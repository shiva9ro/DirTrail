using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using DirTrail.Models;

namespace DirTrail.Services;

internal sealed record SearchProgress(int Directories, int Files, int ContentTotal, int ContentCompleted,
    int FailedFiles, bool EnumerationComplete, string TextStatus = "対象なし", int TextCandidates = 0, int TextCompleted = 0, int TextSearched = -1);

internal enum SearchMode { Names, Contents, Both }
internal enum SearchTarget { All, Files, Folders }
internal sealed record SearchOptions
{
    public SearchMode Mode { get; init; }
    public SearchTarget Target { get; init; }
    public bool UseRegex { get; init; }
    public const string DefaultContentExcludedExtensions = "jpg;jpeg;jpe;jfif;png;gif;bmp;tif;tiff;webp;heic;heif;avif;ico;mp4;m4v;mkv;avi;mov;wmv;mpeg;mpg;webm;mp3;wav;flac;aac;m4a;ogg;wma;exe;dll;sys;pdb;zip;7z;rar;gz;bz2;xz;tar;iso;msi;msix;msixbundle;appx;appxbundle";
    public string ContentExcludedExtensions { get; init; } = DefaultContentExcludedExtensions;
    public string Extensions { get; init; } = "";
    public int MaxResults { get; init; } = 1000;
    public bool Recursive { get; init; } = true;
    public bool IgnoreCase { get; init; } = true;
    public const int MaxEnumerationParallelism = 12;
    public static int NormalizeSearchParallelism(int value) => value is 4 or 8 or 12 ? value : MaxEnumerationParallelism;

    public static int GetRipgrepThreads(int parallelism, bool preferRipgrep) => (parallelism, preferRipgrep) switch
    {
        (4, false) => 1,
        (4, true) => 2,
        (8, false) => 3,
        (8, true) => 5,
        (_, true) => 8,
        _ => 4
    };
    public int Parallelism { get; init; } = MaxEnumerationParallelism;
    public int RipgrepThreads { get; init; } = 4;
    public int PdfWorkerProcesses { get; init; } = 6;
    public int PdfWorkerParallelism { get; init; } = 2;
    public int EnumerationParallelism { get; init; } = MaxEnumerationParallelism;
    public int TimeoutSeconds { get; init; } = 30;
    public string Ripgrep { get; init; } = "";
}

internal static partial class FileSearch
{
    // Aggregated wall durations overlap across workers; they are not CPU time or additive stages.
    internal sealed class SearchTiming(bool enabled = true)
    {
        private readonly object gate = new();
        private long count, ticks, maxTicks, lastTicks;
        internal Scope Measure() => enabled ? new(this) : default;
        internal readonly struct Scope : IDisposable
        {
            private readonly SearchTiming? owner;
            private readonly long start;
            internal Scope(SearchTiming owner) { this.owner = owner; start = Stopwatch.GetTimestamp(); }
            public void Dispose()
            {
                if (owner is null) return;
                long end = Stopwatch.GetTimestamp();
                owner.Record(end - start, end);
            }
        }
        internal void RecordMilliseconds(double value)
        {
            if (enabled) Record((long)(value * Stopwatch.Frequency / 1000), Stopwatch.GetTimestamp());
        }
        private void Record(long duration, long end)
        {
            lock (gate)
            {
                count++; ticks += duration;
                maxTicks = Math.Max(maxTicks, duration);
                lastTicks = Math.Max(lastTicks, end);
            }
        }
        internal string Describe(long origin)
        {
            lock (gate)
            {
                double Ms(long value) => value * 1000.0 / Stopwatch.Frequency;
                return FormattableString.Invariant($"count={count} cumulativeMs={Ms(ticks):F3} maxMs={Ms(maxTicks):F3} lastEndMs={(count == 0 ? -1 : Ms(lastTicks - origin)):F3}");
            }
        }
        internal object Snapshot(long origin)
        {
            lock (gate)
            {
                double Ms(long value) => value * 1000.0 / Stopwatch.Frequency;
                return new { count, cumulativeMs = Math.Round(Ms(ticks), 3), maxMs = Math.Round(Ms(maxTicks), 3),
                    lastEndMs = count == 0 ? -1 : Math.Round(Ms(lastTicks - origin), 3) };
            }
        }
    }

    // Hold through cleanup, even when the cancelled caller has already returned to the UI.
    private static readonly SemaphoreSlim SearchGate = new(1, 1);
    private static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx" };
    private static readonly HashSet<string> DeferredExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".docm", ".pptm", ".xltx", ".xltm", ".dotx", ".dotm", ".potx", ".potm", ".xlsb" };

    internal static string[] RequiredTools(SearchOptions options)
    {
        if (options.Target == SearchTarget.Folders || options.Mode == SearchMode.Names) return Array.Empty<string>();
        var extensions = ParseExtensions(options.Extensions);
        var excluded = ParseExtensions(options.ContentExcludedExtensions);
        return extensions.Count == 0 || extensions.Any(ext => !excluded.Contains(ext) && !DeferredExtensions.Contains(ext)
            && !OfficeExtensions.Contains(ext) && !ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            ? new[] { "rg" } : Array.Empty<string>();
    }

    public static async Task<SearchReport> SearchAsync(string root, string query, SearchOptions options,
        Action<IReadOnlyList<SearchResult>>? publish, CancellationToken token, Action<SearchProgress>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(query) || query.Length > 4096) throw new ArgumentException("検索文字列は1～4,096文字で指定してください。");
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("検索先は絶対パスで指定してください。");
        if (options.MaxResults < 1 || options.MaxResults > 100000) throw new ArgumentException("検索上限は1～100,000件で指定してください。");
        if (options.Target == SearchTarget.Folders)
            options = options with { Mode = SearchMode.Names, Extensions = "", ContentExcludedExtensions = "" };
        ParseExtensions(options.Extensions);
        ParseExtensions(options.ContentExcludedExtensions);
        if (options.UseRegex) CreatePattern(query, options.IgnoreCase);
        // All filesystem/tool resolution and process creation runs away from the dispatcher.
        Task<SearchReport> work = Task.Run(async () =>
        {
            await SearchGate.WaitAsync(token).ConfigureAwait(false);
            try { return await RunAsync(root, query, options, publish, token, progress).ConfigureAwait(false); }
            finally { SearchGate.Release(); }
        }, CancellationToken.None);
        try { return await work.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _ = work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private static async Task<SearchReport> RunAsync(string root, string query, SearchOptions options,
        Action<IReadOnlyList<SearchResult>>? publish, CancellationToken token, Action<SearchProgress>? progress)
    {
        var extensions = ParseExtensions(options.Extensions);
        var excludedContent = ParseExtensions(options.ContentExcludedExtensions);
        var pattern = options.UseRegex ? CreatePattern(query, options.IgnoreCase) : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = stop.Token;
        var timer = Stopwatch.StartNew();
        bool detailed = AppLog.DetailedLogging;
        long timingOrigin = Stopwatch.GetTimestamp();
        string searchId = Guid.NewGuid().ToString("N");
        var timings = new Dictionary<string, SearchTiming>();
        foreach (string stage in new[] { "resolve", "enumerationIncludingQueue", "directoryNext", "entryAttributes", "fileMetadata", "queueWrite", "enumerationGate", "contentGate", "phase1", "rg", "office", "officeWorkerStart", "officeExtract", "officeMatch", "pdf", "pdfWorkerStart", "pdfRoundTrip", "pdfExtract", "pdfMatch", "publish" })
            timings.Add(stage, new SearchTiming(detailed));
        long enumerationEndMs = -1;
        var results = new Dictionary<string, SearchResult>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<SearchResult>();
        object sync = new();
        bool limited = false;
        int officeWorkerStarts = 0;
        int skipped = 0, failed = 0, scanned = 0, processStarts = 0, excludedFiles = 0, unsupportedFiles = 0;
        int directories = 0, files = 0, contentTotal = 0, contentCompleted = 0;
        bool enumerationComplete = false;
        string textStatus = "対象なし";
        int textCandidates = 0;
        int rgFilesSearched = -1;
        int rgFilesCompleted = 0;
        const int totalSlots = SearchOptions.MaxEnumerationParallelism;
        int parallelism = Math.Clamp(options.Parallelism, 1, totalSlots);
        bool mayExtractDocuments = options.Mode != SearchMode.Names && (extensions.Count == 0 || extensions.Any(ext => !excludedContent.Contains(ext) &&
            (OfficeExtensions.Contains(ext) || ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))));
        bool needsRg = options.Mode != SearchMode.Names && (extensions.Count == 0 || extensions.Any(ext =>
            !OfficeExtensions.Contains(ext) && !DeferredExtensions.Contains(ext) && !ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            && !excludedContent.Contains(ext)));
        var unavailable = new HashSet<string>();
        string? rg;
        using (timings["resolve"].Measure())
            rg = needsRg ? SearchTools.Resolve("rg", options.Ripgrep) : null;
        if (needsRg)
        {
            textStatus = rg is null ? "未設定" : "待機中";
            if (rg is null) unavailable.Add("rg");
        }
        bool sequentialRipgrep = rg is not null && parallelism == 1;
        int rgThreads = rg is null ? 0 : Math.Clamp(options.RipgrepThreads, 1, Math.Max(1, parallelism - 1));
        int initialPhase1Slots = sequentialRipgrep ? 1 : parallelism - rgThreads;
        int enumerationParallelism = Math.Clamp(options.EnumerationParallelism, 1,
            mayExtractDocuments && initialPhase1Slots > 1 ? initialPhase1Slots - 1 : initialPhase1Slots);
        int pdfLanes = Math.Min(parallelism, Math.Clamp(options.PdfWorkerParallelism, 1, 8));
        int pdfProcesses = Math.Min((parallelism + pdfLanes - 1) / pdfLanes, Math.Clamp(options.PdfWorkerProcesses, 1, 8));
        AppLog.Write("search", $"started searchId={searchId} network={NetworkLocation.IsNetwork(root)} mode={options.Mode} target={options.Target} recursive={options.Recursive} maxResults={options.MaxResults} timeoutSeconds={options.TimeoutSeconds}");
        if (detailed)
            AppLog.Write("search", $"parameters searchId={searchId} root={root} regex={options.UseRegex} ignoreCase={options.IgnoreCase} extensions={options.Extensions} queryLength={query.Length} enumerationParallelism={enumerationParallelism} contentParallelism={parallelism}");
        var pdfWorkers = new PdfSearchWorkers(pdfProcesses, pdfLanes, timings);
        using var pdfCancellation = ct.Register(() => _ = Task.Run(pdfWorkers.Stop));
        using var currentProcess = detailed ? Process.GetCurrentProcess() : null;
        var initialCpu = currentProcess?.TotalProcessorTime ?? TimeSpan.Zero;
        long parentWorkingSet = currentProcess?.WorkingSet64 ?? 0;
        long parentPeakWorkingSet = parentWorkingSet, combinedPeakWorkingSet = parentWorkingSet;
        using var phase1Slots = new SemaphoreSlim(initialPhase1Slots, parallelism);
        int activePhase1 = 0, peakPhase1 = 0;
        int? rgExitCode = null;
        async Task AcquirePhase1Async(string stage, CancellationToken cancellation)
        {
            using (timings[stage].Measure())
                await phase1Slots.WaitAsync(cancellation).ConfigureAwait(false);
            CountActivePhase1();
        }
        void CountActivePhase1()
        {
            int active = Interlocked.Increment(ref activePhase1);
            int peak;
            do { peak = Volatile.Read(ref peakPhase1); }
            while (active > peak && Interlocked.CompareExchange(ref peakPhase1, active, peak) != peak);
        }
        void ReleasePhase1()
        {
            Interlocked.Decrement(ref activePhase1);
            phase1Slots.Release();
        }
        Channel<FileItem> MakeQueue() => Channel.CreateBounded<FileItem>(new BoundedChannelOptions(256)
            { SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        var pdfQueue = MakeQueue(); var officeQueue = MakeQueue();
        void ReportProgress() => progress?.Invoke(new(Volatile.Read(ref directories), Volatile.Read(ref files),
            Volatile.Read(ref contentTotal), Volatile.Read(ref contentCompleted), Volatile.Read(ref failed),
            Volatile.Read(ref enumerationComplete), Volatile.Read(ref textStatus),
            Volatile.Read(ref textCandidates), Volatile.Read(ref rgFilesCompleted), Volatile.Read(ref rgFilesSearched)));
        void Add(FileItem item, bool name, bool content)
        {
            lock (sync)
            {
                if (ct.IsCancellationRequested) return;
                if (results.TryGetValue(item.FullPath, out var old))
                {
                    if ((!name || old.NameMatched) && (!content || old.ContentMatched)) return;
                    name |= old.NameMatched; content |= old.ContentMatched;
                }
                var value = new SearchResult(item.FullPath, item.IsDirectory) { Item = item, NameMatched = name, ContentMatched = content };
                results[item.FullPath] = value;
                changes.Add(value);
                if (results.Count >= options.MaxResults) { limited = true; stop.Cancel(); }
            }
        }
        void Flush()
        {
            lock (sync)
            {
                if (token.IsCancellationRequested || changes.Count == 0) return;
                using var measurement = timings["publish"].Measure();
                var batch = changes.ToArray(); changes.Clear(); publish?.Invoke(batch);
            }
        }
        async Task EnumerateAsync()
        {
            var pending = new ConcurrentQueue<string>(); pending.Enqueue(root);
            long outstanding = 1;
            using var ready = new SemaphoreSlim(1);
            using var finished = CancellationTokenSource.CreateLinkedTokenSource(ct);
            async Task WalkAsync()
            {
                try
                {
                    while (true)
                    {
                        await ready.WaitAsync(finished.Token).ConfigureAwait(false);
                        if (!pending.TryDequeue(out var directory)) continue;
                        bool holdsSlot = false;
                        try
                        {
                            await AcquirePhase1Async("enumerationGate", finished.Token).ConfigureAwait(false);
                            holdsSlot = true;
                            using var directoryTiming = timings["enumerationIncludingQueue"].Measure();
                            using var entries = new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions
                                { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.System }).GetEnumerator();
                            while (true)
                            {
                                FileSystemInfo entry;
                                using (timings["directoryNext"].Measure())
                                {
                                    if (!entries.MoveNext()) break;
                                    entry = entries.Current;
                                }
                                ct.ThrowIfCancellationRequested();
                                try
                                {
                                    FileAttributes attr;
                                    using (timings["entryAttributes"].Measure()) attr = entry.Attributes;
                                    bool folder = (attr & FileAttributes.Directory) != 0;
                                    if (folder && options.Recursive && (attr & FileAttributes.ReparsePoint) == 0)
                                    {
                                        Interlocked.Increment(ref outstanding);
                                        pending.Enqueue(entry.FullName); ready.Release();
                                    }
                                    if (!folder) Interlocked.Increment(ref files);
                                    if ((folder && options.Target == SearchTarget.Files) ||
                                        (!folder && options.Target == SearchTarget.Folders)) continue;
                                    if (extensions.Count > 0 && (folder || !extensions.Contains(Path.GetExtension(entry.Name)))) continue;
                                    bool nameMatched = options.Mode != SearchMode.Contents && (pattern is not null ? pattern.IsMatch(entry.Name) : entry.Name.Contains(query,
                                        options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
                                    string extension = Path.GetExtension(entry.Name);
                                    if (!folder && options.Mode != SearchMode.Names && DeferredExtensions.Contains(extension))
                                        Interlocked.Increment(ref unsupportedFiles);
                                    bool extract = !folder && options.Mode != SearchMode.Names && !DeferredExtensions.Contains(extension);
                                    if (extract && excludedContent.Contains(extension)) { Interlocked.Increment(ref excludedFiles); extract = false; }
                                    if (extract && !OfficeExtensions.Contains(extension) && !extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                                    { Interlocked.Increment(ref textCandidates); extract = false; }
                                    // UNC metadata can require extra SMB requests. Only read it for a visible hit or an extracted document.
                                    if (!nameMatched && !extract) continue;
                                    DateTime modified;
                                    long size;
                                    using (timings["fileMetadata"].Measure())
                                    {
                                        modified = entry.LastWriteTime;
                                        size = entry is FileInfo f ? f.Length : 0;
                                    }
                                    var item = new FileItem { FullPath = entry.FullName, Name = entry.Name, IsDirectory = folder,
                                        Attributes = attr, Modified = modified, Size = size };
                                    if (nameMatched) Add(item, true, false);
                                    if (extract)
                                    {
                                        var destination = OfficeExtensions.Contains(extension) ? officeQueue : pdfQueue;
                                        Interlocked.Increment(ref contentTotal);
                                        using (timings["queueWrite"].Measure())
                                        {
                                            if (!destination.Writer.TryWrite(item))
                                            {
                                                // A full queue needs a document consumer to take a slot.
                                                ReleasePhase1();
                                                holdsSlot = false;
                                                await destination.Writer.WriteAsync(item, ct).ConfigureAwait(false);
                                                await AcquirePhase1Async("enumerationGate", finished.Token).ConfigureAwait(false);
                                                holdsSlot = true;
                                            }
                                        }
                                    }
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                { Interlocked.Increment(ref failed); if (detailed) AppLog.Write("search", $"metadata failed searchId={searchId} type={ex.GetType().Name} path={entry.FullName}"); }
                            }
                            Interlocked.Increment(ref directories);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { Interlocked.Increment(ref skipped); if (detailed) AppLog.Write("search", $"directory skipped searchId={searchId} type={ex.GetType().Name}"); }
                        finally
                        {
                            // A synchronous SMB call keeps its slot until it actually returns.
                            if (holdsSlot) ReleasePhase1();
                            if (Interlocked.Decrement(ref outstanding) == 0) finished.Cancel();
                        }
                    }
                }
                catch (OperationCanceledException) when (finished.IsCancellationRequested) { }
                catch { stop.Cancel(); throw; }
            }
            try
            {
                await Task.WhenAll(Enumerable.Range(0, enumerationParallelism)
                    .Select(_ => Task.Run(WalkAsync))).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                Volatile.Write(ref enumerationComplete, true);
                enumerationEndMs = timer.ElapsedMilliseconds;
            }
            finally
            {
                pdfQueue.Writer.TryComplete(); officeQueue.Writer.TryComplete();
            }
        }
        async Task SearchOneAsync(FileItem item, int pdfWorker)
        {
            string ext = Path.GetExtension(item.Name);
            const string tool = "pdf";
            try
            {
                using var measurement = timings[tool].Measure();
                bool matched = await pdfWorkers.MatchAsync(pdfWorker, item.FullPath, query, options, ct).ConfigureAwait(false);
                if (matched) Add(item, false, true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                if (detailed)
                    AppLog.Write("search", $"file failed searchId={searchId} tool={tool} extension={ext} type={ex.GetType().Name} hresult={ex.HResult:X8} path={item.FullPath} error={ex.GetBaseException().Message}");
            }
            finally { Interlocked.Increment(ref scanned); }
        }
        async Task RunOfficeWorkerAsync(ChannelReader<FileItem> documents, int lanes)
        {
            if (!await documents.WaitToReadAsync(ct).ConfigureAwait(false)) return;
            if (await RunOfficeSessionAsync(documents, lanes, restarting: false).ConfigureAwait(false)) return;

            if (await documents.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                AppLog.Write("search", "restarting Office worker for remaining documents");
                if (await RunOfficeSessionAsync(documents, lanes, restarting: true).ConfigureAwait(false)) return;
            }

            // Drain remaining jobs after recovery is exhausted so enumeration can finish.
            await foreach (var _ in documents.ReadAllAsync(ct).ConfigureAwait(false))
            {
                Interlocked.Increment(ref failed);
                Interlocked.Increment(ref scanned);
                Interlocked.Increment(ref contentCompleted);
            }
        }
        async Task<bool> RunOfficeSessionAsync(ChannelReader<FileItem> documents, int lanes, bool restarting)
        {
            ct.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "DirTrail.PdfWorker.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false), StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            start.ArgumentList.Add(lanes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("office-queue");
            Process process;
            try
            {
                using (timings["officeWorkerStart"].Measure())
                    process = Process.Start(start) ?? throw new IOException("Office worker could not start.");
            }
            catch (Exception ex) when (restarting && ex is IOException or InvalidOperationException or Win32Exception)
            {
                AppLog.Write("search", $"Office worker restart failed searchId={searchId} type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
                return false;
            }
            using var child = process;
            Interlocked.Increment(ref processStarts);
            Interlocked.Increment(ref officeWorkerStarts);
            using var measurement = timings["office"].Measure();
            using var stopChild = ct.Register(() =>
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            });
            using var feedStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var feedToken = feedStop.Token;
            // Keep jobs available to the child without buffering the entire search.
            using var credits = new SemaphoreSlim(lanes * 4);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            TimeSpan responseTimeout = options.TimeoutSeconds > 0
                ? TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 3600))
                : Timeout.InfiniteTimeSpan;
            var pending = new ConcurrentDictionary<long, FileItem>();
            var deadlineLock = new object();
            void UpdateDeadline()
            {
                // An idle worker waiting for enumeration has no work to time out.
                if (responseTimeout != Timeout.InfiniteTimeSpan)
                    timeout.CancelAfter(pending.IsEmpty ? Timeout.InfiniteTimeSpan : responseTimeout);
            }

            long next = 0;
            async Task FeedAsync()
            {
                var input = child.StandardInput;
                input.AutoFlush = false;
                await input.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(
                    new PdfSearchProtocol.DocumentQuery(query, options.IgnoreCase, options.UseRegex)).AsMemory(), feedToken).ConfigureAwait(false);
                while (await documents.WaitToReadAsync(feedToken).ConfigureAwait(false))
                {
                    await credits.WaitAsync(feedToken).ConfigureAwait(false);
                    do
                    {
                        if (phase1Slots.Wait(0, feedToken))
                            CountActivePhase1();
                        else
                        {
                            // Buffered work must reach the child before waiting for replies to free slots.
                            await input.FlushAsync(feedToken).ConfigureAwait(false);
                            await AcquirePhase1Async("contentGate", feedToken).ConfigureAwait(false);
                        }
                        if (!documents.TryRead(out var item))
                        {
                            ReleasePhase1();
                            credits.Release();
                            break;
                        }
                        long id = ++next;
                        lock (deadlineLock)
                        {
                            bool wasEmpty = pending.IsEmpty;
                            pending.TryAdd(id, item);
                            if (wasEmpty) UpdateDeadline();
                        }
                        await input.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(
                            new PdfSearchProtocol.DocumentPath(id, item.FullPath)).AsMemory(), feedToken).ConfigureAwait(false);
                    } while (credits.Wait(0));
                    await input.FlushAsync(feedToken).ConfigureAwait(false);
                }
                await input.FlushAsync(feedToken).ConfigureAwait(false);
                await input.WriteLineAsync(ReadOnlyMemory<char>.Empty, feedToken).ConfigureAwait(false);
                await input.FlushAsync(feedToken).ConfigureAwait(false);
            }
            async Task ReceiveAsync()
            {
                while (true)
                {
                    string? line = await child.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                    if (line is null) break;
                    var batch = System.Text.Json.JsonSerializer.Deserialize<PdfSearchProtocol.Response[]>(line)
                        ?? throw new IOException("Invalid Office worker response.");
                    foreach (var response in batch)
                    {
                        if (!pending.TryRemove(response.Id, out var item))
                            throw new IOException("Unknown Office worker response.");
                        ReleasePhase1();
                        timings["officeExtract"].RecordMilliseconds(response.ExtractMs);
                        timings["officeMatch"].RecordMilliseconds(response.MatchMs);
                        if (response.Error is not null)
                        {
                            Interlocked.Increment(ref failed);
                            if (detailed) AppLog.Write("search", $"file failed searchId={searchId} tool=office path={item.FullPath} error={response.Error}");
                        }
                        else if (response.Matched) Add(item, false, true);
                        Interlocked.Increment(ref scanned);
                        Interlocked.Increment(ref contentCompleted);
                    }
                    lock (deadlineLock) UpdateDeadline();
                    credits.Release(batch.Length);
                }
            }
            var feed = FeedAsync();
            var receive = ReceiveAsync();
            try
            {
                var first = await Task.WhenAny(feed, receive).ConfigureAwait(false);
                await first.ConfigureAwait(false);
                if (first == receive && (!pending.IsEmpty || !documents.Completion.IsCompleted))
                    throw new IOException("Document worker ended before input completed.");
                await Task.WhenAll(feed, receive).ConfigureAwait(false);
                timeout.CancelAfter(responseTimeout);
                await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (child.ExitCode != 0 || !pending.IsEmpty)
                    throw new IOException($"Office worker exited with code {child.ExitCode}; {pending.Count} documents had no response.");
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is OperationCanceledException or IOException or InvalidOperationException or Win32Exception or System.Text.Json.JsonException)
            {
                AppLog.Write("search", $"worker failed searchId={searchId} tool=office type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
            }
            finally
            {
                feedStop.Cancel();
                timeout.Cancel();
                try { if (!child.HasExited) child.Kill(); }
                catch (InvalidOperationException) when (child.HasExited) { }
                catch (Win32Exception) when (child.HasExited) { }
                try { await Task.WhenAll(feed, receive).ConfigureAwait(false); }
                catch (Exception) { }
                await child.WaitForExitAsync().ConfigureAwait(false);
                foreach (var _ in pending) ReleasePhase1();
            }
            ct.ThrowIfCancellationRequested();
            if (!pending.IsEmpty)
            {
                Interlocked.Add(ref failed, pending.Count);
                Interlocked.Add(ref scanned, pending.Count);
                Interlocked.Add(ref contentCompleted, pending.Count);
            }
            return false;
        }
        async Task SearchTextAsync()
        {
            if (rg is null) return;
            ct.ThrowIfCancellationRequested();
            try
            {
                Volatile.Write(ref textStatus, "検索中");
                var args = new List<string> { "--no-config", "--hidden", "--no-ignore", "--no-follow",
                    "--no-binary", "--encoding", "auto", "--count", "--include-zero", "--max-count", "1", "--stats", "--null", "--color", "never", "--threads", rgThreads.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                if (options.UseRegex) { args.Add("--engine"); args.Add("auto"); }
                else args.Add("--fixed-strings");
                if (options.IgnoreCase) args.Add("--ignore-case");
                if (!options.Recursive) { args.Add("--max-depth"); args.Add("1"); }
                // File types filter files only; globs would also prune folders named e.g. archive.pdf.
                string ExtensionGlob(string ext) => "*" + string.Concat(ext.Select(c => char.IsLetter(c)
                    ? $"[{char.ToLowerInvariant(c)}{char.ToUpperInvariant(c)}]" : c.ToString()));
                if (extensions.Count > 0)
                {
                    foreach (string ext in extensions) { args.Add("--type-add"); args.Add("dirtrailinclude:" + ExtensionGlob(ext)); }
                    args.Add("--type"); args.Add("dirtrailinclude");
                }
                foreach (string ext in excludedContent.Concat(OfficeExtensions).Concat(DeferredExtensions).Append(".pdf").Distinct(StringComparer.OrdinalIgnoreCase))
                { args.Add("--type-add"); args.Add("dirtrailexclude:" + ExtensionGlob(ext)); }
                args.Add("--type-not"); args.Add("dirtrailexclude");
                args.Add("--"); args.Add(query); args.Add(root);
                if (detailed)
                {
                    var loggedArgs = args.ToArray();
                    loggedArgs[^2] = "<query>";
                    AppLog.Write("search", $"text started searchId={searchId} threads={rgThreads} args={System.Text.Json.JsonSerializer.Serialize(loggedArgs)}");
                }
                Interlocked.Increment(ref processStarts);
                using var processTiming = timings["rg"].Measure();
                // The timeout setting is per extracted document, not for a complete directory search.
                await SearchProcess.MatchAsync(rg, args.ToArray(), query, options.IgnoreCase, true, 0, ct, path =>
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if ((info.Attributes & FileAttributes.System) != 0) return;
                        Add(new FileItem { FullPath = info.FullName, Name = info.Name, IsDirectory = false,
                            Attributes = info.Attributes, Modified = info.LastWriteTime, Size = info.Length }, false, true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { Interlocked.Increment(ref failed); if (detailed) AppLog.Write("search", $"text match metadata failed searchId={searchId} type={ex.GetType().Name} path={path}"); }
                }, filesSearched: count => Volatile.Write(ref rgFilesSearched, count),
                    fileCompleted: _ => Interlocked.Increment(ref rgFilesCompleted),
                    exited: code => rgExitCode = code).ConfigureAwait(false);
                if (detailed) AppLog.Write("search", $"text files-searched searchId={searchId} dotNetCandidatesSoFar={Volatile.Read(ref textCandidates)} rgFilesCompleted={rgFilesCompleted} rgFilesSearched={rgFilesSearched}");
                Volatile.Write(ref textStatus, "完了");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                Volatile.Write(ref textStatus, "一部未完了");
                Interlocked.Add(ref failed, ex is SearchProcess.RipgrepFailure rgFailure ? rgFailure.FailedPaths : 1);
                AppLog.Write("search", $"text search failed searchId={searchId} type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
            }
            catch { stop.Cancel(); throw; }
        }
        async Task WorkerAsync(Channel<FileItem> source, int pdfWorker)
        {
            try
            {
                while (await source.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    await AcquirePhase1Async("contentGate", ct).ConfigureAwait(false);
                    try
                    {
                        if (source.Reader.TryRead(out var item))
                        {
                            try { await SearchOneAsync(item, pdfWorker).ConfigureAwait(false); }
                            finally { Interlocked.Increment(ref contentCompleted); }
                        }
                    }
                    finally { ReleasePhase1(); }
                }
            }
            catch { stop.Cancel(); throw; }
        }
        long phase1StartMs = -1, phase1EndMs = -1, phase2StartMs = -1, phase2EndMs = -1;
        async Task RunDocumentSearchAsync()
        {
            phase1StartMs = timer.ElapsedMilliseconds;
            if (detailed) AppLog.Write("search", $"phase=1 started searchId={searchId} workerLimit={parallelism}");
            using (timings["phase1"].Measure())
            {
                Task producer = Task.Run(EnumerateAsync);
                Task workers = mayExtractDocuments
                    ? Task.WhenAll(Enumerable.Range(0, Math.Min(parallelism, pdfProcesses * pdfLanes))
                        .Select(worker => Task.Run(() => WorkerAsync(pdfQueue, worker)))
                        .Append(Task.Run(async () =>
                        {
                            try { await RunOfficeWorkerAsync(officeQueue.Reader, parallelism).ConfigureAwait(false); }
                            catch { stop.Cancel(); throw; }
                        })))
                    : Task.CompletedTask;
                try { await Task.WhenAll(producer, workers).ConfigureAwait(false); }
                finally
                {
                    SampleMemory();
                    pdfWorkers.Dispose();
                    phase1EndMs = timer.ElapsedMilliseconds;
                    if (detailed) AppLog.Write("search", $"phase=1 ended searchId={searchId} elapsedMs={phase1EndMs - phase1StartMs} files={files} documents={contentCompleted}/{contentTotal} peakWorkers={peakPhase1} cancelled={ct.IsCancellationRequested}");
                }
            }
        }
        int? discoveredDocumentsRemainingAtRgEnd = null;
        async Task RunRipgrepAsync()
        {
            ct.ThrowIfCancellationRequested();
            phase2StartMs = timer.ElapsedMilliseconds;
            try { await SearchTextAsync().ConfigureAwait(false); }
            finally
            {
                phase2EndMs = timer.ElapsedMilliseconds;
                discoveredDocumentsRemainingAtRgEnd = Math.Max(0, Volatile.Read(ref contentTotal) - Volatile.Read(ref contentCompleted));
                if (!ct.IsCancellationRequested && parallelism > initialPhase1Slots)
                    phase1Slots.Release(parallelism - initialPhase1Slots);
                if (detailed || rgExitCode is not (null or 0 or 1))
                    AppLog.Write("search", $"phase=2 ended searchId={searchId} elapsedMs={phase2EndMs - phase2StartMs} exitCode={rgExitCode} cancelled={ct.IsCancellationRequested}");
            }
        }
        async Task RunSequentialSearchAsync()
        {
            await RunDocumentSearchAsync().ConfigureAwait(false);
            await RunRipgrepAsync().ConfigureAwait(false);
        }

        Task all = rg is null ? RunDocumentSearchAsync()
            : sequentialRipgrep ? RunSequentialSearchAsync()
            : Task.WhenAll(RunDocumentSearchAsync(), Task.Run(RunRipgrepAsync));
        long lastProgress = -1000;
        void SampleMemory()
        {
            if (currentProcess is null) return;
            currentProcess.Refresh();
            long workingSet = currentProcess.WorkingSet64;
            parentPeakWorkingSet = Math.Max(parentPeakWorkingSet, workingSet);
            combinedPeakWorkingSet = Math.Max(combinedPeakWorkingSet, workingSet + pdfWorkers.SampleWorkingSet());
        }
        try
        {
            while (!all.IsCompleted)
            {
                await Task.WhenAny(all, Task.Delay(100, ct)).ConfigureAwait(false);
                SampleMemory();
                Flush();
                if (timer.ElapsedMilliseconds - lastProgress >= 1000) { ReportProgress(); lastProgress = timer.ElapsedMilliseconds; }
                if (ct.IsCancellationRequested) break;
            }
            await all.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (limited && !token.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            _ = all.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        finally
        {
            SampleMemory();
            stop.Cancel();
            if (!all.IsCompleted)
            {
                try { await all.ConfigureAwait(false); }
                catch (Exception) { } // The original exception still propagates.
            }
            processStarts += pdfWorkers.Starts;
            Flush();
            ReportProgress();
            AppLog.Write("search", $"completed strategy=rg-directory elapsedMs={timer.ElapsedMilliseconds} hits={results.Count} scanned={scanned} directories={directories} files={files} contentCompleted={contentCompleted}/{contentTotal} processStarts={processStarts} enumerationParallelism={enumerationParallelism} contentParallelism={parallelism} failed={failed} skippedDirectories={skipped} cancelled={token.IsCancellationRequested} limited={limited} searchId={searchId} enumerationEndMs={enumerationEndMs} excludedContentFiles={excludedFiles} textCandidates={textCandidates} textStatus={textStatus}");
            if (currentProcess is not null)
            {
                currentProcess.Refresh();
                // One record per run makes UNC parallelism comparisons possible without combining rotated log files.
                // Stage cumulative durations overlap; elapsedMs and enumerationEndMs are wall-clock measurements.
                AppLog.Write("search-benchmark", System.Text.Json.JsonSerializer.Serialize(new {
                    searchId, root, network = NetworkLocation.IsNetwork(root), mode = options.Mode.ToString(),
                    options.Recursive, options.UseRegex, options.IgnoreCase, options.Extensions,
                    queryLength = query.Length, enumerationParallelism,
                    contentParallelism = parallelism, initialPhase1Slots, phase1PeakWorkers = peakPhase1,
                    discoveredDocumentsRemainingAtRgEnd,
                    phase1StartMs, phase1EndMs, phase2StartMs, phase2EndMs, rgThreads, rgExitCode,
                    elapsedMs = timer.ElapsedMilliseconds, enumerationEndMs,
                    directories, files, hits = results.Count, scanned, contentTotal, contentCompleted,
                    processStarts, pdfWorkerStarts = pdfWorkers.Starts, pdfProcesses, pdfLanes, officeWorkerStarts,
                    pdfCpuMs = pdfWorkers.CpuMs, pdfSumPeakWorkingSetBytes = pdfWorkers.SumPeakWorkingSetBytes,
                    parentCpuMs = (currentProcess.TotalProcessorTime - initialCpu).TotalMilliseconds,
                    parentSampledPeakWorkingSetBytes = parentPeakWorkingSet,
                    parentLifetimePeakWorkingSetBytes = currentProcess.PeakWorkingSet64,
                    parentAndPdfSampledPeakWorkingSetBytes = combinedPeakWorkingSet,
                    failed, skippedDirectories = skipped, excludedFiles, textCandidates, rgFilesCompleted, rgFilesSearched, textStatus,
                    limited, cancelled = token.IsCancellationRequested,
                    stages = timings.ToDictionary(pair => pair.Key, pair => pair.Value.Snapshot(timingOrigin))
                }));
                foreach (var stage in timings)
                    AppLog.Write("search-timing", $"searchId={searchId} stage={stage.Key} {stage.Value.Describe(timingOrigin)}");
            }
        }
        token.ThrowIfCancellationRequested();
        string warning = unavailable.Count > 0 ? "未設定の検索ツール: " + string.Join("、", unavailable) : failed > 0 ? "一部のファイルを検索できませんでした" : "";
        return new(results.Values.ToArray(), limited, skipped, warning, scanned, failed)
        {
            MissingTools = unavailable.ToArray(), FilesFound = files, TextCandidates = textCandidates,
            DocumentCandidates = contentTotal, ExcludedContentFiles = excludedFiles, UnsupportedContentFiles = unsupportedFiles
        };
    }
}
