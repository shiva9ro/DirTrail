using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

public static partial class ShellCopyService
{
    private enum Operation { Copy, Move, Delete, Rename }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true,
        CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle OpenDeleteProbe(
        string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    private static string CopyOrigin(string path)
    {
        const string prefix = ".DirTrail-copy-";
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(name[prefix.Length..], "N", out var id) ? $" copyId={id:N}" : "";
    }

    private static void DiagnoseDeleteFailure(Guid status, string root)
    {
        string tag = $"id={status:N}{CopyOrigin(root)}";
        try
        {
            // A new open tests current access only. Never set delete disposition or follow a junction.
            const uint deleteAccess = 0x10000, backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
            void Inspect(string path, FileAttributes attributes)
            {
                int error;
                using (var handle = OpenDeleteProbe(path, deleteAccess, FileShare.ReadWrite | FileShare.Delete,
                    IntPtr.Zero, FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero))
                    error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
                AppLog.Write("file-operation", $"phase=delete-probe {tag} win32={error} attributes={attributes} path={path}");
            }

            var attributes = File.GetAttributes(root);
            Inspect(root, attributes);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return;
            // Bound SMB traffic even if a large tree remains. Close enumeration before probing.
            var pending = new Queue<DirectoryInfo>();
            pending.Enqueue(new DirectoryInfo(root));
            int remaining = 16;
            while (pending.TryDequeue(out var directory))
            {
                var entries = directory.EnumerateFileSystemInfos().Take(remaining + 1).ToArray();
                foreach (var entry in entries)
                {
                    if (remaining-- == 0)
                    {
                        AppLog.Write("file-operation", $"phase=delete-probe {tag} truncated=True");
                        return;
                    }
                    Inspect(entry.FullName, entry.Attributes);
                    if (entry is DirectoryInfo child && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        pending.Enqueue(child);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("file-operation", $"phase=delete-probe-failed {tag} root={root}", ex);
        }
    }
    private const uint WantNukeWarning = 0x4000u;
    private const uint RecycleOnDelete = 0x00080000u;
    private const uint SilentProgress = 0x0004u; // FOF_SILENT
    private const uint NoConfirmation = 0x0010u;
    private const uint NoErrorUi = 0x0400u;
    private const int OperationAborted = unchecked((int)0x80004004);
    internal const uint DeleteOperationFlags = RecycleOnDelete | WantNukeWarning | SilentProgress;
    // All COM objects are created, used and released on this operation's STA.
    public static Task<bool> CopyAsync(IEnumerable<string> sources, string destination, IntPtr owner)
        => RunAsync(sources, destination, owner, Operation.Copy);

    public static Task<bool> MoveAsync(IEnumerable<string> sources, string destination, IntPtr owner)
        => RunAsync(sources, destination, owner, Operation.Move);

    public static Task<bool> DeleteAsync(IEnumerable<string> sources, IntPtr owner, bool permanent = false)
        => RunAsync(sources, null, owner, Operation.Delete, forcePermanentDelete: permanent);

    public static Task<bool> RenameAsync(string source, string name, IntPtr owner, bool extensionConfirmed = false)
    {
        ValidateName(name);
        return RunAsync(new[] { source }, null, owner, Operation.Rename, name, extensionConfirmed);
    }

    internal static bool ChangesExtension(string source, string name) =>
        !string.Equals(Path.GetExtension(source), Path.GetExtension(name), StringComparison.OrdinalIgnoreCase);

    internal static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException("有効なファイル名を入力してください（末尾の空白・ピリオドは使用できません）。");
        string stem = name.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }.Contains(stem, StringComparer.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && "123456789¹²³".Contains(stem[3])))
            throw new ArgumentException("Windowsで予約された名前は使用できません。");
    }

    private static Task<bool> RunAsync(IEnumerable<string> sources, string? destination, IntPtr owner, Operation kind, string? name = null, bool extensionConfirmed = false, bool forcePermanentDelete = false)
    {
        string[] paths = sources.Select(Path.GetFullPath).ToArray();
        destination = destination is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        bool transfer = kind is Operation.Copy or Operation.Move;
        var writes = new List<string>();
        if (kind != Operation.Copy) writes.AddRange(paths);
        if (destination is not null)
        {
            foreach (string path in paths)
            {
                // Shell can choose a new name for a copy within the same folder.
                string source = Path.TrimEndingDirectorySeparator(path);
                writes.Add(kind == Operation.Copy && string.Equals(Path.GetDirectoryName(source), destination, StringComparison.OrdinalIgnoreCase)
                    ? destination : Path.Combine(destination, name ?? Path.GetFileName(source)));
            }
        }
        if (kind == Operation.Rename)
            writes.Add(Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0]))!, name!));
        Guid status = OperationCenter.Begin(OperationTitle(kind), paths, destination, canCancel: true);
        if (kind == Operation.Copy && destination is not null)
            writes.Add(CopyStagingPath(destination, status));
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueMutation(transfer, kind == Operation.Copy ? paths : Array.Empty<string>(), writes.ToArray(), finish =>
        {
            try
            {
                var thread = new Thread(() => RunMutation(completion, finish, () => Execute(paths, destination, owner, kind, name, status, extensionConfirmed: extensionConfirmed, forcePermanentDelete: forcePermanentDelete),
                    ex => AppLog.Write("file-operation", $"kind={kind} destination={destination}", ex)))
                    { IsBackground = true, Name = "Shell file operation" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch (Exception ex)
            {
                OperationCenter.CompleteFailure(status, ex);
                finish();
                completion.SetException(ex);
            }
        }, status, () => completion.SetResult(false));
        return completion.Task;
    }

    private sealed record Mutation(bool Transfer, string[] Reads, string[] Writes, Action<Action> Start,
        Guid? Status, Action? CancelPending);
    private static readonly List<Mutation> PendingMutations = new();
    private static readonly List<Mutation> RunningMutations = new();
    private static readonly object MutationGate = new();
    private static bool _undoRunning;

    private static void EnqueueMutation(bool transfer, string[] reads, string[] writes, Action<Action> start,
        Guid? status = null, Action? cancelPending = null)
    {
        lock (MutationGate)
        {
            if (status is { } id && OperationCenter.IsCancellationRequested(id))
            {
                OperationCenter.Complete(id, false);
                cancelPending!.Invoke();
                return;
            }
            PendingMutations.Add(new(transfer, reads, writes, start, status, cancelPending));
            StartMutations();
        }
    }

    internal static void Cancel(Guid id)
    {
        lock (MutationGate)
        {
            if (!OperationCenter.RequestCancellation(id)) return;
            int index = PendingMutations.FindIndex(mutation => mutation.Status == id);
            if (index < 0) return;
            var mutation = PendingMutations[index];
            PendingMutations.RemoveAt(index);
            OperationCenter.Complete(id, false);
            mutation.CancelPending!.Invoke();
            StartMutations();
        }
    }

    // Called under MutationGate. Transfer requests share one FIFO lane.
    private static void StartMutations()
    {
        if (_undoRunning) return;
        for (int i = 0; i < PendingMutations.Count; i++)
        {
            Mutation next = PendingMutations[i];
            if (RunningMutations.Any(other => Conflicts(next, other)) ||
                PendingMutations.Take(i).Any(other => Conflicts(next, other))) continue;
            PendingMutations.RemoveAt(i--);
            RunningMutations.Add(next);
            _ = Task.Run(() => next.Start(() =>
            {
                lock (MutationGate)
                {
                    RunningMutations.Remove(next);
                    StartMutations();
                }
            }));
        }
    }

    private static void RunMutation<T>(TaskCompletionSource<T> completion, Action finish, Func<T> work, Action<Exception>? report = null)
    {
        T value = default!;
        Exception? error = null;
        try { value = work(); }
        catch (Exception ex) { error = ex; report?.Invoke(ex); }
        finally { finish(); }
        if (error is null) completion.SetResult(value);
        else completion.SetException(error);
    }

    private static bool Conflicts(Mutation first, Mutation second)
    {
        static bool Overlaps(string[] a, string[] b) =>
            a.Any(left => b.Any(right => IsSameOrChild(left, right) || IsSameOrChild(right, left)));
        return (first.Transfer && second.Transfer) ||
            Overlaps(first.Writes, second.Writes) || Overlaps(first.Writes, second.Reads) ||
            Overlaps(first.Reads, second.Writes);
    }

    private static string OperationTitle(Operation kind) => kind switch
    { Operation.Copy => "コピー", Operation.Move => "移動", Operation.Delete => "削除", _ => "名前の変更" };

    private static bool Execute(string[] sources, string? destination, IntPtr owner, Operation kind, string? name, Guid? statusId = null,
        Action<CopySink>? capture = null, bool extensionConfirmed = false, bool forcePermanentDelete = false)
    {
        Guid status = statusId ?? OperationCenter.Begin(OperationTitle(kind), sources, destination);
        OperationCenter.Start(status);
        var timing = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (kind == Operation.Copy)
                AppLog.Write("file-operation", $"kind=Copy phase=begin id={status:N} count={sources.Length} elapsedMs=0");
            if (AppLog.DetailedLogging && kind is Operation.Copy or Operation.Delete)
                AppLog.Write("file-operation", $"kind={kind} phase=execute id={status:N} source={System.Text.Json.JsonSerializer.Serialize(sources)} destination={destination}");
            bool success = !OperationCenter.IsCancellationRequested(status)
                && ExecuteCore(sources, destination, owner, kind, name, status, capture, extensionConfirmed: extensionConfirmed, forcePermanentDelete: forcePermanentDelete);
            if (AppLog.DetailedLogging && kind is Operation.Copy or Operation.Delete)
                AppLog.Write("file-operation", $"kind={kind} phase=returned id={status:N} success={success}");
            OperationCenter.Complete(status, success);
            if (kind == Operation.Copy)
                AppLog.Write("file-operation", $"kind=Copy phase=end id={status:N} success={success} elapsedMs={timing.ElapsedMilliseconds}");
            return success;
        }
        catch (Exception ex)
        {
            if (kind == Operation.Copy)
                AppLog.Write("file-operation", $"kind=Copy phase=error id={status:N} elapsedMs={timing.ElapsedMilliseconds}", ex);
            if (AppLog.DetailedLogging && kind is Operation.Copy or Operation.Delete)
                AppLog.Write("file-operation", $"kind={kind} phase=failed id={status:N}", ex);
            OperationCenter.CompleteFailure(status, ex);
            throw;
        }
    }

    private static bool ExecuteCore(string[] sources, string? destination, IntPtr owner, Operation kind, string? name, Guid status,
        Action<CopySink>? capture, bool recycleOnly = false, bool extensionConfirmed = false,
        Action<string, int>? onRecycleLock = null, bool forcePermanentDelete = false)
    {
        string? target = destination is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (target is not null && !Directory.Exists(target)) throw new DirectoryNotFoundException(target);
        string[] paths = sources.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) throw new InvalidOperationException("操作対象がありません。");
        foreach (string source in paths)
        {
            if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("操作対象が見つかりません。", source);
            if (string.Equals(Path.TrimEndingDirectorySeparator(source), Path.TrimEndingDirectorySeparator(Path.GetPathRoot(source)!), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ドライブまたは共有のルートは操作できません。");
            if (target is not null && Directory.Exists(source) && IsSameOrChild(target, source))
                throw new InvalidOperationException("フォルダー自身またはその配下にはコピー・移動できません。");
        }
        // Moving to the current parent is a no-op, never a duplicate or an overwrite.
        if (kind == Operation.Move)
            paths = paths.Where(path => !string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)), target, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (paths.Length == 0) return true;

        if (kind == Operation.Rename && !_replaying && !extensionConfirmed && File.Exists(paths[0]) &&
            ChangesExtension(paths[0], name!) &&
            OperationCenter.Confirm(status, new("RenameExtensionPrompt", "Rename",
                paths, Items: new[] { new OperationPromptItem(paths[0], Path.Combine(Path.GetDirectoryName(paths[0])!, name!)) })) != OperationDecision.Proceed)
            return false;

        if (kind == Operation.Delete && !recycleOnly && !_replaying)
        {
            var permanent = forcePermanentDelete ? paths : paths.Where(RequiresPermanentDeletion).ToArray();
            var recycle = paths.Except(permanent, StringComparer.OrdinalIgnoreCase).ToArray();
            if (permanent.Length > 0 && OperationCenter.Confirm(status,
                new("PermanentDeletePrompt", "PermanentDelete", permanent)) != OperationDecision.Proceed) return false;
            if (OperationCenter.IsCancellationRequested(status)) return false;
            if (recycle.Length > 0 && !RecycleWithLockPrompt(recycle, owner, status, capture))
                return false;
            Exception? deletionFailure = null;
            int deleted = 0;
            var lockedFiles = new List<(string Path, IOException Error, (FileAttributes Attributes, long Size, DateTime Modified)? Snapshot)>();
            void DeletePermanent(string path)
            {
                string tag = $"kind=Delete id={status:N}{CopyOrigin(path)}";
                try
                {
                    var attributes = File.GetAttributes(path);
                    AppLog.Write("file-operation-item", $"{tag} phase=delete-start attributes={attributes} path={path}");
                    if ((attributes & FileAttributes.Directory) != 0)
                        DeletePermanentDirectory(path, attributes, owner, status);
                    else File.Delete(path);
                    deleted++;
                    OperationCenter.ItemCompleted(status);
                    AppLog.Write("file-operation-item", $"kind=Delete engine=FileSystem id={status:N} source={path} completed=True");
                }
                catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020) && File.Exists(path))
                {
                    lockedFiles.Add((path, ex, MoveDestination(path)));
                    AppLog.Write("file-operation-item", $"{tag} phase=delete-locked path={path} reason={ex.Message}", ex);
                    DiagnoseDeleteFailure(status, path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    deletionFailure = ex;
                    OperationCenter.Issue(status, $"{path}: {ex.Message}", errorCode: ex.HResult, path: path);
                    AppLog.Write("file-operation-item", $"kind=Delete engine=FileSystem id={status:N} source={path} completed=False{CopyOrigin(path)} reason={ex.Message}", ex);
                    DiagnoseDeleteFailure(status, path);
                }
                finally
                {
                    // Recursive deletion can modify the tree before reporting a failure.
                    lock (HistoryGate) _redoCopies.Clear();
                    InvalidateTransferHistory(false, paths, "", "permanent-delete", affectedTargets: new[] { path });
                }
            }
            for (int i = 0; i < permanent.Length; i++)
            {
                if (OperationCenter.IsCancellationRequested(status)) return false;
                DeletePermanent(permanent[i]);
                OperationCenter.Progress(status, (uint)permanent.Length, (uint)(i + 1));
            }
            while (lockedFiles.Count > 0)
            {
                var failed = lockedFiles.ToArray();
                lockedFiles.Clear();
                var prompt = new OperationPrompt("OperationLockedDeletePrompt", "OperationRetry",
                    failed.Select(file => file.Path).ToArray(), CanProceed: failed.Any(file => file.Snapshot is not null));
                bool retry = OperationCenter.Confirm(status, prompt) == OperationDecision.Proceed;
                foreach (var (path, error, snapshot) in failed)
                {
                    if (retry && !OperationCenter.IsCancellationRequested(status))
                    {
                        if (snapshot is not null && File.Exists(path) && MoveDestination(path) == snapshot)
                        {
                            DeletePermanent(path);
                            continue;
                        }
                        deletionFailure = error;
                        OperationCenter.Issue(status, $"{path}: {UiText.Get("OperationRetryTargetChanged")}", path: path);
                    }
                    else
                    {
                        deletionFailure = error;
                        OperationCenter.Issue(status, $"{path}: {error.Message}", errorCode: error.HResult, path: path, reviewed: prompt.WasShown);
                    }
                }
            }
            return recycle.Length > 0 || deleted > 0 || deletionFailure is null;
        }

        if (kind == Operation.Copy)
        {
            bool? copiedFiles = null;
            TryCopyFileSystemItems(paths, target!, owner, name, status, ref copiedFiles);
            if (copiedFiles.HasValue) return copiedFiles.Value;
        }

        Func<string, bool>? validateMove = null;
        if (kind == Operation.Move)
        {
            string Output(string source) => Path.Combine(target!, name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(source)));
            var approved = new Dictionary<string, (FileAttributes Attributes, long Size, DateTime Modified)?>(StringComparer.OrdinalIgnoreCase);
            var destinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var conflicts = new List<OperationPromptItem>();
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool replaceable = true;
            void Inspect(string source, string output, string root)
            {
                if (OperationCenter.IsCancellationRequested(status)) return;
                var state = MoveDestination(output);
                if (!approved.TryAdd(output, state))
                    throw new IOException($"移動先に同じ名前の項目が複数あります: {output}");
                destinations[source] = output;
                if (state is not { } existing) return;
                conflicts.Add(new(source, output));
                skip.Add(root);
                var attributes = File.GetAttributes(source);
                bool sourceDirectory = attributes.HasFlag(FileAttributes.Directory);
                if ((attributes | existing.Attributes).HasFlag(FileAttributes.ReparsePoint) ||
                    sourceDirectory != existing.Attributes.HasFlag(FileAttributes.Directory))
                {
                    replaceable = false;
                    return;
                }
                if (sourceDirectory)
                    foreach (string child in Directory.EnumerateFileSystemEntries(source))
                        Inspect(child, Path.Combine(output, Path.GetFileName(child)), root);
            }
            foreach (string path in paths)
                Inspect(path, Output(path), path);
            if (OperationCenter.IsCancellationRequested(status)) return false;
            if (conflicts.Count > 0)
            {
                var decision = OperationCenter.Confirm(status, new("MoveConflictPrompt", "OperationReplace", conflicts.Select(conflict => conflict.OtherPath!).ToArray(),
                    CanSkip: true, CanProceed: replaceable, Items: conflicts.ToArray()), skip);
                if (decision == OperationDecision.Cancel) return false;
                if (decision == OperationDecision.Skip)
                    paths = paths.Where(path => !skip.Contains(path)).ToArray();
                if (paths.Length == 0) return true;
            }
            validateMove = source => !destinations.TryGetValue(source, out string? output) ||
                MoveDestination(output) == approved[output];
        }

        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        IFileOperation? operation = null;
        var items = new List<IntPtr>();
        var copied = new CopySink(paths, target, status) { RecycleOnly = recycleOnly, ValidateMove = validateMove, OnRecycleLock = onRecycleLock };
        capture?.Invoke(copied);
        uint cookie = 0;
        bool advised = false;
        IntPtr sinkPointer = IntPtr.Zero;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!;
            operation = (IFileOperation)Activator.CreateInstance(type)!;
            operation.SetOwnerWindow(owner);
            // Same-folder copy means duplication, not overwriting the source. Let
            // Shell choose a unique name. Cross-folder collisions retain normal prompts.
            bool duplicateInPlace = kind == Operation.Copy && paths.All(path => string.Equals(
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)), target, StringComparison.OrdinalIgnoreCase));
            // Recycle when possible and ask Shell to warn before permanent deletion.
            // OperationCenter shows progress. Shell still handles error and confirmation prompts.
            uint flags = kind == Operation.Delete ? DeleteOperationFlags : SilentProgress;
            if (recycleOnly) flags = RecycleOnDelete | SilentProgress | NoConfirmation | NoErrorUi;
            if (kind == Operation.Move) flags |= NoConfirmation;
            if (duplicateInPlace) flags |= 0x0008u;
            operation.SetOperationFlags(flags);
            if (!_replaying && kind is Operation.Copy or Operation.Move)
                lock (HistoryGate) _redoCopies.Clear();
            sinkPointer = Marshal.GetComInterfaceForObject(copied, typeof(ICopyProgress));
            operation.Advise(sinkPointer, out cookie);
            advised = true;
            IntPtr folder = target is null ? IntPtr.Zero : CreateItem(target);
            if (folder != IntPtr.Zero) items.Add(folder);
            // Resolve the batch before writing. A source can exist even when the
            // Shell cannot parse its full path, particularly for long UNC paths.
            var shellSources = new List<IntPtr>();
            var fallbackSources = new List<(string Source, string Target)>();
            var proposedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (kind == Operation.Copy)
                foreach (string path in paths)
                    proposedTargets.Add(Path.Combine(target!, name ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path))));
            foreach (string path in paths)
            {
                if (OperationCenter.IsCancellationRequested(status)) return false;
                IntPtr item;
                try { item = CreateItem(path); }
                catch (Exception ex) when (kind == Operation.Copy &&
                    ex.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x800700CE) &&
                    File.Exists(path))
                {
                    string output = Path.Combine(target!, name ?? Path.GetFileName(path));
                    if (string.Equals(path, output, StringComparison.OrdinalIgnoreCase))
                    {
                        string stem = Path.GetFileNameWithoutExtension(output);
                        string extension = Path.GetExtension(output);
                        for (int suffix = 1; ; suffix++)
                        {
                            string duplicateName = suffix == 1 ? $"{stem} - Copy" : $"{stem} - Copy ({suffix})";
                            output = Path.Combine(target!, duplicateName + extension);
                            if (!proposedTargets.Contains(output) && !Path.Exists(output)) break;
                        }
                        proposedTargets.Add(output);
                    }
                    if (Path.Exists(output) || fallbackSources.Any(entry => string.Equals(entry.Target, output, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException($"コピー先に同名の項目があります: {output}", ex);
                    AppLog.Write("file-operation", $"kind=Copy fallback=File.Copy source={path} destination={output}", ex);
                    fallbackSources.Add((path, output));
                    continue;
                }
                items.Add(item);
                shellSources.Add(item);
            }
            foreach (IntPtr item in shellSources)
            {
                switch (kind)
                {
                    case Operation.Copy: operation.CopyItem(item, folder, name, IntPtr.Zero); break;
                    case Operation.Move: operation.MoveItem(item, folder, name, IntPtr.Zero); break;
                    case Operation.Delete: operation.DeleteItem(item, IntPtr.Zero); break;
                    case Operation.Rename: operation.RenameItem(item, name!, IntPtr.Zero); break;
                }
            }
            OperationCenter.Progress(status, 0, 0);
            if (kind == Operation.Copy && AppLog.DetailedLogging)
                copied.BeginDiagnostics(flags, paths.Length, Path.GetPathRoot(paths[0]), Path.GetPathRoot(target!));
            if (kind == Operation.Delete)
            {
                int uncCount = paths.Count(path =>
                    path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
                    (path.StartsWith(@"\\", StringComparison.Ordinal) &&
                        !path.StartsWith(@"\\?\", StringComparison.Ordinal) &&
                        !path.StartsWith(@"\\.\", StringComparison.Ordinal)));
                AppLog.Write("file-operation", $"kind=Delete phase=begin id={status:N} count={paths.Length} uncCount={uncCount} flags=0x{flags:X8} ownerSet={owner != IntPtr.Zero}");
            }
            if (shellSources.Count > 0)
            {
                if (OperationCenter.IsCancellationRequested(status)) return false;
                int hr = operation.PerformOperations();
                operation.GetAnyOperationsAborted(out bool aborted);
                copied.TraceProgress($"returned hr=0x{hr:X8} aborted={aborted}");
                AppLog.Write("file-operation", $"kind={kind} count={shellSources.Count} hr=0x{hr:X8} aborted={aborted} id={status:N}");
                if (OperationCenter.IsCancellationRequested(status) || (hr < 0 && copied.CancellationObserved))
                    return false;
                if (recycleOnly && hr < 0 && !copied.HasDeleteItemFailure)
                    Marshal.ThrowExceptionForHR(hr);
                if (aborted)
                    return false; // May have copied a subset; caller must refresh.
                if (!recycleOnly || !copied.HasDeleteItemFailure) Marshal.ThrowExceptionForHR(hr);
            }
            foreach (var (source, output) in fallbackSources)
            {
                if (OperationCenter.IsCancellationRequested(status)) return false;
                // A destination may have appeared since preflight, including
                // during the Shell portion of this batch.
                File.Copy(source, output, overwrite: false);
                copied.Results.Add((source, output));
                OperationCenter.ItemCompleted(status);
                AppLog.Write("file-operation-item", $"source={source} fallback=File.Copy destination={output} completed=True");
            }
            return true;
        }
        finally
        {
            if (operation is not null && advised)
                try { operation.Unadvise(cookie); } catch (COMException) { }
            if (operation is not null) Marshal.FinalReleaseComObject(operation);
            if (sinkPointer != IntPtr.Zero) Marshal.Release(sinkPointer);
            if (!_replaying && kind is Operation.Copy or Operation.Move)
                RecordCopies(copied, kind == Operation.Move, paths, target!);
            if (!_replaying)
            {
                lock (HistoryGate)
                {
                    if (kind == Operation.Delete) copied.RecordDeletes();
                    if (kind == Operation.Rename) copied.RecordRename();
                }
            }
            foreach (IntPtr item in items) Marshal.Release(item);
            OleUninitialize();
        }
    }

    private static bool RecycleWithLockPrompt(string[] paths, IntPtr owner, Guid status, Action<CopySink>? capture)
    {
        var locked = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        while (!OperationCenter.IsCancellationRequested(status))
        {
            locked.Clear();
            bool completed = ExecuteCore(paths, null, owner, Operation.Delete, null, status, capture,
                recycleOnly: true, onRecycleLock: (path, error) => locked[path] = error);
            if (locked.Count == 0) return completed;

            var stamps = locked.Keys.ToDictionary(path => path, path => File.Exists(path) ? MoveDestination(path) : null,
                StringComparer.OrdinalIgnoreCase);
            var prompt = new OperationPrompt("OperationLockedDeletePrompt", "OperationRetry", locked.Keys.ToArray(),
                CanProceed: stamps.Values.Any(stamp => stamp is not null));
            if (OperationCenter.Confirm(status, prompt) != OperationDecision.Proceed)
            {
                foreach (var (path, error) in locked)
                    OperationCenter.Issue(status, $"{path} (0x{error:X8})", errorCode: error, path: path,
                        reviewed: prompt.WasShown);
                return completed;
            }

            var retryPaths = new List<string>();
            foreach (var (path, stamp) in stamps)
            {
                if (stamp is not null && File.Exists(path) && MoveDestination(path) == stamp) retryPaths.Add(path);
                else OperationCenter.Issue(status, $"{path}: {UiText.Get("OperationRetryTargetChanged")}", path: path);
            }
            if (retryPaths.Count == 0) return completed;
            paths = retryPaths.ToArray();
        }
        return false;
    }

    private static (FileAttributes Attributes, long Size, DateTime Modified)? MoveDestination(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes, (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
                ? new FileInfo(path).Length : 0, File.GetLastWriteTimeUtc(path));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    static partial void TryCopyFileSystemItems(string[] paths, string target, IntPtr owner, string? name, Guid status, ref bool? result);

    private static bool RequiresPermanentDeletion(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal)))
            return true;
        string volumePath = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        var driveType = new DriveInfo(Path.GetPathRoot(volumePath)!).DriveType;
        return driveType is DriveType.Network or DriveType.Removable
            || RequiresPermanentDeletionOnLocalVolume(path);
    }

    static partial void CheckRecyclingDisabled(string path, ref bool disabled);
    private static bool RequiresPermanentDeletionOnLocalVolume(string path)
    {
        bool disabled = false;
        CheckRecyclingDisabled(path, ref disabled);
        return disabled;
    }

    internal static bool IsSameOrChild(string target, string source)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        return string.Equals(target, source, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(Path.EndsInDirectorySeparator(source) ? source : source + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    private static void DeletePermanentDirectory(string path, FileAttributes attributes, IntPtr owner, Guid status)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(path);
            return;
        }
        try { Directory.Delete(path, recursive: true); }
        // Recursive deletion can wrap ERROR_ACCESS_DENIED in a generic IOException.
        catch (IOException ex) when (ex.HResult is unchecked((int)0x80070005) or unchecked((int)0x80131620))
        {
            if (!TryDeleteReadOnlyDirectories(path, owner, status)) throw;
        }
        catch (UnauthorizedAccessException)
        {
            if (!TryDeleteReadOnlyDirectories(path, owner, status)) throw;
        }
    }

    private static bool TryDeleteReadOnlyDirectories(string path, IntPtr owner, Guid status)
    {
        // Inspect what survived the first attempt. Never hand files, links or a
        // partially deleted tree containing either to the silent Shell operation.
        var directories = new List<string> { path };
        bool readOnly = false;
        for (int i = 0; i < directories.Count; i++)
        {
            if (OperationCenter.IsCancellationRequested(status)) return false;
            var attributes = File.GetAttributes(directories[i]);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return false;
            readOnly |= (attributes & FileAttributes.ReadOnly) != 0;
            foreach (var entry in new DirectoryInfo(directories[i]).EnumerateFileSystemInfos())
            {
                if (entry is not DirectoryInfo || entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
                directories.Add(entry.FullName);
            }
        }
        if (!readOnly) return false;
        for (int i = directories.Count - 1; i >= 0; i--)
        {
            if (OperationCenter.IsCancellationRequested(status)) return false;
            string current = directories[i];
            var attributes = File.GetAttributes(current);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if (!attributes.HasFlag(FileAttributes.ReadOnly))
            {
                Directory.Delete(current);
                continue;
            }
            if (Directory.EnumerateFileSystemEntries(current).Any()) return false;
            AppLog.Write("file-operation", $"kind=Delete engine=Shell phase=readonly-directory id={status:N} path={current}");
            DeleteEmptyDirectoryWithShell(current, owner);
        }
        return true;
    }

    private static void DeleteEmptyDirectoryWithShell(string path, IntPtr owner)
    {
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        IFileOperation? operation = null;
        IntPtr item = IntPtr.Zero;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!;
            operation = (IFileOperation)Activator.CreateInstance(type)!;
            operation.SetOwnerWindow(owner);
            operation.SetOperationFlags(SilentProgress | NoConfirmation | NoErrorUi);
            item = CreateItem(path);
            operation.DeleteItem(item, IntPtr.Zero);
            Marshal.ThrowExceptionForHR(operation.PerformOperations());
            operation.GetAnyOperationsAborted(out bool aborted);
            if (aborted) throw new IOException(path);
            try { _ = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            throw new IOException(path);
        }
        catch (COMException ex) { throw new IOException(ex.Message, ex); }
        finally
        {
            if (item != IntPtr.Zero) Marshal.Release(item);
            if (operation is not null) Marshal.FinalReleaseComObject(operation);
            OleUninitialize();
        }
    }

    private static IntPtr CreateItem(string path)
    {
        var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IntPtr item));
        return item;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern void OleUninitialize();

    // Declaration order follows shobjidl_core.h; unused slots are retained for ABI correctness.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr folder);
        void CopyItem(IntPtr item, IntPtr folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr folder);
        void DeleteItem(IntPtr item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string template, IntPtr sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
