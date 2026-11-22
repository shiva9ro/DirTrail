#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateRange(2, 100)][int]$Rounds = 6,
    [string]$Query = 'DIRTRAIL_BENCH_TARGET_2026'
)

$ErrorActionPreference = 'Stop'
if ($Rounds % 2) { throw 'Use an even number of rounds.' }

$repo = Split-Path $PSScriptRoot -Parent
$compare = Join-Path $PSScriptRoot 'Compare-OfficeSearchWorkers.ps1'
$worker = Join-Path $repo 'artifacts/office-worker-queued-check/output/FullTextChecks.exe'
if (!(Test-Path -LiteralPath $worker -PathType Leaf)) {
    throw "Queued Office worker benchmark executable is missing: $worker"
}

$runId = (Get-Date).ToString('yyyyMMdd-HHmmss-fff')
$outputDir = Join-Path $repo "artifacts/office-unc-$runId"
New-Item -ItemType Directory -Path $outputDir | Out-Null

$targets = @(
    @{ Name = '253-share'; Root = '\\192.168.1.253\share\DirTrail_Benchmark' }
    @{ Name = '254-data'; Root = '\\192.168.1.254\data\DirTrail_Benchmark' }
)
$failed = @()
foreach ($target in $targets) {
    $metrics = Join-Path $outputDir "$($target.Name).jsonl"
    $options = @{
        BenchmarkRoot = $target.Root
        Rounds = $Rounds
        Query = $Query
        WorkerExe = $worker
        MetricsPath = $metrics
    }
    Write-Host ""
    Write-Host "=== $($target.Root) ==="
    try {
        & $compare @options
        Write-Host "Metrics: $metrics"
    }
    catch {
        $failed += $target.Root
        Write-Warning "$($target.Root) - $($_.Exception.Message)"
    }
}
if ($failed.Count) { throw "Comparison failed for: $($failed -join ', ')" }
