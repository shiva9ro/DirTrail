#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$BenchmarkRoot,
    [ValidateRange(2, 100)][int]$Rounds = 6,
    [string]$Query = 'DIRTRAIL_BENCH_TARGET_2026'
)

$ErrorActionPreference = 'Stop'
if ($Rounds % 2) { throw 'Use an even number of rounds.' }
foreach ($root in $BenchmarkRoot) {
    if ($root -notmatch '^\\\\[^\\]+\\[^\\]+' -or !(Test-Path -LiteralPath $root -PathType Container)) {
        throw "Specify an accessible UNC benchmark directory: $root"
    }
}

$repo = Split-Path $PSScriptRoot -Parent
$compare = Join-Path $PSScriptRoot 'Compare-OfficeSearchWorkers.ps1'
$worker = Join-Path $repo 'artifacts/office-worker-queued-check/output/FullTextChecks.exe'
if (!(Test-Path -LiteralPath $worker -PathType Leaf)) {
    throw "Queued Office worker benchmark executable is missing: $worker"
}

$runId = (Get-Date).ToString('yyyyMMdd-HHmmss-fff')
$outputDir = Join-Path $repo "artifacts/office-unc-$runId"
New-Item -ItemType Directory -Path $outputDir | Out-Null

$failed = @()
$targetNumber = 0
foreach ($root in $BenchmarkRoot) {
    $targetNumber++
    $metrics = Join-Path $outputDir "share-$targetNumber.jsonl"
    $options = @{
        BenchmarkRoot = $root
        Rounds = $Rounds
        Query = $Query
        WorkerExe = $worker
        MetricsPath = $metrics
    }
    Write-Host ""
    Write-Host "=== $root ==="
    try {
        & $compare @options
        Write-Host "Metrics: $metrics"
    }
    catch {
        $failed += $root
        Write-Warning "$root - $($_.Exception.Message)"
    }
}
if ($failed.Count) { throw "Comparison failed for: $($failed -join ', ')" }
