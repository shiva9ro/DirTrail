using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class OfficeTextPreview
{
    internal const int CharacterLimit = 200_000;
    internal sealed record Result(string Text, bool Truncated);
    internal static async Task<Result> ReadLimitedAsync(TextReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit + 1 - text.Length)), token).ConfigureAwait(false);
            if (count == 0) return new(text.ToString(), false);
            text.Append(buffer, 0, count);
            if (text.Length > limit)
            {
                int length = limit;
                if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
                return new(text.ToString(0, length), true);
            }
        }
    }
    internal static async Task<Result> ExtractAsync(string path, string configuredTool, CancellationToken token)
    {
        string executable = SearchTools.Resolve("office-oxide", configuredTool)
            ?? throw new FileNotFoundException("office-oxideが見つかりません。設定の検索用ツールで実行ファイルを指定してください。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        start.ArgumentList.Add("text"); start.ArgumentList.Add(path);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("office-oxideを起動できませんでした。");
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
        async Task DrainErrorsAsync()
        {
            var buffer = new char[4096];
            while (await process.StandardError.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) > 0) { }
        }
        using var registration = ct.Register(Stop);
        var errors = DrainErrorsAsync();
        try
        {
            var result = await ReadLimitedAsync(process.StandardOutput, CharacterLimit, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result.Truncated) { Stop(); return result; }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException($"文字を抽出できませんでした（終了コード {process.ExitCode}）。パスワード保護やファイル形式を確認してください。");
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("文字の抽出が30秒以内に完了しませんでした。"); }
        finally
        {
            Stop(); timeout.Cancel();
            try { await errors.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (IOException) { }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
    }
}
