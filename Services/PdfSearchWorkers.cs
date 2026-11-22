using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed class PdfSearchWorkers : IDisposable
{
    private const int MaxStartsPerGroup = 3;
    private readonly Group[] groups;
    private readonly int lanes;
    private long nextId;
    private readonly FileSearch.SearchTiming startup;
    private readonly FileSearch.SearchTiming roundTrip;
    private readonly FileSearch.SearchTiming extraction;
    private readonly FileSearch.SearchTiming matching;
    public int Starts { get; private set; }
    public double CpuMs { get; private set; }
    public long SumPeakWorkingSetBytes { get; private set; }

    public PdfSearchWorkers(int processes, int lanes, IReadOnlyDictionary<string, FileSearch.SearchTiming> timings)
    {
        groups = Enumerable.Range(0, processes).Select(_ => new Group()).ToArray();
        this.lanes = lanes;
        startup = timings["pdfWorkerStart"];
        roundTrip = timings["pdfRoundTrip"];
        extraction = timings["pdfExtract"];
        matching = timings["pdfMatch"];
    }

    public async Task<bool> MatchAsync(int worker, string path, string query, SearchOptions options, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (options.TimeoutSeconds > 0)
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 3600)));
        var ct = timeout.Token;
        var group = groups[worker / lanes];
        Session? session = null;
        PdfSearchProtocol.Response response;
        try
        {
            lock (group)
            {
                ct.ThrowIfCancellationRequested();
                if (group.Current is null || group.Current.Process.HasExited)
                {
                    if (group.Attempts >= MaxStartsPerGroup)
                        throw new IOException("PDFワーカーの起動回数が上限に達しました。");
                    group.Attempts++;
                    using (startup.Measure()) group.Current = new Session(lanes);
                    group.Sessions.Add(group.Current);
                }
                session = group.Current;
            }
            var request = new PdfSearchProtocol.Request(Interlocked.Increment(ref nextId), path,
                query, options.IgnoreCase, options.UseRegex);
            using (roundTrip.Measure())
                response = await session.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception or JsonException or OperationCanceledException)
        {
            if (session is not null)
            {
                lock (group)
                {
                    if (ReferenceEquals(group.Current, session))
                    {
                        session.Stop();
                        group.Current = null;
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if (ct.IsCancellationRequested)
                throw new TimeoutException("PDFワーカーの応答が検索のタイムアウトを超えました。", ex);
            throw new IOException("PDFワーカーとの通信に失敗しました。", ex);
        }
        extraction.RecordMilliseconds(response.ExtractMs);
        matching.RecordMilliseconds(response.MatchMs);
        if (response.Error is not null) throw new IOException(response.Error);
        return response.Matched;
    }

    public void Stop()
    {
        foreach (var group in groups)
        {
            lock (group) group.Current?.Stop();
        }
    }

    public void Dispose()
    {
        foreach (var group in groups)
        {
            lock (group)
            {
                foreach (var session in group.Sessions)
                {
                    session.Stop();
                    Starts++;
                    CpuMs += session.CpuMs;
                    SumPeakWorkingSetBytes += session.PeakWorkingSetBytes;
                    session.Dispose();
                }
                group.Sessions.Clear();
                group.Current = null;
            }
        }
    }

    public long SampleWorkingSet()
    {
        long bytes = 0;
        foreach (var group in groups)
        {
            lock (group)
            {
                if (group.Current is not { } session) continue;
                try
                {
                    session.Process.Refresh();
                    if (!session.Process.HasExited) bytes += session.Process.WorkingSet64;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
        }
        return bytes;
    }

    private sealed class Group
    {
        public Session? Current;
        public int Attempts;
        public List<Session> Sessions { get; } = new();
    }

    private sealed class Session : IDisposable
    {
        public Process Process { get; }
        public double CpuMs { get; private set; }
        public long PeakWorkingSetBytes { get; private set; }
        private readonly ConcurrentDictionary<long, TaskCompletionSource<PdfSearchProtocol.Response>> pending = new();
        private readonly SemaphoreSlim inputLock = new(1);
        private readonly StreamWriter input;
        private readonly StreamReader output;
        private readonly Task responses;
        private bool stopped;

#if PDF_QUERY_ONCE_BENCHMARK
        private bool querySent;
#endif

        public Session(int count)
        {
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "DirTrail.PdfWorker.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
#if PDF_QUERY_ONCE_BENCHMARK
            start.ArgumentList.Add("pdf-query-once");
#endif
            Process = Process.Start(start) ?? throw new IOException("PDFワーカーを起動できませんでした。");
            input = Process.StandardInput;
            output = Process.StandardOutput;
            responses = Task.Run(ReadResponsesAsync);
        }

        public async Task<PdfSearchProtocol.Response> SendAsync(PdfSearchProtocol.Request request, CancellationToken token)
        {
            var reply = new TaskCompletionSource<PdfSearchProtocol.Response>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!pending.TryAdd(request.Id, reply)) throw new IOException("PDFワーカーの要求IDが重複しました。");
            try
            {
                await inputLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (responses.IsCompleted) await responses.ConfigureAwait(false);
#if PDF_QUERY_ONCE_BENCHMARK
                    string path = JsonSerializer.Serialize(new PdfSearchProtocol.DocumentPath(request.Id, request.Path));
                    if (!querySent)
                    {
                        var query = new PdfSearchProtocol.DocumentQuery(request.Query, request.IgnoreCase, request.UseRegex);
                        path = JsonSerializer.Serialize(query) + "\n" + path;
                    }
                    await input.WriteLineAsync(path.AsMemory(), token).ConfigureAwait(false);
                    querySent = true;
#else
                    await input.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token).ConfigureAwait(false);
#endif
                }
                finally { inputLock.Release(); }
                if (await Task.WhenAny(reply.Task, responses).WaitAsync(token).ConfigureAwait(false) == reply.Task)
                    return await reply.Task.ConfigureAwait(false);
                await responses.ConfigureAwait(false);
                throw new EndOfStreamException("PDFワーカーが応答前に終了しました。");
            }
            finally { pending.TryRemove(request.Id, out _); }
        }

        private async Task ReadResponsesAsync()
        {
            while (await output.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                var response = JsonSerializer.Deserialize<PdfSearchProtocol.Response>(line)
                    ?? throw new IOException("PDFワーカーから空の応答を受信しました。");
                if (!pending.TryGetValue(response.Id, out var reply) || !reply.TrySetResult(response))
                    throw new IOException("PDFワーカーの応答IDが要求と一致しません。");
            }
        }

        public void Stop()
        {
            if (stopped) return;
            stopped = true;
            try
            {
                Process.Refresh();
                CpuMs = Process.TotalProcessorTime.TotalMilliseconds;
                PeakWorkingSetBytes = Process.PeakWorkingSet64;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            try { if (!Process.HasExited) Process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }

        public void Dispose()
        {
            // Disposal can make the reader fail after its last sender has left.
            _ = responses.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try { input.Dispose(); }
            catch (IOException) { }
            // Phase 2 may start only once the child has actually exited.
            Process.WaitForExit();
            output.Dispose();
            Process.Dispose();
            inputLock.Dispose();
        }
    }
}
