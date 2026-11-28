using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using static DirTrail.Services.PortableWpdNative;

namespace DirTrail.Services;

// Opt-in diagnostics. Never used to select the normal preview path.
internal static class PortablePreviewMeasurement
{
    private const int SampleCount = 15;
    private const uint TargetSize = 512;
    private const int ImageLimit = 4 * 1024 * 1024;
    private const string Category = "portable-preview-bench";

    internal static async Task<int> RunAsync(string directory, bool largeRun, bool candidateOnly, CancellationToken token)
    {
        int sampleCount = largeRun ? 1000 : SampleCount;
        int imageLimit = largeRun ? 16 * 1024 * 1024 : ImageLimit;
        string run = Guid.NewGuid().ToString("N");
        var elapsed = Stopwatch.StartNew();
        string order = candidateOnly ? "WPD" : largeRun ? "WPD,WinRT-256" :
            "WPD,WinRT-256,decode4-256,decode1-512,decode2-512,decode4-512";
        AppLog.Write(Category, $"run={run} start maxSamples={sampleCount} maxImageBytes={imageLimit} order={order}");
        try
        {
            var samples = await PortableDeviceService.RunAsync(async () =>
            {
                var found = new List<string>(sampleCount);
                await PortableWpdReader.ReadAsync(directory, token, null, () => { }, (content, next) =>
                {
                    var entries = new List<PortableWpdEntry>(sampleCount);
                    int scanLimit = largeRun ? 10000 : 96;
                    for (int i = 0; i < scanLimit && entries.Count < sampleCount && next() is { } entry; i++)
                    {
                        if (entry.IsDirectory || entry.Size is not long bytes || bytes < 1 || bytes > imageLimit ||
                            Path.GetExtension(entry.Name).ToLowerInvariant() is not (".jpg" or ".jpeg")) continue;
                        entries.Add(entry);
                        found.Add(PortableLocation.Child(directory, entry.Name));
                    }
                    content.Transfer(out var resources);
                    try
                    {
                        var timer = Stopwatch.StartNew();
                        int available = 0;
                        double first = -1;
                        for (int i = 0; i < entries.Count; i++)
                        {
                            string sample = $"{run} sample={i + 1}";
                            var thumbnail = ReadMeasured(resources, entries[i].Id, token, sample, detail: !largeRun);
                            if (thumbnail is not null)
                            {
                                if (available++ == 0) first = timer.Elapsed.TotalMilliseconds;
                            }
                            LogProgress(run, "wpd-thumbnail", i + 1, available, timer);
                        }
                        LogBatch(run, "wpd-thumbnail", found.Count, available, first, timer);
                    }
                    finally { Release(resources); }
                });
                return found;
            }, token, waitForPrevious: true);
            AppLog.Write(Category, $"run={run} samples-selected={samples.Count} elapsedMs={elapsed.Elapsed.TotalMilliseconds:F1}");

            if (!candidateOnly) await MeasureBaselineAsync(run, samples, largeRun, token);
            if (!largeRun) await MeasurePipelineAsync(run, samples, 4, 256, imageLimit, largeRun, token);
            if (!largeRun)
                foreach (int workers in new[] { 1, 2, 4 })
                    await MeasurePipelineAsync(run, samples, workers, TargetSize, imageLimit, largeRun, token);
            AppLog.Write(Category, $"run={run} complete samples={samples.Count} elapsedMs={elapsed.Elapsed.TotalMilliseconds:F1}");
            return samples.Count;
        }
        catch (Exception ex)
        {
            AppLog.Write(Category, $"run={run} failed elapsedMs={elapsed.Elapsed.TotalMilliseconds:F1}", ex);
            throw;
        }
    }

    private static async Task MeasureBaselineAsync(string run, List<string> samples, bool largeRun, CancellationToken token)
    {
        const string baselineName = "winrt-thumbnail-256";
        var timer = Stopwatch.StartNew();
        int available = 0;
        double first = -1;
        for (int i = 0; i < samples.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string id = $"{run} sample={i + 1}";
            var thumbnail = await ReadBaselineAsync(id, baselineName,
                () => PortableDeviceService.GetThumbnailAsync(samples[i], 256).WaitAsync(token), detail: !largeRun);
            if (thumbnail is not null && available++ == 0) first = timer.Elapsed.TotalMilliseconds;
            LogProgress(run, baselineName, i + 1, available, timer);
        }
        LogBatch(run, baselineName, samples.Count, available, first, timer);
    }

    private static async Task MeasurePipelineAsync(string run, List<string> paths, int workers, uint targetSize,
        int imageLimit, bool largeRun, CancellationToken token)
    {
        string name = $"winrt-image-decode-{workers}-{targetSize}";
        var timer = Stopwatch.StartNew();
        int available = 0;
        long first = -1;
        var pending = new List<Task>(workers);
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                string id = $"{run} sample={i + 1} workers={workers} targetPixels={targetSize}";
                var data = await ReadBaselineAsync(id, "winrt-image",
                    async () => await PortableDeviceService.ReadRenderInputAsync(paths[i], imageLimit, token), detail: !largeRun);
                LogProgress(run, name, i + 1, Volatile.Read(ref available), timer);
                if (data is null) continue;
                if (pending.Count == workers)
                {
                    var completed = await Task.WhenAny(pending);
                    pending.Remove(completed);
                    await completed;
                }
                pending.Add(Task.Run(async () =>
                {
                    var decode = Stopwatch.StartNew();
                    try
                    {
                        using var memory = new MemoryStream(data, writable: false);
                        using var stream = memory.AsRandomAccessStream();
                        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token);
                        double scale = Math.Min(1.0, (double)targetSize / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                        var transform = new BitmapTransform
                        {
                            ScaledWidth = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale)),
                            ScaledHeight = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale))
                        };
                        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
                            BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation,
                            ColorManagementMode.ColorManageToSRgb).AsTask(token);
                        Interlocked.CompareExchange(ref first, timer.ElapsedMilliseconds, -1);
                        Interlocked.Increment(ref available);
                        if (!largeRun) AppLog.Write(Category, $"run={id} case=decode totalMs={decode.Elapsed.TotalMilliseconds:F1} pixels={bitmap.PixelWidth}x{bitmap.PixelHeight}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLog.Write(Category, $"run={id} case=decode unavailable", ex);
                    }
                }, token));
            }
        }
        finally { await Task.WhenAll(pending); }
        LogBatch(run, name, paths.Count, available, first, timer);
    }

    private static void LogProgress(string run, string name, int processed, int available, Stopwatch timer)
    {
        if (processed % 100 == 0)
            AppLog.Write(Category, $"run={run} progress={name} readsAttempted={processed} available={available} elapsedMs={timer.Elapsed.TotalMilliseconds:F1}");
    }

    private static void LogBatch(string run, string name, int samples, int available, double first, Stopwatch timer) =>
        AppLog.Write(Category, $"run={run} batch={name} samples={samples} available={available} firstMs={first:F1} totalMs={timer.Elapsed.TotalMilliseconds:F1}");

    private static byte[]? ReadMeasured(Resources resources, string objectId, CancellationToken token, string id, bool detail)
    {
        var timer = Stopwatch.StartNew();
        long opened = -1;
        try
        {
            PortableDeviceService.MarkStage("benchmark-wpd-thumbnail");
            var data = PortableWpdReader.ReadThumbnail(resources, objectId, token, out opened);
            if (detail) AppLog.Write(Category, $"run={id} case=wpd-thumbnail openMs={opened} totalMs={timer.Elapsed.TotalMilliseconds:F1} bytes={data?.Length ?? 0}");
            return data;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Write(Category, $"run={id} case=wpd-thumbnail openMs={opened} totalMs={timer.Elapsed.TotalMilliseconds:F1} unavailable", ex);
            return null;
        }
    }

    private static async Task<byte[]?> ReadBaselineAsync(string id, string name, Func<Task<byte[]?>> read, bool detail = true)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var data = await read();
            if (detail) AppLog.Write(Category, $"run={id} case={name} totalMs={timer.Elapsed.TotalMilliseconds:F1} bytes={data?.Length ?? 0}");
            return data;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Write(Category, $"run={id} case={name} totalMs={timer.Elapsed.TotalMilliseconds:F1} unavailable", ex);
            return null;
        }
    }

}
