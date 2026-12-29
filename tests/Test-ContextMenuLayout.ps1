$ErrorActionPreference = 'Stop'
$sources = @('ContextMenuLayout.cs','WindowPlacementSettings.cs','AppPreferences.cs','SearchConditions.cs' | ForEach-Object { Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw })
$searchSource = Get-Content -LiteralPath "$PSScriptRoot/../Services/FileSearch.Coordinator.cs" -Raw
$sources += [regex]::Match($searchSource, '(?ms)^internal enum SearchMode\b.*?(?=^internal static partial class FileSearch\b)').Value
$usings = [regex]::Matches(($sources -join "`n"), '(?m)^using .*;') | ForEach-Object Value | Sort-Object -Unique
$body = ($sources | ForEach-Object { $_ -replace '(?m)^using .*;\r?\n','' -replace 'namespace DirTrail.Services;','' }) -join "`n"
$source = ($usings -join "`n") + "`nnamespace DirTrail.Services;`n" + $body
$checks = @'
public static class MenuChecks
{
    public static void Run()
    {
        var prefs = new AppPreferences { PinnedLegacyVerbs = new[] { "opencontaining", "7-Zip" }, ContextMenuCommands = "delete,copy", HiddenModernCommands = "11111111-1111-1111-1111-111111111111", ModernCommandOrder = "22222222-2222-2222-2222-222222222222" };
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppPreferences>(System.Text.Json.JsonSerializer.Serialize(prefs));
        if (restored is null || restored.ContextMenuCommands != prefs.ContextMenuCommands ||
            restored.HiddenModernCommands != prefs.HiddenModernCommands || restored.ModernCommandOrder != prefs.ModernCommandOrder ||
            !System.Linq.Enumerable.SequenceEqual(restored.PinnedLegacyVerbs, prefs.PinnedLegacyVerbs))
            throw new Exception("Menu persistence failed");
        var defaultOrder = ContextMenuLayout.Parse(null);
        foreach (string verb in new[] { "DELETE", "Rename", "cut", "paste", "copy", "copyaspath", "properties", "format", "eject", "" })
            if (ContextMenuLayout.IsSidebarExtension(verb)) throw new Exception($"Standard sidebar action leaked: {verb}");
        foreach (string verb in new[] { "SevenZipCompressToZip", "OpenFileLocation", "session-command:42" })
            if (!ContextMenuLayout.IsSidebarExtension(verb)) throw new Exception($"Shell extension lost: {verb}");
        if (defaultOrder.Length != 15 || !defaultOrder.Take(2).SequenceEqual(new[] { "open", "open-with" }))
            throw new Exception("Default menu must place Open with after Open");
        if (ContextMenuLayout.Parse("").Length != 0) throw new Exception("Empty selection ignored");
        if (string.Join(",", ContextMenuLayout.Parse("delete,unknown,copy,delete")) != "delete,copy") throw new Exception("Order or validation failed");
        foreach (var entry in ContextMenuLayout.Commands)
            if (ContextMenuLayout.IdForLabel(entry.Label) != entry.Id) throw new Exception("Label mapping failed");
        if (ContextMenuLayout.IdForLabel("Windowsの旧メニュー") != null) throw new Exception("Shell menu captured");
        foreach (string verb in new[] { "COPY", "delete", "properties", "copyaspath", "session-command:42", "" })
            if (ContextMenuLayout.CanPinLegacyCommand(verb)) throw new Exception($"Unexpected pin candidate: {verb}");
        if (!ContextMenuLayout.CanPinLegacyCommand("SevenZipCompressToZip") ||
            ContextMenuLayout.LegacyPinLabelKey("sevenZIPcompressTOzip") != "LegacyPin7ZipToZip" ||
            !ContextMenuLayout.CanPinLegacyCommand("OpenFileLocation"))
            throw new Exception("Known Shell operations failed pin discovery");
        var oldSettings = System.Text.Json.JsonSerializer.Deserialize<AppPreferences>(
            """{"PinnedLegacyVerbs":["SevenZipCompressToZip"]}""")!;
        if (!oldSettings.PinnedLegacyVerbs.SequenceEqual(new[] { "SevenZipCompressToZip" }) || oldSettings.PinnedLegacyLabels.Count != 0)
            throw new Exception("Old pins could not be read");
        oldSettings.PinnedLegacyLabels["SevenZipCompressToZip"] = "Personal ZIP action";
        var updated = System.Text.Json.JsonSerializer.Deserialize<AppPreferences>(
            System.Text.Json.JsonSerializer.Serialize(oldSettings))!;
        if (updated.PinnedLegacyLabels["SevenZipCompressToZip"] != "Personal ZIP action")
            throw new Exception("A user-defined title was not saved");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.MenuChecks]::Run()
[xml]$xaml = Get-Content (Join-Path $PSScriptRoot '../Views/FilePane.xaml') -Raw
$ns = 'http://schemas.microsoft.com/winfx/2006/xaml'
$warning = @($xaml.SelectNodes("//*[local-name()='InfoBar']") | Where-Object { $_.GetAttribute('Name', $ns) -eq 'LocationWarningBanner' })
$errorBar = @($xaml.SelectNodes("//*[local-name()='InfoBar']") | Where-Object { $_.GetAttribute('Name', $ns) -eq 'OperationFailureBanner' })
if ($warning.Count -ne 1 -or $warning[0].GetAttribute('IsOpen') -ne 'False' -or $warning[0].GetAttribute('Severity') -ne 'Warning' -or $warning[0].GetAttribute('IsClosable') -ne 'False') { throw 'Location warning must start closed, and stay until recovery' }
if ($errorBar.Count -ne 1 -or $errorBar[0].GetAttribute('Severity') -ne 'Error' -or $warning[0].ParentNode -ne $errorBar[0].ParentNode -or $warning[0].ParentNode.GetAttribute('Grid.Row') -ne '3') { throw 'Warning and operation failure must share the upper notification area' }
if ($warning[0].GetAttribute('Load', $ns) -ne 'False' -or $errorBar[0].GetAttribute('Load', $ns) -ne 'False') { throw 'Both notification banners must be deferred until first use' }
$button = @($warning[0].SelectNodes(".//*[local-name()='Button']") | Where-Object { $_.GetAttribute('Name', $ns) -eq 'LocationRetryButton' })
if ($button.Count -ne 1 -or $button[0].GetAttribute('Click') -ne 'LocationRetry_Click') { throw 'Location warning must offer retry' }
'PASS: defaults, hidden items, order, duplicate/unknown IDs, shell separation, upper warning and retry'
