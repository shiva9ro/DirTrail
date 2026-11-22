using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class SearchProcess
{
    internal sealed class RipgrepFailure : IOException
    {
        internal int FailedPaths { get; }
        internal RipgrepFailure(string message, int failedPaths) : base(message)
            => FailedPaths = Math.Max(1, failedPaths);
    }

    internal sealed class RipgrepErrorCounter
    {
        private readonly HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        private readonly StringBuilder line = new();
        private bool overlong;
        internal int Count => paths.Count;
        internal void Append(ReadOnlySpan<char> text)
        {
            foreach (char c in text)
            {
                if (c == '\n') { CompleteLine(); continue; }
                if (line.Length < 65536) line.Append(c);
                else overlong = true;
            }
        }
        internal void CompleteLine()
        {
            // rg diagnostics are not structured output. Count only unambiguous absolute paths.
            if (!overlong && line.ToString() is string value && value.StartsWith("rg: ", StringComparison.Ordinal))
            {
                int end = value.IndexOf(": ", 4, StringComparison.Ordinal);
                if (end > 4)
                {
                    string path = value.Substring(4, end - 4);
                    try { if (Path.IsPathFullyQualified(path)) paths.Add(Path.GetFullPath(path)); }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
                }
            }
            line.Clear(); overlong = false;
        }
    }

    internal static int? ParseRipgrepFilesSearched(string output)
    {
        var match = System.Text.RegularExpressions.Regex.Match(output,
            @"(?m)^\s*([0-9]+) files searched\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, out int count) ? count : null;
    }

    internal static System.Text.RegularExpressions.Regex CreatePattern(string query, bool ignoreCase) =>
        new(query, System.Text.RegularExpressions.RegexOptions.CultureInvariant |
            (ignoreCase ? System.Text.RegularExpressions.RegexOptions.IgnoreCase : System.Text.RegularExpressions.RegexOptions.None),
            TimeSpan.FromMilliseconds(250));

    internal static async Task<bool> MatchTextAsync(string text, string query, bool ignoreCase,
        System.Text.RegularExpressions.Regex? pattern, CancellationToken token)
    {
        using var reader = new StringReader(text);
        return pattern is null
            ? await ContainsAsync(reader, query, ignoreCase, token).ConfigureAwait(false)
            : await RegexContainsAsync(reader, pattern, token).ConfigureAwait(false);
    }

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
        bool ignoreCase, bool ripgrep, int seconds, CancellationToken token, Action<string>? pathMatch = null, System.Text.RegularExpressions.Regex? pattern = null, bool allowNoMatchExit = false, Action<int>? filesSearched = null, Action<bool>? fileCompleted = null, Action<int>? exited = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (seconds > 0) timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600)));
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
        // Drain both streams concurrently; retain only bounded rg diagnostics on failure.
        async Task DrainAsync(TextReader reader)
        {
            var buffer = new char[4096];
            while (await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) > 0) { }
        }
        var diagnostics = new StringBuilder();
        bool diagnosticsTruncated = false;
        var errorCounter = new RipgrepErrorCounter();
        async Task ReadErrorsAsync()
        {
            var buffer = new char[4096];
            int length;
            while ((length = await process.StandardError.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                if (!ripgrep) continue;
                errorCounter.Append(buffer.AsSpan(0, length));
                int keep = Math.Min(length, 8192 - diagnostics.Length);
                diagnostics.Append(buffer, 0, keep);
                diagnosticsTruncated |= keep < length;
            }
            errorCounter.CompleteLine();
        }
        using var registration = ct.Register(Stop);
        Task errors = ReadErrorsAsync();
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
                    var countText = new StringBuilder();
                    string? countedPath = null;
                    int length;
                    while ((length = await process.StandardOutput.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
                    {
                        for (int i = 0; i < length; i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (fileCompleted is not null && countedPath is not null)
                            {
                                if (buffer[i] == '\n')
                                {
                                    if (!int.TryParse(countText.ToString().TrimEnd('\r'), out int matches) || matches is < 0 or > 1)
                                        throw new IOException("検索ツールの件数出力が不正です。");
                                    fileCompleted(matches != 0);
                                    if (matches != 0) pathMatch(countedPath);
                                    countedPath = null;
                                    countText.Clear();
                                }
                                else if (countText.Length < 16) countText.Append(buffer[i]);
                                else throw new IOException("検索ツールの件数出力が長すぎます。");
                            }
                            else if (buffer[i] == '\0')
                            {
                                if (fileCompleted is not null) countedPath = path.ToString();
                                else if (path.Length > 0) pathMatch(path.ToString());
                                path.Clear();
                            }
                            else if (path.Length < 32768) path.Append(buffer[i]);
                            else throw new IOException("検索ツールの出力パスが長すぎます。");
                        }
                    }
                    if (countedPath is not null) throw new IOException("検索ツールの件数出力が途中で終了しました。");
                    if (filesSearched is not null && ParseRipgrepFilesSearched(path.ToString()) is int count)
                        filesSearched(count);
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
            if (process.ExitCode != 0)
            {
                string detail = ripgrep ? $" stderr={diagnostics.ToString().Trim()} truncated={diagnosticsTruncated}" : "";
                string message = $"抽出ツール終了コード: {process.ExitCode}{detail}";
                if (ripgrep) throw new RipgrepFailure(message, errorCounter.Count);
                throw new IOException(message);
            }
            return false;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("ファイルの検索時間が上限を超えました。"); }
        finally
        {
            Stop();
            timeout.Cancel();
            try { await errors.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (IOException) { }
            if (exited is not null)
            {
                // The coordinator retains the search budget until this process exits.
                await process.WaitForExitAsync().ConfigureAwait(false);
                exited(process.ExitCode);
            }
            else
            {
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
        }
    }
}
