using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using DirTrail.Services;
using Windows.Graphics;

namespace DirTrail;

public sealed partial class MainWindow
{
    private WindowPlacementSettings? _normalPlacement;
    private bool _placementReady;
    private bool _wasMaximized;

    internal async Task PrepareLaunchAsync()
    {
        try { _preferences = await _preferencesStore.LoadAsync(); _settingsWritable = true; }
        catch (Exception ex) { ReportError(UiText.Get("SettingsLoadFailed"), ex); }
        var saved = _preferences.RestoreWindow ? _preferences.WindowPlacement : null;
        if (saved is not null && (saved.Width <= 0 || saved.Height <= 0 || !double.IsFinite(saved.Scale) || saved.Scale <= 0)) saved = null;
        var display = saved is null
            ? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary)
            : DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.Nearest);
        var work = display.WorkArea;
        // Move to the destination monitor before reading its DPI (window is still hidden).
        AppWindow.Move(new PointInt32(work.X, work.Y));
        double scale = PlacementDpi(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        int width = (int)Math.Clamp(saved is null ? 1100 * scale : saved.Width / saved.Scale * scale, 1, work.Width);
        int height = (int)Math.Clamp(saved is null ? 700 * scale : saved.Height / saved.Scale * scale, 1, work.Height);
        bool sameArea = saved is not null && saved.WorkX == work.X && saved.WorkY == work.Y &&
            saved.WorkWidth == work.Width && saved.WorkHeight == work.Height;
        int x = sameArea ? Math.Clamp(saved!.X, work.X, work.X + work.Width - width) : work.X + (work.Width - width) / 2;
        int y = sameArea ? Math.Clamp(saved!.Y, work.Y, work.Y + work.Height - height) : work.Y + (work.Height - height) / 2;
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        CaptureNormalPlacement();
        if (saved?.Maximized == true && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
            _wasMaximized = true;
        }
        _placementReady = true;
        AppWindow.Changed += PlacementChanged;
    }

    private void PlacementChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_placementReady || sender.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Minimized) return;
        _wasMaximized = presenter.State == OverlappedPresenterState.Maximized;
        if (!_wasMaximized) CaptureNormalPlacement();
    }

    private void CaptureNormalPlacement()
    {
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        double scale = PlacementDpi(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        _normalPlacement = new(position.X, position.Y, size.Width, size.Height, scale, false,
            work.X, work.Y, work.Width, work.Height);
    }

    private void SaveWindowPlacement()
    {
        if (!_settingsWritable || _normalPlacement is null) return;
        _preferences = _preferences with { WindowPlacement = _normalPlacement with { Maximized = _wasMaximized } };
        _lastSave = PersistPreferencesAsync(_preferences);
    }

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint PlacementDpi(IntPtr window);
}
