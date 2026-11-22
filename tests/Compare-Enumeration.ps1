# Run from PowerShell 7. No app build, GUI automation, or cache clearing.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Root,
    [string]$Ripgrep = 'rg.exe',
    [string]$Query = '個人情報',
    [string]$OutputDirectory = '',
    [ValidateRange(1,32)][int]$Threads = 4,
    [ValidateRange(1,100)][int]$Repeats = 8,
    [ValidateRange(5,3600)][int]$TimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Windows / PowerShell 7 is required.' }
$rootPath = (Resolve-Path -LiteralPath $Root).Path
$rgPath = (Get-Command $Ripgrep -CommandType Application -ErrorAction Stop).Source
function Test-InSearchRoot([string]$Path) {
    $relative = [IO.Path]::GetRelativePath($rootPath, [IO.Path]::GetFullPath($Path))
    return -not ([IO.Path]::IsPathRooted($relative) -or $relative -eq '..' -or $relative.StartsWith('..\') -or $relative.StartsWith('../'))
}
# Never write result files into the tree being measured (including Downloads itself).
$bases = if ($OutputDirectory) { @([IO.Path]::GetFullPath($OutputDirectory)) } else {
    @((Join-Path $env:USERPROFILE 'Downloads'), [IO.Path]::GetTempPath())
}
$base = $bases | Where-Object { -not (Test-InSearchRoot $_) } | Select-Object -First 1
if (-not $base) { throw 'Specify -OutputDirectory outside the searched tree (another drive if necessary).' }
$output = Join-Path $base ('DirTrail-Enumeration-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($output)
Write-Host "Results will be saved outside the search root: $output"

$project = Join-Path $PSScriptRoot 'EnumerationBench/EnumerationBench.csproj'
& dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Benchmark build failed.' }
$dll = Join-Path $PSScriptRoot 'EnumerationBench/bin/Release/net11.0-windows/EnumerationBench.dll'

function Get-PeArchitecture([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($stream)
    try {
        $stream.Position = 60; $offset = $reader.ReadInt32()
        $stream.Position = $offset + 4
        switch ($reader.ReadUInt16()) { 0xAA64 {'Arm64'} 0x8664 {'X64'} 0x014c {'X86'} default {'Unknown'} }
    } finally { $reader.Dispose() }
}
$rgArchitecture = Get-PeArchitecture $rgPath
$rgVersion = & $rgPath --version | Out-String
if ($LASTEXITCODE -ne 0) { throw 'rg --version failed.' }
@{
    Root = $rootPath; Query = $Query; Threads = $Threads; Repeats = $Repeats
    Ripgrep = $rgPath; RipgrepArchitecture = $rgArchitecture; RipgrepVersion = $rgVersion.Trim()
    StartedUtc = [DateTime]::UtcNow.ToString('o'); OS = [Environment]::OSVersion.VersionString
    Note = 'No cache clearing. Round 0 is first-uncontrolled, not cold. Each sample uses a new process.'
} | ConvertTo-Json | Set-Content (Join-Path $output 'environment.json') -Encoding utf8
$results = [Collections.Generic.List[object]]::new()
$modes = @('net-serial','net-parallel','rg-serial','rg-parallel')
# Rotate a randomized initial order so no method always runs first.
$random = [Random]::new(7319)
$modes = @($modes | Sort-Object { $random.Next() })
for ($round = 0; $round -le $Repeats; $round++) {
    for ($position = 0; $position -lt 4; $position++) {
        $mode = $modes[($round + $position) % 4]
        $start = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application).Source)
        $start.UseShellExecute = $false; $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
        foreach ($arg in @($dll,$rootPath,$mode,$rgPath,$Query,"$Threads")) { $start.ArgumentList.Add($arg) }
        $process = [Diagnostics.Process]::new(); $process.StartInfo = $start
        $record = [ordered]@{ Round=$round; Phase=$(if($round -eq 0){'first-uncontrolled'}else{'repeat'}); Position=$position; Mode=$mode; Outcome='Failed'; ProcessMs=$null }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        try {
            if (-not $process.Start()) { throw 'Could not start sample.' }
            $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
            if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
                $process.Kill($true); $process.WaitForExit(); $record.Outcome = 'Timeout'
            }
            $record.ProcessMs = $clock.Elapsed.TotalMilliseconds
            $text = $stdout.GetAwaiter().GetResult(); $errorText = $stderr.GetAwaiter().GetResult()
            if ($record.Outcome -ne 'Timeout' -and $process.ExitCode -eq 0) {
                $sample = $text | ConvertFrom-Json
                foreach ($property in $sample.PSObject.Properties) { $record[$property.Name] = $property.Value }
                $record.Outcome = if ($sample.Architecture -eq $rgArchitecture) { 'Passed' } else { 'ArchitectureMismatch' }
            }
            if ($record.Outcome -ne 'Passed') {
                ($text + "`n" + $errorText) | Set-Content (Join-Path $output "$round-$mode.log") -Encoding utf8
            }
        } finally { $process.Dispose() }
        $results.Add([pscustomobject]$record)
        $results | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'raw.json') -Encoding utf8
        Write-Host ("{0}/{1} {2}: {3}" -f $round,$Repeats,$mode,$record.Outcome)
    }
}
# Compare sets across all successful rounds, not just counts. Changing datasets invalidate the comparison.
$passed = @($results | Where-Object Outcome -eq Passed)
$signatures = @($passed | ForEach-Object { "$($_.Files):$($_.Folders):$($_.FileHits):$($_.FolderHits):$($_.FileHash):$($_.FolderHash)" } | Sort-Object -Unique)
if ($signatures.Count -gt 1) {
    foreach ($row in $passed) { $row.Outcome = 'ResultMismatch' }
    Write-Warning 'Returned path sets or hit counts differ. Timing comparison is invalid; check links, exclusions, or concurrent file changes.'
}
$columns = 'Round','Phase','Position','Mode','Outcome','Architecture','Files','Folders','FileHits','FolderHits','FirstFileMs','EnumerationMs','TotalMs','ProcessMs','FileHash','FolderHash'
$results | Select-Object $columns | Export-Csv (Join-Path $output 'raw.csv') -NoTypeInformation -Encoding utf8
$results | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'raw.json') -Encoding utf8
function Median($Values) {
    $sorted = @($Values | Sort-Object); $n = $sorted.Count
    if ($n % 2) { return $sorted[[int][Math]::Floor($n/2)] }
    return ($sorted[$n/2-1] + $sorted[$n/2]) / 2
}
$summary = @($results | Where-Object { $_.Outcome -eq 'Passed' -and $_.Phase -eq 'repeat' } | Group-Object Mode | ForEach-Object {
    [pscustomobject]@{
        Mode=$_.Name; Samples=$_.Count
        EnumerationMedianMs=[Math]::Round((Median $_.Group.EnumerationMs),2)
        WithFolderNamesMedianMs=[Math]::Round((Median $_.Group.TotalMs),2)
        ProcessMedianMs=[Math]::Round((Median $_.Group.ProcessMs),2)
        Files=$_.Group[0].Files; Folders=$_.Group[0].Folders
    }
})
$summary | Export-Csv (Join-Path $output 'summary.csv') -NoTypeInformation -Encoding utf8
$summary | Format-Table -AutoSize
Write-Host "Results: $output"
if (@($results | Where-Object Outcome -ne Passed).Count) { Write-Warning 'Some trials failed or are incomparable. Do not rank methods from incomplete results.'; exit 1 }
