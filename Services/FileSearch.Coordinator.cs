using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using DirTrail.Models;

namespace DirTrail.Services;

internal enum SearchMode { Names, Contents, Both }
internal sealed record SearchOptions
{
    public SearchMode Mode { get; init; }
    public bool UseRegex { get; init; }
    public string Extensions { get; init; } = "";
    public int MaxResults { get; init; } = 1000;
    public bool Recursive { get; init; } = true;
    public bool IgnoreCase { get; init; } = true;
    public int Parallelism { get; init; } = 4;
    public int TimeoutSeconds { get; init; } = 30;
    public string Ripgrep { get; init; } = "";
    public string Office { get; init; } = "";
    public string Pdf { get; init; } = "";
}

internal static partial class FileSearch
{
    // Separate from normal folder navigation. A stuck SMB enumeration retains its slot;
    // cancelling/restarting searches cannot create an unbounded number of blocked threads.
    private static readonly SemaphoreSlim EnumerationGate = new(2);
    private static readonly SemaphoreSlim WorkerGate = new(8);
    private static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx" };
    private static readonly HashSet<string> DeferredExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".docm", ".pptm", ".xltx", ".xltm", ".dotx", ".dotm", ".potx", ".potm", ".xlsb" };

    public static async Task<SearchReport> SearchAsync(string root, string query, SearchOptions options,
        Action<IReadOnlyList<SearchResult>>? publish, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(query) || query.Length > 4096) throw new ArgumentException("検索文字列は1～4,096文字で指定してください。");
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("検索先は絶対パスで指定してください。");
        if (options.MaxResults < 1 || options.MaxResults > 100000) throw new ArgumentException("検索上限は1～100,000件で指定してください。");
        ParseExtensions(options.Extensions);
        if (options.UseRegex) CreatePattern(query, options.IgnoreCase);
        // All filesystem/tool resolution and process creation runs away from the dispatcher.
        Task<SearchReport> work = Task.Run(() => RunAsync(root, query, options, publish, token), CancellationToken.None);
        try { return await work.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _ = work.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private static async Task<SearchReport> RunAsync(string root, string query, SearchOptions options,
        Action<IReadOnlyList<SearchResult>>? publish, CancellationToken token)
    {
        var extensions = ParseExtensions(options.Extensions);
        var pattern = options.UseRegex ? CreatePattern(query, options.IgnoreCase) : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct = stop.Token;
        var timer = Stopwatch.StartNew();
        var results = new Dictionary<string, SearchResult>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<SearchResult>();
        object sync = new();
        bool limited = false;
        int skipped = 0, failed = 0, scanned = 0;
        var unavailable = new HashSet<string>();
        string? rg = options.Mode == SearchMode.Names ? null : SearchTools.Resolve("rg", options.Ripgrep);
        string? office = options.Mode == SearchMode.Names ? null : SearchTools.Resolve("office-oxide", options.Office);
        string? pdf = options.Mode == SearchMode.Names ? null : SearchTools.Resolve("pdftotext", options.Pdf);
        var queue = Channel.CreateBounded<FileItem>(new BoundedChannelOptions(128) { SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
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
                var batch = changes.ToArray(); changes.Clear(); publish?.Invoke(batch);
            }
        }
        async Task EnumerateAsync()
        {
            bool acquired = false;
            try
            {
                await EnumerationGate.WaitAsync(ct).ConfigureAwait(false); acquired = true;
                var pending = new Stack<string>(); pending.Push(root);
                while (pending.TryPop(out var directory))
                {
                    ct.ThrowIfCancellationRequested();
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
                            if (folder && options.Recursive && (attr & FileAttributes.ReparsePoint) == 0) pending.Push(entry.FullName);
                            if (extensions.Count > 0 && (folder || !extensions.Contains(Path.GetExtension(entry.Name)))) continue;
                            var item = new FileItem { FullPath = entry.FullName, Name = entry.Name, IsDirectory = folder,
                                Attributes = attr, Modified = entry.LastWriteTime, Size = entry is FileInfo f ? f.Length : 0 };
                            if (options.Mode != SearchMode.Contents && (pattern is not null ? pattern.IsMatch(entry.Name) : entry.Name.Contains(query,
                                options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) Add(item, true, false);
                            if (folder)
                            {
                                // Traversal was queued before applying the extension filter.
                            }
                            else if (options.Mode != SearchMode.Names) await queue.Writer.WriteAsync(item, ct).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            { Interlocked.Increment(ref failed); AppLog.Write("search", $"metadata failed type={ex.GetType().Name} path={entry.FullName}"); }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { Interlocked.Increment(ref skipped); AppLog.Write("search", $"directory skipped type={ex.GetType().Name}"); }
                }
            }
            finally { if (acquired) EnumerationGate.Release(); queue.Writer.TryComplete(); }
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
            if (executable is null) { lock (sync) unavailable.Add(tool); Interlocked.Increment(ref failed); return; }
            try
            {
                string[] arguments;
                if (tool == "office-oxide") arguments = new[] { "text", item.FullPath };
                else if (tool == "pdftotext") arguments = new[] { "-enc", "UTF-8", item.FullPath, "-" };
                else if (options.UseRegex) arguments = new[] { "--no-config", "--color", "never", "--no-heading", "--no-line-number", "--no-filename", "--", "^", item.FullPath };
                else arguments = TextArguments(new[] { item.FullPath });
                bool hit = false;
                bool bodyHit = await SearchProcess.MatchAsync(executable, arguments, query, options.IgnoreCase, tool == "rg" && !options.UseRegex, options.TimeoutSeconds, ct,
                    tool == "rg" && !options.UseRegex ? _ => hit = true : null, pattern, tool == "rg").ConfigureAwait(false);
                if (tool == "rg" && !options.UseRegex ? hit : bodyHit) Add(item, false, true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                Interlocked.Increment(ref failed);
                AppLog.Write("search", $"file failed tool={tool} extension={ext} type={ex.GetType().Name} hresult={ex.HResult:X8} path={item.FullPath}");
            }
            finally { Interlocked.Increment(ref scanned); }
        }
        string[] TextArguments(IEnumerable<string> paths)
        {
            var args = new List<string> { "--no-config", "--files-with-matches", "--null", "--fixed-strings", "--color", "never", "--threads", "1" };
            if (options.IgnoreCase) args.Add("--ignore-case");
            args.Add("--"); args.Add(query); args.AddRange(paths); return args.ToArray();
        }
        async Task TextBatchAsync(List<FileItem> items)
        {
            if (items.Count == 0) return;
            if (options.UseRegex || rg is null || items.Count == 1) { foreach (var item in items) await SearchOneAsync(item).ConfigureAwait(false); return; }
            var lookup = items.ToDictionary(x => x.FullPath, StringComparer.OrdinalIgnoreCase);
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                await SearchProcess.MatchAsync(rg, TextArguments(lookup.Keys), query, options.IgnoreCase, true,
                    options.TimeoutSeconds, ct, path =>
                    {
                        if (lookup.TryGetValue(path, out var item)) { matched.Add(path); Add(item, false, true); }
                    }).ConfigureAwait(false);
                Interlocked.Add(ref scanned, items.Count);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                // A slow/bad file must not discard the rest of the batch. Retry unmatched
                // files individually, where the configured per-file timeout applies.
                Interlocked.Add(ref scanned, matched.Count);
                foreach (var item in items.Where(x => !matched.Contains(x.FullPath))) await SearchOneAsync(item).ConfigureAwait(false);
            }
        }
        async Task<bool> IsTextCandidateAsync(FileItem item)
        {
            // Explicit file arguments make rg search binary files too. Preserve automatic
            // binary filtering, including rg's UTF-16 BOM exception, before batching paths.
            using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 3600)));
            try
            {
                await using var file = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
                byte[] buffer = new byte[8192];
                int length = await file.ReadAsync(buffer.AsMemory(), probeTimeout.Token).ConfigureAwait(false);
                if (length >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF))) return true;
                return Array.IndexOf(buffer, (byte)0, 0, length) < 0;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { Interlocked.Increment(ref failed); AppLog.Write("search", "file probe timeout"); return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Interlocked.Increment(ref failed); AppLog.Write("search", "file probe failed type=" + ex.GetType().Name); return false; }
        }
        async Task WorkerAsync()
        {
            await WorkerGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
            while (await queue.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                var text = new List<FileItem>();
                int argumentLength = query.Length + 512;
                for (int i = 0; i < 32 && argumentLength < 16000 && queue.Reader.TryRead(out var item); i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DeferredExtensions.Contains(Path.GetExtension(item.Name))) continue;
                    if (Tool(item) == "rg")
                    {
                        if (!await IsTextCandidateAsync(item).ConfigureAwait(false)) continue;
                        if (argumentLength + item.FullPath.Length + 3 > 24000 && text.Count > 0)
                        { await TextBatchAsync(text).ConfigureAwait(false); text.Clear(); argumentLength = query.Length + 512; }
                        text.Add(item); argumentLength += item.FullPath.Length + 3;
                    }
                    else await SearchOneAsync(item).ConfigureAwait(false);
                }
                await TextBatchAsync(text).ConfigureAwait(false);
            }
            }
            finally { WorkerGate.Release(); }
        }
        // Schedule enumeration independently: synchronous MoveNext may block on SMB.
        Task producer = Task.Run(EnumerateAsync);
        Task workers = Task.WhenAll(Enumerable.Range(0, Math.Clamp(options.Parallelism, 1, 8)).Select(_ => WorkerAsync()));
        Task all = Task.WhenAll(producer, workers);
        try
        {
            while (!all.IsCompleted)
            {
                await Task.WhenAny(all, Task.Delay(100, ct)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested(); Flush();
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
            AppLog.Write("search", $"completed elapsedMs={timer.ElapsedMilliseconds} hits={results.Count} scanned={scanned} failed={failed} skippedDirectories={skipped} cancelled={token.IsCancellationRequested}");
        }
        token.ThrowIfCancellationRequested();
        string warning = unavailable.Count > 0 ? "未設定の検索ツール: " + string.Join("、", unavailable) : failed > 0 ? "一部のファイルを検索できませんでした" : "";
        return new(results.Values.ToArray(), limited, skipped, warning, scanned, failed);
    }
}
