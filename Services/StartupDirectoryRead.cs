using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;

namespace DirTrail.Services;

// One initial listing per pane. Never share mutable FileItems between panes or
// keep the listing as a cache for later navigation.
internal sealed class StartupDirectoryRead : IDisposable
{
    private readonly string _path;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<FileItem[]?> _completion;
    private bool _taken;
    internal string Outcome { get; private set; } = "unused";

    private StartupDirectoryRead(string path)
    {
        _path = path;
        _completion = DirectoryWork.RunAsync<FileItem[]?>(() =>
        {
            // Drive probing and enumeration both run off the UI thread. Do not
            // prefetch disconnected, removable, virtual or mapped drives.
            try
            {
                if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
            return new FileSystemService().GetEntries(path).ToArray();
        }, _stop.Token);
        // A mismatched or abandoned request may never be awaited by the pane.
        _ = _completion.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal static StartupDirectoryRead? Start(string path)
    {
        // Only ordinary fully qualified drive paths. Let normal navigation
        // resolve all other forms, including UNC, portable and relative paths.
        try
        {
            path = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(path) || Path.GetPathRoot(path) is not { Length: 3 } root || root[1] != ':') return null;
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)));
            if (Path.GetPathRoot(path) is not { Length: 3 } resolved || resolved[1] != ':') return null;
            return new StartupDirectoryRead(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    internal async Task<FileItem[]?> TryTakeAsync(string path, CancellationToken cancellationToken)
    {
        if (_taken || !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase)) return null;
        cancellationToken.ThrowIfCancellationRequested();
        _taken = true;
        bool ready = _completion.IsCompleted;
        Outcome = "failed";
        // Actual enumeration errors follow the existing navigation error path;
        // do not repeat a failed or timed-out filesystem call just for startup.
        var entries = await _completion.WaitAsync(cancellationToken);
        Outcome = entries is null ? "skipped" : ready ? "ready" : "awaited";
        return entries;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
