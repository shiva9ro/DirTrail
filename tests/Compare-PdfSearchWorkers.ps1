#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$BenchmarkRoot = (Join-Path $env:USERPROFILE 'AppData/Local/DirTrail_Benchmark_20261122_130423'),
    [ValidateRange(2, 100)][int]$Rounds = 12,
    [switch]$Queued,
    [string]$Query = 'DIRTRAIL_BENCH_TARGET_2026'
)

$ErrorActionPreference = 'Stop'
if ($Rounds % 2) { throw 'Use an even number of rounds.' }
$root = (Resolve-Path -LiteralPath $BenchmarkRoot).ProviderPath
$repo = Split-Path $PSScriptRoot -Parent
$runId = (Get-Date).ToString('yyyyMMdd-HHmmss-fff')
$variant = if ($Queued) { 'Queued' } else { 'QueryOnce' }
$work = Join-Path $repo "artifacts/pdf-$variant-$runId"
New-Item -ItemType Directory -Path $work | Out-Null
$build = Join-Path $PSScriptRoot 'Test-FullTextSearch.ps1'

function New-TestRunner([switch]$Candidate) {
    $lines = @(& $build -BuildOnly -PdfQueueBenchmark:($Candidate -and $Queued) -PdfQueryOnceBenchmark:($Candidate -and !$Queued) -WorkRoot $work)
    $lines | Select-Object -SkipLast 1 | ForEach-Object { Write-Host $_ }
    return (Get-Item -LiteralPath $lines[-1]).FullName
}

$baseline = New-TestRunner
$candidate = New-TestRunner -Candidate
$metrics = Join-Path $work 'metrics.jsonl'
Write-Host "PDF only. PerFile = existing protocol. Candidate = $variant."
& (Join-Path $PSScriptRoot 'Compare-OfficeSearchWorkers.ps1') -BenchmarkRoot $root -Rounds $Rounds -Query $Query -BaselineExe $baseline -WorkerExe $candidate -PdfOnly -PdfWorkerLabel $variant -MetricsPath $metrics
Write-Host "Metrics: $metrics"
