using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly Queue<string> _externalFolders = new();
    private DispatcherTimer? _externalOpenTimer;
    private bool _externalOpenRunning;
    internal void QueueExternalOpen(string? path)
    {
        if (_closing) return;
        if (path is not null) _externalFolders.Enqueue(path);
        ShowForExternalActivation();
        if (_externalFolders.Count == 0) return;
        if (_externalOpenTimer is null)
        {
            _externalOpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _externalOpenTimer.Tick += OpenExternalFolder_Tick;
            Closed += (_, _) => _externalOpenTimer.Stop();
        }
        _externalOpenTimer.Start();
    }
    private void ShowForExternalActivation()
    {
        bool wasBackground = _background;
        bool wasMinimized = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter current &&
            current.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized;
        ResumeBackground();
        if (wasMinimized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            presenter.Restore();
        AppWindow.Show();
        base.Activate();
        // AppInstance transfers foreground permission during redirection.
        // Request it immediately, before folder loading can wait on a network.
        IntPtr window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        bool requested = SetForegroundWindow(window);
        AppLog.Write("activation", $"foreground background={wasBackground} minimized={wasMinimized} requested={requested} active={GetForegroundWindow() == window}");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private async void OpenExternalFolder_Tick(object? sender, object e)
    {
        if (_closing) { _externalOpenTimer?.Stop(); return; }
        if (_externalOpenRunning || !_sessionReady || _dialogOpen || !ActivePane.CanAcceptExternalOpen) return;
        if (_externalFolders.Count == 0) { _externalOpenTimer?.Stop(); return; }
        _externalOpenRunning = true;
        string path = _externalFolders.Dequeue();
        var pane = ActivePane;
        try
        {
            AppLog.Write("activation", $"open-tab pane={pane.Name} path={path}");
            await pane.AddTabAsync(path);
            // Do not steal the foreground again after a slow folder load.
            if (GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this))
                pane.FocusFileList();
        }
        catch (Exception ex) { AppLog.Write("activation", "open-tab failed", ex); ReportError(UiText.Get("FolderOpenFailed"), ex); }
        finally { _externalOpenRunning = false; }
    }
}
