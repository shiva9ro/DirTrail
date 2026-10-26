using System;
using System.Linq;
using DirTrail.Services;
using Microsoft.UI.Xaml.Controls;

namespace DirTrail;

public sealed partial class MainWindow
{
    private TrayIcon? _tray;
    private bool _background, _forceExit, _endingSession;
    private bool EnterBackground()
    {
        try
        {
            _tray ??= new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
                () => DispatcherQueue.TryEnqueue(() => QueueExternalOpen(null)),
                () => DispatcherQueue.TryEnqueue(async () => { _forceExit = true; await CloseOrBackgroundAsync(); }),
                ending => { _endingSession = ending; _forceExit = ending; });
            if (!_tray.Show()) return false;
            SaveSession();
            SaveWindowPlacement();
            _background = true;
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
            AppWindow.Show();
            ShellProperties.SetOwnedWindowsVisible(WinRT.Interop.WindowNative.GetWindowHandle(this), true);
            _statusTimer.Start();
            LeftPane.ResumeFromBackground();
            RightPane.ResumeFromBackground();
            AppLog.Write("lifetime", "resumed");
        }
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
            var dialog = new ContentDialog { XamlRoot = WindowRoot.XamlRoot, Title = "処理中です",
                Content = "終了すると、実行中のコピーなどが中断される場合があります。終了しますか？",
                PrimaryButtonText = "終了", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Close };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { _dialogOpen = false; }
    }
}
