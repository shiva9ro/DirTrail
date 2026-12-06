$ErrorActionPreference = 'Stop'
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-ProfileTest-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
$profileFile = Join-Path $root 'profile.ps1'
$resultFile = Join-Path $root 'status.txt'
$executable = Join-Path $root 'zoxide.exe'
[IO.File]::WriteAllText($executable, 'fixture - never executed')
$original = "# 日本語の既存設定`r`n`$customSetting = 42`r`n"
[IO.File]::WriteAllText($profileFile, $original)
# Redirect every profile reference into the fixture; never read/write the user's profile.
$source = Get-Content "$PSScriptRoot/../scripts/Set-PowerShellZoxide.ps1" -Raw
$literal = "'" + $profileFile.Replace("'", "''") + "'"
$source = $source.Replace('$PROFILE.CurrentUserAllHosts', $literal).Replace('$PROFILE.CurrentUserCurrentHost', $literal)
$script = [scriptblock]::Create($source)
function Invoke-Fixture([string]$Action) {
    & $script -Action $Action -PackageFamily 'DirTrail.fixture' -Executable $executable -DataDirectory $root -ResultPath $resultFile
}
Invoke-Fixture Status
if ([IO.File]::ReadAllText($resultFile) -ne 'False') { throw 'Absent registration reported on' }
Invoke-Fixture Enable
$enabled = [IO.File]::ReadAllText($profileFile)
Invoke-Fixture Enable
if ([IO.File]::ReadAllText($profileFile) -cne $enabled) { throw 'Repeated enable changed profile' }
Invoke-Fixture Status
if ([IO.File]::ReadAllText($resultFile) -ne 'True') { throw 'Registration reported off' }
Invoke-Fixture Disable
if ([IO.File]::ReadAllText($profileFile) -cne $original) { throw 'Unrelated profile content changed' }
Invoke-Fixture Disable
foreach ($malformed in @("# >>> DirTrail zoxide >>>`n", ($enabled + $enabled))) {
    [IO.File]::WriteAllText($profileFile, $malformed)
    $rejected = $false
    try { Invoke-Fixture Status } catch { $rejected = $true }
    if (!$rejected) { throw 'Malformed registration silently interpreted as on/off' }
    if ([IO.File]::ReadAllText($profileFile) -cne $malformed) { throw 'Status read changed profile' }
}
"PASS: absent/present profile state, idempotent enable/disable, unrelated content preserved, malformed state rejected. Fixture: $root"
