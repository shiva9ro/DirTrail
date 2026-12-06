$ErrorActionPreference = 'Stop'
$source = Get-Content "$PSScriptRoot/../Services/HistoryCleanup.cs" -Raw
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
        Console.WriteLine("PASS: existing/missing folders, unavailable roots, descendant boundaries.");
    }
}
'@
Add-Type -TypeDefinition ($source + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-HistoryCleanup-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.HistoryCleanupChecks]::Run($root)
"Fixture: $root"
