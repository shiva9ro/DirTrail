using System;
using DirTrail.Services;
using Microsoft.UI.Xaml;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private DirectoryChangeMonitor? _directoryMonitor;
    private bool _watchDirty;
    private readonly DispatcherTimer _watchRetryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private void PauseDirectoryWatching(Exception ex)
    {
        StopDirectoryWatching();
        ConnectionStatus.Text = UiText.Get("WatchPaused");
        ConnectionStatus.Visibility = Visibility.Visible;
        AppLog.Write("directory-watch", $"paused path={_currentPath}", ex);
        if (IsLoaded) _watchRetryTimer.Start();
    }
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private void InitializeDirectoryWatching()
    {
        _watchRetryTimer.Tick += (_, _) =>
        {
            _watchRetryTimer.Stop();
            if (!IsLoaded || _currentPath.Length == 0) return;
            _watchDirty = true;
            _watchTimer.Start();
        };
        _watchTimer.Tick += async (_, _) =>
        {
            if (!_watchDirty) { _watchTimer.Stop(); return; }
            if (_inlineEditor is not null || IsNativeLeftButtonDown || _nativeSourceRunning) return;
            if (IsRecycleBinOpen || _copyInProgress || _navigationCancellation is not null || _selectionOrigin is not null || _dragRead is not null) return;
            _watchDirty = false; _watchTimer.Stop();
            await LoadDirectoryAsync(_currentPath, NavigationKind.Refresh, background: true);
        };
        Unloaded += (_, _) => StopDirectoryWatching();
        Loaded += (_, _) => { if (_currentPath.Length > 0) WatchDirectory(_currentPath); };
    }
    private void StopDirectoryWatching()
    {
        _watchRetryTimer.Stop();
        _directoryMonitor?.Dispose(); _directoryMonitor = null;
        _watchDirty = false; _watchTimer.Stop();
    }
    private void WatchDirectory(string path)
    {
        if (_backgroundSuspended) return;
        if (PortableLocation.IsPortable(path) || NetworkShares.IsServer(path)) { StopDirectoryWatching(); return; }
        if (_directoryMonitor?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true) return;
        StopDirectoryWatching();
        DirectoryChangeMonitor? monitor = null;
        monitor = new DirectoryChangeMonitor(path,
            () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_directoryMonitor != monitor || !IsLoaded) return;
                _watchDirty = true; _watchTimer.Start();
            }),
            ex => DispatcherQueue.TryEnqueue(() =>
            {
                if (_directoryMonitor != monitor) return;
                PauseDirectoryWatching(ex);
            }));
        _directoryMonitor = monitor;
        _ = monitor.StartAsync();
    }
}
