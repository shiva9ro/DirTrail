using System;
using System.Diagnostics;
using System.Threading.Tasks;
using DirTrail.Services;
using Microsoft.UI.Xaml.Media;

namespace DirTrail;

public sealed partial class MainWindow
{
    private long _restoreSequence;
    private long _restoreStarted;
    private bool _restoreWasMinimized;
    private bool _restoreAwaitingActivation;
    private TrayRestoreMeasurement? _trayRestore;

    private void QueueTrayOpen()
    {
        if (!_background)
        {
            DispatcherQueue.TryEnqueue(() => QueueExternalOpen(null));
            return;
        }

        var measurement = new TrayRestoreMeasurement(++_restoreSequence, Stopwatch.GetTimestamp());
        measurement.Log("tray-open");
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (!_background || _closing)
            {
                measurement.Log("dispatch-skipped");
                QueueExternalOpen(null);
                return;
            }

            measurement.Log("dispatched");
            StopTrayRestoreRendering();
            _trayRestore = measurement;
            CompositionTarget.Rendering += TrayRestoreRendering;
            QueueExternalOpen(null);
            measurement.Log("activation-request-end");
        })) measurement.Log("dispatch-rejected");
    }

    private async Task ObserveTrayListsAsync(TrayRestoreMeasurement measurement, Task left, Task right)
    {
        await Task.WhenAll(ObserveAsync("left", left), ObserveAsync("right", right));
        measurement.ListsCompleted = true;
        measurement.Log("lists-end");
        if (ReferenceEquals(_trayRestore, measurement) && measurement.FirstRendering)
            CompositionTarget.Rendering += TrayRestoreRendering;

        async Task ObserveAsync(string pane, Task refresh)
        {
            try
            {
                await refresh;
                string outcome = refresh is Task<bool> directoryRead
                    ? (directoryRead.Result ? "applied" : "not-applied")
                    : "completed";
                measurement.Log(pane + "-list-end", $" outcome={outcome}");
            }
            catch (Exception ex)
            {
                measurement.Log(pane + "-list-end", $" outcome={ex.GetType().Name}");
            }
        }
    }

    private void TrayRestoreRendering(object? sender, object args)
    {
        if (_trayRestore is not { } measurement) return;
        CompositionTarget.Rendering -= TrayRestoreRendering;
        if (!measurement.FirstRendering)
        {
            measurement.FirstRendering = true;
            measurement.Log("first-rendering");
        }
        if (!measurement.ListsCompleted) return;
        measurement.Log("rendering-after-lists");
        _trayRestore = null;
    }

    private void StopTrayRestoreRendering()
    {
        if (_trayRestore is null) return;
        CompositionTarget.Rendering -= TrayRestoreRendering;
        _trayRestore = null;
    }

    private sealed class TrayRestoreMeasurement(long id, long started)
    {
        internal bool FirstRendering { get; set; }
        internal bool ListsCompleted { get; set; }
        internal void Log(string stage, string details = "") =>
            LogRestore(id, started, stage, " source=tray" + details);
    }

    private void ObserveRestoreSize(bool minimized)
    {
        if (minimized)
        {
            CompositionTarget.Rendering -= RestoreRendering;
            _restoreWasMinimized = !_background;
            _restoreAwaitingActivation = _restoreWasMinimized;
            _restoreStarted = 0;
            return;
        }
        if (!_restoreWasMinimized) return;
        _restoreWasMinimized = false;
        StartRestoreMeasurement();
        LogRestore(_restoreSequence, _restoreStarted, "restored-size");
        CompositionTarget.Rendering += RestoreRendering;
    }

    private long ObserveRestoreActivation()
    {
        if (!_restoreAwaitingActivation || _background) return 0;
        _restoreAwaitingActivation = false;
        StartRestoreMeasurement();
        LogRestore(_restoreSequence, _restoreStarted, "activated");
        return _restoreSequence;
    }

    private void StartRestoreMeasurement()
    {
        if (_restoreStarted != 0) return;
        _restoreStarted = Stopwatch.GetTimestamp();
        ++_restoreSequence;
    }

    private void RestoreRendering(object? sender, object args)
    {
        CompositionTarget.Rendering -= RestoreRendering;
        LogRestore(_restoreSequence, _restoreStarted, "rendering");
    }

    private void MeasureRestoreRefresh(long restoreId, string name, Func<Task> refresh)
    {
        long started = _restoreStarted;
        if (restoreId != 0) LogRestore(restoreId, started, name + "-start");
        Task task = refresh();
        if (restoreId == 0) return;

        // Observe completion without delaying activation or changing error handling.
        var awaiter = task.ConfigureAwait(false).GetAwaiter();
        if (awaiter.IsCompleted) Complete();
        else awaiter.OnCompleted(Complete);

        void Complete() => LogRestore(restoreId, started, name + "-end", $" status={task.Status}");
    }

    private static void LogRestore(long id, long started, string stage, string details = "") =>
        AppLog.Write("window-restore", FormattableString.Invariant(
            $"id={id} stage={stage} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}{details}"));
}
