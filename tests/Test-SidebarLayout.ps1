$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/SidebarLayout.cs') -Raw
$checks = @'
public static class SidebarLayoutChecks
{
    public static async Task Run(string root)
    {
        string file = Path.Combine(root, "sidebar-layout.json");
        var store = new SidebarLayoutStore(file);
        if (await store.LoadAsync() != new SidebarLayout()) throw new Exception("Default must be half and both open");
        var expected = new SidebarLayout(0.32, true, false);
        await store.SaveAsync(expected);
        if (await new SidebarLayoutStore(file).LoadAsync() != expected) throw new Exception("Layout failed to round-trip");
        await store.SaveAsync(expected with { PlacesCollapsed = false, HistoryCollapsed = true });
        var restored = await store.LoadAsync();
        if (restored.PlacesRatio != 0.32 || restored.PlacesCollapsed || !restored.HistoryCollapsed)
            throw new Exception("Collapsing must preserve split ratio and independent states");
        await store.SaveAsync(new SidebarLayout(double.NaN, true, true));
        restored = await store.LoadAsync();
        if (restored.PlacesRatio != 0.5 || !restored.PlacesCollapsed || !restored.HistoryCollapsed)
            throw new Exception("Invalid ratio/default or both collapsed failed");
        if (new SidebarLayout(-4).Normalize().PlacesRatio != 0.15 || new SidebarLayout(4).Normalize().PlacesRatio != 0.85)
            throw new Exception("Drag bounds failed");
        var first = store.SaveAsync(new SidebarLayout(0.2));
        var last = store.SaveAsync(new SidebarLayout(0.7));
        await Task.WhenAll(first, last);
        if ((await store.LoadAsync()).PlacesRatio != 0.7) throw new Exception("Latest update lost");
        if (Directory.GetFiles(root, "*.tmp").Length != 0) throw new Exception("Temporary files leaked");
        Console.WriteLine("PASS: defaults, ratio/collapse persistence, invalid ratio normalization, bounds, ordered writes, atomic file replacement.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-SidebarLayoutTest-' + [guid]::NewGuid().ToString('N'))
$null = [DirTrail.Services.SidebarLayoutChecks]::Run($root).GetAwaiter().GetResult()
Write-Output "Harness retained at $root"
