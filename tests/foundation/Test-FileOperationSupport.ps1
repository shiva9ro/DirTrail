#requires -Version 7.0
param([string]$ParentDirectory = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults')))
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '../FileOperationTestSupport.psm1')
$ParentDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ParentDirectory)
[void][IO.Directory]::CreateDirectory($ParentDirectory)
$ws = New-TestWorkspace $ParentDirectory 'DirTrail-TestRun-Foundation'
Write-Host "Results: $($ws.Root)"
$f = New-CopyTestFixture $ws
$initial = Get-TestSnapshot $ws.Data
$file = Join-Path $f.Source $f.SelectedName
$bytes = [IO.File]::ReadAllBytes($file)
$ticks = [IO.File]::GetLastWriteTimeUtc($file)
$attributes = [IO.File]::GetAttributes($file)
$name = Join-Path 'Smoke source' $f.SelectedName

function Assert-Difference([string]$Expected, $Actual, [hashtable]$Options = @{}, [string]$Path) {
    $result = Compare-TestSnapshot $initial $Actual @Options
    if ($Expected -eq 'Match') {
        if (!$result.Match) { throw "Unexpected differences: $($result.Differences | ConvertTo-Json -Compress)" }
    } elseif (!($result.Differences | Where-Object { $_.Kind -eq $Expected -and (!$Path -or $_.Path -ceq $Path) })) {
        throw "Expected $Expected at '$Path'."
    }
    Write-Host "PASS: $Expected $Path"
}

function Assert-CleanupRefused($Workspace, [string]$Parent, [string]$Expected) {
    try { Remove-TestWorkspaceData $Workspace $Parent; throw 'Unsafe cleanup unexpectedly returned.' }
    catch { if ($_.Exception.Message -notmatch $Expected) { throw } }
    if (!(Test-Path -LiteralPath $Workspace.Data)) { throw 'Cleanup refusal did not preserve the data.' }
    Write-Host "PASS: refused cleanup ($Expected)"
}

Assert-Difference Match (Get-TestSnapshot $ws.Data)
$caseEntry = $initial.Entries.Where({ $_.Path -ceq $name })[0].PSObject.Copy()
$caseEntry.Path = $caseEntry.Path.ToUpperInvariant()
$expectedCase = [pscustomobject]@{ Entries = @($initial.Entries.Where({ $_.Path -ceq $name })[0]); Errors = @() }
$observedCase = [pscustomobject]@{ Entries = @($caseEntry); Errors = @() }
if ((Compare-TestSnapshot $expectedCase $observedCase).Match -or
    !(Compare-TestSnapshot $expectedCase $observedCase -IgnorePathCase).Match) {
    throw 'Incorrect case-sensitive or case-insensitive comparison.'
}
Write-Host 'PASS: explicit path case policy'
$altered = $bytes.Clone(); $altered[0] = $altered[0] -bxor 1
[IO.File]::WriteAllBytes($file, $altered)
[IO.File]::SetAttributes($file, $attributes)
[IO.File]::SetLastWriteTimeUtc($file, $ticks)
if ((Get-Item -LiteralPath $file).Length -ne $bytes.Length -or [IO.File]::GetLastWriteTimeUtc($file) -ne $ticks) {
    throw 'H10 fixture did not retain size and last-write timestamp.'
}
Assert-Difference Content (Get-TestSnapshot $ws.Data) -Path $name
[IO.File]::WriteAllBytes($file, $bytes)
[IO.File]::SetLastWriteTimeUtc($file, $ticks)
[IO.File]::Delete($file)
Assert-Difference Missing (Get-TestSnapshot $ws.Data) -Path $name
[void][IO.Directory]::CreateDirectory($file)
Assert-Difference Type (Get-TestSnapshot $ws.Data) -Path $name
[IO.Directory]::Delete($file)
[IO.File]::WriteAllBytes($file, $bytes)
$extra = Join-Path $f.Target 'extra.txt'
[IO.File]::WriteAllText($extra, 'extra')
Assert-Difference Unexpected (Get-TestSnapshot $ws.Data)
[IO.File]::Delete($extra)
$staging = Join-Path $f.Target ('.DirTrail-copy-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($staging)
Assert-Difference Residual (Get-TestSnapshot $ws.Data)
[IO.Directory]::Delete($staging)
$empty = Join-Path $f.Source 'Nested folder/Empty folder'
[IO.Directory]::Delete($empty)
Assert-Difference Missing (Get-TestSnapshot $ws.Data) -Path (Join-Path 'Smoke source' 'Nested folder/Empty folder')
[void][IO.Directory]::CreateDirectory($empty)
[IO.File]::SetAttributes($file, ($attributes -bor [IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System))
Assert-Difference Attributes (Get-TestSnapshot $ws.Data) @{ Fields = @('Attributes') } $name
Assert-Difference Match (Get-TestSnapshot $ws.Data)
[IO.File]::SetAttributes($file, $attributes)
[IO.File]::SetLastWriteTimeUtc($file, $ticks.AddSeconds(2))
$actualTicks = [IO.File]::GetLastWriteTimeUtc($file)
$delta = $actualTicks.Ticks - $ticks.Ticks
if ($delta -le 0) { throw 'Could not set a distinct timestamp.' }
$expectedFile = $initial.Entries.Where({ $_.Path -ceq $name })[0]
$onlyFile = [pscustomobject]@{ Entries = @($expectedFile); Errors = @() }
$actualFile = (Get-TestSnapshot $ws.Data).Entries.Where({ $_.Path -ceq $name })[0]
$single = [pscustomobject]@{ Entries = @($actualFile); Errors = @() }
if (!(Compare-TestSnapshot $onlyFile $single -Fields WriteTicks -TimeToleranceTicks $delta).Match -or
    (Compare-TestSnapshot $onlyFile $single -Fields WriteTicks -TimeToleranceTicks ($delta-1)).Match) {
    throw 'Incorrect timestamp tolerance boundary.'
}
Write-Host 'PASS: timestamp tolerance boundary'
$locked = [IO.File]::Open($file, 'Open', 'ReadWrite', 'None')
try { Assert-Difference AcquisitionError (Get-TestSnapshot $ws.Data) -Path $name }
finally { $locked.Dispose() }
$link = Join-Path $f.Target 'Junction'
$junctionCreated = $false
try {
    [void](New-Item -ItemType Junction -Path $link -Target $f.Source)
    $junctionCreated = $true
} catch {
    if ($_.Exception -isnot [UnauthorizedAccessException] -and
        !($_.Exception -is [ComponentModel.Win32Exception] -and $_.Exception.NativeErrorCode -in 5,1314) -and
        $_.CategoryInfo.Category -ne 'PermissionDenied') { throw }
    Write-Host "BLOCKED: junction creation denied. $($_.Exception.Message)"
}
if ($junctionCreated) { try {
    $snapshot = Get-TestSnapshot $ws.Data
    $name = Join-Path 'Smoke destination' 'Junction'
    if ($snapshot.Errors.Count -or @($snapshot.Entries | Where-Object { $_.Path.StartsWith("$name\") }).Count -or
        !($snapshot.Entries | Where-Object { $_.Path -ceq $name -and $_.Kind -eq 'ReparsePoint' })) {
        throw 'Junction was not recorded correctly or its target was traversed.'
    }
    Assert-CleanupRefused $ws $ParentDirectory 'reparse point'
} finally { [IO.Directory]::Delete($link) } }
$marker = Join-Path $ws.Root '.dirtrail-test-owner'
[IO.File]::WriteAllText($marker, 'different owner')
Assert-CleanupRefused $ws $ParentDirectory 'marker mismatch'
[IO.File]::WriteAllText($marker, $ws.Id)
Assert-CleanupRefused $ws $ws.Evidence 'outside its allowed parent'
Remove-TestWorkspaceData $ws $ParentDirectory
if ((Test-Path -LiteralPath $ws.Data) -or !(Test-Path -LiteralPath $ws.Evidence)) { throw 'Incorrect post-cleanup state.' }
if (!$junctionCreated) { Write-Host "Other foundation checks passed. Evidence: $($ws.Evidence)"; exit 2 }
Write-Host "PASS: foundation checks. Evidence: $($ws.Evidence)"
