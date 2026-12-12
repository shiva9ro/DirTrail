using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Windows.Storage;

namespace DirTrail.Services;

internal static class AppLog
{
    private static readonly Lazy<string> Folder = new(() =>
    {
        string root;
        if (AppDataPaths.OverrideDirectory is { } directory) return Path.Combine(directory, "Logs");
        try { root = ApplicationData.Current.LocalFolder.Path; }
        catch { root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DirTrail"); }
        return Path.Combine(root, "Logs");
    });
    private static int _retentionDays;
    private static readonly Timer RetentionTimer = new(_ => PruneExpiredLogs(), null, Timeout.Infinite, Timeout.Infinite);
    internal static bool DetailedLogging { get; private set; }
    internal static void Configure(int retentionDays, bool detailed)
    {
        DetailedLogging = detailed;
        int days = Math.Clamp(retentionDays, 1, 90);
        int previous = Interlocked.Exchange(ref _retentionDays, days);
        if (previous == days) return;
        if (previous == 0) RetentionTimer.Change(TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        _ = Task.Run(PruneExpiredLogs);
    }

    internal static void PruneExpiredLogs()
    {
        try
        {
            int days = Volatile.Read(ref _retentionDays);
            if (days == 0 || !Directory.Exists(DirectoryPath)) return;
            DateTime cutoff = DateTime.UtcNow.AddDays(-days);
            foreach (var file in new DirectoryInfo(DirectoryPath).EnumerateFiles("DirTrail-*.log*"))
                if (file.LastWriteTimeUtc < cutoff)
                    try { file.Delete(); } catch { /* Retry during the next cleanup. */ }
        }
        catch { /* Logging must not interrupt file operations. */ }
    }

    private static readonly object DiagnosticLock = new();
    private static readonly LogSeries StandardLogs = new("DirTrail", 4);
    private static readonly LogSeries TreeLogs = new("DirTrail-tree", 2);
    private static long _diagnosticSequence;
    internal static string TreeStep = "not-started";

    // A separate local file avoids waiting for the normal asynchronous log queue.
    // Record only phase boundaries; individual node mutations update TreeStep in memory.
    internal static void Checkpoint(string message, Exception? error = null)
    {
        if (error is null)
        {
            if (DetailedLogging) Write("tree", $"{message} step={TreeStep}");
            return;
        }
        try
        {
            lock (DiagnosticLock)
            {
                Directory.CreateDirectory(DirectoryPath);
                string path = TreeLogs.NextPath();
                string line = JsonSerializer.Serialize(new {
                    time = DateTimeOffset.Now, pid = Environment.ProcessId,
                    sequence = ++_diagnosticSequence, thread = Environment.CurrentManagedThreadId,
                    message, step = TreeStep, error = error?.ToString(),
                    hresult = error is null ? null : $"0x{error.HResult:X8}"
                });
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch { /* Diagnostics must not change application behavior. */ }
    }

    public static string DirectoryPath => Folder.Value;
    private static readonly Channel<string> Queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(2048) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    static AppLog()
    {
        _ = Task.Run(WriteLoopAsync);
        Write("session", $"version={typeof(AppLog).Assembly.GetName().Version} process={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} os={System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
    }
    public static void Write(string category, string message, Exception? exception = null)
    {
        try
        {
            bool detailed = DetailedLogging;
            if (!detailed && exception is null && category is "tree" or "drop-diagnostic" or "preview-detail" or "focus-detail"
                or "shell-menu" or "legacy-pinned" or "context-menu" or "portable-preview" or "zoxide-detail"
                or "file-operation-item" or "copy-progress" or "rename" or "preview" or "portable-thumbnail") return;
            Queue.Writer.TryWrite(JsonSerializer.Serialize(new {
                time = DateTimeOffset.Now, pid = Environment.ProcessId,
                category, message, error = detailed ? exception?.ToString() : exception?.GetType().FullName,
                hresult = exception is null ? null : $"0x{exception.HResult:X8}"
            }));
        }
        catch { }
    }
    private static async Task WriteLoopAsync()
    {
        await foreach (string line in Queue.Reader.ReadAllAsync())
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                await File.AppendAllTextAsync(StandardLogs.NextPath(), line + Environment.NewLine);
            }
            catch { /* Logging must not interrupt file operations. */ }
        }
    }

    // The queue owns the normal series. DiagnosticLock protects the synchronous tree series.
    private sealed class LogSeries(string prefix, int maxFiles)
    {
        private const int MaxFileBytes = 2 * 1024 * 1024;
        private DateOnly _day;
        private string _basePath = "";
        private int _part;

        private string PartPath(int part) => $"{_basePath}-{part:D2}.log";

        internal string NextPath()
        {
            DateTime now = DateTime.Now;
            var day = DateOnly.FromDateTime(now);
            if (_day != day)
            {
                _day = day;
                _basePath = Path.Combine(DirectoryPath, FormattableString.Invariant(
                    $"{prefix}-{now:yyyy-MM-dd_HHmmssfff}-p{Environment.ProcessId}"));
                _part = 1;
            }

            string path = PartPath(_part);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length < MaxFileBytes) return path;

            int expiredPart = _part + 1 - maxFiles;
            if (expiredPart > 0)
                try { File.Delete(PartPath(expiredPart)); } catch { /* Keep writing if an older file is in use. */ }
            return PartPath(++_part);
        }
    }
}
