using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DirTrail.Services;
using DirTrail.Views;
using Windows.Foundation;

namespace DirTrail;

public sealed partial class MainWindow
{
    private OleFileReceiver? _oleReceiver;
    private bool _nativeDropRunning;
    private string? _lastDropFeedback;

    private void InitializeNativeDrop()
    {
        InitializeLocalDrag();
        try
        {
            _oleReceiver = new OleFileReceiver(WinRT.Interop.WindowNative.GetWindowHandle(this), NativeDropEffect, NativeDrop, ClearNativeDropFeedback);
        }
        catch (Exception ex) { ReportError("外部ドラッグ＆ドロップを初期化できませんでした", ex); }
    }

    private (FilePane? Pane, string? Destination) LocateNativeDrop(DropPoint screen)
    {
        if (_dialogOpen || _closing || _nativeDropRunning || !WindowRoot.IsHitTestVisible) return default;
        if (!ScreenToClient(WinRT.Interop.WindowNative.GetWindowHandle(this), ref screen)) return default;
        double scale = WindowRoot.XamlRoot.RasterizationScale;
        var point = new Point(screen.X / scale, screen.Y / scale);
        string? destination = LeftBorder.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? LeftPane.NativeDropDestination(point) : null;
        if (destination is not null) return (LeftPane, destination);
        destination = RightBorder.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? RightPane.NativeDropDestination(point) : null;
        return destination is null ? default : (RightPane, destination);
    }

    private uint NativeDropEffect(DropPoint point, string[] paths, uint keys, uint allowed)
    {
        var target = LocateNativeDrop(point);
        uint effect = target.Destination is null ? 0 : DropOperationPolicy.Choose(paths, target.Destination, allowed,
            (keys & 8) != 0, (keys & 4) != 0, (GetKeyState(0x12) & 0x8000) != 0);
        bool sameParent = effect == 2 && paths.Length > 0 && paths.All(path => string.Equals(
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)),
            Path.TrimEndingDirectorySeparator(target.Destination!), StringComparison.OrdinalIgnoreCase));
        if (sameParent) effect = 0;
        string feedback = $"pane={target.Pane?.Name ?? "none"} destination={target.Destination ?? "none"} effect={effect} sameParent={sameParent}";
        if (feedback != _lastDropFeedback)
        {
            _lastDropFeedback = feedback;
            OleFileReceiver.Log($"Hover screen=({point.X},{point.Y}) scale={WindowRoot.XamlRoot.RasterizationScale} keys={keys} allowed={allowed} {feedback}");
            LeftPane.ClearNativeDropFeedback();
            RightPane.ClearNativeDropFeedback();
            target.Pane?.ShowNativeDropFeedback($"{paths.Length} 項目 · " +
                (effect == 1 ? "コピー" : effect == 2 ? "移動" : "ドロップ不可"));
        }
        return effect;
    }

    private bool NativeDrop(DropPoint point, string[] paths, uint keys, uint effect)
    {
        var target = LocateNativeDrop(point);
        if (target.Pane is null || target.Destination is null) return false;
        _nativeDropRunning = true;
        try
        {
            ClearNativeDropFeedback();
            OleFileReceiver.Log($"Operation pane={target.Pane.Name} destination={target.Destination} effect={effect} sources={string.Join(" | ", paths)}");
            return target.Pane.ReceiveNativeDrop(paths, target.Destination, effect);
        }
        finally { _nativeDropRunning = false; }
    }

    private void ClearNativeDropFeedback()
    {
        _lastDropFeedback = null;
        LeftPane.ClearNativeDropFeedback(); RightPane.ClearNativeDropFeedback();
    }

    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref DropPoint point);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
}
