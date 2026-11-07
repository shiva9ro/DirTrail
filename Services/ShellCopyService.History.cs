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
    private sealed record CopyRecord(string Source, string Target, string Stamp, string SourceStamp, bool Move);
    private const int HistoryLimit = 20;
    // Each stack entry is one user operation, including all selected items.
    private static readonly LinkedList<CopyRecord[]> _undoCopies = new(), _redoCopies = new();
    private static void PushHistory(LinkedList<CopyRecord[]> history, CopyRecord[] batch)
    {
        history.AddLast(batch);
        if (history.Count > HistoryLimit) history.RemoveFirst();
    }
    private static bool _replaying;
    internal static string? HistoryAction(bool redo, out bool busy)
    {
        busy = !Monitor.TryEnter(HistoryGate);
        if (busy) return null;
        try { var history = redo ? _redoCopies : _undoCopies; return history.Last is null ? null : history.Last.Value[0].Move ? "移動" : "コピー"; }
        finally { Monitor.Exit(HistoryGate); }
    }
    internal static Task<string[]> UndoCopyAsync(IntPtr owner, bool redo = false)
    {
        var result = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            lock (HistoryGate)
            {
                try
                {
                    var history = redo ? _redoCopies : _undoCopies;
                    if (history.Count == 0) throw new InvalidOperationException(redo ? "やり直せる操作はありません。" : "元に戻せる操作はありません。");
                    var batch = history.Last!.Value;
                    foreach (var entry in batch)
                    {
                        if (redo)
                        {
                            if (File.Exists(entry.Target) || Directory.Exists(entry.Target) || Stamp(entry.Source) != entry.SourceStamp)
                                throw new IOException("コピー元またはコピー先が変更されています。やり直しは行いません。");
                        }
                        else if (Stamp(entry.Target) != entry.Stamp || (entry.Move && (File.Exists(entry.Source) || Directory.Exists(entry.Source))))
                            throw new IOException("操作後に項目が変更されたか、元の場所に同名の項目があります。取り消しは行いません。");
                    }
                    _replaying = true;
                    foreach (var entry in batch)
                    {
                        bool done = redo
                            ? Execute(new[] { entry.Source }, Path.GetDirectoryName(entry.Target), owner, entry.Move ? Operation.Move : Operation.Copy, Path.GetFileName(entry.Target))
                            : entry.Move ? Execute(new[] { entry.Target }, Path.GetDirectoryName(entry.Source), owner, Operation.Move, Path.GetFileName(entry.Source))
                            : Execute(new[] { entry.Target }, null, owner, Operation.Delete, null);
                        if (!done) throw new IOException("操作を中断しました。一覧を確認してください。");
                    }
                    history.RemoveLast();
                    if (redo) PushHistory(_undoCopies, batch.Select(entry => entry with { Stamp = Stamp(entry.Target) }).ToArray());
                    else PushHistory(_redoCopies, batch.Select(entry => entry.Move ? entry with { SourceStamp = Stamp(entry.Source) } : entry).ToArray());
                    result.SetResult(batch.SelectMany(entry => new[] { Path.GetDirectoryName(entry.Target)!, Path.GetDirectoryName(entry.Source)! }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                }
                catch (Exception ex) { _undoCopies.Clear(); _redoCopies.Clear(); result.SetException(ex); }
                finally { _replaying = false; }
            }
        }) { IsBackground = true, Name = "Copy undo" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return result.Task;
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

    private static void RecordCopies(CopySink sink, bool move)
    {
        if (sink.Unsafe) { _undoCopies.Clear(); return; }
        try
        {
            var batch = sink.Results.Select(pair => new CopyRecord(pair.Source, pair.Target, Stamp(pair.Target), move ? "" : Stamp(pair.Source), move)).ToArray();
            if (batch.Length > 0) PushHistory(_undoCopies, batch);
        }
        catch { _undoCopies.Clear(); } // Copy itself succeeded, but cannot be safely reversed.
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class CopySink : ICopyProgress
    {
        private readonly HashSet<string> _sources;
        private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr, string> _movingSources = new();
        public readonly List<(string Source, string Target)> Results = new();
        public bool Unsafe;
        private readonly Guid? _status;
        public CopySink(string[] sources, string? target, Guid? status = null)
        {
            _status = status;
            _sources = new(sources, StringComparer.OrdinalIgnoreCase);
            if (target is not null)
                foreach (string source in sources)
                {
                    string proposed = Path.Combine(target, Path.GetFileName(source));
                    if (File.Exists(proposed) || Directory.Exists(proposed)) _existing.Add(proposed);
                }
        }
        public int StartOperations() => 0;
        public int FinishOperations(int hr) => 0;
        public int PreRenameItem(uint flags, IntPtr item, string name) => 0;
        public int PostRenameItem(uint flags, IntPtr item, string name, int hr, IntPtr created) => 0;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr folder, string name)
        {
            try { _movingSources[item] = ItemPath(item); } catch { Unsafe = true; }
            return 0;
        }
        public int PostMoveItem(uint flags, IntPtr item, IntPtr folder, string name, int hr, IntPtr created) => PostCopyItem(flags, item, folder, name, hr, created);
        public int PreCopyItem(uint flags, IntPtr item, IntPtr folder, string name) => 0;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr folder, string name, int hr, IntPtr created)
        {
            try
            {
                string source = _movingSources.TryGetValue(item, out var original) ? original : ItemPath(item);
                AppLog.Write("file-operation-item", $"source={source} hr=0x{hr:X8} created={created != IntPtr.Zero}");
                if (hr < 0 && _status is { } id)
                    OperationCenter.Issue(id, $"処理できなかった項目: {source} (0x{hr:X8})");
                if (!_sources.Contains(source)) return 0;
                if (hr < 0 || created == IntPtr.Zero) { Unsafe = true; return 0; }
                string target = ItemPath(created);
                if (_existing.Contains(target)) Unsafe = true; // Replacement/merge is not reversible by deleting the target.
                else Results.Add((source, target));
            }
            catch { Unsafe = true; }
            return 0;
        }
        public int PreDeleteItem(uint flags, IntPtr item) => 0;
        public int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr created) => 0;
        public int PreNewItem(uint flags, IntPtr folder, string name) => 0;
        public int PostNewItem(uint flags, IntPtr folder, string name, string template, uint attributes, int hr, IntPtr created) => 0;
        public int UpdateProgress(uint total, uint done)
        {
            if (_status is { } id) OperationCenter.Progress(id, total, done);
            return 0;
        }
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
    private static string ItemPath(IntPtr pointer)
    {
        var item = (IHistoryShellItem)Marshal.GetObjectForIUnknown(pointer);
        try { item.GetDisplayName(0x80058000, out var text); try { return Marshal.PtrToStringUni(text)!; } finally { Marshal.FreeCoTaskMem(text); } }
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
