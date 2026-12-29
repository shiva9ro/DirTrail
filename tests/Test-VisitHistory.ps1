$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/VisitHistory.cs') -Raw
$checks = @'
public static class VisitHistoryChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static IEnumerable<HistoryBranch> Flatten(IEnumerable<HistoryBranch> roots) => roots.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "history.json");
        var store = new VisitHistory(file);
        await store.LoadAsync();
        await store.TrimAsync();
        Check(!File.Exists(file), "Empty unchanged history must not create a file");
        const string a = @"\\server\share\部門\総務\2026\案件A\資料";
        const string b = @"\\server\share\部門\総務\2026\案件A\提出用";
        const string c = @"\\server\share\部門\総務\2026\案件B\見積";
        await Task.WhenAll(store.RecordAsync(a), store.RecordAsync(b), store.RecordAsync(c));
        var tree = VisitHistory.Build(store.Visits);
        Check(tree.Count == 1 && tree[0].Path == @"\\server\share\部門\総務\2026", "Common UNC ancestor compression failed");
        Check(tree[0].Children.Count == 2, "Branch point was compressed away");
        Check(Flatten(tree).Any(n => n.Name == @"案件B\見積" && n.Path == c), "Single-child chain lost destination");
        Check(Flatten(tree).Count(n => n.Visit != null) == 3, "Visit missing");
        string parent = @"\\server\share\部門\総務";
        await store.RecordAsync(parent);
        tree = VisitHistory.Build(store.Visits);
        Check(tree[0].Path == parent && tree[0].Visit != null, "Visited ancestor must remain its own row");
        Check(Flatten(tree).Any(n => n.Path == a), "Deep destination disappeared");
        var filtered = VisitHistory.Build(store.Visits, "案件A 資料");
        Check(Flatten(filtered).Any(n => n.Path == a) && !Flatten(filtered).Any(n => n.Path == b || n.Path == c), "Full-path token search failed");
        await store.RecordAsync(a.ToUpperInvariant() + "\\");
        Check(store.Visits.Count == 4 && store.Visits.First().Count == 2, "Case/trailing separator deduplication failed");
        await store.SetExpandedAsync(parent, false);
        var reloaded = new VisitHistory(file);
        await reloaded.LoadAsync();
        Check(reloaded.Visits.Count == 4 && !reloaded.IsExpanded(parent), "Persistence/expansion restore failed");
        File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var beforeTrim = File.GetLastWriteTimeUtc(file);
        await reloaded.TrimAsync();
        Check(File.GetLastWriteTimeUtc(file) == beforeTrim, "Unchanged history was rewritten");
        await reloaded.SetExpansionsAsync(new Dictionary<string, bool> { [parent] = true, [a] = false });
        Check(reloaded.IsExpanded(parent) && !reloaded.IsExpanded(a), "Batch expansion state failed");
        await reloaded.RemoveAsync(parent);
        Check(!reloaded.Visits.Any(v => v.Path == parent) && reloaded.Visits.Count == 3, "Removing parent removed descendants");
        Check(Flatten(VisitHistory.Build(reloaded.Visits)).Any(n => string.Equals(n.Path, a, StringComparison.OrdinalIgnoreCase)), "Deleting visit lost child");
        await reloaded.RecordAsync(@"C:\");
        await reloaded.RecordAsync(@"C:\deep\one\two\three\four\five\leaf");
        await reloaded.RecordAsync(@"\\other\share");
        tree = VisitHistory.Build(reloaded.Visits);
        Check(tree.Count == 3, "Drive/UNC roots merged");
        Check(Flatten(tree).Any(n => n.Path.EndsWith(@"five\leaf")), "Fixed-depth truncation detected");
        var persisted = JsonSerializer.Deserialize<VisitHistory.Document>(await File.ReadAllTextAsync(file))!;
        Check(persisted.Visits.Count == 6, "Atomic saved JSON incomplete");
        Check(Directory.GetFiles(directory, "*.tmp").Length == 0, "Temporary file leaked");
        string corrupt = Path.Combine(directory, "corrupt.json");
        await File.WriteAllTextAsync(corrupt, "invalid-json");
        bool rejected = false;
        try { await new VisitHistory(corrupt).RecordAsync(@"C:\test"); } catch (JsonException) { rejected = true; }
        Check(rejected && await File.ReadAllTextAsync(corrupt) == "invalid-json", "Corrupt settings silently overwritten");
        var many = new VisitHistory.Document { Visits = Enumerable.Range(0, 1005)
            .Select(i => new FolderVisit($@"C:\load\{i}", DateTimeOffset.UtcNow.AddMinutes(i), 1)).ToList() };
        string boundedFile = Path.Combine(directory, "bounded.json");
        await File.WriteAllTextAsync(boundedFile, JsonSerializer.Serialize(many));
        var bounded = new VisitHistory(boundedFile);
        await bounded.LoadAsync();
        await bounded.TrimAsync();
        Check(VisitHistory.Capacity == 100 && bounded.Visits.Count == VisitHistory.Capacity, "Default retention bound missing");
        Check(JsonSerializer.Deserialize<VisitHistory.Document>(await File.ReadAllTextAsync(boundedFile))!.Visits.Count
            == VisitHistory.Capacity, "Retention trimming was not persisted");
        Check(Flatten(VisitHistory.Build(bounded.Visits)).Count(n => n.Visit != null) == 100, "Recent display bound missing");
        string customLimitFile = Path.Combine(directory, "custom-limit.json");
        await File.WriteAllTextAsync(customLimitFile, JsonSerializer.Serialize(many));
        var customLimit = new VisitHistory(customLimitFile) { RetentionLimit = 1000 };
        await customLimit.TrimAsync();
        Check(customLimit.Visits.Count == 1000, "Custom retention limit was not preserved");
        Check(Flatten(VisitHistory.Build(customLimit.Visits)).Count(n => n.Visit != null) == 100, "Custom retention must not change display limit");
        Check(Flatten(VisitHistory.Build(customLimit.Visits, @"load\10")).Any(n => n.Path == @"C:\load\10"), "Search did not include older stored visits");
        await reloaded.RemoveManyAsync(new[] { a, b, @"C:\external-only" });
        Check(!reloaded.Visits.Any(v => v.Path.Equals(a, StringComparison.OrdinalIgnoreCase) || v.Path == b), "Batch removal failed");
        var cleaned = new VisitHistory(file);
        await cleaned.LoadAsync();
        Check(cleaned.IsHidden(a.ToUpperInvariant()) && cleaned.IsHidden(@"C:\external-only"), "External history suppression not persisted");
        Check(cleaned.Visits.Any(v => v.Path == c), "Batch removal changed a sibling");
        await cleaned.RecordAsync(a);
        Check(!cleaned.IsHidden(a) && cleaned.IsHidden(b), "Revisit must restore only the visited location");
        string repairFile = Path.Combine(directory, "repair.json");
        var repair = new VisitHistory.Document { Visits = new() { new FolderVisit(@"C:\repair\", DateTimeOffset.UtcNow, 0) } };
        await File.WriteAllTextAsync(repairFile, JsonSerializer.Serialize(repair));
        await new VisitHistory(repairFile).TrimAsync();
        var repaired = JsonSerializer.Deserialize<VisitHistory.Document>(await File.ReadAllTextAsync(repairFile))!;
        Check(repaired.Visits.Single().Path == @"C:\repair" && repaired.Visits.Single().Count == 1,
            "Startup trim failed to persist normalization repairs");
        repaired.Expansion[@"C:\obsolete"] = false;
        await File.WriteAllTextAsync(repairFile, JsonSerializer.Serialize(repaired));
        await new VisitHistory(repairFile).TrimAsync();
        Check(!JsonSerializer.Deserialize<VisitHistory.Document>(await File.ReadAllTextAsync(repairFile))!.Expansion.ContainsKey(@"C:\obsolete"),
            "Startup trim failed to persist obsolete expansion cleanup");
        Console.WriteLine("PASS: compressed branches, visited ancestors, deep paths, UNC/drive roots, search, deduplication, concurrent writes, persistence, expansion, removal, corruption protection, retention.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-VisitHistoryTest-' + [guid]::NewGuid().ToString('N'))
$null = [DirTrail.Services.VisitHistoryChecks]::Run($root).GetAwaiter().GetResult()
Write-Output "Harness retained at $root"
