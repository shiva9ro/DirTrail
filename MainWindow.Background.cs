using System;
using System.Linq;
using DirTrail.Services;
using Microsoft.UI.Xaml.Controls;

namespace DirTrail;

public sealed partial class MainWindow
{
    private TrayIcon? _tray;
    private SessionEndMonitor? _sessionEndMonitor;
    private bool _background, _forceExit, _endingSession;
    private bool EnterBackground()
    {
        try
        {
            _tray ??= new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
                QueueTrayOpen,
                () => DispatcherQueue.TryEnqueue(async () => { _forceExit = true; await CloseOrBackgroundAsync(); }));
            if (!_tray.Show()) return false;
            SaveSession();
            SaveWindowPlacement();
            _background = true;
            StopTrayRestoreRendering();
            ++_previewVersion;
            _previewKey = null;
            SharedPreview.Clear();
            _cancelSearch?.Invoke();
            _statusTimer.Stop();
            _externalOpenTimer?.Stop();
            LeftPane.SuspendForBackground();
            RightPane.SuspendForBackground();
            ShellProperties.SetOwnedWindowsVisible(WinRT.Interop.WindowNative.GetWindowHandle(this), false);
            AppWindow.Hide();
            AppLog.Write("lifetime", "background");
            return true;
        }
        catch (Exception ex) { AppLog.Write("lifetime", "background failed", ex); ResumeBackground(); return false; }
    }
    private void ResumeBackground()
    {
        if (_background)
        {
            _background = false;
            _trayRestore?.Log("show-start");
            AppWindow.Show();
            _trayRestore?.Log("show-end");
            ShellProperties.SetOwnedWindowsVisible(WinRT.Interop.WindowNative.GetWindowHandle(this), true);
            _statusTimer.Start();
            _trayRestore?.Log("left-list-start");
            var left = LeftPane.ResumeFromBackground();
            _trayRestore?.Log("right-list-start");
            var right = RightPane.ResumeFromBackground();
            if (_trayRestore is { } measurement) _ = ObserveTrayListsAsync(measurement, left, right);
            UpdatePreview();
            AppLog.Write("lifetime", "resumed");
        }
    }
    private void OnSessionEnd(SessionEndMonitor.Notice notice, long flags)
    {
        AppLog.Write("lifetime", $"system-session notice={notice} flags=0x{flags:X} background={_background} closing={_closing}");
        if (notice == SessionEndMonitor.Notice.Cancelled)
        {
            _endingSession = false;
            return;
        }
        _endingSession = true;
        if (notice == SessionEndMonitor.Notice.Query)
        {
            // Session state is normally saved on navigation. Start the latest snapshot now,
            // without blocking the native message thread on disk or an external tool.
            SaveSession();
            if (!_background) SaveWindowPlacement();
            return;
        }
        // Windows has committed to shutdown/update. Do not route through hide-to-tray,
        // confirmation dialogs, drag guards, or asynchronous zoxide waits.
        _forceExit = _allowClose = _closing = true;
        DisposeExplorerTakeover();
        AppLog.Write("lifetime", $"system-exit settingsPending={!_lastSave.IsCompleted}");
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    private async System.Threading.Tasks.Task<bool> ConfirmExitAsync()
    {
        if (_endingSession || (!LeftPane.IsOperationBusy && !RightPane.IsOperationBusy &&
            !OperationCenter.Snapshot().Any(item => item.Active))) return true;
        ResumeBackground();
        base.Activate();
        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = UiText.Get("BusyTitle"),
                Content = UiText.Get("ExitConfirm"),
                PrimaryButtonText = UiText.Get("Exit"), CloseButtonText = UiText.Get("CancelDialog"), DefaultButton = ContentDialogButton.Close };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { _dialogOpen = false; }
    }
}
