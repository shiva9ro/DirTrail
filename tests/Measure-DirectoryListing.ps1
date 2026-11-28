param(
    [Parameter(Mandatory)][string]$Path,
    [ValidateRange(1, 30)][int]$Iterations = 5
)
$ErrorActionPreference = 'Stop'
# Read-only. Measures enumeration/model creation, not rendering or Explorer performance.
$sources = 'Models/FileItem.cs','Services/NetworkShares.cs','Services/FileSystemService.cs' | ForEach-Object {
    $text = Get-Content (Join-Path $PSScriptRoot "../$_") -Raw
    $ns = [regex]::Match($text, 'namespace ([\w.]+);')
    'namespace ' + $ns.Groups[1].Value + ' {' + $text.Replace($ns.Value, '') + '}'
}
$probe = @'
namespace DirTrail.Services {
public static class ListingProbe {
    public static int Run(string path) => System.Linq.Enumerable.Count(new FileSystemService().GetEntries(path));
} }
'@
Add-Type -TypeDefinition ("#nullable enable`n" + ($sources -join "`n") + $probe)
$resolved = [IO.Path]::GetFullPath($Path)
for ($i = 1; $i -le $Iterations; $i++) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $count = [DirTrail.Services.ListingProbe]::Run($resolved)
    $timer.Stop()
    [pscustomobject]@{ Path=$resolved; Run=$i; Items=$count; ElapsedMs=[math]::Round($timer.Elapsed.TotalMilliseconds, 1); Phase= $(if($i -eq 1){'First (cache state unknown)'}else{'Repeated'}) }
}
