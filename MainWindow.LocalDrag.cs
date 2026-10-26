using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using DirTrail.Services;
using DirTrail.Views;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _localDragTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private FilePane? _localDragSource;
    private string[] _localDragPaths = Array.Empty<string>();

    private void InitializeLocalDrag()
    {
        LeftPane.LocalDragRequested += BeginLocalDrag;
        RightPane.LocalDragRequested += BeginLocalDrag;
        _localDragTimer.Tick += LocalDragTick;
        Closed += (_, _) => EndLocalDrag();
    }

    private void BeginLocalDrag(FilePane source, string[] paths)
    {
        if (_localDragSource is not null) { source.EndLocalDrag(); return; }
        _localDragSource = source;
        _localDragPaths = (string[])paths.Clone();
        OleFileReceiver.Log($"Local session begin pane={source.Name} count={paths.Length}");
        _localDragTimer.Start();
    }

    private void LocalDragTick(object? sender, object e)
    {
        if (_localDragSource is null) return;
        try
        {
            if (KeyDown(0x1B) || _dialogOpen || _closing) { EndLocalDrag(); return; }
            if (!GetDragCursorPos(out var point)) { EndLocalDrag(); return; }
            uint keys = (KeyDown(1) ? 1u : 0) | (KeyDown(0x11) ? 8u : 0) | (KeyDown(0x10) ? 4u : 0);
            uint effect = NativeDropEffect(point, _localDragPaths, keys, 3);
            // Local sessions use the retained paths; no OLE roundtrip within this window.
            if ((keys & 1) == 0)
            {
                _localDragTimer.Stop();
                try { if (effect != 0) NativeDrop(point, _localDragPaths, keys, effect); }
                finally { EndLocalDrag(); }
                return;
            }
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (GetDragWindowRect(hwnd, out var rect) &&
                (point.X < rect.Left || point.X >= rect.Right || point.Y < rect.Top || point.Y >= rect.Bottom))
            {
                _localDragTimer.Stop();
                ClearNativeDropFeedback();
                OleFileReceiver.Log("Local session crossing window boundary -> OLE UI source");
                try
                {
                    if (OleFileSender.Send(_localDragPaths) == 2) _localDragSource.RefreshLocation();
                }
                finally { EndLocalDrag(); }
            }
        }
        catch (Exception ex)
        {
            EndLocalDrag();
            ReportError("ドラッグ＆ドロップを完了できませんでした", ex);
        }
    }

    private void EndLocalDrag()
    {
        _localDragTimer.Stop();
        var source = _localDragSource;
        _localDragSource = null;
        _localDragPaths = Array.Empty<string>();
        ClearNativeDropFeedback();
        source?.EndLocalDrag();
    }

    private static bool KeyDown(int key) => (GetDragKeyState(key) & 0x8000) != 0;
    [StructLayout(LayoutKind.Sequential)] private struct DragWindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")] private static extern short GetDragKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool GetDragCursorPos(out DropPoint point);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetDragWindowRect(IntPtr hwnd, out DragWindowRect rect);
}
