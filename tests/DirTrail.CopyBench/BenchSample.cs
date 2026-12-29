using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

// Host process only: external rg, PDF workers and robocopy are not included.
internal sealed record BenchSample(double ElapsedMs, double CpuMs, long StartWorkingSetBytes,
    long EndWorkingSetBytes, long SampledPeakWorkingSetBytes)
{
    public long PeakIncreaseBytes => SampledPeakWorkingSetBytes - StartWorkingSetBytes;

    public static async Task<BenchSample> Measure(Func<Task> action)
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        long start = process.WorkingSet64, peak = start;
        TimeSpan cpu = process.TotalProcessorTime;
        using var stop = new CancellationTokenSource();
        var sample = Task.Run(async () =>
        {
            using var sampler = Process.GetCurrentProcess();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    sampler.Refresh();
                    peak = Math.Max(peak, sampler.WorkingSet64);
                    await Task.Delay(10, stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
        var watch = Stopwatch.StartNew();
        try { await action(); }
        finally { watch.Stop(); stop.Cancel(); await sample; }
        process.Refresh();
        long end = process.WorkingSet64;
        return new(watch.Elapsed.TotalMilliseconds, (process.TotalProcessorTime - cpu).TotalMilliseconds,
            start, end, Math.Max(peak, end));
    }
}
