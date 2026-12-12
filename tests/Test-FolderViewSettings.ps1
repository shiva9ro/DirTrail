$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/FolderViewSettings.cs') -Raw
$pathsSource = Get-Content (Join-Path $PSScriptRoot '../Services/AppDataPaths.cs') -Raw
$pathsType = $pathsSource.Substring($pathsSource.IndexOf('internal static class AppDataPaths'))
$source += "`n" + $pathsType
$checks = @'
public static class FolderViewSettingsChecks
{
    public static async Task Run(string root)
    {
        string file = Path.Combine(root, "views.json");
        var store = new FolderViewSettingsStore(file);
        var left = await store.LoadAsync(@"C:\Photos");
        var right = await store.LoadAsync(@"c:\photos\");
        if (left != new FolderViewSettings()) throw new Exception("Default failed");
        left = new FolderViewSettings(3, "Created", true, true, true, "4,2.6,1.2,1.2,2.6,1.2,1.2", false, "Name,Created,Extension,Attributes");
        await store.SaveAsync(@"C:\Photos", left);
        if (right.ViewMode != 0) throw new Exception("Open pane changed");
        if (await store.LoadAsync(@"c:\PHOTOS\") != left) throw new Exception("Re-entry failed");
        var restarted = new FolderViewSettingsStore(file);
        if (await restarted.LoadAsync(@"C:\Photos") != left) throw new Exception("Restart failed");
        var first = store.SaveAsync(@"C:\Photos", new FolderViewSettings(2));
        var last = store.SaveAsync(@"C:\Photos", new FolderViewSettings(4, "Size", true));
        await Task.WhenAll(first, last);
        if ((await store.LoadAsync(@"C:\Photos")).ViewMode != 4) throw new Exception("Last edit lost");
        await store.SaveAsync(@"\\server\share\deep", new FolderViewSettings(1));
        if ((await store.LoadAsync(@"\\SERVER\share\deep\")).ViewMode != 1) throw new Exception("UNC key failed");
        if ((await store.LoadAsync(@"C:\Other")).ViewMode != 0) throw new Exception("Folder isolation failed");
        if (new FolderViewSettings(99, "bad").Normalize() != new FolderViewSettings()) throw new Exception("Validation failed");
        await File.WriteAllTextAsync(file, "broken JSON");
        try
        {
            await new FolderViewSettingsStore(file).SaveAsync(@"C:\Photos", left);
            throw new Exception("Corrupt file silently overwritten");
        }
        catch (JsonException) { }
        if (await File.ReadAllTextAsync(file) != "broken JSON") throw new Exception("Corrupt file changed");
        if (Directory.GetFiles(root, "*.tmp").Length != 0) throw new Exception("Temporary file leaked");
        Console.WriteLine("PASS: pane snapshot isolation, re-entry/restart, last edit, case/trailing separator, UNC, defaults, validation, corrupt-file preservation.");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-FolderViewTest-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.FolderViewSettingsChecks]::Run($root).GetAwaiter().GetResult()
Write-Output "Harness retained at $root"
