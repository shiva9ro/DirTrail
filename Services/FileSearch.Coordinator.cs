using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using DirTrail.Models;

namespace DirTrail.Services;

internal sealed record SearchProgress(int Directories, int Files, int ContentTotal, int ContentCompleted,
    int FailedFiles, bool EnumerationComplete, string TextStatus = "対象なし");

internal enum SearchMode { Names, Contents, Both }
internal sealed record SearchOptions
{
    public SearchMode Mode { get; init; }
    public bool UseRegex { get; init; }
    public const string DefaultContentExcludedExtensions = "jpg;jpeg;jpe;jfif;png;gif;bmp;tif;tiff;webp;heic;heif;avif;ico;mp4;m4v;mkv;avi;mov;wmv;mpeg;mpg;webm;mp3;wav;flac;aac;m4a;ogg;wma;exe;dll;sys;pdb;zip;7z;rar;gz;bz2;xz;tar;iso;msi;msix;msixbundle;appx;appxbundle";
    public string ContentExcludedExtensions { get; init; } = DefaultContentExcludedExtensions;
    public string Extensions { get; init; } = "";
    public int MaxResults { get; init; } = 1000;
    public bool Recursive { get; init; } = true;
    public bool IgnoreCase { get; init; } = true;
    public int Parallelism { get; init; } = 4;
    public int EnumerationParallelism { get; init; } = 2;
    public int TimeoutSeconds { get; init; } = 30;
    public string Ripgrep { get; init; } = "";
    public string Office { get; init; } = "";
    public string Pdf { get; init; } = "";
}

internal static partial class FileSearch
{
    // Aggregated wall durations overlap across workers; they are not CPU time or additive stages.
    internal sealed class SearchTiming
    {
        private readonly object gate = new();
        private long count, ticks, maxTicks, lastTicks;
        internal Scope Measure() => new(this);
        internal readonly struct Scope : IDisposable
        {
            private readonly SearchTiming owner;
            private readonly long start;
            internal Scope(SearchTiming owner) { this.owner = owner; start = Stopwatch.GetTimestamp(); }
            public void Dispose()
            {
                long end = Stopwatch.GetTimestamp();
                lock (owner.gate)
                {
                    owner.count++; owner.ticks += end - start;
                    owner.maxTicks = Math.Max(owner.maxTicks, end - start);
                    owner.lastTicks = Math.Max(owner.lastTicks, end);
                }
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

    // Separate from normal folder navigation. A stuck SMB enumeration retains its slot;
    // cancelling/restarting searches cannot create an unbounded number of blocked threads.
    private static readonly SemaphoreSlim EnumerationGate = new(8);
    private static readonly SemaphoreSlim WorkerGate = new(8);
    private static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx" };
    private static readonly HashSet<string> DeferredExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".docm", ".pptm", ".xltx", ".xltm", ".dotx", ".dotm", ".potx", ".potm", ".xlsb" };

    internal static string[] RequiredTools(SearchOptions options)
    {
        if (options.Mode == SearchMode.Names) return Array.Empty<string>();
        var extensions = ParseExtensions(options.Extensions);
        var excluded = ParseExtensions(options.ContentExcludedExtensions);
        if (extensions.Count == 0) return new[] { "rg", "office-oxide", "pdftotext" };
        return extensions.Where(ext => !excluded.Contains(ext) && !DeferredExtensions.Contains(ext))
            .Select(ext => OfficeExtensions.Contains(ext) ? "office-oxide" : ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "pdftotext" : "rg")
            .Distinct().ToArray();
    }

    public static async Task<SearchReport> SearchAsync(string root, string query, SearchOptions options,
        Action<IReadOnlyList<SearchResult>>? publish, CancellationToken token, Action<SearchProgress>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(query) || query.Length > 4096) throw new ArgumentException("検索文字列は1～4,096文字で指定してください。");
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("検索先は絶対パスで指定してください。");
        if (options.MaxResults < 1 || options.MaxResults > 100000) throw new ArgumentException("検索上限は1～100,000件で指定してください。");
        ParseExtensions(options.Extensions);
        ParseExtensions(options.ContentExcludedExtensions);
        if (options.UseRegex) CreatePattern(query, options.IgnoreCase);
        // All filesystem/tool resolution and process creation runs away from the dispatcher.
        Task<SearchReport> work = Task.Run(() => RunAsync(root, query, options, publish, token, progress), CancellationToken.None);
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
        long timingOrigin = Stopwatch.GetTimestamp();
        string searchId = Guid.NewGuid().ToString("N");
        var timings = new Dictionary<string, SearchTiming>();
        foreach (string stage in new[] { "resolve", "enumerationIncludingQueue", "queueWrite", "enumerationGate", "contentGate", "globalContentGate", "rg", "office", "pdf", "publish" })
            timings.Add(stage, new SearchTiming());
        long enumerationEndMs = -1;
        AppLog.Write("search", $"started searchId={searchId} root={root} network={IsNetworkLocation(root)} mode={options.Mode} recursive={options.Recursive} regex={options.UseRegex} ignoreCase={options.IgnoreCase} extensions={options.Extensions} maxResults={options.MaxResults} queryLength={query.Length} enumerationParallelism={Math.Clamp(options.EnumerationParallelism, 1, 8)} contentParallelism={Math.Clamp(options.Parallelism, 1, 8)} timeoutSeconds={options.TimeoutSeconds}");
        var results = new Dictionary<string, SearchResult>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<SearchResult>();
        object sync = new();
        bool limited = false;
        int skipped = 0, failed = 0, scanned = 0, processStarts = 0, excludedFiles = 0;
        int directories = 0, files = 0, contentTotal = 0, contentCompleted = 0;
        bool enumerationComplete = false;
        string textStatus = "対象なし";
        int textCandidates = 0;
        int rgFilesSearched = -1;
        int parallelism = Math.Clamp(options.Parallelism, 1, 8);
        using var contentSlots = new SemaphoreSlim(parallelism);
        var unavailable = new HashSet<string>();
        string? rg, office, pdf;
        using (timings["resolve"].Measure())
        {
            rg = options.Mode == SearchMode.Names ? null : SearchTools.Resolve("rg", options.Ripgrep);
            office = options.Mode == SearchMode.Names ? null : SearchTools.Resolve("office-oxide", options.Office);
            pdf = options.Mode == SearchMode.Names ? null : SearchTools.Resolve("pdftotext", options.Pdf);
        }
        Channel<FileItem> MakeQueue() => Channel.CreateBounded<FileItem>(new BoundedChannelOptions(256)
            { SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        var pdfQueue = MakeQueue(); var officeQueue = MakeQueue();
        void ReportProgress() => progress?.Invoke(new(Volatile.Read(ref directories), Volatile.Read(ref files),
            Volatile.Read(ref contentTotal), Volatile.Read(ref contentCompleted), Volatile.Read(ref failed),
            Volatile.Read(ref enumerationComplete), Volatile.Read(ref textStatus)));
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
                        using (timings["enumerationGate"].Measure())
                            await EnumerationGate.WaitAsync(finished.Token).ConfigureAwait(false);
                        using var directoryTiming = timings["enumerationIncludingQueue"].Measure();
                        try
                        {
                            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions
                                { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.System }))
                            {
                                ct.ThrowIfCancellationRequested();
                                try
                                {
                                    var attr = entry.Attributes;
                                    bool folder = (attr & FileAttributes.Directory) != 0;
                                    if (folder && options.Recursive && (attr & FileAttributes.ReparsePoint) == 0)
                                    {
                                        Interlocked.Increment(ref outstanding);
                                        pending.Enqueue(entry.FullName); ready.Release();
                                    }
                                    if (!folder) Interlocked.Increment(ref files);
                                    if (extensions.Count > 0 && (folder || !extensions.Contains(Path.GetExtension(entry.Name)))) continue;
                                    bool nameMatched = options.Mode != SearchMode.Contents && (pattern is not null ? pattern.IsMatch(entry.Name) : entry.Name.Contains(query,
                                        options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
                                    string extension = Path.GetExtension(entry.Name);
                                    bool extract = !folder && options.Mode != SearchMode.Names && !DeferredExtensions.Contains(extension);
                                    if (extract && excludedContent.Contains(extension)) { Interlocked.Increment(ref excludedFiles); extract = false; }
                                    if (extract && !OfficeExtensions.Contains(extension) && !extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                                    { Interlocked.Increment(ref textCandidates); extract = false; }
                                    // UNC metadata can require extra SMB requests. Only read it for a visible hit or an extracted document.
                                    if (!nameMatched && !extract) continue;
                                    var item = new FileItem { FullPath = entry.FullName, Name = entry.Name, IsDirectory = folder,
                                        Attributes = attr, Modified = entry.LastWriteTime, Size = entry is FileInfo f ? f.Length : 0 };
                                    if (nameMatched) Add(item, true, false);
                                    if (extract)
                                    {
                                        var destination = Tool(item) == "office-oxide" ? officeQueue : pdfQueue;
                                        Interlocked.Increment(ref contentTotal);
                                        using (timings["queueWrite"].Measure())
                                            await destination.Writer.WriteAsync(item, ct).ConfigureAwait(false);
                                    }
                                }
                                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                { Interlocked.Increment(ref failed); AppLog.Write("search", $"metadata failed type={ex.GetType().Name} path={entry.FullName}"); }
                            }
                            Interlocked.Increment(ref directories);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { Interlocked.Increment(ref skipped); AppLog.Write("search", $"directory skipped type={ex.GetType().Name}"); }
                        finally
                        {
                            // A synchronous SMB call keeps its slot until it actually returns.
                            EnumerationGate.Release();
                            if (Interlocked.Decrement(ref outstanding) == 0) finished.Cancel();
                        }
                    }
                }
                catch (OperationCanceledException) when (finished.IsCancellationRequested) { }
                catch { stop.Cancel(); throw; }
            }
            try
            {
                await Task.WhenAll(Enumerable.Range(0, Math.Clamp(options.EnumerationParallelism, 1, 8))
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
        string Tool(FileItem item)
        {
            string ext = Path.GetExtension(item.Name);
            return OfficeExtensions.Contains(ext) ? "office-oxide" : ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "pdftotext" : "rg";
        }
        async Task SearchOneAsync(FileItem item)
        {
            string ext = Path.GetExtension(item.Name);
            if (DeferredExtensions.Contains(ext)) return;
            string tool = Tool(item);
            string? executable = tool == "office-oxide" ? office : tool == "pdftotext" ? pdf : rg;
            if (executable is null) { lock (sync) unavailable.Add(tool); Interlocked.Increment(ref failed); Interlocked.Increment(ref scanned); return; }
            try
            {
                string[] arguments = tool == "office-oxide" ? new[] { "text", item.FullPath }
                    : new[] { "-enc", "UTF-8", item.FullPath, "-" };
                Interlocked.Increment(ref processStarts);
                using var processTiming = timings[tool == "office-oxide" ? "office" : "pdf"].Measure();
                if (await SearchProcess.MatchAsync(executable, arguments, query, options.IgnoreCase, false,
                    options.TimeoutSeconds, ct, pattern: pattern).ConfigureAwait(false)) Add(item, false, true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                Interlocked.Increment(ref failed);
                AppLog.Write("search", $"file failed tool={tool} extension={ext} type={ex.GetType().Name} hresult={ex.HResult:X8} path={item.FullPath}");
            }
            finally { Interlocked.Increment(ref scanned); }
        }
        async Task SearchTextAsync()
        {
            if (options.Mode == SearchMode.Names || (extensions.Count > 0 && extensions.All(ext =>
                OfficeExtensions.Contains(ext) || DeferredExtensions.Contains(ext) || ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || excludedContent.Contains(ext)))) return;
            if (rg is null) { lock (sync) unavailable.Add("rg"); Volatile.Write(ref textStatus, "未設定"); return; }
            Volatile.Write(ref textStatus, "待機中");
            try
            {
                using (timings["contentGate"].Measure())
                    await contentSlots.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using (timings["globalContentGate"].Measure())
                        await WorkerGate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        Volatile.Write(ref textStatus, "検索中");
                        var args = new List<string> { "--no-config", "--hidden", "--no-ignore", "--no-follow",
                            "--no-binary", "--encoding", "auto", "--files-with-matches", "--stats", "--null", "--color", "never", "--threads", parallelism.ToString(System.Globalization.CultureInfo.InvariantCulture) };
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
                        AppLog.Write("search", $"text started searchId={searchId} threads={parallelism}");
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
                            { Interlocked.Increment(ref failed); AppLog.Write("search", $"text match metadata failed type={ex.GetType().Name} path={path}"); }
                        }, filesSearched: count => Volatile.Write(ref rgFilesSearched, count)).ConfigureAwait(false);
                        AppLog.Write("search", $"text files-searched searchId={searchId} dotNetCandidates={textCandidates} rgFilesSearched={rgFilesSearched}");
                        Volatile.Write(ref textStatus, "完了");
                    }
                    finally { WorkerGate.Release(); }
                }
                finally { contentSlots.Release(); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                Volatile.Write(ref textStatus, "一部未完了");
                Interlocked.Add(ref failed, ex is SearchProcess.RipgrepFailure rgFailure ? rgFailure.FailedPaths : 1);
                AppLog.Write("search", $"text search failed searchId={searchId} type={ex.GetType().Name} message={ex.Message}");
            }
            catch { stop.Cancel(); throw; }
        }
        async Task WorkerAsync(Channel<FileItem> source)
        {
            try
            {
                while (await source.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                {
                    using (timings["contentGate"].Measure())
                        await contentSlots.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        using (timings["globalContentGate"].Measure())
                            await WorkerGate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            if (source.Reader.TryRead(out var item))
                            {
                                try { await SearchOneAsync(item).ConfigureAwait(false); }
                                finally { Interlocked.Increment(ref contentCompleted); }
                            }
                        }
                        finally { WorkerGate.Release(); }
                    }
                    finally { contentSlots.Release(); }
                }
            }
            catch { stop.Cancel(); throw; }
        }
        Task producer = Task.Run(EnumerateAsync);
        Task textSearch = SearchTextAsync();
        Task workers = Task.WhenAll(new[] { pdfQueue, officeQueue }
            .SelectMany(queue => Enumerable.Range(0, parallelism).Select(_ => WorkerAsync(queue))));
        Task all = Task.WhenAll(producer, workers, textSearch);
        long lastProgress = -1000;
        try
        {
            while (!all.IsCompleted)
            {
                await Task.WhenAny(all, Task.Delay(100, ct)).ConfigureAwait(false);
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
            stop.Cancel();
            Flush();
            ReportProgress();
            AppLog.Write("search", $"completed strategy=rg-directory elapsedMs={timer.ElapsedMilliseconds} hits={results.Count} scanned={scanned} directories={directories} files={files} contentCompleted={contentCompleted}/{contentTotal} processStarts={processStarts} enumerationParallelism={Math.Clamp(options.EnumerationParallelism, 1, 8)} contentParallelism={parallelism} failed={failed} skippedDirectories={skipped} cancelled={token.IsCancellationRequested} limited={limited} searchId={searchId} enumerationEndMs={enumerationEndMs} excludedContentFiles={excludedFiles} textCandidates={textCandidates} textStatus={textStatus}");
            // One record per run makes UNC parallelism comparisons possible without combining rotated log files.
            // Stage cumulative durations overlap; elapsedMs and enumerationEndMs are wall-clock measurements.
            AppLog.Write("search-benchmark", System.Text.Json.JsonSerializer.Serialize(new {
                searchId, root, network = IsNetworkLocation(root), mode = options.Mode.ToString(),
                options.Recursive, options.UseRegex, options.IgnoreCase, options.Extensions,
                queryLength = query.Length, enumerationParallelism = Math.Clamp(options.EnumerationParallelism, 1, 8),
                contentParallelism = parallelism, elapsedMs = timer.ElapsedMilliseconds, enumerationEndMs,
                directories, files, hits = results.Count, scanned, contentTotal, contentCompleted,
                processStarts, failed, skippedDirectories = skipped, excludedFiles, textCandidates, rgFilesSearched, textStatus,
                limited, cancelled = token.IsCancellationRequested,
                stages = timings.ToDictionary(pair => pair.Key, pair => pair.Value.Snapshot(timingOrigin))
            }));
            foreach (var stage in timings)
                AppLog.Write("search-timing", $"searchId={searchId} stage={stage.Key} {stage.Value.Describe(timingOrigin)}");
        }
        token.ThrowIfCancellationRequested();
        string warning = unavailable.Count > 0 ? "未設定の検索ツール: " + string.Join("、", unavailable) : failed > 0 ? "一部のファイルを検索できませんでした" : "";
        return new(results.Values.ToArray(), limited, skipped, warning, scanned, failed) { MissingTools = unavailable.ToArray() };
    }
}
