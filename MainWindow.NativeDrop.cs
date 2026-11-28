using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DirTrail.Services;
using DirTrail.Views;
using Windows.Foundation;
using Microsoft.UI.Xaml;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace DirTrail;

public sealed partial class MainWindow
{
    private OleFileReceiver? _oleReceiver;
    private bool _nativeDropRunning;
    private string? _lastDropFeedback;
    private string? _lastDropLocation;

    private void InitializeNativeDrop()
    {
        InitializeLocalDrag();
        InitializeWinUiDrop();
        try
        {
            _oleReceiver = new OleFileReceiver(WinRT.Interop.WindowNative.GetWindowHandle(this), NativeDropEffect, NativeDrop, ClearNativeDropFeedback);
        }
        catch (Exception ex) { ReportError(UiText.Get("DropInitFailed"), ex); }
    }

    private bool _winUiDropInitialized;
    private int _winUiDragVersion;
    private Task<System.Collections.Generic.IReadOnlyList<string>>? _winUiDragRead;
    private string[] _winUiDragPaths = Array.Empty<string>();
    private bool _winUiDropPending;

    private void InitializeWinUiDrop()
    {
        if (_winUiDropInitialized) return;
        _winUiDropInitialized = true;
        WindowRoot.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(WinUiDragEnter), true);
        WindowRoot.AddHandler(UIElement.DragOverEvent, new DragEventHandler(WinUiDragOver), true);
        WindowRoot.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler(WinUiDragLeave), true);
        WindowRoot.AddHandler(UIElement.DropEvent, new DragEventHandler(WinUiDrop), true);
        WindowRoot.AllowDrop = true;
        OleFileReceiver.Log("WinUI receiver attached alongside OLE");
    }

    private async void WinUiDragEnter(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.None;
        if (_winUiDropPending) return;
        int version = ++_winUiDragVersion;
        _winUiDragPaths = Array.Empty<string>();
        _winUiDragRead = null;
        var deferral = args.GetDeferral();
        try
        {
            OleFileReceiver.Log($"WinUI Enter formats={string.Join(",", args.DataView.AvailableFormats)} allowed={args.AllowedOperations}");
            _winUiDragRead = FileDropData.ReadAsync(args.DataView);
            var paths = await _winUiDragRead;
            if (version != _winUiDragVersion || _closing) return;
            _winUiDragPaths = paths.ToArray();
            args.AcceptedOperation = WinUiEffect(args);
            OleFileReceiver.Log($"WinUI Enter count={paths.Count} accepted={args.AcceptedOperation}");
        }
        catch (Exception ex) { OleFileReceiver.Log("WinUI Enter failed " + ex); }
        finally { deferral.Complete(); }
    }

    private void WinUiDragOver(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.None;
        try { if (!_winUiDropPending) args.AcceptedOperation = WinUiEffect(args); }
        catch (Exception ex) { OleFileReceiver.Log("WinUI Over failed " + ex.Message); }
    }

    private void WinUiDragLeave(object sender, DragEventArgs args)
    {
        args.Handled = true;
        if (_winUiDropPending) return;
        ResetWinUiDrag();
        OleFileReceiver.Log("WinUI Leave");
    }

    private async void WinUiDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.None;
        if (_winUiDropPending || _nativeDropRunning) return;
        _winUiDropPending = true;
        var deferral = args.GetDeferral();
        try
        {
            // Retain the release point across asynchronous data retrieval.
            var point = WinUiScreenPoint(args);
            uint keys = WinUiKeys(args);
            uint allowed = (uint)args.AllowedOperations;
            var paths = (await (_winUiDragRead ?? FileDropData.ReadAsync(args.DataView))).ToArray();
            var dropData = new NativeDropTargetData(paths);
            uint effect = _closing ? 0 : NativeDropEffect(point, dropData, keys, allowed);
            if (effect != 0 && NativeDrop(point, dropData, keys, effect))
                args.AcceptedOperation = (DataPackageOperation)effect;
            OleFileReceiver.Log($"WinUI Drop count={paths.Length} completed={args.AcceptedOperation}");
        }
        catch (Exception ex) { OleFileReceiver.Log("WinUI Drop failed " + ex); }
        finally
        {
            _winUiDropPending = false;
            ResetWinUiDrag();
            deferral.Complete();
        }
    }

    private DataPackageOperation WinUiEffect(DragEventArgs args) =>
        (DataPackageOperation)NativeDropEffect(WinUiScreenPoint(args), new NativeDropTargetData(_winUiDragPaths), WinUiKeys(args), (uint)args.AllowedOperations);

    private DropPoint WinUiScreenPoint(DragEventArgs args)
    {
        var point = args.GetPosition(WindowRoot);
        double scale = WindowRoot.XamlRoot.RasterizationScale;
        var screen = new DropPoint { X = (int)Math.Round(point.X * scale), Y = (int)Math.Round(point.Y * scale) };
        if (!ClientToScreen(WinRT.Interop.WindowNative.GetWindowHandle(this), ref screen))
            throw new InvalidOperationException("Cannot convert drop coordinates.");
        return screen;
    }

    private static uint WinUiKeys(DragEventArgs args) =>
        (args.Modifiers.HasFlag(DragDropModifiers.Control) ? 8u : 0) |
        (args.Modifiers.HasFlag(DragDropModifiers.Shift) ? 4u : 0);

    private void ResetWinUiDrag()
    {
        ++_winUiDragVersion;
        _winUiDragRead = null;
        _winUiDragPaths = Array.Empty<string>();
        ClearNativeDropFeedback();
    }

    private (FilePane? Pane, string? Destination) LocateNativeDrop(DropPoint screen)
    {
        string reason = _dialogOpen ? "dialog-open" : _closing ? "closing" :
            _nativeDropRunning ? "drop-running" : !WindowRoot.IsHitTestVisible ? "root-hit-test-disabled" : "eligible";
        var original = screen;
        if (reason != "eligible")
        {
            LogDropLocation(reason, original, null);
            return default;
        }
        if (!ScreenToClient(WinRT.Interop.WindowNative.GetWindowHandle(this), ref screen))
        {
            LogDropLocation("screen-to-client-failed", original, null);
            return default;
        }
        double scale = WindowRoot.XamlRoot.RasterizationScale;
        var point = new Point(screen.X / scale, screen.Y / scale);
        string? place = SharedTree.DropDestination(point);
        if (place is not null)
        {
            LogDropLocation($"places target={place}", original, point);
            return (ActivePane, place);
        }
        string left = "hidden", right = "not-tested";
        string? destination = LeftBorder.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? LeftPane.NativeDropDestination(point, out left) : null;
        if (destination is not null)
        {
            LogDropLocation($"left={left} target=LeftPane", original, point);
            return (LeftPane, destination);
        }
        right = "hidden";
        destination = RightBorder.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? RightPane.NativeDropDestination(point, out right) : null;
        LogDropLocation($"left={left} right={right} target={(destination is null ? "none" : "RightPane")}", original, point);
        return destination is null ? default : (RightPane, destination);
    }

    private void LogDropLocation(string diagnosis, DropPoint screen, Point? root)
    {
        // Coordinates change on every move; only state/bounds changes trigger a record.
        if (diagnosis == _lastDropLocation) return;
        _lastDropLocation = diagnosis;
        OleFileReceiver.Log($"Location {diagnosis} screen=({screen.X},{screen.Y}) root={root} scale={WindowRoot.XamlRoot?.RasterizationScale}");
    }

    private bool _localSameParent;

    private uint NativeDropEffect(DropPoint point, string[] paths, uint keys, uint allowed) =>
        NativeDropEffect(point, new NativeDropTargetData(paths), keys, allowed);

    private uint NativeDropEffect(DropPoint point, NativeDropTargetData data, uint keys, uint allowed)
    {
        var target = LocateNativeDrop(point);
        if (target.Destination is null || data.Count == 0) return 0;

        uint effect;
        bool sameParent = false;

        bool toPortable = PortableLocation.IsPortable(target.Destination);
        bool fromPortable = data.Paths.Any(PortableLocation.IsPortable) ||
            (data.IsVirtual && _localDragSource is not null && _localDragSource.IsPortableLocation);
        if (toPortable && (!PortableLocation.CanWriteTo(target.Destination) || fromPortable))
            return 0;
        if (fromPortable && !data.Paths.All(PortableLocation.CanModify))
            return 0;
        if (data.IsDelayedDrop || data.IsVirtual || toPortable || fromPortable)
        {
            // Virtual items and portable transfers use the copy effect.
            if ((GetKeyState(0x12) & 0x8000) != 0 || (keys & 4) != 0) // Alt(link) or Shift(move)
                effect = 0;
            else
                effect = (allowed & 1u) != 0 ? 1u : 0u; // DROPEFFECT_COPY only
        }
        else
        {
            effect = DropOperationPolicy.Choose(data.Paths, target.Destination, allowed,
                (keys & 8) != 0, (keys & 4) != 0, (GetKeyState(0x12) & 0x8000) != 0);
            sameParent = effect == 2 && data.Paths.Length > 0 && data.Paths.All(path => string.Equals(
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)),
                Path.TrimEndingDirectorySeparator(target.Destination!), StringComparison.OrdinalIgnoreCase));
            if (sameParent) effect = 0;
        }

        if (_localDragSource is not null) _localSameParent = sameParent;
        string feedback = $"pane={target.Pane?.Name ?? "none"} destination={target.Destination ?? "none"} effect={effect} virtual={data.IsVirtual} delayed={data.IsDelayedDrop} sameParent={sameParent}";
        if (feedback != _lastDropFeedback)
        {
            _lastDropFeedback = feedback;
            OleFileReceiver.Log($"Hover screen=({point.X},{point.Y}) scale={WindowRoot.XamlRoot.RasterizationScale} keys={keys} allowed={allowed} {feedback}");
            LeftPane.ClearNativeDropFeedback();
            RightPane.ClearNativeDropFeedback();
        }
        return effect;
    }

    private bool NativeDrop(DropPoint point, string[] paths, uint keys, uint effect) =>
        NativeDrop(point, new NativeDropTargetData(paths), keys, effect);

    private bool NativeDrop(DropPoint point, NativeDropTargetData data, uint keys, uint effect)
    {
        var target = LocateNativeDrop(point);
        if (target.Pane is null || target.Destination is null || data.Count == 0) return false;
        _nativeDropRunning = true;
        try
        {
            ClearNativeDropFeedback();
            if ((data.IsVirtual || data.IsDelayedDrop) && data.VirtualDataObject is not null)
            {
                OleFileReceiver.Log($"Operation virtual pane={target.Pane.Name} destination={target.Destination} count={data.VirtualDescriptors.Length}");
                return target.Pane.ReceiveVirtualDrop(data.VirtualDescriptors, data.VirtualDataObject, target.Destination, data.IsDelayedDrop);
            }
            else if (data.Paths.Length > 0)
            {
                OleFileReceiver.Log($"Operation pane={target.Pane.Name} destination={target.Destination} effect={effect} sources={string.Join(" | ", data.Paths)}");
                return target.Pane.ReceiveNativeDrop(data.Paths, target.Destination, effect);
            }
            else
            {
                OleFileReceiver.Log($"Operation failed: no paths available on drop delayed={data.IsDelayedDrop}");
                return false;
            }
        }
        finally { _nativeDropRunning = false; }
    }

    private void ClearNativeDropFeedback()
    {
        _lastDropFeedback = null;
        _lastDropLocation = null;
        LeftPane.ClearNativeDropFeedback(); RightPane.ClearNativeDropFeedback();
    }

    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref DropPoint point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref DropPoint point);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
}
