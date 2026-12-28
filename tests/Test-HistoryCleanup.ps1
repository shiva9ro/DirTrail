$ErrorActionPreference = 'Stop'
$source = Get-Content "$PSScriptRoot/../Services/HistoryCleanup.cs" -Raw
$directoryWork = (Get-Content "$PSScriptRoot/../Services/DirectoryWork.cs" -Raw) -replace '(?m)^using .*;\s*|^namespace DirTrail\.Services;\s*', ''
$checks = @'
public static class HistoryCleanupChecks
{
    public static void Run(string root)
    {
        Directory.CreateDirectory(root);
        string folder = Path.Combine(root, "existing");
        Directory.CreateDirectory(folder);
        if (HistoryCleanup.IsMissing(folder)) throw new Exception("Existing folder considered missing");
        if (!HistoryCleanup.IsMissing(Path.Combine(root, "missing", "child"))) throw new Exception("Missing child not detected");
        if (!HistoryCleanup.IsWithin(@"C:\old\child", @"c:\OLD") || HistoryCleanup.IsWithin(@"C:\old2", @"C:\old"))
            throw new Exception("Prefix boundary failure");
        if (!HistoryCleanup.IsWithin(@"\\server\share\child", @"\\server\share")) throw new Exception("UNC boundary failure");
        bool unavailable = false;
        try { HistoryCleanup.IsMissing(@"?:\missing"); } catch { unavailable = true; }
        if (!unavailable) throw new Exception("Invalid root accepted as missing history");
        string missing = Path.Combine(root, "missing");
        var result = HistoryCleanup.ScanAsync(new[] { folder, missing, @"?:\missing" }, CancellationToken.None).GetAwaiter().GetResult();
        if (!result.MissingPaths.SequenceEqual(new[] { missing }) || result.Progress.Checked != 3 || result.Progress.Unknown != 1)
            throw new Exception("Scan did not distinguish missing and unavailable locations");
        using var stop = new CancellationTokenSource();
        var partial = HistoryCleanup.ScanAsync(new[] { missing, folder }, stop.Token,
            progress => { if (progress.Checked == 1) stop.Cancel(); }).GetAwaiter().GetResult();
        if (partial.Progress.Checked != 1 || !partial.MissingPaths.SequenceEqual(new[] { missing }))
            throw new Exception("Cancellation did not retain the checked candidates");
        var limited = HistoryCleanup.ScanAsync(Enumerable.Repeat(@"?:\missing", 1001).ToArray(), CancellationToken.None).GetAwaiter().GetResult();
        if (limited.Progress.Checked != 1000 || limited.Progress.Total != 1001 || limited.Progress.Unknown != 1000 || limited.MissingPaths.Length != 0)
            throw new Exception("Scan limit or unavailable root handling changed");
        Console.WriteLine("PASS: existing/missing folders, unavailable roots, descendant boundaries, shared scan, cancellation and scan limit.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + "`n" + $directoryWork + "`n" + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-HistoryCleanup-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.HistoryCleanupChecks]::Run($root)
"Fixture: $root"
