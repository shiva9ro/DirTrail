using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Xaml;
using DirTrail.Services;
using DirTrail.Views;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _localDragTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private FilePane? _localDragSource;
    private DragVisual? _dragVisual;
    private string[] _localDragPaths = Array.Empty<string>();
    private CancellationTokenSource? _portableDragPreparation;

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
        var appearance = source.DragAppearance(paths[0]);
        _dragVisual = new DragVisual(WinRT.Interop.WindowNative.GetWindowHandle(this),
            paths.Length == 1 ? appearance.Name : UiText.Format("ItemCount", paths.Length), appearance.Folder, appearance.Image);
        UpdateDragVisual();
        OleFileReceiver.Log($"Local session begin pane={source.Name} count={paths.Length}");
        if (AppLog.DetailedLogging || AppDataPaths.OverrideDirectory is not null)
            OleFileReceiver.Log("Local session filenames=" + System.Text.Json.JsonSerializer.Serialize(
                Array.ConvertAll(paths, path => System.IO.Path.GetFileName(path))));
        _localDragTimer.Start();
    }

    private async void LocalDragTick(object? sender, object e)
    {
        if (_localDragSource is null) return;
        try
        {
            if (_portableDragPreparation is { } pending)
            {
                if (_closing || _dialogOpen || !KeyDown(1) || KeyDown(0x1B)) pending.Cancel();
                else UpdateDragVisual();
                return;
            }
            if (KeyDown(0x1B) || _dialogOpen || _closing) { EndLocalDrag(); return; }
            if (!GetDragCursorPos(out var point)) { EndLocalDrag(); return; }
            uint keys = (KeyDown(1) ? 1u : 0) | (KeyDown(0x11) ? 8u : 0) | (KeyDown(0x10) ? 4u : 0);
            UpdateDragVisual();
            uint effect = NativeDropEffect(point, _localDragPaths, keys, 3);
            bool cursorHandled = UpdateDragEffect(effect);
            if (!cursorHandled) SetDragCursor(LoadDragCursor(IntPtr.Zero, (IntPtr)32512));
            // Local sessions use the retained paths; no OLE roundtrip within this window.
            if ((keys & 1) == 0)
            {
                _localDragTimer.Stop();
                HideDragVisual();
                try
                {
                    if (effect != 0)
                    {
                        var target = LocateNativeDrop(point);
                        if (target.Pane is not null && target.Destination is not null)
                        {
                            _nativeDropRunning = true;
                            ClearNativeDropFeedback();
                            // Internal drops have no OLE caller to return a synchronous effect to.
                            await target.Pane.ReceiveLocalDropAsync(_localDragPaths, target.Destination, effect);
                        }
                    }
                }
                finally { _nativeDropRunning = false; EndLocalDrag(); }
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
                    if (PortableLocation.IsPortable(_localDragPaths[0]))
                    {
                        using var preparation = new CancellationTokenSource();
                        _portableDragPreparation = preparation;
                        _localDragTimer.Start();
                        var entries = await PortableDeviceService.GetDragEntriesAsync(_localDragPaths, preparation.Token);
                        _localDragTimer.Stop();
                        if (_closing || !KeyDown(1) || KeyDown(0x1B)) return;
                        OleFileSender.SendPortable(entries, UpdateDragVisual, HideDragVisual, UpdateDragEffect);
                    }
                    else if (OleFileSender.Send(_localDragPaths, UpdateDragVisual, HideDragVisual, UpdateDragEffect) == 2)
                        _localDragSource?.RefreshLocation();
                }
                finally { _portableDragPreparation = null; EndLocalDrag(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            EndLocalDrag();
            ReportError(UiText.Get("DropFailed"), ex);
        }
    }

    private void EndLocalDrag()
    {
        _localDragTimer.Stop();
        _portableDragPreparation?.Cancel();
        _localSameParent = false;
        SetDragCursor(LoadDragCursor(IntPtr.Zero, (IntPtr)32512));
        HideDragVisual();
        var source = _localDragSource;
        _localDragSource = null;
        _localDragPaths = Array.Empty<string>();
        ClearNativeDropFeedback();
        source?.EndLocalDrag();
    }

    private void UpdateDragVisual()
    {
        _dragVisual?.Move();
    }

    private bool UpdateDragEffect(uint effect)
    {
        bool neutral = false;
        if ((effect & 7) == 0 && _localSameParent && GetDragCursorPos(out var point))
        {
            var owner = WinRT.Interop.WindowNative.GetWindowHandle(this);
            neutral = GetDragAncestor(DragWindowFromPoint(point), 2) == owner;
        }
        _dragVisual?.SetForbidden((effect & 7) == 0 && !neutral);
        if (!neutral) return false; // Keep OLE's standard feedback; the image covers rejected targets.
        IntPtr cursor = LoadDragCursor(IntPtr.Zero, (IntPtr)32512);
        if (cursor == IntPtr.Zero) return false;
        SetDragCursor(cursor);
        return true;
    }

    private void HideDragVisual()
    {
        _dragVisual?.Dispose(); _dragVisual = null;
    }

    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")] private static extern IntPtr DragWindowFromPoint(DropPoint point);
    [DllImport("user32.dll", EntryPoint = "GetAncestor")] private static extern IntPtr GetDragAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] private static extern IntPtr LoadDragCursor(IntPtr instance, IntPtr name);
    [DllImport("user32.dll", EntryPoint = "SetCursor")] private static extern IntPtr SetDragCursor(IntPtr cursor);

    private static bool KeyDown(int key) => (GetDragKeyState(key) & 0x8000) != 0;
    [StructLayout(LayoutKind.Sequential)] private struct DragWindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")] private static extern short GetDragKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool GetDragCursorPos(out DropPoint point);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetDragWindowRect(IntPtr hwnd, out DragWindowRect rect);
}
