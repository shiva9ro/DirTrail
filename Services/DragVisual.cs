using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

// A click-through, non-activating image only. It never owns input or performs a drop.
internal sealed class DragVisual : IDisposable
{
    private IntPtr _window;
    private readonly string _label;
    private readonly bool _folder;
    private readonly byte[]? _image;
    private uint _dpi;
    private int _width, _height;
    private int _moveCount;
    private long _lastMoveLog;
    private bool _forbidden;
    internal bool Available => _window != IntPtr.Zero;
    internal bool Visible => Available;

    internal DragVisual(IntPtr owner, string label, bool folder, byte[]? image)
    {
        _label = label; _folder = folder; _image = image;
        try
        {
            // WS_EX_LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW: never intercept the target.
            _window = CreateWindowEx(0x080800A0, "STATIC", "", 0x8000000E,
                0, 0, 1, 1, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_window == IntPtr.Zero)
                throw new Win32Exception();
            _dpi = GetDpiForWindow(owner);
            Render();
            Move();
        }
        catch (Exception ex) { Dispose(); AppLog.Write("drag-visual", "image unavailable: " + ex); }
    }

    internal void SetForbidden(bool forbidden)
    {
        if (!Available || _forbidden == forbidden) return;
        _forbidden = forbidden;
        try
        {
            Render();
            Move();
            if (AppLog.DetailedLogging)
                AppLog.Write("drag-visual", $"Feedback hwnd=0x{_window:X} forbidden={forbidden}");
        }
        catch (Exception ex) { Dispose(); AppLog.Write("drag-visual", "feedback unavailable: " + ex); }
    }

    internal void Move()
    {
        if (!Visible) return;
        ++_moveCount;
        long started = Environment.TickCount64;
        try
        {
            if (!GetCursorPos(out var point)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetCursorPos");
            var monitor = MonitorFromPoint(point, 2);
            if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi != _dpi)
            { _dpi = dpi; Render(); }
            int offset = Math.Max(12, (int)(16 * _dpi / 96));
            var position = new Point { X = point.X + offset, Y = point.Y + offset };
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                position = PositionNearCursor(point, info.Work, _width, _height, offset);
            }
            if (!SetWindowPos(_window, new IntPtr(-1), position.X, position.Y, _width, _height, 0x0010 | 0x0040))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetWindowPos");
            long now = Environment.TickCount64;
            if (AppLog.DetailedLogging && (_moveCount == 1 || now - _lastMoveLog >= 500))
            {
                _lastMoveLog = now;
                bool rectOk = GetWindowRect(_window, out var actual);
                int rectError = rectOk ? 0 : Marshal.GetLastWin32Error();
                AppLog.Write("drag-visual", $"Move hwnd=0x{_window:X} count={_moveCount} elapsedMs={now - started} " +
                    $"cursor={point.X},{point.Y} requested={position.X},{position.Y},{_width},{_height} " +
                    $"actual={actual.Left},{actual.Top},{actual.Right},{actual.Bottom} rectOk={rectOk} error={rectError} visible={IsWindowVisible(_window)}");
            }
        }
        catch (Exception ex) { Dispose(); AppLog.Write("drag-visual", "tracking stopped: " + ex); }
    }

    private void Render()
    {
        int Px(int value) => Math.Max(1, (int)Math.Round(value * Math.Max(96, _dpi) / 96.0));
        _width = Px(_forbidden ? 32 : 240); _height = Px(_forbidden ? 32 : 40);
        IntPtr screen = GetDC(IntPtr.Zero), dc = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        IntPtr brush = IntPtr.Zero, border = IntPtr.Zero, font = IntPtr.Zero, oldFont = IntPtr.Zero;
        try
        {
            dc = CreateCompatibleDC(screen);
            int scale = _forbidden ? 4 : 1;
            int renderWidth = _width * scale, renderHeight = _height * scale;
            var info = new BitmapInfo { Size = 40, Width = renderWidth, Height = -renderHeight, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (dc == IntPtr.Zero || bitmap == IntPtr.Zero) throw new Win32Exception();
            previous = SelectObject(dc, bitmap);
            var rect = new Rect { Right = _width, Bottom = _height };
            if (_forbidden)
            {
                // LR_SHARED is required for this system cursor resource; do not destroy it.
                IntPtr cursor = LoadImage(IntPtr.Zero, (IntPtr)32648, 2, renderWidth, renderHeight, 0x8000);
                if (cursor == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Load prohibition cursor");
                var black = new int[renderWidth * renderHeight];
                var white = new int[black.Length];
                Marshal.Copy(black, 0, bits, black.Length);
                if (!DrawIconEx(dc, 0, 0, cursor, renderWidth, renderHeight, 0, IntPtr.Zero, 3))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Draw cursor on black");
                GdiFlush();
                Marshal.Copy(bits, black, 0, black.Length);
                Array.Fill(white, 0x00FFFFFF);
                Marshal.Copy(white, 0, bits, white.Length);
                if (!DrawIconEx(dc, 0, 0, cursor, renderWidth, renderHeight, 0, IntPtr.Zero, 3))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Draw cursor on white");
                GdiFlush();
                Marshal.Copy(bits, white, 0, white.Length);
                for (int i = 0; i < black.Length; i++) black[i] = RestoreCursorAlpha(black[i], white[i]);
                var reduced = DownsampleCursor(black, _width, _height, scale);
                // The DIB keeps its larger stride; present only the finished top-left image.
                for (int y = 0; y < _height; y++)
                    Marshal.Copy(reduced, y * _width, IntPtr.Add(bits, y * renderWidth * 4), _width);
                Present(screen, dc, 255);
                return;
            }
            brush = CreateSolidBrush(0x202020); border = CreateSolidBrush(0x806040);
            FillRect(dc, ref rect, brush); FrameRect(dc, ref rect, border);
            SetBkMode(dc, 1);
            if (!DrawCachedImage(dc, Px(10), Px(8), Px(24)))
            {
                font = CreateFont(-Px(23), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe Fluent Icons");
                oldFont = SelectObject(dc, font);
                SetTextColor(dc, _folder ? 0x50D8FFu : 0xFFB780u);
                var iconRect = new Rect { Left = Px(10), Top = Px(7), Right = Px(36), Bottom = Px(34) };
                DrawText(dc, _folder ? "\uE8B7" : "\uE7C3", -1, ref iconRect, 0x24);
                SelectObject(dc, oldFont); DeleteObject(font); font = IntPtr.Zero;
            }
            font = CreateFont(-Px(13), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            oldFont = SelectObject(dc, font); SetTextColor(dc, 0xFFFFFF);
            var textRect = new Rect { Left = Px(44), Top = 0, Right = _width - Px(10), Bottom = _height };
            DrawText(dc, _label, -1, ref textRect, 0x24 | 0x8000 | 0x800); // single line, vertical center, ellipsis, literal ampersand
            SelectObject(dc, oldFont); oldFont = IntPtr.Zero;
            // GDI text leaves alpha undefined; the card is opaque before global opacity.
            GdiFlush();
            var pixels = new int[_width * _height];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 0; i < pixels.Length; i++) pixels[i] |= unchecked((int)0xFF000000);
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            Present(screen, dc, 240);
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(dc, previous);
            if (oldFont != IntPtr.Zero) SelectObject(dc, oldFont);
            if (font != IntPtr.Zero) DeleteObject(font);
            if (brush != IntPtr.Zero) DeleteObject(brush);
            if (border != IntPtr.Zero) DeleteObject(border);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (dc != IntPtr.Zero) DeleteDC(dc);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private bool DrawCachedImage(IntPtr dc, int x, int y, int size)
    {
        if (_image is not { Length: > 0 and <= 4194304 }) return false;
        var startup = new GdiStartup { Version = 1 };
        UIntPtr token = UIntPtr.Zero;
        IntPtr stream = IntPtr.Zero, image = IntPtr.Zero, graphics = IntPtr.Zero;
        try
        {
            if (GdiplusStartup(out token, ref startup, IntPtr.Zero) != 0) return false;
            stream = SHCreateMemStream(_image, (uint)_image.Length);
            if (stream == IntPtr.Zero || GdipLoadImageFromStream(stream, out image) != 0 ||
                GdipCreateFromHDC(dc, out graphics) != 0 || GdipGetImageWidth(image, out uint w) != 0 ||
                GdipGetImageHeight(image, out uint h) != 0 || w == 0 || h == 0) return false;
            double scale = (double)size / Math.Max(w, h);
            int width = Math.Max(1, (int)(w * scale)), height = Math.Max(1, (int)(h * scale));
            return GdipDrawImageRectI(graphics, image, x + (size - width) / 2, y + (size - height) / 2, width, height) == 0;
        }
        catch { return false; }
        finally
        {
            if (graphics != IntPtr.Zero) GdipDeleteGraphics(graphics);
            if (image != IntPtr.Zero) GdipDisposeImage(image);
            if (stream != IntPtr.Zero) Marshal.Release(stream);
            if (token != UIntPtr.Zero) GdiplusShutdown(token);
        }
    }

    internal static Point PositionNearCursor(Point cursor, Rect work, int width, int height, int offset)
    {
        int x = cursor.X + offset, y = cursor.Y + offset;
        if (x + width > work.Right) x = cursor.X - offset - width;
        if (y + height > work.Bottom) y = cursor.Y - offset - height;
        return new Point { X = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width)),
            Y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height)) };
    }

    // Recover premultiplied coverage without contaminating edges with a color key.
    internal static int RestoreCursorAlpha(int black, int white)
    {
        int alpha = 255 - Math.Clamp((white & 255) - (black & 255), 0, 255);
        return (alpha << 24) | (black & 0x00FFFFFF);
    }

    internal static int[] DownsampleCursor(int[] source, int width, int height, int scale)
    {
        var result = new int[width * height];
        int stride = width * scale, count = scale * scale;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int a = 0, r = 0, g = 0, b = 0;
                for (int sy = 0; sy < scale; sy++)
                    for (int sx = 0; sx < scale; sx++)
                    {
                        uint pixel = unchecked((uint)source[(y * scale + sy) * stride + x * scale + sx]);
                        a += (int)(pixel >> 24); r += (int)((pixel >> 16) & 255);
                        g += (int)((pixel >> 8) & 255); b += (int)(pixel & 255);
                    }
                // Average premultiplied channels and coverage together to avoid colored fringes.
                result[y * width + x] = (((a + count / 2) / count) << 24) |
                    (((r + count / 2) / count) << 16) | (((g + count / 2) / count) << 8) | ((b + count / 2) / count);
            }
        return result;
    }

    private void Present(IntPtr screen, IntPtr dc, byte opacity)
    {
        var size = new Point { X = _width, Y = _height };
        var origin = new Point();
        var blend = new BlendFunction { Alpha = opacity, Format = 1 };
        // Both modes are presented atomically; never switch color-key/window styles.
        if (!UpdateLayeredWindow(_window, screen, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Present drag surface");
    }

    public void Dispose()
    {
        if (_window != IntPtr.Zero && AppLog.DetailedLogging)
            AppLog.Write("drag-visual", $"Dispose hwnd=0x{_window:X} moveCount={_moveCount}");
        if (_window != IntPtr.Zero) { DestroyWindow(_window); _window = IntPtr.Zero; }
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct GdiStartup { public uint Version; public IntPtr Callback; public int SuppressThread, SuppressCodecs; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, ImageSize; public int XPels, YPels; public uint Colors, Important, Color;
    }
    [StructLayout(LayoutKind.Sequential, Pack=1)] private struct BlendFunction { public byte Op, Flags, Alpha, Format; }
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll", SetLastError=true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr destination, ref Point size, IntPtr source, ref Point origin, uint key, ref BlendFunction blend, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", EntryPoint="LoadImageW", SetLastError=true)] private static extern IntPtr LoadImage(IntPtr instance, IntPtr name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll")] private static extern int FrameRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr CreateFont(int h, int w, int e, int o, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint pitch, string face);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref Rect rect, uint format);
    [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream(byte[] bytes, uint size);
    [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out UIntPtr token, ref GdiStartup input, IntPtr output);
    [DllImport("gdiplus.dll")] private static extern void GdiplusShutdown(UIntPtr token);
    [DllImport("gdiplus.dll")] private static extern int GdipLoadImageFromStream(IntPtr stream, out IntPtr image);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateFromHDC(IntPtr dc, out IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipGetImageWidth(IntPtr image, out uint width);
    [DllImport("gdiplus.dll")] private static extern int GdipGetImageHeight(IntPtr image, out uint height);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawImageRectI(IntPtr graphics, IntPtr image, int x, int y, int width, int height);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr image);
}
