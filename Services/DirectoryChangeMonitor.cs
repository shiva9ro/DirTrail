using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed class DirectoryChangeMonitor : IDisposable
{
    // Let short-lived temporary files disappear before refreshing, but never
    // starve the view when a writer keeps producing events.
    private const int QuietMilliseconds = 800;
    private const int MaximumBatchMilliseconds = 2000;
    private readonly Action _changed;
    private readonly Action<Exception> _failed;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private long? _firstEvent;
    private long _lastEvent;
    private FileSystemWatcher? _watcher;
    private int _disposed;
    public string Path { get; }
    public DirectoryChangeMonitor(string path, Action changed, Action<Exception> failed)
    {
        Path = path; _changed = changed; _failed = failed;
        _timer = new Timer(_ => Flush());
    }
    public async Task StartAsync()
    {
        try
        {
            var watcher = await Task.Run(() =>
            {
                var value = new FileSystemWatcher(Path) { IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes };
                try
                {
                    value.Created += Changed; value.Deleted += Changed; value.Changed += Changed;
                    value.Renamed += Changed;
                    value.Error += (_, e) => { if (Volatile.Read(ref _disposed) == 0) _failed(e.GetException()); };
                    value.EnableRaisingEvents = true;
                    return value;
                }
                catch { value.Dispose(); throw; }
            }).ConfigureAwait(false);
            if (Interlocked.CompareExchange(ref _watcher, watcher, null) is not null) watcher.Dispose();
            if (Volatile.Read(ref _disposed) != 0) Interlocked.Exchange(ref _watcher, null)?.Dispose();
            else Changed(this, null!); // Close the initial enumeration/watch-registration gap.
        }
        catch (Exception ex) { if (Volatile.Read(ref _disposed) == 0) _failed(ex); }
    }
    private int Remaining(long now) => (int)Math.Max(0, Math.Min(
        QuietMilliseconds - (now - _lastEvent),
        MaximumBatchMilliseconds - (now - _firstEvent!.Value)));
    private void Changed(object sender, FileSystemEventArgs args)
    {
        lock (_gate)
        {
            if (_disposed != 0) return;
            long now = Environment.TickCount64;
            _firstEvent ??= now; _lastEvent = now;
            _timer.Change(Remaining(now), Timeout.Infinite);
        }
    }
    private void Flush()
    {
        lock (_gate)
        {
            if (_disposed != 0 || _firstEvent is null) return;
            int remaining = Remaining(Environment.TickCount64);
            // An older queued timer callback must not flush a newer event early.
            if (remaining > 0) { _timer.Change(remaining, Timeout.Infinite); return; }
            _firstEvent = null;
        }
        if (Volatile.Read(ref _disposed) == 0) _changed();
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _firstEvent = null;
            _timer.Dispose();
        }
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is not null) _ = Task.Run(() => watcher.Dispose());
    }
}
