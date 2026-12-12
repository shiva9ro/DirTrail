using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

public static partial class ShellCopyService
{
    private static readonly object HistoryGate = new();
    private abstract record HistoryRecord;
    private sealed record CopyRecord(string Source, string Target, string Stamp, string SourceStamp, bool Move) : HistoryRecord;
    private sealed record DeleteRecord(string OriginalPath, string RecyclePath, string? RestoredStamp = null) : HistoryRecord;
    private sealed record CreateRecord(string Path, bool Folder, string Stamp, DateTime LastWrite, byte[]? Contents) : HistoryRecord;
    private sealed record RenameRecord(string Source, string Target, string Stamp) : HistoryRecord;
    private const int HistoryLimit = 20;
    private const int CopyEngineDontProcessChildren = 0x00270008;
    // Each stack entry is one user operation, including all selected items.
    private static readonly LinkedList<HistoryRecord[]> _undoCopies = new(), _redoCopies = new();
    private static void PushHistory(LinkedList<HistoryRecord[]> history, HistoryRecord[] batch)
    {
        history.AddLast(batch);
        if (history.Count > HistoryLimit) history.RemoveFirst();
    }
    private static bool _replaying;
    internal static string? HistoryAction(bool redo, out bool busy)
    {
        lock (MutationGate)
        {
            busy = _undoRunning || RunningMutations.Count != 0 || PendingMutations.Count != 0;
            if (busy) return null;
        }
        busy = !Monitor.TryEnter(HistoryGate);
        if (busy) return null;
        try
        {
            var history = redo ? _redoCopies : _undoCopies;
            return history.Last?.Value[0] switch
            {
                DeleteRecord => "削除",
                CreateRecord => "新規作成",
                RenameRecord => "名前の変更",
                CopyRecord copy => copy.Move ? "移動" : "コピー",
                _ => null
            };
        }
        finally { Monitor.Exit(HistoryGate); }
    }
    internal static Task<string[]> UndoCopyAsync(IntPtr owner, bool redo = false,
        Func<string, IntPtr, Task>? restoreRecycleItem = null)
    {
        var completion = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (MutationGate)
        {
            if (_undoRunning || RunningMutations.Count != 0 || PendingMutations.Count != 0)
                return Task.FromException<string[]>(new InvalidOperationException("ファイル操作の完了後に実行してください。"));
            _undoRunning = true;
        }
        void FinishUndo()
        {
            lock (MutationGate)
            {
                _undoRunning = false;
                StartMutations();
            }
        }
        string[] Replay()
        {
            lock (HistoryGate)
            {
                var history = redo ? _redoCopies : _undoCopies;
                if (history.Last is not { } node)
                    throw new InvalidOperationException(redo ? "やり直せる操作はありません。" : "元に戻せる操作はありません。");
                try
                {
                    if (node.Value is DeleteRecord[] deleted)
                        return redo ? RedoDeleted(deleted, owner) : RestoreDeleted(deleted, owner, restoreRecycleItem);
                    if (node.Value[0] is CreateRecord or RenameRecord)
                        return ReplayItemHistory(history, owner, redo);

                    var batch = (CopyRecord[])node.Value;
                    var completed = new List<CopyRecord>();
                    int consumed = 0;
                    _replaying = true;
                    try
                    {
                        foreach (var entry in batch)
                        {
                            // Discard a stale entry so the next request can reach older history.
                            string input = redo ? entry.Source : entry.Target;
                            string? output = redo ? entry.Target : entry.Move ? entry.Source : null;
                            bool stale;
                            try
                            {
                                stale = Stamp(input) != (redo ? entry.SourceStamp : entry.Stamp) ||
                                    (output is not null && (File.Exists(output) || Directory.Exists(output)));
                            }
                            catch (FileNotFoundException) { stale = true; }
                            catch (DirectoryNotFoundException) { stale = true; }
                            if (stale)
                            {
                                consumed++;
                                throw new IOException("対象が変更されたか、同名の項目があります。この項目の履歴を除外しました。");
                            }

                            bool done;
                            try
                            {
                                done = output is null
                                    ? Execute(new[] { input }, null, owner, Operation.Delete, null)
                                    : Execute(new[] { input }, Path.GetDirectoryName(output), owner,
                                        entry.Move ? Operation.Move : Operation.Copy, Path.GetFileName(output));
                            }
                            catch
                            {
                                // A failed Shell call can have already modified the item.
                                consumed++;
                                throw;
                            }

                            if (!done)
                            {
                                // Keep a cancelled entry only while its preconditions still hold.
                                if ((!File.Exists(input) && !Directory.Exists(input)) ||
                                    (output is not null && (File.Exists(output) || Directory.Exists(output))))
                                    consumed++;
                                throw new IOException("操作を中断しました。残りの履歴を保持しました。");
                            }

                            consumed++;
                            if ((!redo || entry.Move) && (File.Exists(input) || Directory.Exists(input)))
                                throw new IOException("処理した項目が元の場所に残っています。一覧を確認してください。");
                            completed.Add(redo ? entry with { Stamp = Stamp(entry.Target) }
                                : entry.Move ? entry with { SourceStamp = Stamp(entry.Source) } : entry);
                        }
                    }
                    finally
                    {
                        if (consumed == batch.Length) history.Remove(node);
                        else if (consumed > 0) node.Value = batch[consumed..];
                        if (completed.Count > 0)
                            PushHistory(redo ? _undoCopies : _redoCopies, completed.ToArray());
                    }
                    return batch.SelectMany(entry => new[] { Path.GetDirectoryName(entry.Target)!, Path.GetDirectoryName(entry.Source)! }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
                finally { _replaying = false; }
            }
        }
        var thread = new Thread(() => RunMutation(completion, FinishUndo, Replay))
            { IsBackground = true, Name = "Copy undo" };
        try { thread.SetApartmentState(ApartmentState.STA); thread.Start(); }
        catch (Exception ex) { FinishUndo(); completion.SetException(ex); }
        return completion.Task;
    }

    internal static Task<string> CreateWithHistoryAsync(string path, bool folder, byte[]? contents)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueMutation(false, Array.Empty<string>(), new[] { path }, finish => RunMutation(completion, finish, () =>
        {
            string created = NewItemService.CreateExact(path, folder, contents);
            try
            {
                var record = new CreateRecord(path, folder, Stamp(path), File.GetLastWriteTimeUtc(path), contents);
                lock (HistoryGate) { _redoCopies.Clear(); PushHistory(_undoCopies, new HistoryRecord[] { record }); }
            }
            catch (Exception ex)
            {
                lock (HistoryGate) _redoCopies.Clear();
                AppLog.Write("file-operation", "Could not record creation for undo.", ex);
            }
            return created;
        }));
        return completion.Task;
    }

    private static bool MatchesCreatedFile(string path, byte[]? contents)
    {
        using var file = File.OpenRead(path);
        if (file.Length != (contents?.Length ?? 0)) return false;
        if (contents is null) return true;
        Span<byte> actual = stackalloc byte[contents.Length];
        file.ReadExactly(actual);
        return actual.SequenceEqual(contents);
    }

    private static string[] ReplayItemHistory(LinkedList<HistoryRecord[]> history, IntPtr owner, bool redo)
    {
        string path;
        HistoryRecord next;
        var entry = history.Last!.Value[0];
        _replaying = true;
        if (entry is CreateRecord created)
        {
            path = created.Path;
            if (redo)
            {
                NewItemService.CreateExact(path, created.Folder, created.Contents);
                if (created.Folder) Directory.SetLastWriteTimeUtc(path, created.LastWrite);
                else File.SetLastWriteTimeUtc(path, created.LastWrite);
                next = created with { Stamp = Stamp(path) };
            }
            else
            {
                if (Stamp(path) != created.Stamp ||
                    (created.Folder ? Directory.EnumerateFileSystemEntries(path).Any() : !MatchesCreatedFile(path, created.Contents)))
                    throw new IOException("作成した項目が変更されています。取り消せません。");
                // Non-recursive removal also refuses a folder populated after the preflight.
                if (created.Folder) Directory.Delete(path);
                else
                {
                    if (!Execute(new[] { path }, null, owner, Operation.Delete, null))
                        throw new IOException("新規作成の取り消しが中断されました。");
                    CheckRestoreDestination(path);
                }
                next = created;
            }
        }
        else
        {
            var rename = (RenameRecord)entry;
            string from = redo ? rename.Source : rename.Target;
            path = redo ? rename.Target : rename.Source;
            if (Stamp(from) != rename.Stamp) throw new IOException("名前を変更した項目が変更されています。");
            if (!string.Equals(from, path, StringComparison.OrdinalIgnoreCase)) CheckRestoreDestination(path);
            if (!Execute(new[] { from }, null, owner, Operation.Rename, Path.GetFileName(path)))
                throw new IOException("名前変更の取り消し・やり直しが中断されました。");
            next = rename with { Stamp = Stamp(path) };
        }
        history.RemoveLast();
        PushHistory(redo ? _undoCopies : _redoCopies, new[] { next });
        return new[] { Path.GetDirectoryName(path)! };
    }

    private static string[] RestoreDeleted(DeleteRecord[] batch, IntPtr owner, Func<string, IntPtr, Task>? restore)
    {
        if (restore is null) throw new InvalidOperationException("ごみ箱の復元処理を利用できません。");
        foreach (var entry in batch) CheckRestoreDestination(entry.OriginalPath);

        int restored = 0;
        var redo = new List<DeleteRecord>();
        try
        {
            foreach (var entry in batch)
            {
                CheckRestoreDestination(entry.OriginalPath);
                restore(entry.RecyclePath, owner).GetAwaiter().GetResult();
                // The Shell verb can return successfully even if its dialog was cancelled.
                File.GetAttributes(entry.OriginalPath);
                restored++;
                try { redo.Add(entry with { RestoredStamp = Stamp(entry.OriginalPath) }); }
                catch (Exception ex) { AppLog.Write("file-operation-undo", "Could not record restored item for redo.", ex); }
            }
        }
        finally
        {
            if (restored == batch.Length) _undoCopies.RemoveLast();
            else if (restored > 0) _undoCopies.Last!.Value = batch[restored..];
            if (redo.Count > 0) PushHistory(_redoCopies, redo.ToArray());
        }
        return batch.Select(entry => Path.GetDirectoryName(entry.OriginalPath)!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] RedoDeleted(DeleteRecord[] batch, IntPtr owner)
    {
        var paths = batch.Select(entry => entry.OriginalPath).ToArray();
        foreach (var entry in batch)
            if (Stamp(entry.OriginalPath) != entry.RestoredStamp)
                throw new IOException("復元した項目が変更されています。削除のやり直しは行いません。");

        _replaying = true;
        CopySink? sink = null;
        try
        {
            if (!Execute(paths, null, owner, Operation.Delete, null, capture: value => sink = value))
                throw new IOException("削除のやり直しが中断されました。");
            if (paths.Any(path => File.Exists(path) || Directory.Exists(path)))
                throw new IOException("削除できなかった項目があります。一覧を確認してください。");
        }
        finally
        {
            var recycled = sink?.RecycledItems().Select(item => new DeleteRecord(item.OriginalPath, item.RecyclePath)).ToArray()
                ?? Array.Empty<DeleteRecord>();
            var recycledPaths = recycled.Select(entry => entry.OriginalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var remaining = batch.Where(entry => !recycledPaths.Contains(entry.OriginalPath) &&
                (File.Exists(entry.OriginalPath) || Directory.Exists(entry.OriginalPath))).ToArray();
            if (remaining.Length == 0) _redoCopies.RemoveLast();
            else _redoCopies.Last!.Value = remaining;
            if (recycled.Length > 0) PushHistory(_undoCopies, recycled);
        }
        return paths.Select(path => Path.GetDirectoryName(path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void CheckRestoreDestination(string path)
    {
        try { File.GetAttributes(path); }
        catch (FileNotFoundException)
        {
            if ((File.GetAttributes(Path.GetDirectoryName(path)!) & FileAttributes.Directory) != 0) return;
            throw;
        }
        throw new IOException("元の場所に同名の項目があります。削除を取り消せません。");
    }

    private static string Stamp(string path)
    {
        // Metadata only: detect edits/extra children without reading file contents. Never traverse links.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count = 0;
        void Add(string item)
        {
            if (++count > 10000) throw new IOException("取り消し記録の項目数上限を超えています。");
            var attrs = File.GetAttributes(item);
            if ((attrs & FileAttributes.ReparsePoint) != 0) throw new IOException("リンクを含むコピーは取り消し対象外です。");
            bool dir = (attrs & FileAttributes.Directory) != 0;
            string data = $"{Path.GetRelativePath(path, item)}|{(int)attrs}|{File.GetLastWriteTimeUtc(item).Ticks}|{(dir ? 0 : new FileInfo(item).Length)}\n";
            hash.AppendData(Encoding.UTF8.GetBytes(data));
            if (dir) foreach (string child in Directory.EnumerateFileSystemEntries(item).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) Add(child);
        }
        Add(path); return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void RecordCopies(CopySink sink, bool move, string[] sources, string destination)
    {
        if (sink.Unsafe)
        {
            InvalidateTransferHistory(move, sources, destination, "untracked-transfer", affectedTargets: sink.UntrackedTargets);
            return;
        }
        try
        {
            var batch = sink.Results.Select(pair => new CopyRecord(pair.Source, pair.Target, Stamp(pair.Target), move ? "" : Stamp(pair.Source), move)).ToArray();
            if (batch.Length > 0)
                lock (HistoryGate) PushHistory(_undoCopies, batch);
        }
        catch (Exception ex) { InvalidateTransferHistory(move, sources, destination, "stamp-failed", ex); }
    }

    private static void InvalidateTransferHistory(bool move, string[] sources, string destination, string reason,
        Exception? error = null, IReadOnlyCollection<string>? affectedTargets = null)
    {
        IEnumerable<string> locations = affectedTargets is { Count: > 0 } ? affectedTargets : new[] { destination };
        if (move) locations = locations.Concat(sources);
        bool Overlaps(string path) => locations.Any(location => IsSameOrChild(path, location) || IsSameOrChild(location, path));
        int removed = 0;
        lock (HistoryGate)
        {
            for (var node = _undoCopies.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.Any(entry => entry switch
                {
                    CopyRecord copy => Overlaps(copy.Source) || Overlaps(copy.Target),
                    DeleteRecord deleted => Overlaps(deleted.OriginalPath),
                    CreateRecord created => Overlaps(created.Path),
                    RenameRecord renamed => Overlaps(renamed.Source) || Overlaps(renamed.Target),
                    _ => true
                }))
                {
                    _undoCopies.Remove(node);
                    removed++;
                }
                node = next;
            }
        }
        AppLog.Write("file-operation-undo", $"transfer-untracked reason={reason} removed={removed} destination={destination}", error);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class CopySink : ICopyProgress
    {
        private readonly HashSet<string> _sources;
        private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr, string> _movingSources = new();
        public readonly List<(string Source, string Target)> Results = new();
        private readonly Dictionary<string, DeleteRecord> _deleted = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr, string> _deleting = new();
        private RenameRecord? _rename;
        internal bool DeletedItemsChanged { get; private set; }
        internal bool RecycleOnly { get; init; }
        public bool Unsafe;
        private bool _unknownTarget;
        private readonly HashSet<string> _replacedTargets = new(StringComparer.OrdinalIgnoreCase);
        internal IReadOnlyCollection<string>? UntrackedTargets => _unknownTarget ? null :
            _replacedTargets.Concat(Results.Select(result => result.Target)).ToArray();
        private readonly Guid? _status;
        private readonly bool _reportProgress;
        private System.Diagnostics.Stopwatch? _progressClock;
        private long _lastProgressMs = -250;
        private int _progressBand = -1;
        private uint _lastTotal;
        private uint _lastDone;

        internal void BeginDiagnostics(uint? flags, int count, string? sourceRoot, string? targetRoot)
        {
            _progressClock = System.Diagnostics.Stopwatch.StartNew();
            string flagDescription = flags is uint value ? $"0x{value:X8}" : "shell-default";
            TraceProgress($"perform flags={flagDescription} count={count} sourceRoot={sourceRoot} targetRoot={targetRoot}");
        }

        internal void TraceProgress(string message)
        {
            if (_progressClock is { } clock)
                AppLog.Write("copy-progress", $"id={_status} elapsedMs={clock.ElapsedMilliseconds} {message}");
        }
        public CopySink(string[] sources, string? target, Guid? status = null, bool reportProgress = true)
        {
            _status = status;
            _reportProgress = reportProgress;
            _sources = new(sources, StringComparer.OrdinalIgnoreCase);
            if (target is not null)
                foreach (string source in sources)
                {
                    string proposed = Path.Combine(target, Path.GetFileName(source));
                    if (File.Exists(proposed) || Directory.Exists(proposed)) _existing.Add(proposed);
                }
        }
        internal bool CancellationObserved { get; private set; }
        private int CheckCancellation()
        {
            if (_status is not { } id || !OperationCenter.IsCancellationRequested(id)) return 0;
            CancellationObserved = true;
            return OperationAborted;
        }
        public int StartOperations() { TraceProgress("start"); return CheckCancellation(); }
        public int FinishOperations(int hr) { TraceProgress($"finish hr=0x{hr:X8} total={_lastTotal} done={_lastDone}"); return 0; }
        public int PreRenameItem(uint flags, IntPtr item, string name) => CheckCancellation();
        public int PostRenameItem(uint flags, IntPtr item, string name, int hr, IntPtr created)
        {
            if (hr < 0)
            {
                if (_status is { } id && !(CancellationObserved && hr is OperationAborted or unchecked((int)0x800704C7)))
                {
                    string source = _sources.Single();
                    OperationCenter.Issue(id, $"{source} (0x{hr:X8})", errorCode: hr, path: source);
                }
                return 0;
            }
            if (created == IntPtr.Zero || _replaying) return 0;
            try
            {
                string source = _sources.Single();
                string target = ItemPath(created);
                if (!string.Equals(source, target, StringComparison.Ordinal))
                {
                    _rename = new RenameRecord(source, target, Stamp(target));
                }
            }
            catch (Exception ex) { AppLog.Write("file-operation", "Could not record rename for undo.", ex); }
            return 0;
        }
        internal void RecordRename()
        {
            if (_rename is null) return;
            _redoCopies.Clear();
            PushHistory(_undoCopies, new HistoryRecord[] { _rename });
        }
        internal Func<string, bool>? ValidateMove { get; init; }
        public int PreMoveItem(uint flags, IntPtr item, IntPtr folder, string name)
        {
            int cancellation = CheckCancellation();
            if (cancellation != 0) return cancellation;
            try
            {
                string source = ItemPath(item);
                if (ValidateMove?.Invoke(source) == false)
                {
                    if (_status is { } id) OperationCenter.Issue(id, $"移動先が確認後に変更されました: {source}");
                    return OperationAborted;
                }
                _movingSources[item] = source;
            }
            catch
            {
                Unsafe = _unknownTarget = true;
                if (ValidateMove is not null) return OperationAborted;
            }
            return 0;
        }
        public int PostMoveItem(uint flags, IntPtr item, IntPtr folder, string name, int hr, IntPtr created) => PostCopyItem(flags, item, folder, name, hr, created);
        public int PreCopyItem(uint flags, IntPtr item, IntPtr folder, string name) => CheckCancellation();
        public int PostCopyItem(uint flags, IntPtr item, IntPtr folder, string name, int hr, IntPtr created)
        {
            if (CancellationObserved && hr is OperationAborted or unchecked((int)0x800704C7)) return 0;
            if (hr is 0x0027000B or 0x00270005) // COPYENGINE_S_PENDING / COPYENGINE_S_USER_IGNORED
            {
                AppLog.Write("file-operation-item", $"phase=post-transfer id={_status:N} hr=0x{hr:X8} created={created != IntPtr.Zero} history=ignored-not-completed");
                return 0;
            }
            try
            {
                string source = _movingSources.TryGetValue(item, out var original) ? original : ItemPath(item);
                if (AppLog.DetailedLogging)
                    AppLog.Write("file-operation-item", $"phase=post-transfer id={_status:N} source={source} hr=0x{hr:X8} created={created != IntPtr.Zero}");
                else if (hr < 0)
                    AppLog.Write("file-operation", $"phase=post-transfer id={_status:N} hr=0x{hr:X8}");
                if (hr < 0 && _status is { } id)
                    OperationCenter.Issue(id, $"処理できなかった項目: {source} (0x{hr:X8})", errorCode: hr, path: source);
                if (!_sources.Contains(source)) return 0;
                if (hr < 0 || created == IntPtr.Zero) { Unsafe = _unknownTarget = true; return 0; }
                string target = ItemPath(created);
                if (_status is { } completedId) OperationCenter.ItemCompleted(completedId);
                if (_existing.Contains(target))
                {
                    Unsafe = true;
                    _replacedTargets.Add(target);
                }
                else Results.Add((source, target));
            }
            catch { Unsafe = _unknownTarget = true; }
            return 0;
        }
        public int PreDeleteItem(uint flags, IntPtr item)
        {
            int cancellation = CheckCancellation();
            if (cancellation != 0) return cancellation;
            if (RecycleOnly && (flags & 0x80u) == 0) // TSF_DELETE_RECYCLE_IF_POSSIBLE
            {
                if (_status is { } status)
                    OperationCenter.Issue(status, "Windowsのごみ箱に移動できないため、削除を中止しました。");
                return OperationAborted;
            }
            AppLog.Write("file-operation-item", $"kind=Delete phase=pre id={_status:N} transferFlags=0x{flags:X8}");
            try { _deleting[item] = ItemPath(item); }
            catch (Exception ex) { AppLog.Write("file-operation", "Could not identify the source item before deletion.", ex); }
            return 0;
        }
        internal Action<string, int>? OnRecycleLock { get; init; }
        internal bool HasDeleteItemFailure { get; private set; }

        public int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created)
        {
            if (CancellationObserved && hr is OperationAborted or unchecked((int)0x800704C7)) return 0;
            if (hr < 0) HasDeleteItemFailure = true;
            AppLog.Write("file-operation-item", $"kind=Delete phase=post id={_status:N} transferFlags=0x{flags:X8} hr=0x{hr:X8} recycled={created != IntPtr.Zero}");
            if (AppLog.DetailedLogging && _deleting.TryGetValue(item, out var deletedPath))
                AppLog.Write("file-operation-item", $"kind=Delete phase=target-result id={_status:N} hr=0x{hr:X8} source={deletedPath}");
            if (_status is { } id && _deleting.TryGetValue(item, out var path))
            {
                if (hr < 0)
                {
                    if (OnRecycleLock is { } locked && _sources.Contains(path) &&
                        hr is unchecked((int)0x80070020) or -2144927705 or -2144927704)
                        locked(path, hr);
                    else
                        OperationCenter.Issue(id, $"{path} (0x{hr:X8})", errorCode: hr, path: path);
                }
                else if (_sources.Contains(path) && (hr is 0 or CopyEngineDontProcessChildren || created != IntPtr.Zero))
                    OperationCenter.ItemCompleted(id);
            }
            else if (hr < 0 && _status is { } unknownId)
                OperationCenter.Issue(unknownId, $"削除できなかった項目があります (0x{hr:X8})", errorCode: hr);
            if (hr < 0) return 0;
            DeletedItemsChanged |= hr is 0 or CopyEngineDontProcessChildren || created != IntPtr.Zero;
            if (created == IntPtr.Zero) return 0;
            try
            {
                string source = _deleting.TryGetValue(item, out var original) ? original : ItemPath(item);
                if (_sources.Contains(source) && !_deleted.ContainsKey(source))
                    _deleted.Add(source, new(source, ItemPath(created)));
            }
            catch (Exception ex) { AppLog.Write("file-operation", "Could not identify the recycled item for undo.", ex); }
            return 0;
        }
        internal void RecordDeletes()
        {
            if (DeletedItemsChanged) _redoCopies.Clear();
            if (_deleted.Count > 0) PushHistory(_undoCopies, _deleted.Values.ToArray());
        }
        internal IEnumerable<(string OriginalPath, string RecyclePath)> RecycledItems()
            => _deleted.Values.Select(entry => (entry.OriginalPath, entry.RecyclePath));
        public int PreNewItem(uint flags, IntPtr folder, string name) => 0;
        public int PostNewItem(uint flags, IntPtr folder, string name, string template, uint attributes, int hr, IntPtr created) => 0;
        public int UpdateProgress(uint total, uint done)
        {
            if (total == 0 || done < total)
            {
                int cancellation = CheckCancellation();
                if (cancellation != 0) return cancellation;
            }
            if (_progressClock is { } clock)
            {
                int band = total == 0 ? 0 : done >= total ? 3 : 100UL * done >= 99UL * total ? 2 : 1;
                long ms = clock.ElapsedMilliseconds;
                if (band != _progressBand || ms - _lastProgressMs >= 250)
                {
                    TraceProgress($"update total={total} done={done}");
                    _progressBand = band;
                    _lastProgressMs = ms;
                }
                _lastTotal = total;
                _lastDone = done;
            }
            if (_reportProgress && _status is { } id) OperationCenter.Progress(id, total, done);
            return 0;
        }
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
    private static string ItemPath(IntPtr pointer)
    {
        var item = (IHistoryShellItem)Marshal.GetObjectForIUnknown(pointer);
        try { item.GetDisplayName(0x80058000, out var text); try { return Marshal.PtrToStringUni(text) ?? throw new IOException("Shell項目を識別できませんでした。"); } finally { Marshal.FreeCoTaskMem(text); } }
        finally { Marshal.ReleaseComObject(item); }
    }
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IHistoryShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
        void GetParent(out IntPtr parent);
        void GetDisplayName(uint name, out IntPtr value);
    }
    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICopyProgress
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IntPtr created);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IntPtr created);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IntPtr created);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created);
        [PreserveSig] int PreNewItem(uint flags, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostNewItem(uint flags, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int hr, IntPtr created);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
