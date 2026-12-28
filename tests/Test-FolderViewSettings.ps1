$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../Services/FolderViewSettings.cs') -Raw
$pathsSource = Get-Content (Join-Path $PSScriptRoot '../Services/AppDataPaths.cs') -Raw
$pathsType = $pathsSource.Substring($pathsSource.IndexOf('internal static class AppDataPaths'))
$source += "`n" + $pathsType
$widthSource = Get-Content (Join-Path $PSScriptRoot '../Services/PaneWidthPolicy.cs') -Raw
$source += "`n" + $widthSource.Substring($widthSource.IndexOf('internal static class PaneWidthPolicy'))
$checks = @'
public static class FolderViewSettingsChecks
{
    private static void CheckWidth(double actual, double expected, string description)
    {
        if (actual != expected) throw new Exception($"{description}: expected {expected}, got {actual}");
    }

    private static void CheckLayoutWidths()
    {
        CheckWidth(PaneWidthPolicy.PreviewLimit(2000, 220, true), 1272, "wide dual-pane preview limit");
        CheckWidth(PaneWidthPolicy.PreviewLimit(2000, 0, true), 1504, "hidden sidebar releases its width and splitter");
        CheckWidth(PaneWidthPolicy.PreviewLimit(2000, 0, false), 1704, "hidden sidebar single-pane preview limit");
        CheckWidth(PaneWidthPolicy.PreviewLimit(2000, 220, false), 1472, "wide single-pane preview limit");
        CheckWidth(PaneWidthPolicy.PreviewLimit(1000, 220, true), 272, "narrow dual-pane preview limit");
        CheckWidth(PaneWidthPolicy.PreviewLimit(600, 220, true), 0, "insufficient preview space");
        CheckWidth(PaneWidthPolicy.RestorePreviewWidth(1200), 1200, "saved width above former cap");
        CheckWidth(PaneWidthPolicy.RestorePreviewWidth(90), 180, "minimum saved width");
        CheckWidth(PaneWidthPolicy.RestorePreviewWidth(double.NaN), 320, "invalid saved width");
        CheckWidth(PaneWidthPolicy.ResizePreview(800, -500, 1272), 1272, "drag beyond former cap, limited by panes");
        CheckWidth(PaneWidthPolicy.ResizePreview(800, 900, 1272), 180, "minimum drag width");
        CheckWidth(PaneWidthPolicy.ListRightPadding(1600, 800, true), 792, "wide details background");
        CheckWidth(PaneWidthPolicy.ListRightPadding(1600, 980, true), 612, "extra visible date column");
        CheckWidth(PaneWidthPolicy.ListRightPadding(500, 800, true), 64, "narrow details background");
        CheckWidth(PaneWidthPolicy.ListRightPadding(1600, 800, false), 64, "other view modes unchanged");
        Console.WriteLine("PASS: adaptive preview width and detail column background policy.");
    }

    public static async Task Run(string root)
    {
        CheckLayoutWidths();
        string file = Path.Combine(root, "views.json");
        var store = new FolderViewSettingsStore(file);
        var left = await store.LoadAsync(@"C:\Photos");
        var right = await store.LoadAsync(@"c:\photos\");
        if (left != new FolderViewSettings() || left.ColumnWidths != "4,1.8,1.2,1") throw new Exception("Default failed");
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
        Task pending;
        using (var reader = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            pending = store.SaveAsync(@"C:\Photos", new FolderViewSettings(3));
            if (await Task.WhenAny(pending, Task.Delay(150)) == pending)
                throw new Exception("Replacement did not wait for the reader to release the file", pending.Exception);
        }
        await pending;
        if ((await new FolderViewSettingsStore(file).LoadAsync(@"C:\Photos")).ViewMode != 3)
            throw new Exception("Retry did not persist the new view after the reader closed");
        using (var reader = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            try
            {
                await store.SaveAsync(@"C:\Photos", new FolderViewSettings(2));
                throw new Exception("Persistent lock silently ignored");
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                ex.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020) or unchecked((int)0x80070021)) { }
        }
        if ((await store.LoadAsync(@"C:\Photos")).ViewMode != 3 ||
            (await new FolderViewSettingsStore(file).LoadAsync(@"C:\Photos")).ViewMode != 3)
            throw new Exception("Failed replacement changed the saved or cached view");
        if (Directory.GetFiles(root, "*.tmp").Length != 0) throw new Exception("Retry temporary file leaked");
        Console.WriteLine("PASS: temporary reader collision recovered; persistent lock failed without losing saved settings.");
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
