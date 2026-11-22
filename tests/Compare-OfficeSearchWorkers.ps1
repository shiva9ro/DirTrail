#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$BenchmarkRoot = (Join-Path $env:USERPROFILE 'AppData/Local/DirTrail_Benchmark_20261122_130423'),
    [ValidateRange(2, 100)][int]$Rounds = 6,
    [string]$Query = 'DIRTRAIL_BENCH_TARGET_2026',
    [string]$BaselineExe,
    [string]$WorkerExe,
    [switch]$PdfOnly,
    [string]$PdfWorkerLabel = 'Queued',
    [string]$MetricsPath
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$benchmarkPath = (Resolve-Path -LiteralPath $BenchmarkRoot).ProviderPath
if (!(Test-Path -LiteralPath $benchmarkPath -PathType Container)) {
    throw "BenchmarkRoot must be a directory: $benchmarkPath"
}
if ($Rounds % 2) { throw 'Use an even number of rounds so each build runs first equally often.' }

function Get-RunnerPath([string]$ExplicitPath, [string]$ArtifactFolder) {
    if ($ExplicitPath) { return (Get-Item -LiteralPath $ExplicitPath).FullName }
    $folder = Join-Path $repo "artifacts/$ArtifactFolder"
    $runner = @(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter 'FullTextChecks.exe')
    if ($runner.Count -ne 1) {
        throw "Expected one FullTextChecks.exe in $folder. Specify the executable path explicitly."
    }
    return $runner[0].FullName
}

$runners = @{
    InProcess = Get-RunnerPath $BaselineExe 'runtime-bench-net11-9bd97e19'
    Worker = Get-RunnerPath $WorkerExe 'office-worker-single-check'
}
if ($runners.InProcess -eq $runners.Worker) { throw 'The comparison requires two different executables.' }

function Invoke-SearchSample([string]$Build, [int]$Round) {
    $exe = $runners[$Build]
    $runnerArgs = @('bench', $benchmarkPath, $Query, 1, 'unused-office', 'unused-pdf', 'fixed-rg4')
    if ($PdfOnly) { $runnerArgs += 'pdf-only' }
    $output = @(& $exe @runnerArgs)
    if ($LASTEXITCODE -ne 0) { throw "$Build exited with code $LASTEXITCODE." }
    $line = @($output | Where-Object { $_ -like 'benchmark repetition=*' })
    if ($line.Count -ne 1 -or
        $line[0] -notmatch '^benchmark repetition=1 rgThreads=4 elapsedMs=(\d+) hits=(\d+) hitHash=([0-9A-Fa-f]{64}) failed=(\d+)$') {
        throw "Unexpected benchmark output from $Build."
    }
    if ($MetricsPath) {
        $metrics = @($output | Where-Object { $_ -like '{"*' })
        if ($metrics.Count -eq 1) {
            [pscustomobject]@{
                Round = $Round
                Build = Get-BuildLabel $Build
                Search = ConvertFrom-Json -InputObject $metrics[0] -AsHashtable
            } | ConvertTo-Json -Depth 16 -Compress |
                Add-Content -LiteralPath $MetricsPath -Encoding utf8
        }
    }
    [pscustomobject]@{
        Round = $Round
        Build = Get-BuildLabel $Build
        Ms = [int]$Matches[1]
        Hits = [int]$Matches[2]
        HitHash = $Matches[3]
        Failed = [int]$Matches[4]
    }
}

function Get-Median($Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [int][math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

$baselineLabel = if ($PdfOnly) { 'PerFile' } else { 'InProcess' }
$workerLabel = if ($PdfOnly) { $PdfWorkerLabel } else { 'Worker' }
function Get-BuildLabel([string]$Build) {
    if ($Build -eq 'InProcess') { return $baselineLabel }
    return $workerLabel
}
Write-Host "Dataset: $benchmarkPath"
Write-Host "${baselineLabel}: $($runners.InProcess)"
Write-Host "${workerLabel}:    $($runners.Worker)"
Write-Host 'Round 0 warms both builds and is excluded.'

$samples = @(for ($round = 0; $round -le $Rounds; $round++) {
    $order = if ($round % 2) { 'Worker', 'InProcess' } else { 'InProcess', 'Worker' }
    foreach ($build in $order) {
        $sample = Invoke-SearchSample $build $round
        Write-Host ("{0,2} {1,-9} {2,6} ms  hits={3}  failed={4}" -f
            $round, (Get-BuildLabel $build), $sample.Ms, $sample.Hits, $sample.Failed)
        $sample
    }
})

$pairs = @(for ($round = 1; $round -le $Rounds; $round++) {
    $before = $samples | Where-Object { $_.Round -eq $round -and $_.Build -eq $baselineLabel }
    $after = $samples | Where-Object { $_.Round -eq $round -and $_.Build -eq $workerLabel }
    [pscustomobject]@{
        Round = $round
        "${baselineLabel}Ms" = $before.Ms
        "${workerLabel}Ms" = $after.Ms
        DeltaMs = $after.Ms - $before.Ms
    }
})
$pairs | Format-Table -AutoSize

$beforeMedian = Get-Median $pairs.("${baselineLabel}Ms")
$afterMedian = Get-Median $pairs.("${workerLabel}Ms")
Write-Host "Median: $baselineLabel $beforeMedian ms / $workerLabel $afterMedian ms"
if ($beforeMedian -gt 0) {
    Write-Host ('{0} time change: {1:+0.0;-0.0;0.0}%' -f $workerLabel, (100 * ($afterMedian - $beforeMedian) / $beforeMedian))
}
Write-Host "Hits: $($samples[0].Hits) / SHA-256: $($samples[0].HitHash)"
if (($samples.HitHash | Sort-Object -Unique).Count -ne 1 -or
    ($samples.Hits | Sort-Object -Unique).Count -ne 1 -or
    ($samples | Where-Object { $_.Failed -ne 0 })) {
    throw 'Search results differ or a search reported failed files.'
}
