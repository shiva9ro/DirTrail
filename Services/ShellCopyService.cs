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
    // Ordinary recycle confirmation is suppressed; irreversible deletion still warns.
    internal const uint DeleteOperationFlags = 0x00080000u | 0x0010u | 0x4000u;
    // All COM objects are created, used and released on this operation's STA.
    public static Task<bool> CopyAsync(IEnumerable<string> sources, string destination, IntPtr owner)
        => RunAsync(sources, destination, owner, Operation.Copy);

    public static Task<bool> MoveAsync(IEnumerable<string> sources, string destination, IntPtr owner)
        => RunAsync(sources, destination, owner, Operation.Move);

    public static Task<bool> DeleteAsync(IEnumerable<string> sources, IntPtr owner)
        => RunAsync(sources, null, owner, Operation.Delete);

    public static Task<bool> RenameAsync(string source, string name, IntPtr owner)
    {
        ValidateName(name);
        return RunAsync(new[] { source }, null, owner, Operation.Rename, name);
    }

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

    private static Task<bool> RunAsync(IEnumerable<string> sources, string? destination, IntPtr owner, Operation kind, string? name = null)
    {
        string[] paths = sources.ToArray();
        Guid status = OperationCenter.Begin(OperationTitle(kind), paths, destination);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { lock (HistoryGate) { completion.SetResult(Execute(paths, destination, owner, kind, name, status)); } }
            catch (Exception ex) { AppLog.Write("file-operation", $"kind={kind} destination={destination}", ex); completion.SetException(ex); }
        }) { IsBackground = true, Name = "Shell file operation" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static string OperationTitle(Operation kind) => kind switch
    { Operation.Copy => "コピー", Operation.Move => "移動", Operation.Delete => "削除", _ => "名前の変更" };

    private static bool Execute(string[] sources, string? destination, IntPtr owner, Operation kind, string? name, Guid? statusId = null)
    {
        Guid status = statusId ?? OperationCenter.Begin(OperationTitle(kind), sources, destination);
        OperationCenter.Start(status);
        try
        {
            bool success = ExecuteCore(sources, destination, owner, kind, name, status);
            OperationCenter.Complete(status, success);
            return success;
        }
        catch (Exception ex) { OperationCenter.Complete(status, false, ex.Message); throw; }
    }

    private static bool ExecuteCore(string[] sources, string? destination, IntPtr owner, Operation kind, string? name, Guid status)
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

        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        IFileOperation? operation = null;
        var items = new List<IntPtr>();
        var copied = new CopySink(paths, target, status);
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
            // Recycle when possible; Shell must warn before irreversible deletion (e.g. UNC).
            // Rename progress is already shown by OperationCenter. FOF_SILENT suppresses only
            // the Shell progress window; errors and collision/permission prompts remain enabled.
            uint flags = kind == Operation.Delete ? DeleteOperationFlags : kind == Operation.Rename ? 0x0004u : 0;
            operation.SetOperationFlags(flags | (duplicateInPlace ? 0x0008u : 0));
            if (!_replaying)
            {
                _redoCopies.Clear();
                if (kind is not (Operation.Copy or Operation.Move)) _undoCopies.Clear();
            }
            sinkPointer = Marshal.GetComInterfaceForObject(copied, typeof(ICopyProgress));
            operation.Advise(sinkPointer, out cookie);
            advised = true;
            IntPtr folder = target is null ? IntPtr.Zero : CreateItem(target);
            if (folder != IntPtr.Zero) items.Add(folder);
            foreach (string path in paths)
            {
                IntPtr item = CreateItem(path);
                items.Add(item);
                switch (kind)
                {
                    case Operation.Copy: operation.CopyItem(item, folder, name, IntPtr.Zero); break;
                    case Operation.Move: operation.MoveItem(item, folder, name, IntPtr.Zero); break;
                    case Operation.Delete: operation.DeleteItem(item, IntPtr.Zero); break;
                    case Operation.Rename: operation.RenameItem(item, name!, IntPtr.Zero); break;
                }
            }
            OperationCenter.Progress(status, 0, 0);
            int hr = operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            AppLog.Write("file-operation", $"kind={kind} count={paths.Length} destination={target} hr=0x{hr:X8} aborted={aborted}");
            if (aborted) return false; // May have copied a subset; caller must refresh.
            Marshal.ThrowExceptionForHR(hr);
            return true;
        }
        finally
        {
            if (operation is not null && advised)
                try { operation.Unadvise(cookie); } catch (COMException) { }
            if (operation is not null) Marshal.FinalReleaseComObject(operation);
            if (sinkPointer != IntPtr.Zero) Marshal.Release(sinkPointer);
            if (kind is Operation.Copy or Operation.Move && !_replaying) RecordCopies(copied, kind == Operation.Move);
            foreach (IntPtr item in items) Marshal.Release(item);
            OleUninitialize();
        }
    }

    internal static bool IsSameOrChild(string target, string source)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        return string.Equals(target, source, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(Path.EndsInDirectorySeparator(source) ? source : source + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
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
