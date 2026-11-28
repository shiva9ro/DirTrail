param([string]$WorkRoot = "$env:USERPROFILE/Downloads")
$ErrorActionPreference = 'Stop'
$files = 'Services/WindowPlacementSettings.cs','Services/AppPreferences.cs','Services/SearchConditions.cs','Services/NetworkLocation.cs','Services/PdfSearchWorkers.cs','Services/PdfSearchProtocol.cs','Services/ContextMenuLayout.cs','Services/DirectoryWork.cs','Services/FileSearch.cs','Services/FileSearch.Coordinator.cs','Services/SearchProcess.cs','Services/SearchTools.cs','Models/FileItem.cs'
$source = ($files | ForEach-Object {
    $s = Get-Content (Join-Path $PSScriptRoot "../$_") -Raw
    $m = [regex]::Match($s, 'namespace ([\w.]+);')
    'namespace ' + $m.Groups[1].Value + ' {' + $s.Remove($m.Index,$m.Length) + '}'
}) -join "`n"
$checks = @'
public static class StartupSearchChecks
{
    public static async Task Run(string root, string rg)
    {
        Directory.CreateDirectory(root);
        string settings = Path.Combine(root, "settings.json");
        var store = new AppPreferencesStore(settings);
        var prefs = await store.LoadAsync();
        if (!prefs.RestoreSession) throw new Exception("Defaults failed");
        if (!prefs.LocalSearchRecursive || prefs.NetworkSearchRecursive || prefs.LocalSearchContents || prefs.NetworkSearchContents)
            throw new Exception("Search defaults failed");
        if (!NetworkLocation.IsNetwork(@"\\server\share") || !NetworkLocation.IsNetwork(@"\\?\UNC\server\share"))
            throw new Exception("UNC classification failed");
        if (NetworkLocation.IsNetwork(@"C:\Work") || NetworkLocation.IsNetwork(@"\\?\C:\Work")
            || NetworkLocation.IsNetwork(@"\\.\C:\Work") || NetworkLocation.IsNetwork(@"C:Work"))
            throw new Exception("Local path classification failed");
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Network))
            if (!NetworkLocation.IsNetwork(drive.Name) || !NetworkLocation.IsNetwork(@"\\?\" + drive.Name))
                throw new Exception("Mapped network drive classification failed");
        prefs = prefs with { LocalSearchContents = true, NetworkSearchRecursive = true };
        prefs = prefs with { LastLeft = @"C:\left", LastRight = @"\\server\share", LeftActive = false,
            LeftStart = @"C:\fixed-left", RightStart = @"C:\fixed-right", RipgrepPath = rg };
        await store.SaveAsync(prefs);
        if (System.Text.Json.JsonSerializer.Serialize(await store.LoadAsync()) != System.Text.Json.JsonSerializer.Serialize(prefs) || prefs.StartPath(false) != @"\\server\share") throw new Exception("Session roundtrip failed");
        if ((prefs with { RestoreSession = false }).StartPath(true) != @"C:\fixed-left") throw new Exception("Fixed startup failed");
        await Task.WhenAll(store.SaveAsync(prefs with { LastLeft = "first" }), store.SaveAsync(prefs with { LastLeft = "last" }));
        if ((await store.LoadAsync()).LastLeft != "last") throw new Exception("Save ordering failed");
        string fixture = Path.Combine(root, "search space 日本語");
        Directory.CreateDirectory(Path.Combine(fixture, "nested"));
        await File.WriteAllTextAsync(Path.Combine(fixture, "日本語.txt"), "literal --needle [a] 日本語");
        await File.WriteAllTextAsync(Path.Combine(fixture, "nested", "needle.txt"), "other content");
        if (!FileSearch.MatchesLocation(@"C:\projects\DirTrail", "dtr proj") || FileSearch.MatchesLocation("abc", "zz"))
            throw new Exception("Fuzzy matching failed");
        var names = await FileSearch.NamesAsync(fixture, "NEEDLE", CancellationToken.None);
        if (names.Results.Count != 1 || !names.Results[0].Path.EndsWith("needle.txt")) throw new Exception("Recursive name search failed");
        if ((await FileSearch.NamesAsync(fixture, "needle", CancellationToken.None, false)).Results.Count != 0)
            throw new Exception("Nonrecursive name search failed");
        if ((await FileSearch.ContentsAsync(rg, fixture, "other content", CancellationToken.None, false)).Results.Count != 0)
            throw new Exception("Nonrecursive content search failed");
        var merged = await FileSearch.SearchAsync(rg, fixture, "needle", true, true, CancellationToken.None);
        if (merged.Results.Count != 2) throw new Exception("Name/content union failed");
        merged = await FileSearch.SearchAsync(rg, fixture, "日本語", true, true, CancellationToken.None);
        if (merged.Results.Count != 1) throw new Exception("Name/content deduplication failed");
        string csv = Path.Combine(fixture, "large.csv");
        await File.WriteAllTextAsync(csv, new string('a', 17 * 1024 * 1024) + "\nlargecsvmarker");
        if ((await FileSearch.ContentsAsync(rg, fixture, "largecsvmarker", CancellationToken.None, false)).Results.Count != 1)
            throw new Exception("Large CSV excluded");
        var content = await FileSearch.ContentsAsync(rg, fixture, "--needle [a] 日本語", CancellationToken.None);
        if (content.Results.Count != 1 || !content.Results[0].Path.EndsWith("日本語.txt")) throw new Exception("Literal/Unicode search failed");
        if ((await FileSearch.ContentsAsync(rg, fixture, "no match here", CancellationToken.None)).Results.Count != 0)
            throw new Exception("No-match exit failed");
        await File.WriteAllTextAsync(Path.Combine(fixture, ".hidden.txt"), "excludedneedle");
        await File.WriteAllBytesAsync(Path.Combine(fixture, "binary.dat"), new byte[] { 0, 101, 120, 99, 108, 117, 100, 101, 100, 110, 101, 101, 100, 108, 101 });
        await File.WriteAllTextAsync(Path.Combine(fixture, ".ignore"), "ignored.txt\n");
        await File.WriteAllTextAsync(Path.Combine(fixture, "ignored.txt"), "excludedneedle");
        if ((await FileSearch.ContentsAsync(rg, fixture, "excludedneedle", CancellationToken.None)).Results.Count != 2)
            throw new Exception("Hidden/ignored files included; binary excluded");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await FileSearch.NamesAsync(fixture, "x", cancelled.Token); throw new Exception("Name cancellation failed"); }
        catch (OperationCanceledException) { }
        try { await FileSearch.ContentsAsync(rg, fixture, "x", cancelled.Token); throw new Exception("Content cancellation failed"); }
        catch (OperationCanceledException) { }
        for (int i = 0; i < 1005; i++) await File.WriteAllTextAsync(Path.Combine(fixture, $"cap{i}.txt"), "capneedle");
        var cap = await FileSearch.NamesAsync(fixture, "cap", CancellationToken.None);
        if (!cap.Limited || cap.Results.Count != FileSearch.Limit) throw new Exception("Name cap failed");
        cap = await FileSearch.ContentsAsync(rg, fixture, "capneedle", CancellationToken.None);
        if (!cap.Limited || cap.Results.Count != FileSearch.Limit) throw new Exception("Content cap failed");
        string slow = Path.Combine(root, "cancel");
        Directory.CreateDirectory(slow);
        for (int i = 0; i < 8; i++) await File.WriteAllTextAsync(Path.Combine(slow, $"large{i}.txt"), new string('a', 8 * 1024 * 1024));
        using var activeCancellation = new CancellationTokenSource();
        var activeSearch = FileSearch.ContentsAsync(rg, slow, "never-found", activeCancellation.Token);
        activeCancellation.Cancel();
        try { await activeSearch; throw new Exception("Active process cancellation failed"); }
        catch (OperationCanceledException) { }
        await File.WriteAllTextAsync(settings, "broken JSON");
        try { await store.LoadAsync(); throw new Exception("Corrupt settings accepted"); } catch (System.Text.Json.JsonException) { }
        Console.WriteLine("PASS: session/fixed startup, ordered persistence, fuzzy locations, recursive names, literal Unicode content, no matches, cancellation, 1000-result limits, corrupt settings.");
    }
}
'@
$testNamespace = "namespace DirTrail.Services { using System; using System.IO; using System.Linq; using System.Threading; using System.Threading.Tasks; internal static class AppLog { public static bool DetailedLogging => false; public static void Write(string category,string message) {} } " + $checks + "}"
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $testNamespace)
$root = Join-Path $WorkRoot ('DirTrail-StartupSearchTest-' + [Guid]::NewGuid().ToString('N'))
$rgPath = (Get-Command rg.exe -ErrorAction Stop).Source
$null = [DirTrail.Services.StartupSearchChecks]::Run($root, $rgPath).GetAwaiter().GetResult()
Write-Output "Harness retained at $root"
