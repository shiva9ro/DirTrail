using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using DirTrail.Services;
using Windows.Graphics;

namespace DirTrail;

public sealed partial class MainWindow
{
    private WindowPlacementSettings? _normalPlacement;
    private bool _placementReady;
    private bool _wasMaximized;
    private bool _changingFullScreen;
    private OverlappedPresenter? _windowedPresenter;

    private bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    private void ToggleFullScreen()
    {
        if (!_sessionReady || _dialogOpen || _settingsOpening || _closing || _changingFullScreen) return;
        _changingFullScreen = true;
        if (_resizeBorder is not null) _resizeBorder.ResizeHitTestEnabled = false;
        try
        {
            if (IsFullScreen)
            {
                // The normal bounds and maximized flag have not been changed while fullscreen.
                var placement = _normalPlacement;
                bool maximize = _wasMaximized;
                if (_windowedPresenter is not null) AppWindow.SetPresenter(_windowedPresenter);
                else AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                if (AppWindow.Presenter is OverlappedPresenter restoredPresenter)
                {
                    if (restoredPresenter.State != OverlappedPresenterState.Restored) restoredPresenter.Restore();
                    if (placement is not null)
                        AppWindow.MoveAndResize(new RectInt32(placement.X, placement.Y, placement.Width, placement.Height));
                    if (maximize) restoredPresenter.Maximize();
                }
            }
            else if (AppWindow.Presenter is OverlappedPresenter windowed &&
                     windowed.State != OverlappedPresenterState.Minimized)
            {
                _wasMaximized = windowed.State == OverlappedPresenterState.Maximized;
                if (!_wasMaximized) CaptureNormalPlacement();
                _windowedPresenter = windowed;
                AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
        }
        catch (Exception ex) { ReportError(UiText.Get("FullScreen"), ex); }
        finally
        {
            bool fullScreen = IsFullScreen;
            AppTitleBar.Visibility = fullScreen || !UseCustomTitleBar ? Visibility.Collapsed : Visibility.Visible;
            if (_resizeBorder is not null) _resizeBorder.ResizeHitTestEnabled = !fullScreen;
            if (!fullScreen) _windowedPresenter = null;
            _changingFullScreen = false;
        }
    }

    internal void PrepareLaunch(StartupPreferences startup, StartupDirectoryRead? leftRead, StartupDirectoryRead? rightRead)
    {
        StartupTiming.Mark("placement.settings.begin");
        _preferences = startup.Preferences;
        _leftStartupRead = leftRead;
        _rightStartupRead = rightRead;
        _settingsWritable = startup.Error is null;
        if (startup.Error is { } error) ReportError(UiText.Get("SettingsLoadFailed"), error);
        StartupTiming.Mark("placement.settings.end");

        StartupTiming.Mark("placement.layout.begin");
        _previewVisible = _preferences.PreviewVisible;
        _previewWidth = PaneWidthPolicy.RestorePreviewWidth(_preferences.PreviewWidth);
        _sidebarWidth = double.IsFinite(_preferences.SidebarWidth) ? Math.Clamp(_preferences.SidebarWidth, 140, 600) : 220;
        _sidebarVisible = _preferences.SidebarVisible;
        // Select the saved pane while switching is still allowed, then collapse
        // its counterpart before the first visible layout.
        bool left = !_preferences.RestoreSession || _preferences.LeftActive;
        if (left != _leftActive) Activate(left);
        _dualPane = _preferences.DualPane;
        ApplyPaneMode();
        StartupTiming.Mark("placement.layout.end");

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
        StartupTiming.Mark("placement.window.end");
    }

    private void PlacementChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_placementReady || _changingFullScreen || sender.Presenter is not OverlappedPresenter presenter) return;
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
