using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record FolderSizeResult(long Bytes, long Files, int Skipped, DateTime MeasuredAt);

internal static class FolderSizeService
{
    // Separate from navigation workers. One active recursive scan across both panes.
    private static readonly SemaphoreSlim Slot = new(1);
    internal static async Task<FolderSizeResult> CalculateAsync(string path, CancellationToken token, IProgress<long>? progress = null)
    {
        await Slot.WaitAsync(token);
        var work = Task.Run(() =>
        {
            try { return Calculate(path, token, progress); }
            finally { Slot.Release(); }
        });
        // Cancellation releases the UI immediately, even if SMB is waiting inside an OS call.
        // The slot remains occupied until that call returns.
        _ = work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await work.WaitAsync(token);
    }

    private static FolderSizeResult Calculate(string path, CancellationToken token, IProgress<long>? progress)
    {
        var pending = new Stack<string>();
        pending.Push(path);
        long bytes = 0, files = 0, lastReport = Environment.TickCount64;
        int skipped = 0;
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string current = pending.Pop();
            try
            {
                var directory = new DirectoryInfo(current);
                // Do not follow junctions/symlinks, including a selected root link.
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                        if (entry is DirectoryInfo) pending.Push(entry.FullName);
                        else if (entry is FileInfo file) { bytes = checked(bytes + file.Length); files++; }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
                    if (Environment.TickCount64 - lastReport >= 250)
                    { progress?.Report(files); lastReport = Environment.TickCount64; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        token.ThrowIfCancellationRequested();
        progress?.Report(files);
        return new(bytes, files, skipped, DateTime.Now);
    }
}
