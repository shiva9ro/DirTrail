using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class SearchProcess
{
    // Keeps only the overlap needed to match a literal split across stdout chunks.
    internal static async Task<bool> ContainsAsync(TextReader reader, string query, bool ignoreCase, CancellationToken token)
    {
        var buffer = new char[8192];
        string tail = "";
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            token.ThrowIfCancellationRequested();
            string text = tail + new string(buffer, 0, count);
            if (text.Contains(query, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return true;
            tail = text.Substring(Math.Max(0, text.Length - Math.Max(0, query.Length - 1)));
        }
        return false;
    }

    internal static async Task<bool> RegexContainsAsync(TextReader reader, System.Text.RegularExpressions.Regex pattern, CancellationToken token)
    {
        var buffer = new char[8192];
        var line = new StringBuilder();
        bool afterCr = false;
        bool Match()
        {
            try { return pattern.IsMatch(line.ToString()); }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { throw new TimeoutException("正規表現の照合時間が上限を超えました。"); }
        }
        int length;
        while ((length = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            for (int i = 0; i < length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (buffer[i] == '\n' && afterCr) { afterCr = false; continue; }
                afterCr = buffer[i] == '\r';
                if (buffer[i] == '\n' || buffer[i] == '\r')
                { if (Match()) return true; line.Clear(); }
                else
                {
                    if (line.Length >= 1048576) throw new IOException("正規表現検索の1行上限（1,048,576文字）を超えました。");
                    line.Append(buffer[i]);
                }
            }
        }
        return line.Length > 0 && Match();
    }

    public static async Task<bool> MatchAsync(string executable, string[] arguments, string query,
        bool ignoreCase, bool ripgrep, int seconds, CancellationToken token, Action<string>? pathMatch = null, System.Text.RegularExpressions.Regex? pattern = null, bool allowNoMatchExit = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600)));
        var ct = timeout.Token;
        var start = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("検索ツールを起動できませんでした。");
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
        // Read stderr concurrently but do not retain document text or sensitive tool diagnostics.
        async Task DrainAsync(TextReader reader)
        {
            var buffer = new char[4096];
            while (await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) > 0) { }
        }
        using var registration = ct.Register(Stop);
        Task errors = DrainAsync(process.StandardError);
        try
        {
            bool matched;
            if (ripgrep)
            {
                if (pathMatch is null) await DrainAsync(process.StandardOutput).ConfigureAwait(false);
                else
                {
                    var buffer = new char[4096];
                    var path = new StringBuilder();
                    int length;
                    while ((length = await process.StandardOutput.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                    {
                        for (int i = 0; i < length; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (buffer[i] == '\0') { if (path.Length > 0) pathMatch(path.ToString()); path.Clear(); }
                            else if (path.Length < 32768) path.Append(buffer[i]);
                            else throw new IOException("検索ツールの出力パスが長すぎます。");
                        }
                    }
                }
                matched = false;
            }
            else
            {
                matched = pattern is null
                    ? await ContainsAsync(process.StandardOutput, query, ignoreCase, ct).ConfigureAwait(false)
                    : await RegexContainsAsync(process.StandardOutput, pattern, ct).ConfigureAwait(false);
                if (matched) Stop();
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (matched) return true; // Nonzero exit after our deliberate early stop is expected.
            if (ripgrep && process.ExitCode <= 1) return process.ExitCode == 0;
            if (allowNoMatchExit && process.ExitCode == 1) return false;
            if (process.ExitCode != 0) throw new IOException($"抽出ツール終了コード: {process.ExitCode}");
            return false;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("ファイルの検索時間が上限を超えました。"); }
        finally
        {
            Stop();
            timeout.Cancel();
            try { await errors.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (IOException) { }
            // Never wait indefinitely for a process blocked in a network driver.
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
    }
}
