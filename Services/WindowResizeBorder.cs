using System;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// Enlarge the native resize hit area without replacing Windows move/resize behavior.
internal sealed class WindowResizeBorder : IDisposable
{
    private readonly SubclassProc _callback;
    private IntPtr _window;
    internal Action? DevicesChanged { get; set; }
    internal Action<bool>? MinimizedSizeChanged { get; set; }
    internal bool ResizeHitTestEnabled { get; set; } = true;
    private static readonly UIntPtr Id = new(0x4D465252);

    internal WindowResizeBorder(IntPtr window)
    {
        _callback = Handle;
        if (!SetWindowSubclass(window, _callback, Id, UIntPtr.Zero))
            throw new InvalidOperationException("Could not configure window resize border.");
        _window = window;
    }

    private IntPtr Handle(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        // WM_SIZE: capture the transition before dispatching to WinUI.
        if (message == 0x0005 && wParam.ToInt64() is 0 or 1 or 2)
        {
            try { MinimizedSizeChanged?.Invoke(wParam.ToInt64() == 1); } catch { }
        }
        var result = DefSubclassProc(window, message, wParam, lParam);
        if (message == 0x0219 && (wParam.ToInt64() is 0x8000 or 0x8004 or 0x0007))
        {
            try { DevicesChanged?.Invoke(); } catch { } // Queue only; never enumerate inside the native callback.
        }
        if (message == 0x0082) { Dispose(); return result; } // WM_NCDESTROY
        if (message != 0x0084 || !ResizeHitTestEnabled || IsZoomed(window) || IsIconic(window)) return result;
        // Preserve caption buttons and all existing native resize results.
        long hit = result.ToInt64();
        if (hit != 1 && hit != 2 && hit != 18) return result;
        if (!GetWindowRect(window, out var rect)) return result;
        long point = lParam.ToInt64();
        int x = (short)(point & 0xffff), y = (short)((point >> 16) & 0xffff);
        if (x < rect.Left || x >= rect.Right || y < rect.Top || y >= rect.Bottom) return result;
        double scale = GetDpiForWindow(window) / 96.0;
        int edge = (int)Math.Ceiling(12 * scale);
        int corner = (int)Math.Ceiling(24 * scale);
        bool left = x - rect.Left < edge, right = rect.Right - x <= edge;
        bool top = y - rect.Top < edge, bottom = rect.Bottom - y <= edge;
        if ((left || right) && y - rect.Top < corner) return new IntPtr(left ? 13 : 14);
        if ((left || right) && rect.Bottom - y <= corner) return new IntPtr(left ? 16 : 17);
        if ((top || bottom) && x - rect.Left < corner) return new IntPtr(top ? 13 : 16);
        if ((top || bottom) && rect.Right - x <= corner) return new IntPtr(top ? 14 : 17);
        return left ? new IntPtr(10) : right ? new IntPtr(11) : top ? new IntPtr(12) : bottom ? new IntPtr(15) : result;
    }

    public void Dispose()
    {
        if (_window == IntPtr.Zero) return;
        RemoveWindowSubclass(_window, _callback, Id);
        _window = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate IntPtr SubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr window, SubclassProc callback, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc callback, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
}
