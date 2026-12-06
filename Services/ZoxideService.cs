using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record ZoxideCandidate(string Path, string Score);

internal sealed class ZoxideService
{
    private readonly string _executable;
    private readonly string? _dataDirectory;
    public ZoxideService(string executable, string? dataDirectory = null)
    { _executable = executable; _dataDirectory = dataDirectory; }

    public static string? FindExecutable() => SearchTools.Resolve("zoxide", "");

    public async Task<string[]> QueryAsync(CancellationToken token = default)
    {
        // --all avoids probing/pruning unavailable network folders merely to show suggestions.
        string output = await RunAsync(new[] { "query", "--list", "--all" }, token, true);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(p => p.TrimEnd('\r'))
            .Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).Take(5000).ToArray();
    }

    public async Task<ZoxideCandidate[]> QueryScoredAsync(CancellationToken token)
    {
        // The score is right-aligned and separated from the path by one space.
        string output = await RunAsync(new[] { "query", "--list", "--all", "--score" }, token, true);
        var results = new List<ZoxideCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string entry = line.TrimStart(' ').TrimEnd('\r');
            int separator = entry.IndexOf(' ');
            if (separator <= 0) continue;
            string path = entry[(separator + 1)..];
            if (Path.IsPathFullyQualified(path) && seen.Add(path))
                results.Add(new ZoxideCandidate(path, entry[..separator]));
        }
        return results.ToArray();
    }

    public async Task AddAsync(string path, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("訪問先は絶対パスで指定してください。");
        await RunAsync(new[] { "add", "--", path }, token, false);
    }

    public async Task RemoveAsync(string path, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Absolute path required.");
        await RunAsync(new[] { "remove", "--", path }, token, false);
    }

    public async Task<string?> ResolveAsync(string[] words, string current, CancellationToken token = default)
    {
        var args = new List<string> { "query", "--exclude", current, "--" };
        args.AddRange(words);
        string result = (await RunAsync(args.ToArray(), token, true)).TrimEnd('\r', '\n');
        return Path.IsPathFullyQualified(result) ? result : null;
    }

    private async Task<string> RunAsync(string[] arguments, CancellationToken cancellation, bool allowEmpty)
    {
        string id = Guid.NewGuid().ToString("N");
        var timer = Stopwatch.StartNew();
        Log($"{id} start exe={_executable} args={System.Text.Json.JsonSerializer.Serialize(arguments)} dataDir={_dataDirectory ?? Environment.GetEnvironmentVariable("_ZO_DATA_DIR")} localAppData={Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)} excludeDirs={Environment.GetEnvironmentVariable("_ZO_EXCLUDE_DIRS")} resolveSymlinks={Environment.GetEnvironmentVariable("_ZO_RESOLVE_SYMLINKS")}");
        try
        {
            string result = await RunCoreAsync(arguments, cancellation, allowEmpty, id);
            AppLog.Write("zoxide", $"{id} operation={arguments[0]} completed elapsedMs={timer.ElapsedMilliseconds} outputLength={result.Length}");
            return result;
        }
        catch (Exception ex)
        {
            AppLog.Write("zoxide", $"{id} operation={arguments[0]} {(ex is OperationCanceledException ? "cancelled" : "failed")} elapsedMs={timer.ElapsedMilliseconds} type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
            Log($"{id} error={ex.Message}");
            throw;
        }
    }

    internal static void Log(string message) => AppLog.Write("zoxide-detail", message);

    private async Task<string> RunCoreAsync(string[] arguments, CancellationToken cancellation, bool allowEmpty, string id)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(_executable) || !File.Exists(_executable))
            throw new FileNotFoundException("設定でzoxide.exeの場所を指定してください。", _executable);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var start = new ProcessStartInfo(_executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        if (_dataDirectory is not null) start.Environment["_ZO_DATA_DIR"] = _dataDirectory;
        using var process = Process.Start(start) ?? throw new IOException("zoxideを起動できませんでした。");
        void Stop() { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } }
        using var registration = timeout.Token.Register(Stop);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            string text = await output;
            string error = await errors;
            Log($"{id} exit={process.ExitCode} stderr={error.Trim()}");
            timeout.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 && !(allowEmpty && process.ExitCode == 1 && error.Contains("no match", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("zoxide: " + error.Trim());
            return text;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new TimeoutException("zoxideが5秒以内に応答しませんでした。"); }
        finally { Stop(); await process.WaitForExitAsync(); await Task.WhenAll(output, errors); }
    }
}
