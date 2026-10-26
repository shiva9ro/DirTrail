using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// Lives on the window's UI thread; no Shell extension or worker thread owns this HWND.
internal sealed class TrayIcon : IDisposable
{
    private readonly IntPtr window;
    private readonly SubclassProc callback;
    private readonly Action open, quit;
    private readonly Action<bool> shutdown;
    private readonly uint taskbarCreated;
    private IntPtr icon;
    private bool installed, disposed;
    private const uint Message = 0x8000 + 74;
    private static readonly UIntPtr SubclassId = new(0x44545259);
    internal TrayIcon(IntPtr window, Action open, Action quit, Action<bool> shutdown)
    {
        this.window = window; this.open = open; this.quit = quit; this.shutdown = shutdown;
        callback = Handle;
        taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        icon = LoadImage(IntPtr.Zero, Path.Combine(AppContext.BaseDirectory, "Assets", "DirTrail.ico"), 1, 0, 0, 0x10 | 0x40);
        if (icon == IntPtr.Zero) throw new InvalidOperationException("通知領域のアイコンを読み込めませんでした。");
        if (!SetWindowSubclass(window, callback, SubclassId, UIntPtr.Zero))
        { DestroyIcon(icon); icon = IntPtr.Zero; throw new InvalidOperationException("通知領域を初期化できませんでした。"); }
    }
    internal bool Show()
    {
        if (disposed) return false;
        if (installed) return true;
        var data = Data();
        installed = Shell_NotifyIcon(0, ref data);
        return installed;
    }
    private NotifyIconData Data() => new() { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = window,
        Id = 1, Flags = 1 | 2 | 4, Callback = Message, Icon = icon, Tip = "DirTrail", Info = "", InfoTitle = "" };
    private IntPtr Handle(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data)
    {
        try
        {
            if (message == taskbarCreated && taskbarCreated != 0 && installed)
            { installed = false; if (!Show()) open(); }
            if (message == 0x11) shutdown(true); // WM_QUERYENDSESSION: never hide instead of ending the session.
            if (message == 0x16 && wparam == IntPtr.Zero) shutdown(false);
            if (message == Message)
            {
                if (lparam.ToInt64() == 0x202) open();
                else if (lparam.ToInt64() == 0x205) ShowMenu();
                return IntPtr.Zero;
            }
        }
        catch (Exception ex) { AppLog.Write("tray", "callback failed", ex); }
        return DefSubclassProc(hwnd, message, wparam, lparam);
    }
    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenu(menu, 0, new UIntPtr(1), "開く");
            AppendMenu(menu, 0x800, UIntPtr.Zero, "");
            AppendMenu(menu, 0, new UIntPtr(2), "終了");
            GetCursorPos(out var point);
            SetForegroundWindow(window);
            uint command = TrackPopupMenuEx(menu, 0x100 | 0x2, point.X, point.Y, window, IntPtr.Zero);
            PostMessage(window, 0, IntPtr.Zero, IntPtr.Zero);
            if (command == 1) open();
            if (command == 2) quit();
        }
        finally { DestroyMenu(menu); }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (installed) { var data = Data(); Shell_NotifyIcon(2, ref data); installed = false; }
        RemoveWindowSubclass(window, callback, SubclassId);
        if (icon != IntPtr.Zero) { DestroyIcon(icon); icon = IntPtr.Zero; }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size; public IntPtr Window; public uint Id, Flags, Callback; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int x, int y, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
}
