using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DirTrail.Services;

// Diagnostic-only OLE or legacy Shell receiver (one protocol per test window).
// Kept under the existing type name so MainWindow.xaml.cs requires no changes.
// A separate owned top-level HWND makes the actual mouse target unambiguous.
// No file copy or move is performed.
internal sealed class OleDropDiagnostic : IDisposable
{
    private const uint CS_HREDRAW = 0x0002;
    private const uint CS_VREDRAW = 0x0001;
    private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint WS_VISIBLE = 0x10000000;
    private const int CW_USEDEFAULT = unchecked((int)0x80000000);
    private const uint WM_DROPFILES = 0x0233;
    private const uint WM_NCDESTROY = 0x0082;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_COPYGLOBALDATA = 0x0049;
    private const uint MSGFLT_ALLOW = 1;

    private IntPtr _hwnd;
    private WndProcDelegate? _wndProc;
    private string? _className;
    private IntPtr _instance;
    private bool _disposed;
    private readonly bool _useOle;
    private NativeOleDropTarget? _target;
    private bool _registered;
    private bool _oleInitialized;

    public OleDropDiagnostic(bool useOle) => _useOle = useOle;

    private void Log(string message) => AppLog.Write("drop-diagnostic", message);

    public void Initialize(IntPtr parentHwnd)
    {
        if (_hwnd != IntPtr.Zero || _disposed) return;
        Log($"Init parentHWND=0x{parentHwnd.ToInt64():X} thread={GetCurrentThreadId()}");
        Log($"PID={Environment.ProcessId} architecture={RuntimeInformation.ProcessArchitecture} apartment={System.Threading.Thread.CurrentThread.GetApartmentState()} mode={(_useOle ? "OLE" : "legacy")}");

        try
        {
            if (_useOle)
            {
                int hr = OleInitialize(IntPtr.Zero);
                Log($"OleInitialize HRESULT=0x{hr:X8}");
                if (hr < 0) return;
                _oleInitialized = true;
            }
            _instance = GetModuleHandleW(null);
            _className = "DirTrail.WmDropDiagnostic." + Guid.NewGuid().ToString("N");
            _wndProc = WindowProc; // Hold strong reference while native HWND exists.

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                style = CS_HREDRAW | CS_VREDRAW,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = _instance,
                lpszClassName = _className
            };
            ushort atom = RegisterClassExW(ref wc);
            if (atom == 0)
            {
                Log($"RegisterClassEx FAILED Win32={Marshal.GetLastWin32Error()}");
                return;
            }

            // Owner is the WinUI main window, but this is NOT its child window.
            // It has its own independent on-screen client area / hit-test.
            int x = CW_USEDEFAULT;
            int y = CW_USEDEFAULT;
            if (GetWindowRect(parentHwnd, out RECT parentRect))
            {
                x = parentRect.Left + 50;
                y = parentRect.Top + 100;
            }

            _hwnd = CreateWindowExW(0, _className,
                _useOle ? "OLE TEST - diagnostic only, no copy" : "WM_DROPFILES TEST - diagnostic only, no copy",
                WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                x, y, 600, 230,
                parentHwnd, IntPtr.Zero, _instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Log($"CreateWindowEx FAILED Win32={Marshal.GetLastWin32Error()}");
                return;
            }

            if (_useOle)
            {
                _target = new NativeOleDropTarget(Log);
                int hr = RegisterDragDrop(_hwnd, _target);
                _registered = hr == 0;
                Log($"RegisterDragDrop HWND=0x{_hwnd.ToInt64():X} HRESULT=0x{hr:X8}");
            }
            else
            {
                DragAcceptFiles(_hwnd, true);
                Log($"DragAcceptFiles=true HWND=0x{_hwnd.ToInt64():X}");
                // Preserve the existing legacy test's per-window message filters.
                foreach (uint msg in new[] { WM_DROPFILES, WM_COPYDATA, WM_COPYGLOBALDATA })
                {
                    bool ok = ChangeWindowMessageFilterEx(_hwnd, msg, MSGFLT_ALLOW, IntPtr.Zero);
                    Log($"ChangeWindowMessageFilterEx msg=0x{msg:X4} success={ok}" +
                        (ok ? "" : $" Win32={Marshal.GetLastWin32Error()}"));
                }
            }
            SetTimer(_hwnd, new UIntPtr(1), 1000, IntPtr.Zero);

            if (GetWindowRect(_hwnd, out RECT targetRect))
            {
                Log($"TargetRect=({targetRect.Left},{targetRect.Top})-({targetRect.Right},{targetRect.Bottom})");
                var center = new POINT
                {
                    X = (targetRect.Left + targetRect.Right) / 2,
                    Y = (targetRect.Top + targetRect.Bottom) / 2
                };
                IntPtr hit = WindowFromPoint(center);
                Log($"WindowFromPoint(center)=0x{hit.ToInt64():X} expected=0x{_hwnd.ToInt64():X}");
            }
            Log("Drag an ordinary Explorer file onto the blank client area. Diagnostic only; no copy or move.");
        }
        catch (Exception ex)
        {
            Log($"Initialize ERROR {ex}");
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == WM_TIMER && (GetAsyncKeyState(1) & 0x8000) != 0 && GetCursorPos(out POINT cursor))
            {
                IntPtr hit = WindowFromPoint(cursor);
                var name = new StringBuilder(256);
                GetClassNameW(hit, name, name.Capacity);
                Log($"Pointer ({cursor.X},{cursor.Y}) HWND=0x{hit.ToInt64():X} class={name} parent=0x{GetParent(hit).ToInt64():X} target=0x{_hwnd.ToInt64():X}");
                return IntPtr.Zero;
            }
            if (message == WM_DROPFILES)
            {
                Log($"WM_DROPFILES received HWND=0x{hwnd.ToInt64():X}");
                try
                {
                    uint count = DragQueryFileW(wParam, uint.MaxValue, null, 0);
                    Log($"Received count={count}");
                    for (uint i = 0; i < count; i++)
                    {
                        uint length = DragQueryFileW(wParam, i, null, 0);
                        var buffer = new StringBuilder(checked((int)length + 1));
                        DragQueryFileW(wParam, i, buffer, (uint)buffer.Capacity);
                        Log($"Received {buffer}");
                    }
                }
                finally { DragFinish(wParam); }
                return IntPtr.Zero;
            }
            if (message == WM_CLOSE)
            {
                Log("Diagnostic window closed (the main file manager remains open)");
            }
            if (message == WM_DESTROY)
            {
                KillTimer(hwnd, new UIntPtr(1));
                RevokeTarget();
            }
            if (message == WM_NCDESTROY)
            {
                Log("Diagnostic HWND destroyed");
                _hwnd = IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            Log($"WndProc ERROR msg=0x{message:X4} {ex}");
            if (message == WM_DROPFILES)
            {
                // DragFinish also runs via the finally above if enumeration fails.
                return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RevokeTarget();
        IntPtr hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
        {
            DragAcceptFiles(hwnd, false);
            DestroyWindow(hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_className is not null)
        {
            UnregisterClassW(_className, _instance);
        }
        _wndProc = null;
        if (_oleInitialized) { OleUninitialize(); _oleInitialized = false; }
    }

    private void RevokeTarget()
    {
        if (_registered)
        {
            Log($"RevokeDragDrop HRESULT=0x{RevokeDragDrop(_hwnd):X8}");
            _registered = false;
        }
        _target = null;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void OleUninitialize();
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RegisterDragDrop(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] INativeDropTarget target);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int RevokeDragDrop(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint interval, IntPtr callback);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr hwnd, UIntPtr id);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int length);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW", SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName,
        uint style, int x, int y, int width, int height, IntPtr owner,
        IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void DragAcceptFiles(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint index, StringBuilder? path, uint length);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void DragFinish(IntPtr hDrop);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message,
        uint action, IntPtr changeFilterStruct);
}
