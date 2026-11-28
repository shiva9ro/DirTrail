using System;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// Installed with the main HWND, independently of whether the tray icon has been used.
internal sealed class SessionEndMonitor : IDisposable
{
    internal enum Notice { Query, Confirmed, Cancelled }
    private IntPtr window;
    private readonly SubclassProc callback;
    private readonly Action<Notice, long> notify;
    private static readonly UIntPtr Id = new(0x44545345);

    internal SessionEndMonitor(IntPtr window, Action<Notice, long> notify)
    {
        this.window = window;
        this.notify = notify;
        callback = Handle;
        if (!SetWindowSubclass(window, callback, Id, UIntPtr.Zero))
            throw new InvalidOperationException("Could not monitor Windows session termination.");
    }

    // Kept separate so query/cancellation/confirmation can be tested without ending a session.
    internal static bool Dispatch(uint message, IntPtr wparam, IntPtr lparam,
        Action<Notice, long> notify, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (message == 0x11) // WM_QUERYENDSESSION: consent, but do not exit yet.
        {
            notify(Notice.Query, lparam.ToInt64());
            result = new IntPtr(1);
            return true;
        }
        if (message == 0x16) // WM_ENDSESSION
        {
            notify(wparam != IntPtr.Zero ? Notice.Confirmed : Notice.Cancelled, lparam.ToInt64());
            return true;
        }
        return false;
    }

    private IntPtr Handle(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data)
    {
        try
        {
            if (Dispatch(message, wparam, lparam, notify, out var result)) return result;
        }
        catch (Exception ex) { AppLog.Write("lifetime", "session notification failed", ex); }
        return DefSubclassProc(hwnd, message, wparam, lparam);
    }

    public void Dispose()
    {
        if (window == IntPtr.Zero) return;
        RemoveWindowSubclass(window, callback, Id);
        window = IntPtr.Zero;
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
}
