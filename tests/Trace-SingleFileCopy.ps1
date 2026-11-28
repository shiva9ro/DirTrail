[CmdletBinding()]
param(
    [ValidateSet('local-local', 'unc-local', 'local-unc')]
    [string]$Scenario = 'local-local',
    [string]$LocalSource,
    [string]$LocalDestination,
    [string]$OutputDirectory = (Join-Path $env:USERPROFILE 'Downloads/DirTrail_CopyTraces')
)

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'WPRのFile I/O記録には管理者権限が必要です。PowerShellを「管理者として実行」で開き直してください。コピーは開始していません。'
}

$benchDirectory = Join-Path $PSScriptRoot 'DirTrail.CopyBench'
$bench = Join-Path $benchDirectory 'bin/Release/net11.0-windows/DirTrail.CopyBench.dll'
if (-not (Test-Path -LiteralPath $bench -PathType Leaf)) {
    throw 'CopyBench Release is missing. Build tests/DirTrail.CopyBench first.'
}

$wpr = Join-Path $env:SystemRoot 'System32/wpr.exe'
$settings = Get-Content -LiteralPath (Join-Path $benchDirectory 'benchsettings.json') -Raw | ConvertFrom-Json
$runId = [guid]::NewGuid().ToString('N')
$output = [IO.Path]::GetFullPath((Join-Path $OutputDirectory "$Scenario-$runId"))
$settings.iterations = 1
if ($LocalSource) {
    $settings.localSource = Join-Path ([IO.Path]::GetFullPath($LocalSource)) "DirTrail_TraceSource-$runId"
}
if ($LocalDestination) {
    $destinationPath = [IO.Path]::GetFullPath($LocalDestination)
    $destinationRoot = [IO.Path]::GetPathRoot($destinationPath)
    if (-not (Test-Path -LiteralPath $destinationRoot -PathType Container)) {
        throw "コピー先のドライブまたは共有を、このPowerShellから参照できません: $destinationRoot"
    }
    $settings.localDestination = Join-Path $destinationPath "DirTrail_TraceDestination-$runId"
}

Write-Host "Trace output: $output"
foreach ($engine in 'copyfile2', 'dirtrail') {
    $engineOutput = Join-Path $output $engine
    [void][IO.Directory]::CreateDirectory($engineOutput)
    $settings.results = $engineOutput
    $config = Join-Path $engineOutput 'settings.json'
    $settings | ConvertTo-Json | Set-Content -LiteralPath $config -Encoding utf8
    $trace = Join-Path $output "$engine.etl"

    & $wpr -start FileIO -filemode
    if ($LASTEXITCODE -ne 0) {
        throw "WPR could not start (exit $LASTEXITCODE). Use an elevated PowerShell and check for another recording."
    }

    try {
        & dotnet $bench --config $config --datasets single-bin --scenarios $Scenario --engines $engine
        $copyExit = $LASTEXITCODE
    }
    finally {
        & $wpr -stop $trace
        if ($LASTEXITCODE -ne 0) { throw "WPR could not save $trace (exit $LASTEXITCODE)." }
    }

    if ($copyExit -ne 0) { throw "CopyBench failed for $engine (exit $copyExit). See $engineOutput." }
    Write-Host "Saved: $trace"
}
