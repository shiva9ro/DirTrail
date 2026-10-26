$ErrorActionPreference='Stop'
$sources=@('FileDropPayload.cs','NativeFileClipboard.cs','LegacyMenuCatalog.cs') | ForEach-Object {
    'namespace DirTrail.Services {' + (Get-Content (Join-Path $PSScriptRoot "../Services/$_") -Raw).Replace('namespace DirTrail.Services;','') + '}'
}
$checks=@'
namespace DirTrail.Services {
using System;
using System.Linq;
internal sealed record MenuCandidate(string Id,string Title);
public static class ClipboardDiscoveryChecks {
    public static string Run() {
        var paths = new[] { @"C:\日本語\a.txt", @"\\offline-server\share\large.csv" };
        if (!FileDropPayload.Parse(FileDropPayload.Create(paths)).SequenceEqual(paths)) throw new Exception("File paths roundtrip failed");
        // Invalid owner fails before touching the user's clipboard.
        try { NativeFileClipboard.SetAsync(paths, false, IntPtr.Zero).GetAwaiter().GetResult(); throw new Exception("Missing owner accepted"); }
        catch (ArgumentException) {}
        var result = LegacyMenuCatalog.ReadAsync().GetAwaiter().GetResult();
        if (result.Commands.Any(c => string.IsNullOrWhiteSpace(c.Id) || string.IsNullOrWhiteSpace(c.Title))) throw new Exception("Empty command");
        if (result.Commands.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Commands.Length) throw new Exception("Duplicate commands");
        return $"passed: commands={result.Commands.Length} dynamic={result.DynamicExtensions.Length} skipped={result.Skipped}";
    }
}
}
'@
Add-Type -TypeDefinition (($sources -join "`n") + $checks) -CompilerOptions '/nullable:enable'
[DirTrail.Services.ClipboardDiscoveryChecks]::Run()
