using System;
using System.Collections.Generic;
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
        ResumeBackground();
        if (path is not null) _externalFolders.Enqueue(path);
        base.Activate();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
            presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
        if (_externalFolders.Count == 0) return;
        if (_externalOpenTimer is null)
        {
            _externalOpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _externalOpenTimer.Tick += OpenExternalFolder_Tick;
            Closed += (_, _) => _externalOpenTimer.Stop();
        }
        _externalOpenTimer.Start();
    }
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
            pane.FocusFileList();
            base.Activate();
        }
        catch (Exception ex) { AppLog.Write("activation", "open-tab failed", ex); ReportError("フォルダーを開けませんでした", ex); }
        finally { _externalOpenRunning = false; }
    }
}
