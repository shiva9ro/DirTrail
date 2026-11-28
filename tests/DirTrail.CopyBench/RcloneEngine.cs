using System.Diagnostics;
using System.Globalization;

internal static class RcloneEngine
{
    internal static CopyEngine Create(int streams, bool folder = false) => new(
        folder ? "rclone-folder" : streams == 0 ? "rclone-serial" : $"rclone-{streams}",
        "external rclone", folder ? 4 : Math.Max(1, streams),
        (request, _, token) => CopyAsync(request, streams, folder, token));

    private static async Task<CopyResult> CopyAsync(CopyRequest request, int streams, bool folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string executable = Environment.GetEnvironmentVariable("DIRTRAIL_BENCH_RCLONE") ?? "rclone.exe";
        string source = request.Source;
        string destination = request.Target;
        if (!folder)
        {
            var entries = Directory.GetFileSystemEntries(source);
            if (entries.Length != 1 || !File.Exists(entries[0]) ||
                File.GetAttributes(entries[0]).HasFlag(FileAttributes.ReparsePoint))
                throw new NotSupportedException("rclone comparison requires exactly one regular source file.");
            source = entries[0];
            destination = Path.Combine(destination, Path.GetFileName(source));
        }
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (string argument in new[]
        {
            folder ? "copy" : "copyto", source, destination, "--config", "NUL", "--retries", "1",
            "--low-level-retries", "1", "--multi-thread-cutoff", "1",
            "--multi-thread-chunk-size", "32Mi", "--multi-thread-streams",
            streams.ToString(CultureInfo.InvariantCulture)
        })
            start.ArgumentList.Add(argument);
        if (folder)
        {
            start.ArgumentList.Add("--create-empty-src-dirs");
            start.ArgumentList.Add("--transfers");
            start.ArgumentList.Add("4");
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var cancellation = token.Register(() =>
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        await process.WaitForExitAsync();
        await output;
        string error = await errors;
        token.ThrowIfCancellationRequested();
        return new(process.ExitCode, process.ExitCode == 0 ? null : error.Trim());
    }
}
