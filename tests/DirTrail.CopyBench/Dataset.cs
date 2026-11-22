using System.Security.Cryptography;

internal record FileStamp(long Length, string Hash);
internal record Inventory(SortedDictionary<string, FileStamp> Files, SortedSet<string> Directories)
{
    public long Bytes => Files.Values.Sum(x => x.Length);

    public static Inventory Read(string root, CancellationToken token)
    {
        var inventory = new Inventory(new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        void Visit(string folder)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Unexpected reparse point: {path}");
                string relative = Path.GetRelativePath(root, path);
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    inventory.Directories.Add(relative);
                    Visit(path);
                }
                else
                {
                    using var input = File.OpenRead(path);
                    inventory.Files.Add(relative, new(input.Length, Convert.ToHexString(SHA256.HashData(input))));
                }
            }
        }
        Visit(root);
        return inventory;
    }
}

internal static class Dataset
{
    private const int MiB = 1024 * 1024;
    public static void Generate(string path, string name, int seed, CancellationToken token)
    {
        var random = new Random(seed);
        var buffer = new byte[MiB];
        if (name is "single-csv" or "single-bin" or "single-bin-512m" or "single-bin-4g")
        {
            int sizeMiB = name switch { "single-bin-4g" => 4096, "single-bin-512m" => 512, _ => 256 };
            bool csv = name == "single-csv";
            if (csv)
            {
                const int rowBytes = 128;
                for (int index = 0; index < buffer.Length / rowBytes; index++)
                {
                    string row = FormattableString.Invariant($"{index:D8},2026-11-21,{index % 24:D2},{index % 1000:D4},SAMPLE");
                    System.Text.Encoding.ASCII.GetBytes(row.PadRight(rowBytes - 2, ' ') + "\r\n", buffer.AsSpan(index * rowBytes, rowBytes));
                }
            }
            Directory.CreateDirectory(path);
            using var output = File.Open(Path.Combine(path, csv ? "sample.csv" : "sample.bin"), FileMode.CreateNew);
            for (int index = 0; index < sizeMiB; index++)
            {
                token.ThrowIfCancellationRequested();
                if (!csv) random.NextBytes(buffer);
                output.Write(buffer);
            }
            return;
        }
        Directory.CreateDirectory(Path.Combine(path, "空フォルダー"));
        using (File.Create(Path.Combine(path, "空ファイル.txt"))) { }

        void Group(string group, int count, long size)
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                string directory = Path.Combine(path, "データ", group, (i / 250).ToString("D3"));
                Directory.CreateDirectory(directory);
                using var output = File.Open(Path.Combine(directory, $"ファイル-{i:D5}.bin"), FileMode.CreateNew);
                for (long remaining = size; remaining > 0; remaining -= buffer.Length)
                {
                    token.ThrowIfCancellationRequested();
                    random.NextBytes(buffer);
                    output.Write(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                }
            }
        }

        if (name == "large") Group("large", 10, 1024L * MiB);
        if (name == "mixed") Group("large", 9, 1024L * MiB);
        if (name is "medium" or "mixed") Group("medium", 1000, MiB);
        if (name is "small" or "mixed") Group("small", 10000, 4096);
        if (name == "smoke") Group("smoke", 8, 4096);
        if (name == "quick")
        {
            Group("small", 100, 4096);
            Group("medium", 8, MiB);
        }
    }

    public static void Stage(string source, string target, Inventory inventory, CancellationToken token)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in inventory.Directories)
            Directory.CreateDirectory(Path.Combine(target, directory));
        foreach (var file in inventory.Files.Keys)
        {
            token.ThrowIfCancellationRequested();
            File.Copy(Path.Combine(source, file), Path.Combine(target, file), overwrite: false);
        }
    }
}

internal static class BenchPaths
{
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)));
    public static bool IsUnc(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);
    public static bool Within(string parent, string child) =>
        child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static void CheckRoots(params string[] roots)
    {
        foreach (var path in roots)
        {
            if (path == Path.GetPathRoot(path) || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\"))
                throw new ArgumentException($"Unsafe benchmark root: {path}");
            if (IsUnc(path) && !path[Path.GetPathRoot(path)!.Length..].TrimStart(Path.DirectorySeparatorChar)
                .StartsWith(@"DirTrail_CopyBench\", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"UNC path is outside the benchmark share directory: {path}");
            if (path.Split(Path.DirectorySeparatorChar).Any(s =>
                s.Equals("DirTrail_Benchmark", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Protected directory: {path}");
            if (roots.Count(other => Within(path, other)) != 1)
                throw new ArgumentException($"Overlapping benchmark roots: {path}");
        }
    }

    public static void CheckAncestors(string path)
    {
        for (var current = new DirectoryInfo(path); current is not null; current = current.Parent)
        {
            if (current.Parent is null) break; // Drive/share root is checked by the write probe.
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Reparse point in benchmark path: {current.FullName}");
        }
    }

    public static void Probe(string root)
    {
        string volume = Path.GetPathRoot(root)!;
        if (!File.GetAttributes(volume).HasFlag(FileAttributes.Directory))
            throw new IOException($"Benchmark volume is not a directory: {volume}");
        CheckAncestors(root);
        Directory.CreateDirectory(root);
        string probe = Path.Combine(root, $".copybench-{Guid.NewGuid():N}");
        using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 4096, FileOptions.DeleteOnClose);
        stream.WriteByte(1);
        stream.Position = 0;
        if (stream.ReadByte() != 1) throw new IOException($"Read/write probe failed: {root}");
    }

    public static void DeleteTrial(string root, string batch, Guid id)
    {
        string parent = Path.Combine(root, batch);
        string path = Path.Combine(parent, id.ToString("N"));
        if (!Within(root, path) || !Guid.TryParseExact(batch, "N", out _) ||
            Path.GetDirectoryName(path) != parent)
            throw new IOException($"Unsafe trial path: {path}");
        CheckAncestors(path);
        if (!Directory.Exists(path)) return;
        DeleteChildren(path);
    }

    private static void DeleteChildren(string path)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(entry);
                else DeleteChildren(entry);
            }
            else
            {
                if (attributes.HasFlag(FileAttributes.ReadOnly) && !attributes.HasFlag(FileAttributes.ReparsePoint))
                    File.SetAttributes(entry, attributes & ~FileAttributes.ReadOnly);
                File.Delete(entry);
            }
        }
        Directory.Delete(path);
    }
}
