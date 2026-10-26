using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;
using Windows.Storage;

namespace DirTrail.Services;

internal static class AppLog
{
    private static readonly Lazy<string> Folder = new(() =>
    {
        string root;
        try { root = ApplicationData.Current.LocalFolder.Path; }
        catch { root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DirTrail"); }
        return Path.Combine(root, "Logs");
    });
    private static int _retentionDays;
    internal static bool DetailedLogging { get; private set; }
    internal static void Configure(int retentionDays, bool detailed)
    {
        DetailedLogging = detailed;
        int days = Math.Clamp(retentionDays, 1, 90);
        if (System.Threading.Interlocked.Exchange(ref _retentionDays, days) == days) return;
        _ = Task.Run(() => {
            try {
                if (!Directory.Exists(DirectoryPath)) return;
                foreach (var file in new DirectoryInfo(DirectoryPath).EnumerateFiles("DirTrail-*.log*"))
                    if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-days))
                        try { file.Delete(); } catch { }
            } catch { }
        });
    }
    private static readonly object DiagnosticLock = new();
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
                string path = Path.Combine(DirectoryPath, $"DirTrail-tree-{DateTime.Now:yyyyMMdd}-{Environment.ProcessId}.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 2 * 1024 * 1024)
                    File.Move(path, path + ".1", true);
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
            if (!DetailedLogging && exception is null && category is "tree" or "drop-diagnostic" or "preview-detail" or "focus-detail") return;
            Queue.Writer.TryWrite(JsonSerializer.Serialize(new {
                time = DateTimeOffset.Now, pid = Environment.ProcessId,
                category, message, error = exception?.ToString(),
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
                string path = Path.Combine(DirectoryPath, $"DirTrail-{DateTime.Now:yyyyMMdd}-{Environment.ProcessId}.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 2 * 1024 * 1024)
                {
                    for (int i = 2; i >= 1; i--)
                        if (File.Exists(path + "." + i)) File.Move(path + "." + i, path + "." + (i + 1), true);
                    File.Move(path, path + ".1", true);
                }
                await File.AppendAllTextAsync(path, line + Environment.NewLine);
            }
            catch { /* Logging must not interrupt file operations. */ }
        }
    }
}
