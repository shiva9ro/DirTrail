using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// shldisp.h: BOOL is 32-bit, IBindCtx is reserved/null, HRESULT is preserved for diagnosis.
[ComImport, Guid("3D8B0590-F691-11D2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDataObjectAsyncCapability
{
    [PreserveSig] int SetAsyncMode([MarshalAs(UnmanagedType.Bool)] bool enabled);
    [PreserveSig] int GetAsyncMode([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [PreserveSig] int StartOperation(IntPtr reserved);
    [PreserveSig] int InOperation([MarshalAs(UnmanagedType.Bool)] out bool inOperation);
    [PreserveSig] int EndOperation(int result, IntPtr reserved, uint effect);
}

// Prepared/disposed on the Drop STA. Only marshaled pointers and immutable metadata cross to the worker.
internal sealed class OleDropTransfer : IDisposable
{
    private IntPtr _dataStream, _asyncStream;
    private readonly IDataObjectAsyncCapability? _sourceAsync;
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _operationStarted, _workerStarted;
    private int _endCalled;
    private readonly string _id = Guid.NewGuid().ToString("N");
    internal bool IsAsync => _operationStarted;
    internal Task<bool> Completion => _completion.Task;
    private void Log(string message) => AppLog.Write("native-drop", $"Transfer {_id} {message}");

    internal static IDataObjectAsyncCapability? GetAsyncCapability(IDataObject data)
    {
        IntPtr unknown = Marshal.GetIUnknownForObject(data);
        IntPtr pointer = IntPtr.Zero;
        try
        {
            Guid iid = typeof(IDataObjectAsyncCapability).GUID;
            int hr = Marshal.QueryInterface(unknown, in iid, out pointer);
            AppLog.Write("native-drop", $"Async QueryInterface iid={iid} hr=0x{hr:X8}");
            if (hr < 0) return null;
            var capability = (IDataObjectAsyncCapability)data;
            hr = capability.GetAsyncMode(out bool enabled);
            AppLog.Write("native-drop", $"Async GetAsyncMode hr=0x{hr:X8} enabled={enabled}");
            return hr >= 0 && enabled ? capability : null;
        }
        finally
        {
            if (pointer != IntPtr.Zero) Marshal.Release(pointer);
            Marshal.Release(unknown);
        }
    }

    internal OleDropTransfer(IDataObject source, bool requireAsync)
    {
        _sourceAsync = GetAsyncCapability(source);
        if (requireAsync && _sourceAsync is null)
            throw new NotSupportedException(UiText.Get("DropAsyncUnavailable"));
        try
        {
            Guid iid = typeof(IDataObject).GUID;
            Marshal.ThrowExceptionForHR(CoMarshalInterThreadInterfaceInStream(ref iid, source, out _dataStream));
            if (_sourceAsync is not null)
            {
                iid = typeof(IDataObjectAsyncCapability).GUID;
                Marshal.ThrowExceptionForHR(CoMarshalInterThreadInterfaceInStream(ref iid, _sourceAsync, out _asyncStream));
                int hr = _sourceAsync.StartOperation(IntPtr.Zero);
                Log($"StartOperation hr=0x{hr:X8}");
                Marshal.ThrowExceptionForHR(hr);
                _operationStarted = true;
            }
            Log($"Prepared async={IsAsync}");
        }
        catch { Dispose(); throw; }
    }

    internal void Start(VirtualFileDropService.VirtualFileDescriptor[] descriptors, string destination, IntPtr owner)
    {
        if (_workerStarted) throw new InvalidOperationException("Drop transfer already started.");
        var worker = new Thread(() => Run(descriptors, destination, owner))
            { IsBackground = true, Name = "OLE drop extraction" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        _workerStarted = true;
    }

    private void Run(VirtualFileDropService.VirtualFileDescriptor[] descriptors, string destination, IntPtr owner)
    {
        object? dataInstance = null, asyncInstance = null;
        bool initialized = false, success = false;
        Exception? failure = null;
        string? staging = null;
        try
        {
            Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
            initialized = true;
            Log($"Worker begin thread={Environment.CurrentManagedThreadId} apartment={Thread.CurrentThread.GetApartmentState()}");
            if (_asyncStream != IntPtr.Zero)
                asyncInstance = Unmarshal(ref _asyncStream, typeof(IDataObjectAsyncCapability).GUID);
            dataInstance = Unmarshal(ref _dataStream, typeof(IDataObject).GUID);
            var data = (IDataObject)dataInstance;
            string[] paths;
            if (descriptors.Length != 0)
            {
                staging = Path.Combine(Path.GetTempPath(), "DirTrail-Drop-" + _id);
                Directory.CreateDirectory(staging);
                paths = VirtualFileDropService.StageFiles(data, descriptors, staging);
            }
            else
            {
                // StartOperation has completed and Drop has returned before this read.
                paths = OleFileReceiver.ReadPaths(data, "AsyncDrop", out _);
                if (paths.Length == 0) throw new InvalidDataException(UiText.Get("DropFilesUnavailable"));
            }
            Log($"Copy begin count={paths.Length} destination={destination}");
            // Keep source temporary files alive until the existing Shell copy operation finishes.
            if (PortableLocation.IsPortable(destination))
            {
                PortableDeviceService.CopyPathsAsync(paths, destination, CancellationToken.None).GetAwaiter().GetResult();
                success = true;
            }
            else success = ShellCopyService.CopyAsync(paths, destination, owner).GetAwaiter().GetResult();
            Log($"Copy end completed={success}");
        }
        catch (Exception ex) { failure = ex; Log($"Failed hr=0x{ex.HResult:X8} {ex}"); }
        finally
        {
            if (asyncInstance is IDataObjectAsyncCapability capability)
            {
                Interlocked.Exchange(ref _endCalled, 1);
                int result = failure?.HResult ?? (success ? 0 : unchecked((int)0x800704C7));
                try
                {
                    int hr = capability.EndOperation(result, IntPtr.Zero, success && failure is null ? 1u : 0u);
                    Log($"EndOperation result=0x{result:X8} effect={(success && failure is null ? 1 : 0)} hr=0x{hr:X8}");
                    Marshal.ThrowExceptionForHR(hr);
                }
                catch (Exception ex) { failure ??= ex; Log($"EndOperation failed {ex}"); }
            }
            // Cleanup failures must not leave Completion pending or terminate the worker process.
            try { ReleaseInstance(dataInstance); }
            catch (Exception ex) { failure ??= ex; Log($"Data-object release failed: {ex}"); }
            try { ReleaseInstance(asyncInstance); }
            catch (Exception ex) { failure ??= ex; Log($"Async-interface release failed: {ex}"); }
            if (initialized) OleUninitialize();
            if (staging is not null)
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception ex) { Log($"Staging cleanup failed path={staging}: {ex.Message}"); }
            }
            if (failure is null) _completion.TrySetResult(success);
            else _completion.TrySetException(failure);
        }
    }

    private static object Unmarshal(ref IntPtr stream, Guid iid)
    {
        IntPtr value = stream;
        stream = IntPtr.Zero; // CoGetInterfaceAndReleaseStream consumes it, including on failure.
        Marshal.ThrowExceptionForHR(CoGetInterfaceAndReleaseStream(value, ref iid, out IntPtr pointer));
        try { return Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    private static void ReleaseInstance(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    public void Dispose()
    {
        // Called after Completion, or before Start if queuing failed. Never while the worker is using streams.
        if (_workerStarted && !Completion.IsCompleted) throw new InvalidOperationException("Drop transfer is still running.");
        try
        {
            if (_operationStarted && Interlocked.Exchange(ref _endCalled, 1) == 0)
            {
                int hr = _sourceAsync!.EndOperation(unchecked((int)0x80004005), IntPtr.Zero, 0);
                Log($"EndOperation startup failure hr=0x{hr:X8}");
            }
        }
        finally
        {
            try { ReleaseMarshalStream(ref _dataStream); }
            finally { ReleaseMarshalStream(ref _asyncStream); }
        }
    }

    private static void ReleaseMarshalStream(ref IntPtr stream)
    {
        if (stream == IntPtr.Zero) return;
        IntPtr value = stream;
        stream = IntPtr.Zero;
        // The marshaling packet must be released, not just its containing IStream.
        object? instance = null;
        try
        {
            instance = Marshal.GetObjectForIUnknown(value);
            ((IStream)instance).Seek(0, 0, IntPtr.Zero);
            Marshal.ThrowExceptionForHR(CoReleaseMarshalData(value));
        }
        finally
        {
            try { ReleaseInstance(instance); }
            finally { Marshal.Release(value); }
        }
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int CoMarshalInterThreadInterfaceInStream(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] object value, out IntPtr stream);
    [DllImport("ole32.dll")] private static extern int CoGetInterfaceAndReleaseStream(IntPtr stream, ref Guid iid, out IntPtr value);
    [DllImport("ole32.dll")] private static extern int CoReleaseMarshalData(IntPtr stream);
}
