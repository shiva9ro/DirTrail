using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

// Property sheets may outlive ShellExecuteEx and use another Shell thread.
// Keep this OLE apartment pumping until the main window actually closes.
internal static class ShellProperties
{
    private sealed record Request(string[] Paths, IntPtr Owner, TaskCompletionSource<bool> Completion);
    private static readonly object Gate = new();
    private static readonly ConcurrentQueue<Request> Pending = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static bool _started, _stopped;

    internal static Task ShowAsync(string[] paths, IntPtr owner)
    {
        if (paths.Length == 0) return Task.CompletedTask;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            if (_stopped) return Task.FromException(new InvalidOperationException(UiText.Get("AppExiting")));
            if (owner == IntPtr.Zero || !IsWindow(owner))
                return Task.FromException(new InvalidOperationException(UiText.Get("PropertiesOwnerMissing")));
            if (Pending.Count >= 8)
                return Task.FromException(new InvalidOperationException(UiText.Get("PropertiesOpening")));
            if (!_started)
            {
                var thread = new Thread(Run) { IsBackground = true, Name = "Shell properties STA" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                _started = true;
            }
            PropertySheetDiagnostics.Track(owner);
            Pending.Enqueue(new((string[])paths.Clone(), owner, completion));
            Wake.Set();
        }
        return completion.Task;
    }

    internal static void Shutdown()
    {
        lock (Gate) { _stopped = true; Wake.Set(); }
        PropertySheetDiagnostics.Stop();
        // Never join a Shell thread from the UI thread: handlers may send HWND messages.
    }

    internal static void SetOwnedWindowsVisible(IntPtr owner, bool visible)
    {
        if (owner != IntPtr.Zero) ShowOwnedPopups(owner, visible);
    }

    private static bool Stopped { get { lock (Gate) return _stopped; } }
    private static void Run()
    {
        bool initialized = false;
        try
        {
            Marshal.ThrowExceptionForHR(OleInitialize(IntPtr.Zero));
            initialized = true;
            var handles = new[] { Wake.SafeWaitHandle.DangerousGetHandle() };
            while (!Stopped)
            {
                if (Pending.TryDequeue(out var request))
                {
                    try
                    {
                        if (!IsWindow(request.Owner)) throw new InvalidOperationException(UiText.Get("WindowClosed"));
                        SignaturePropertyFilter.Track(request.Owner);
                        AppLog.Write("shell-properties", $"launch count={request.Paths.Length} owner=0x{request.Owner.ToInt64():X} thread={Environment.CurrentManagedThreadId}");
                        if (request.Paths.Length == 1)
                        {
                            var info = new ExecuteInfo {
                                Size = Marshal.SizeOf<ExecuteInfo>(), Mask = 0x0000000C | 0x00000100,
                                Window = request.Owner, Verb = "properties", File = request.Paths[0], Show = 1
                            };
                            bool success = ShellExecuteExW(ref info);
                            int error = Marshal.GetLastWin32Error();
                            AppLog.Write("shell-properties", $"ShellExecuteEx returned success={success} error={(success ? 0 : error)} path={request.Paths[0]} apartment-retained=True");
                            if (!success) throw new Win32Exception(error);
                        }
                        else
                        {
                            // Preserve the combined multi-selection sheet, with the real owner.
                            LegacyContextMenu.ShowPropertiesCore(request.Paths, request.Owner);
                        }
                        request.Completion.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write("shell-properties", "launch failed", ex);
                        request.Completion.TrySetException(ex);
                    }
                }
                while (PeekMessage(out var message, IntPtr.Zero, 0, 0, 1))
                {
                    if (message.Id == 0x12) { Shutdown(); break; }
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
                if (!Stopped && Pending.IsEmpty)
                    MsgWaitForMultipleObjectsEx(1, handles, 0xFFFFFFFF, 0x04FF, 0x0004);
            }
        }
        catch (Exception ex) { AppLog.Write("shell-properties", "apartment failed", ex); }
        finally
        {
            SignaturePropertyFilter.Stop();
            Shutdown();
            while (Pending.TryDequeue(out var request))
                request.Completion.TrySetException(new InvalidOperationException(UiText.Get("PropertiesEnded")));
            if (initialized) OleUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ExecuteInfo
    {
        public int Size; public uint Mask; public IntPtr Window;
        public string? Verb, File, Parameters, Directory;
        public int Show; public IntPtr Instance, IdList;
        public string? Class;
        public IntPtr ClassKey; public uint HotKey; public IntPtr IconOrMonitor, Process;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window; public uint Id; public UIntPtr WParam; public IntPtr LParam;
        public uint Time; public int X, Y; public uint Private;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShellExecuteExW(ref ExecuteInfo info);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowOwnedPopups(IntPtr owner, bool show);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint timeout, uint mask, uint flags);
}
