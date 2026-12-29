using System.Text.Json;
using DirTrail.Services;

internal static class OperationBench
{
    private static readonly string[] Cases = ["copy-small", "copy-big", "move", "delete", "recycle"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private sealed record Trial(string Case, string Engine, int Repetition, int Files, long Bytes,
        BenchSample? Metrics, string Status, string? Error);

    internal static async Task<int> Run(string[] args, CancellationToken token)
    {
        var options = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--operations") continue;
            if (args[i] is not ("--root" or "--cases" or "--repeats") || i + 1 >= args.Length)
                throw new ArgumentException($"Invalid operation benchmark option: {args[i]}");
            options.Add(args[i], args[++i]);
        }
        string root = BenchPaths.Normalize(options["--root"]);
        string[] cases = options.GetValueOrDefault("--cases", string.Join(',', Cases)).Split(',');
        int repeats = int.Parse(options.GetValueOrDefault("--repeats", "2"));
        if (repeats is < 1 or > 20 || cases.Any(c => !Cases.Contains(c)) || cases.Distinct().Count() != cases.Length)
            throw new ArgumentException("Invalid cases/repeats.");
        BenchPaths.CheckRoots(root);
        BenchPaths.CheckAncestors(root);
        if (BenchPaths.IsUnc(root) || Directory.Exists(root) || File.Exists(root) ||
            new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed)
            throw new IOException("Use a new directory on a fixed local drive.");
        Directory.CreateDirectory(root);
        string batch = Guid.NewGuid().ToString("N");
        var rows = new List<Trial>();
        foreach (string kind in cases)
        for (int round = 1; round <= repeats; round++)
        foreach (string engine in round % 2 == 1 ? new[] { "dirtrail", "shell" } : new[] { "shell", "dirtrail" })
        {
            token.ThrowIfCancellationRequested();
            Guid id = Guid.NewGuid();
            string trial = Path.Combine(root, batch, id.ToString("N"));
            string src = Path.Combine(trial, "source"), dst = Path.Combine(trial, "target");
            Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
            BenchSample? metrics = null;
            Inventory? expected = null;
            try
            {
                Stage(src, kind, id, token);
                expected = Inventory.Read(src, token);
                string[] paths = Directory.GetFileSystemEntries(src);
                OperationCenter.ClearCompleted();
                Console.WriteLine($"{kind} {engine} #{round}: measuring...");
                metrics = await BenchSample.Measure(async () =>
                {
                    if (engine == "shell")
                        await ShellEngine.RunOperation(kind, src, dst, token).WaitAsync(TimeSpan.FromMinutes(5), token);
                    else await RunDirTrail(kind, paths, dst, token);
                });
                if (kind is "delete" or "recycle")
                {
                    if (Directory.EnumerateFileSystemEntries(src).Any()) throw new IOException("Source was not deleted.");
                    if (kind == "recycle")
                    {
                        await Restore(paths.Single(), token);
                        Verify(expected, src, token);
                    }
                }
                else
                {
                    Verify(expected, dst, token);
                    if (kind == "move" && Directory.EnumerateFileSystemEntries(src).Any()) throw new IOException("Move left source entries.");
                    if (kind != "move") Verify(expected, src, token);
                }
                BenchPaths.DeleteTrial(root, batch, id);
                rows.Add(new(kind, engine, round, expected.Files.Count, expected.Bytes, metrics, "PASS", null));
                Console.WriteLine($"PASS {metrics.ElapsedMs:F1} ms");
            }
            catch (Exception ex)
            {
                rows.Add(new(kind, engine, round, expected?.Files.Count ?? 0, expected?.Bytes ?? 0, metrics, "FAIL", ex.ToString()));
                Console.Error.WriteLine($"FAIL: {ex.Message}; fixture retained: {trial}");
                Save(root, rows);
                // An operation may still be active; never remove its fixture or continue.
                return 1;
            }
            Save(root, rows);
        }
        return 0;
    }

    private static void Save(string root, List<Trial> rows) =>
        File.WriteAllText(Path.Combine(root, "operations.json"), JsonSerializer.Serialize(rows, Json));

    private static void Stage(string root, string kind, Guid id, CancellationToken token)
    {
        if (kind == "copy-big")
        {
            var block = new byte[4 * 1024 * 1024];
            for (int i = 0; i < block.Length; i++) block[i] = unchecked((byte)(((uint)i * 2654435761u) >> 24));
            using var file = File.Open(Path.Combine(root, "big.bin"), FileMode.CreateNew);
            for (int i = 0; i < 256; i++) { token.ThrowIfCancellationRequested(); file.Write(block); }
            return;
        }
        if (kind == "move")
        {
            for (int i = 0; i < 10000; i++) { token.ThrowIfCancellationRequested(); using var file = File.Create(Path.Combine(root, $"file {i:D5}.txt")); }
            return;
        }
        string folder = Path.Combine(root, kind == "recycle" ? $"DirTrail-bench-{id:N}" : "copy small");
        var bytes = new byte[4096];
        for (int d = 0; d < 100; d++)
        {
            string sub = Directory.CreateDirectory(Path.Combine(folder, $"folder {d:D3}")).FullName;
            for (int f = 0; f < 100; f++)
            {
                token.ThrowIfCancellationRequested();
                for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((i + f * 7 + d) % 251);
                File.WriteAllBytes(Path.Combine(sub, $"file {f:D3}.dat"), bytes);
            }
        }
    }

    private static void Verify(Inventory expected, string root, CancellationToken token)
    {
        var actual = Inventory.Read(root, token);
        if (!expected.Directories.SetEquals(actual.Directories) || !expected.Files.SequenceEqual(actual.Files))
            throw new IOException($"Inventory/hash mismatch: {root}");
    }

    private static async Task RunDirTrail(string kind, string[] paths, string destination, CancellationToken token)
    {
        var task = kind switch
        {
            "move" => ShellCopyService.MoveAsync(paths, destination, IntPtr.Zero),
            "delete" or "recycle" => ShellCopyService.DeleteAsync(paths, IntPtr.Zero, permanent: kind == "delete"),
            _ => ShellCopyService.CopyAsync(paths, destination, IntPtr.Zero)
        };
        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (!task.IsCompleted)
        {
            foreach (var item in OperationCenter.Snapshot())
            {
                if (token.IsCancellationRequested || DateTime.UtcNow >= deadline) ShellCopyService.Cancel(item.Id);
                if (item.Prompt is not { } prompt) continue;
                bool approved = ((kind == "delete" && prompt.Action == "PermanentDelete") ||
                    (kind == "recycle" && prompt.Action == "OperationRecycle")) && prompt.Paths.Length > 0 &&
                    prompt.Paths.All(p => paths.Contains(p, StringComparer.OrdinalIgnoreCase));
                OperationCenter.Decide(item.Id, approved ? OperationDecision.Proceed : OperationDecision.Cancel, prompt);
            }
            token.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("DirTrail operation timed out.");
            await Task.Delay(10, token);
        }
        if (!await task || OperationCenter.Snapshot().Any(item => item.HasProblems)) throw new IOException("DirTrail operation reported failure.");
    }

    private static async Task Restore(string path, CancellationToken token)
    {
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException("Restore destination occupied.");
        await ShellEngine.RunCore(() =>
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
            dynamic items = shell.NameSpace(10).Items();
            var matches = new List<object>();
            for (int i = 0; i < (int)items.Count; i++)
            {
                dynamic item = items.Item(i);
                if (!string.Equals((string)item.Name, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals((string)item.ExtendedProperty("System.Recycle.DeletedFrom"), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
                    matches.Add(item);
            }
            if (matches.Count != 1) throw new IOException($"Expected exactly one recycled folder: {path}; found {matches.Count}");
            ((dynamic)matches[0]).InvokeVerb("undelete");
        }).WaitAsync(TimeSpan.FromSeconds(30), token);
        for (int i = 0; i < 300 && !Directory.Exists(path); i++) await Task.Delay(100, token);
        if (!Directory.Exists(path)) throw new IOException($"Recycle restore did not complete: {path}");
    }
}
