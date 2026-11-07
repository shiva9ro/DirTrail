using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// One sample per process: the PowerShell runner owns the timeout and result files.
if (args.Length != 5) throw new ArgumentException("root mode rg query threads");
string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
string mode = args[1], rg = args[2], query = args[3];
int threads = int.Parse(args[4]);
if (threads < 1 || threads > 32) throw new ArgumentException("threads must be 1..32");
if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
var paths = new ConcurrentBag<string>();
long firstTicks = -1;
var timer = Stopwatch.StartNew();
void Add(string path)
{
    Interlocked.CompareExchange(ref firstTicks, timer.ElapsedTicks, -1);
    paths.Add(Path.GetFullPath(path));
}
void WalkDirectory(string directory, Action<string> addDirectory)
{
    foreach (var info in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions {
        AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false }))
    {
        // Do not traverse junctions/symlinks. A set mismatch is reported, not hidden.
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
        if (info is DirectoryInfo) addDirectory(info.FullName);
        else {
            // Match the metadata access performed by DirTrail's search enumerator.
            _ = info.LastWriteTime;
            _ = ((FileInfo)info).Length;
            Add(info.FullName);
        }
    }
}
if (mode == "net-serial")
{
    var pending = new Stack<string>(); pending.Push(root);
    while (pending.TryPop(out var directory)) WalkDirectory(directory, pending.Push);
}
else if (mode == "net-parallel")
{
    // A bounded worker pool shares pending directories; no thread per folder.
    var pending = new ConcurrentQueue<string>(); pending.Enqueue(root);
    long outstanding = 1;
    using var ready = new SemaphoreSlim(1);
    using var stop = new CancellationTokenSource();
    var workers = Enumerable.Range(0, threads).Select(_ => Task.Run(async () => {
        try {
            while (true) {
                await ready.WaitAsync(stop.Token);
                if (!pending.TryDequeue(out var directory)) continue;
                WalkDirectory(directory, child => {
                    Interlocked.Increment(ref outstanding);
                    pending.Enqueue(child); ready.Release();
                });
                if (Interlocked.Decrement(ref outstanding) == 0) { stop.Cancel(); return; }
            }
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch { stop.Cancel(); throw; }
    })).ToArray();
    await Task.WhenAll(workers);
}
else if (mode is "rg-serial" or "rg-parallel")
{
    var start = new ProcessStartInfo(rg) {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
    };
    foreach (var argument in new[] {"--no-config", "--files", "--hidden", "--no-ignore", "--null", "--color", "never", "--threads", mode == "rg-serial" ? "1" : threads.ToString(), "--", root})
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new IOException("Could not start rg");
    var errors = process.StandardError.ReadToEndAsync();
    var buffer = new char[16384]; var path = new StringBuilder();
    int read;
    while ((read = await process.StandardOutput.ReadAsync(buffer)) != 0)
        for (int i = 0; i < read; i++) {
            if (buffer[i] == '\0') { Add(path.ToString()); path.Clear(); }
            else path.Append(buffer[i]);
        }
    await process.WaitForExitAsync();
    string error = await errors;
    if (process.ExitCode > 1 || error.Length != 0 || path.Length != 0)
        throw new IOException($"rg failed ({process.ExitCode}): {error}");
}
else throw new ArgumentException("Unknown mode");
double enumerationMs = timer.Elapsed.TotalMilliseconds;
var files = paths.ToArray();
var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
int fileHits = 0;
foreach (var file in files)
{
    if (Path.GetFileName(file).Contains(query, StringComparison.OrdinalIgnoreCase)) fileHits++;
    var parent = Path.GetDirectoryName(file);
    while (parent is not null && !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)) {
        if (!folders.Add(parent)) break;
        parent = Path.GetDirectoryName(parent);
    }
}
int folderHits = folders.Count(path => Path.GetFileName(path).Contains(query, StringComparison.OrdinalIgnoreCase));
double totalMs = timer.Elapsed.TotalMilliseconds;
// Validation and hashing are intentionally outside the timed region.
string Fingerprint(IEnumerable<string> values)
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (string value in values.Select(p => Path.GetRelativePath(root, p).ToUpperInvariant()).Order(StringComparer.Ordinal))
        hash.AppendData(Encoding.UTF8.GetBytes(value + "\0"));
    return Convert.ToHexString(hash.GetHashAndReset());
}
Console.WriteLine(JsonSerializer.Serialize(new {
    Mode = mode, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    Runtime = RuntimeInformation.FrameworkDescription, Files = files.Length, Folders = folders.Count,
    FileHits = fileHits, FolderHits = folderHits,
    FirstFileMs = firstTicks < 0 ? (double?)null : firstTicks * 1000.0 / Stopwatch.Frequency,
    EnumerationMs = enumerationMs, TotalMs = totalMs,
    FileHash = Fingerprint(files), FolderHash = Fingerprint(folders)
}));
