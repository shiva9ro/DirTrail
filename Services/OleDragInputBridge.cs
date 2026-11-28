using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DirTrail.Services;

// The WinUI pointer pipeline can consume WM_LBUTTONUP before OLE sees it.
// Monitor the *physical* mouse state on a worker timer: a WM_TIMER callback on
// the DoDragDrop STA can be starved by OLE's modal message loop.
// Only post mouse moves to OLE's own clipboard/capture window in our process.
internal sealed class OleDragInputBridge : IDisposable
{
    private const uint WmMouseMove = 0x0200;
    private const int VkLeftButton = 0x01;

    private readonly uint _uiThread = GetCurrentThreadId();
    private readonly uint _process = (uint)Environment.ProcessId;
    private readonly Timer _timer;
    private int _working;
    private int _disposed;
    private int _lastKeys = -1;
    private bool _reportedUnexpectedCapture;
    private bool _reportedMissingWindow;

    private readonly Func<string>? _diagnosticSnapshot;
    private long _lastDiagnosticTick;
    private IntPtr _lastDiagnosticWindow;

    internal OleDragInputBridge(Func<string>? diagnosticSnapshot = null)
    {
        _diagnosticSnapshot = diagnosticSnapshot;
        _timer = new Timer(Tick, null, 0, 16);
    }

    private void Tick(object? state)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _working, 1) != 0) return;
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            TraceCursor();
            // GetCapture() checks only the *calling* thread. This callback is on
            // a worker thread, so query the GUI state of the DoDragDrop thread.
            IntPtr capture = IntPtr.Zero;
            var info = new GuiThreadInfo { cbSize = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (GetGUIThreadInfo(_uiThread, ref info)) capture = info.hwndCapture;
            if (capture == IntPtr.Zero)
                capture = FindThreadWindow(_uiThread, _process, "CLIPBRDWNDCLASS");
            if (capture == IntPtr.Zero)
            {
                if (!_reportedMissingWindow)
                {
                    _reportedMissingWindow = true;
                    OleFileReceiver.Log("OLE input bridge: no OLE capture/clipboard window yet");
                }
                return;
            }

            uint thread = GetWindowThreadProcessId(capture, out uint process);
            var name = new StringBuilder(128);
            GetClassName(capture, name, name.Capacity);
            if (!IsOleCapture(thread, process, name.ToString(), _uiThread, _process))
            {
                if (!_reportedUnexpectedCapture)
                {
                    _reportedUnexpectedCapture = true;
                    OleFileReceiver.Log($"OLE input bridge ignored capture=0x{capture.ToInt64():X} class={name} thread={thread} process={process}");
                }
                return;
            }

            if (!GetCursorPos(out var point) || !ScreenToClient(capture, ref point)) return;
            uint keys = MouseKeys(Down(VkLeftButton), Down(2), Down(4), Down(0x10), Down(0x11));
            if (Volatile.Read(ref _disposed) != 0) return;
            bool posted = PostMessage(capture, WmMouseMove, new UIntPtr(keys), PackPoint(point.X, point.Y));
            // Log transitions, especially the first physical button release.
            if (Interlocked.Exchange(ref _lastKeys, unchecked((int)keys)) != unchecked((int)keys) || !posted)
                OleFileReceiver.Log($"OLE input bridge capture=0x{capture.ToInt64():X} keys={keys} posted={posted}");
        }
        catch (Exception ex)
        {
            OleFileReceiver.Log("OLE input bridge " + ex.Message);
        }
        finally { Volatile.Write(ref _working, 0); }
    }

    private void TraceCursor()
    {
        if (!AppLog.DetailedLogging || _diagnosticSnapshot is null) return;
        long now = Environment.TickCount64;
        if (now - _lastDiagnosticTick < 200 || !GetCursorPos(out var point)) return;
        IntPtr window = WindowFromPoint(point);
        if (window == _lastDiagnosticWindow && now - _lastDiagnosticTick < 1000) return;
        _lastDiagnosticWindow = window;
        _lastDiagnosticTick = now;
        uint thread = GetWindowThreadProcessId(window, out uint process);
        var name = new StringBuilder(128);
        GetClassName(window, name, name.Capacity);
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        bool cursorOk = GetCursorInfo(ref cursor);
        int cursorError = cursorOk ? 0 : Marshal.GetLastWin32Error();
        IntPtr prohibited = LoadCursor(IntPtr.Zero, (IntPtr)32648);
        OleFileReceiver.Log($"Source monitor screen=({point.X},{point.Y}) cursorWindow=0x{window.ToInt64():X} " +
            $"class={name} pid={process} tid={thread} physicalLeft={Down(1)} escape={Down(0x1B)} " +
            $"cursorOk={cursorOk} cursorError={cursorError} cursorFlags={cursor.Flags} cursorHandle=0x{cursor.Cursor:X} " +
            $"prohibitedHandle=0x{prohibited:X} {_diagnosticSnapshot()}");
    }

    internal static bool IsOleCapture(uint thread, uint process, string name, uint expectedThread, uint expectedProcess) =>
        thread == expectedThread && process == expectedProcess && name == "CLIPBRDWNDCLASS";

    internal static IntPtr FindThreadWindow(uint thread, uint process, string className)
    {
        IntPtr result = IntPtr.Zero;
        for (IntPtr candidate = FindWindowEx(new IntPtr(-3), IntPtr.Zero, className, null);
             candidate != IntPtr.Zero;
             candidate = FindWindowEx(new IntPtr(-3), candidate, className, null))
        {
            if (GetWindowThreadProcessId(candidate, out uint owner) == thread && owner == process)
                return candidate;
        }
        EnumThreadWindows(thread, (candidate, _) =>
        {
            var name = new StringBuilder(128);
            GetClassName(candidate, name, name.Capacity);
            if (name.ToString() != className || GetWindowThreadProcessId(candidate, out uint owner) != thread || owner != process)
                return true;
            result = candidate;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    internal static uint MouseKeys(bool left, bool right, bool middle, bool shift, bool control) =>
        (left ? 1u : 0) | (right ? 2u : 0) | (middle ? 16u : 0) | (shift ? 4u : 0) | (control ? 8u : 0);
    internal static IntPtr PackPoint(int x, int y) => new(unchecked((int)((uint)(ushort)x | ((uint)(ushort)y << 16))));
    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _timer.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size; public uint Flags; public IntPtr Cursor; public Point Position; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo
    {
        public uint cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public Rect rcCaret;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref Point point);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
