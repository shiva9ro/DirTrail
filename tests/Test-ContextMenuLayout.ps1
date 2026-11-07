$ErrorActionPreference = 'Stop'
$sources = 'ContextMenuLayout.cs','WindowPlacementSettings.cs','AppPreferences.cs' | ForEach-Object { Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw }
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
        if (ContextMenuLayout.Parse(null).Length != 14) throw new Exception("Default menu lost commands");
        if (ContextMenuLayout.Parse("").Length != 0) throw new Exception("Empty selection ignored");
        if (string.Join(",", ContextMenuLayout.Parse("delete,unknown,copy,delete")) != "delete,copy") throw new Exception("Order or validation failed");
        foreach (var entry in ContextMenuLayout.Commands)
            if (ContextMenuLayout.IdForLabel(entry.Label) != entry.Id) throw new Exception("Label mapping failed");
        if (ContextMenuLayout.IdForLabel("Windowsの旧メニュー") != null) throw new Exception("Shell menu captured");
    }
}
'@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
[DirTrail.Services.MenuChecks]::Run()
[xml]$xaml = Get-Content (Join-Path $PSScriptRoot '../Views/FilePane.xaml') -Raw
$button = @($xaml.SelectNodes("//*[local-name()='Button']") | Where-Object { $_.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml') -eq 'RestoreNetworkButton' })
if ($button.Count -ne 1 -or $button[0].GetAttribute('Visibility') -ne 'Collapsed' -or $button[0].GetAttribute('Click') -ne 'RestoreNetwork_Click') { throw 'Reconnect button must start hidden and retain its action' }
'PASS: defaults, hidden items, order, duplicate/unknown IDs, shell separation, reconnect hidden default/action'
