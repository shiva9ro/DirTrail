using System.Runtime.InteropServices;

public static class ShellEngine
{
    internal static Task Run(string source, string target, CancellationToken token, Action<uint,uint> progress)
        => RunCore(() => Copy(source, target, token, progress));

    internal static Task RunOperation(string kind, string source, string target, CancellationToken token)
        => RunCore(() => Copy(source, target, token, (_, _) => { }, kind));

    internal static Task RunCore(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void Copy(string source, string target, CancellationToken token, Action<uint,uint> progress, string kind = "legacy")
    {
        Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
        IFileOperation? operation = null;
        var items = new List<IntPtr>();
        var fallback = new List<(string Source, string Destination)>();
        IntPtr sink = IntPtr.Zero;
        uint? cookie = null;
        try
        {
            operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!)!;
            operation.SetOwnerWindow(IntPtr.Zero);
            operation.SetOperationFlags(kind == "legacy" ? 0x0004u : 0x0614u | (kind == "recycle" ? 0x00080000u : 0u));
            var callbacks = new Sink(token, progress);
            sink = Marshal.GetComInterfaceForObject(callbacks, typeof(ICopyProgress));
            operation.Advise(sink, out uint registration);
            cookie = registration;
            var folder = CreateItem(target);
            items.Add(folder);
            foreach (string path in Directory.EnumerateFileSystemEntries(source))
            {
                token.ThrowIfCancellationRequested();
                try { items.Add(CreateItem(path)); }
                catch (Exception ex) when (kind == "legacy" && File.Exists(path) &&
                    ex.HResult is unchecked((int)0x80070002) or unchecked((int)0x80070003) or unchecked((int)0x800700CE))
                {
                    fallback.Add((path, Path.Combine(target, Path.GetFileName(path))));
                }
            }
            foreach (IntPtr item in items.Skip(1))
                if (kind == "move") operation.MoveItem(item, folder, null, IntPtr.Zero);
                else if (kind is "delete" or "recycle") operation.DeleteItem(item, IntPtr.Zero);
                else operation.CopyItem(item, folder, null, IntPtr.Zero);
            if (items.Count > 1)
            {
                token.ThrowIfCancellationRequested();
                int hr = operation.PerformOperations();
                operation.GetAnyOperationsAborted(out bool aborted);
                token.ThrowIfCancellationRequested();
                if (aborted) throw new IOException("Shell aborted the copy.");
                Marshal.ThrowExceptionForHR(hr);
                Marshal.ThrowExceptionForHR(callbacks.Error);
            }
            foreach (var pair in fallback)
            {
                token.ThrowIfCancellationRequested();
                File.Copy(pair.Source, pair.Destination, overwrite: false);
            }
        }
        finally
        {
            if (operation is not null)
            {
                if (cookie is uint value)
                    try { operation.Unadvise(value); } catch (COMException) { }
                Marshal.FinalReleaseComObject(operation);
            }
            if (sink != IntPtr.Zero) Marshal.Release(sink);
            foreach (IntPtr item in items) Marshal.Release(item);
            OleUninitialize();
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Sink(CancellationToken token, Action<uint,uint> progress) : ICopyProgress
    {
        public int Error { get; private set; }
        private int Check() => token.IsCancellationRequested ? unchecked((int)0x800704C7) : 0;
        public int StartOperations() => Check();
        public int FinishOperations(int hr) { if (hr < 0) Error = hr; return 0; }
        public int PreRenameItem(uint f, IntPtr i, string n) => Check();
        public int PostRenameItem(uint f, IntPtr i, string n, int hr, IntPtr c) => 0;
        public int PreMoveItem(uint f, IntPtr i, IntPtr d, string n) => Check();
        public int PostMoveItem(uint f, IntPtr i, IntPtr d, string n, int hr, IntPtr c) { if (hr < 0) Error = hr; return Check(); }
        public int PreCopyItem(uint f, IntPtr i, IntPtr d, string n) => Check();
        public int PostCopyItem(uint f, IntPtr i, IntPtr d, string n, int hr, IntPtr c)
        { if (hr < 0) Error = hr; return Check(); }
        public int PreDeleteItem(uint f, IntPtr i) => Check();
        public int PostDeleteItem(uint f, IntPtr i, int hr, IntPtr c) { if (hr < 0) Error = hr; return Check(); }
        public int PreNewItem(uint f, IntPtr d, string n) => Check();
        public int PostNewItem(uint f, IntPtr d, string n, string t, uint a, int hr, IntPtr c) => 0;
        public int UpdateProgress(uint total, uint done) { progress(done, total); return Check(); }
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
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

