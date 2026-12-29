using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal record Settings(string LocalSource, string LocalDestination, string UncSource, string UncDestination,
    string Pcp, string Results, int Parallelism, int Iterations, int Seed);

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--help"))
        {
            Console.WriteLine("DirTrail.CopyBench [--config FILE] [--datasets quick|small,medium|all|smoke|single-csv,single-bin] " +
                "[--scenarios local-local,unc-local,local-unc] [--engines dirtrail,shell,robosharp,framework,portable,parcopy] " +
                "[--compat] [--fresh-unc-source]");
            Console.WriteLine("Defaults: quick, local-local, all six engines.");
            Console.WriteLine("Operation suite: --operations --root NEW_DIRECTORY --cases copy-small,copy-big,move,delete,recycle --repeats 2");
            Console.WriteLine("Single-file datasets: single-bin-512m, single-bin-4g. Optional engines: copyfile2, range-1, range-8, rclone-serial, rclone-1, rclone-4, rclone-8, rclone-folder, robosharp-j, robosharp-compress.");
            return 0;
        }
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try { return await (args.Contains("--operations") ? OperationBench.Run(args, stop.Token) : Run(args, stop.Token)); }
        catch (OperationCanceledException) { return 130; }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); return 1; }
    }

    private static async Task<int> Run(string[] args, CancellationToken token)
    {
        var options = new Dictionary<string, string>();
        bool compatibility = args.Contains("--compat");
        bool freshUncSource = args.Contains("--fresh-unc-source");
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--compat" or "--fresh-unc-source") continue;
            if (args[i] is not ("--config" or "--datasets" or "--scenarios" or "--engines") ||
                i + 1 >= args.Length || args[i + 1].StartsWith("--"))
                throw new ArgumentException($"Invalid option: {args[i]}");
            options.Add(args[i], args[++i]);
        }
        string config = Path.GetFullPath(options.GetValueOrDefault("--config", Path.Combine(AppContext.BaseDirectory, "benchsettings.json")));
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(config), Json)
            ?? throw new ArgumentException("Missing settings.");
        if (settings.Parallelism is < 1 or > 128 || settings.Iterations < 1)
            throw new ArgumentException("Invalid parallelism or iterations.");

        string localSource = BenchPaths.Normalize(settings.LocalSource);
        string localTarget = BenchPaths.Normalize(settings.LocalDestination);
        string uncSource = BenchPaths.Normalize(settings.UncSource);
        string uncTarget = BenchPaths.Normalize(settings.UncDestination);
        BenchPaths.CheckRoots(localSource, localTarget, uncSource, uncTarget);
        if (BenchPaths.IsUnc(localSource) || BenchPaths.IsUnc(localTarget) ||
            !BenchPaths.IsUnc(uncSource) || !BenchPaths.IsUnc(uncTarget))
            throw new ArgumentException("Local and UNC settings do not match their path types.");

        var catalog = new Dictionary<string, (string Source, string Target)> {
            ["local-local"] = (localSource, localTarget), ["unc-local"] = (uncSource, localTarget),
            ["local-unc"] = (localSource, uncTarget)
        };
        var scenarios = Select(options, "--scenarios", ["local-local"], catalog.Keys.ToArray());
        var datasets = Select(options, "--datasets", ["quick"], ["quick", "small", "medium", "large", "mixed", "smoke", "single-csv", "single-bin", "single-bin-512m", "single-bin-4g"]);
        if (options.GetValueOrDefault("--datasets") == "all") datasets = ["small", "medium", "large", "mixed"];
        string executable = BenchPaths.Normalize(Path.GetFullPath(
            Environment.ExpandEnvironmentVariables(settings.Pcp), Path.GetDirectoryName(config)!));
        var engines = Engines.Create(executable, settings.Parallelism);
        var names = engines.Select(e => e.Name).ToArray();
        var selected = Select(options, "--engines",
            names.Where(name => name is not ("copyfile2" or "robosharp-j" or "robosharp-compress") &&
                !name.StartsWith("rclone-", StringComparison.Ordinal) &&
                !name.StartsWith("range-", StringComparison.Ordinal)).ToArray(), names);
        engines = engines.Where(e => selected.Contains(e.Name)).ToArray();
        if (selected.Contains("robosharp-compress"))
            Engines.EnableRobocopyCompression();
        string batch = Guid.NewGuid().ToString("N");
        string results = Path.Combine(Path.GetFullPath(Environment.ExpandEnvironmentVariables(settings.Results), Path.GetDirectoryName(config)!), batch);
        Directory.CreateDirectory(results);
        Console.WriteLine($"Results CSV: {Path.Combine(results, "benchmark_results.csv")}");
        Console.WriteLine($"Summary CSV: {Path.Combine(results, "benchmark_summary.csv")}");

        var paths = scenarios.SelectMany(s => new[] { catalog[s].Source, catalog[s].Target })
            .Append(localSource).Distinct(StringComparer.OrdinalIgnoreCase);
        var checks = new Dictionary<string, string?>();
        foreach (string path in paths)
        {
            try { BenchPaths.Probe(path); checks[path] = null; }
            catch (Exception ex) { checks[path] = ex.Message; Console.Error.WriteLine(ex.Message); }
        }
        File.WriteAllText(Path.Combine(results, "environment.json"), JsonSerializer.Serialize(new
        {
            os = RuntimeInformation.OSDescription, osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(), runtime = RuntimeInformation.FrameworkDescription,
            cpu = Hardware.CpuName(), logicalProcessors = Environment.ProcessorCount,
            physicalMemoryBytes = Hardware.PhysicalMemory(),
            storage = Hardware.Storage(),
            smb = Hardware.Smb(), paths = checks, settings, args, pcp = executable,
            pcpMachine = Hardware.PeMachine(executable),
            robocopyMachine = Hardware.PeMachine(Path.Combine(Environment.SystemDirectory, "robocopy.exe")),
            engines = engines.Select(e => new { e.Name, e.Version, e.Parallelism })
        }, Json));

        using var details = new Csv(results, "benchmark_results.csv", "run_id,timestamp,engine,engine_version,scenario,dataset,iteration,execution_order,first_for_condition,requested_parallelism,effective_parallelism,files_expected,bytes_expected,elapsed_ms,throughput_mib_s,files_per_sec,cpu_time_ms,peak_working_set_mb,process_io_read_bytes,process_io_write_bytes,child_peak_working_set_mb,metrics_scope,max_reported_progress,error_count,status,exit_code,validation_status,error_message");
        using var summary = new Csv(results, "benchmark_summary.csv", "engine,scenario,dataset,success_count,elapsed_min_ms,elapsed_median_ms,elapsed_max_ms,throughput_median_mib_s,speedup_vs_shell,validation_passed,rank");
        using var validation = new Csv(results, "validation_results.csv", "run_id,test_type,test_name,expected,actual,status,details,engine,scenario,dataset");
        var trials = new List<Trial>();
        int order = 0;
        var random = new Random(settings.Seed);
        try
        {
            foreach (string dataset in datasets)
            {
                string localData = Path.Combine(localSource, batch, dataset);
                string uncData = Path.Combine(uncSource, batch, dataset);
                Inventory? expected = null;
                string? generationError = checks[localSource];
                if (generationError is null)
                {
                    try
                    {
                        BenchPaths.CheckAncestors(localData);
                        Dataset.Generate(localData, dataset, settings.Seed, token);
                        expected = Inventory.Read(localData, token);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { generationError = ex.Message; }
                }
                string? stagingError = checks.GetValueOrDefault(uncSource);
                if (!freshUncSource && expected is not null && scenarios.Contains("unc-local") && stagingError is null)
                {
                    try
                    {
                        BenchPaths.CheckAncestors(uncData);
                        Dataset.Stage(localData, uncData, expected, token);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { stagingError = ex.Message; }
                }

                foreach (string scenario in scenarios)
                {
                    var roots = catalog[scenario];
                    string source = scenario == "unc-local" ? uncData : localData;
                    string? blocker = generationError ?? checks[roots.Source] ?? checks[roots.Target] ??
                        (scenario == "unc-local" ? stagingError : null);
                    var shuffled = engines.OrderBy(_ => random.Next()).ToArray();
                    for (int iteration = 1; iteration <= settings.Iterations; iteration++)
                    {
                        foreach (var engine in shuffled.Skip((iteration - 1) % engines.Length)
                            .Concat(shuffled.Take((iteration - 1) % engines.Length)))
                        {
                            token.ThrowIfCancellationRequested();
                            Guid id = Guid.NewGuid();
                            string target = Path.Combine(roots.Target, batch, id.ToString("N"));
                            bool stageTrial = freshUncSource && scenario == "unc-local";
                            string trialSource = stageTrial ? Path.Combine(uncSource, batch, id.ToString("N")) : source;
                            var time = DateTimeOffset.UtcNow;
                            double? elapsed = null, maxProgress = null;
                            string status = "blocked", verified = "skipped";
                            string? error = blocker, scope = null;
                            CopyResult? copy = null;
                            ProcessMetrics? metrics = null;
                            bool canCleanUp = true;
                            if (blocker is null)
                            {
                                try
                                {
                                    if (stageTrial)
                                    {
                                        BenchPaths.CheckAncestors(trialSource);
                                        Dataset.Stage(localData, trialSource, expected!, token);
                                    }
                                    BenchPaths.CheckAncestors(target);
                                    Directory.CreateDirectory(target);
                                    using var process = Process.GetCurrentProcess();
                                    var before = ProcessMetrics.Read(process);
                                    int progressBasisPoints = -1;
                                    var watch = Stopwatch.StartNew();
                                    try
                                    {
                                        copy = await engine.CopyAsync(new(trialSource, target, settings.Parallelism),
                                            percent => RecordProgress(ref progressBasisPoints, percent), token);
                                    }
                                    finally { elapsed = watch.Elapsed.TotalMilliseconds; }
                                    if (progressBasisPoints >= 0) maxProgress = progressBasisPoints / 100d;
                                    var after = ProcessMetrics.Read(process);
                                    scope = engine.Name is "robosharp" or "parcopy" && copy.Child is null ? "host_only" :
                                        copy.Child is null ? "host" : "host_plus_pcp";
                                    metrics = new(after.CpuMs - before.CpuMs + (copy.Child?.CpuMs ?? 0),
                                        after.PeakBytes, Delta(after.ReadBytes, before.ReadBytes, copy.Child?.ReadBytes),
                                        Delta(after.WriteBytes, before.WriteBytes, copy.Child?.WriteBytes));
                                    error = copy.Error;
                                    status = error is null ? "success" : "failed";
                                    var actual = Inventory.Read(target, token);
                                    bool ok = Validate(validation, id, engine.Name, scenario, dataset, expected!, actual);
                                    verified = ok ? "pass" : "fail";
                                    if (!ok)
                                    {
                                        status = "failed";
                                        error ??= "Destination inventory differs";
                                    }
                                }
                                catch (Exception ex)
                                {
                                    var cause = ex.GetBaseException();
                                    canCleanUp = ex is not CopyStillRunningException;
                                    status = token.IsCancellationRequested ? "cancelled" :
                                        ex is NotSupportedException || cause is NotSupportedException or MissingMemberException ? "unsupported" : "failed";
                                    error = ex is NotSupportedException ? ex.Message : cause.Message;
                                }
                                finally
                                {
                                    if (stageTrial)
                                    {
                                        try { if (canCleanUp) BenchPaths.DeleteTrial(uncSource, batch, id); }
                                        catch (Exception ex)
                                        {
                                            status = "failed";
                                            error = $"{error} Source cleanup: {ex.Message}".Trim();
                                        }
                                    }
                                    try { if (canCleanUp) BenchPaths.DeleteTrial(roots.Target, batch, id); }
                                    catch (Exception ex)
                                    {
                                        status = "failed";
                                        error = $"{error} Cleanup: {ex.Message}".Trim();
                                    }
                                }
                            }
                            double? speed = status == "success" ? expected!.Bytes / 1048576d * 1000 / elapsed : null;
                            details.Write(id, time.ToString("O"), engine.Name, engine.Version, scenario, dataset,
                                iteration, ++order, iteration == 1, settings.Parallelism, engine.Parallelism,
                                expected?.Files.Count, expected?.Bytes, elapsed, speed,
                                status == "success" ? expected!.Files.Count * 1000d / elapsed : null,
                                metrics?.CpuMs, metrics?.PeakBytes / 1048576d, metrics?.ReadBytes, metrics?.WriteBytes,
                                copy?.Child?.PeakBytes / 1048576d, scope, maxProgress, error is null ? 0 : 1, status, copy?.ExitCode, verified, error);
                            trials.Add(new(engine.Name, scenario, dataset, status == "success", elapsed, speed));
                            Console.WriteLine($"{order}: {engine.Name} {scenario} {dataset} {iteration}: {status}");
                            if (error is not null)
                                Console.WriteLine($"    {error}");
                        }
                    }
                }
            }
            if (compatibility)
                await Compatibility.Run(engines, scenarios.Select(s => (s, catalog[s].Source, catalog[s].Target)),
                    checks, batch, settings.Parallelism, validation, token);
        }
        finally { Summary.Write(summary, trials); }
        token.ThrowIfCancellationRequested();
        return trials.All(t => t.Passed) ? 0 : 2;
    }

    private static void RecordProgress(ref int maximum, double percent)
    {
        if (!double.IsFinite(percent)) return;
        int candidate = (int)Math.Clamp(percent * 100, 0, 10000);
        int current = Volatile.Read(ref maximum);
        while (candidate > current)
        {
            int observed = Interlocked.CompareExchange(ref maximum, candidate, current);
            if (observed == current) return;
            current = observed;
        }
    }

    private static ulong? Delta(ulong? after, ulong? before, ulong? child) => after - before + (child ?? 0);

    private static string[] Select(Dictionary<string, string> options, string key, string[] defaults, string[] valid)
    {
        if (!options.TryGetValue(key, out var raw)) return defaults;
        if (key == "--datasets" && raw == "all") return ["small", "medium", "large", "mixed"];
        var items = raw.Split(',', StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (items.Any(item => !valid.Contains(item))) throw new ArgumentException($"Invalid {key}: {raw}");
        return items;
    }

    private static bool Validate(Csv csv, Guid id, string engine, string scenario, string dataset,
        Inventory expected, Inventory actual)
    {
        bool all = true;
        void Check(string name, object e, object a, bool pass, string? details = null)
        {
            all &= pass;
            csv.Write(id, "integrity", name, e, a, pass ? "pass" : "fail", details, engine, scenario, dataset);
        }
        Check("file_count", expected.Files.Count, actual.Files.Count, expected.Files.Count == actual.Files.Count);
        Check("directory_structure", expected.Directories.Count, actual.Directories.Count,
            expected.Directories.SetEquals(actual.Directories),
            string.Join(" | ", expected.Directories.Except(actual.Directories).Take(5)));
        var missing = expected.Files.Keys.Except(actual.Files.Keys).Concat(actual.Files.Keys.Except(expected.Files.Keys)).ToArray();
        Check("file_names", 0, missing.Length, missing.Length == 0, string.Join(" | ", missing.Take(5)));
        var shared = expected.Files.Keys.Intersect(actual.Files.Keys).ToArray();
        var sizes = shared.Where(f => expected.Files[f].Length != actual.Files[f].Length).ToArray();
        var emptyFiles = expected.Files.Where(pair => pair.Value.Length == 0).Select(pair => pair.Key).ToArray();
        int copiedEmptyFiles = emptyFiles.Count(path => actual.Files.TryGetValue(path, out var stamp) && stamp.Length == 0);
        Check("empty_files", emptyFiles.Length, copiedEmptyFiles, emptyFiles.Length == copiedEmptyFiles);
        var emptyFolders = expected.Directories.Where(path => !expected.Directories.Any(d => d != path && BenchPaths.Within(path, d)) &&
            !expected.Files.Keys.Any(file => BenchPaths.Within(path, file))).ToArray();
        int copiedEmptyFolders = emptyFolders.Count(path => actual.Directories.Contains(path) &&
            !actual.Directories.Any(d => d != path && BenchPaths.Within(path, d)) &&
            !actual.Files.Keys.Any(file => BenchPaths.Within(path, file)));
        Check("empty_directories", emptyFolders.Length, copiedEmptyFolders, emptyFolders.Length == copiedEmptyFolders);
        var japanese = expected.Files.Keys.Where(path => path.Any(c => c is >= '\u3040' and <= '\u9fff')).ToArray();
        int copiedJapanese = japanese.Count(actual.Files.ContainsKey);
        Check("japanese_file_names", japanese.Length, copiedJapanese, japanese.Length == copiedJapanese);
        Check("file_sizes", 0, sizes.Length, sizes.Length == 0 && missing.Length == 0, string.Join(" | ", sizes.Take(5)));
        var hashes = shared.Where(f => expected.Files[f].Hash != actual.Files[f].Hash).ToArray();
        Check("sha256", 0, hashes.Length, hashes.Length == 0 && missing.Length == 0, string.Join(" | ", hashes.Take(5)));
        return all;
    }
}
