$ErrorActionPreference = 'Stop'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('DirTrail-CleanupTest-' + [guid]::NewGuid().ToString('N'))
$target = Join-Path $fixture 'DirTrail\ShellIntegration'
New-Item -ItemType Directory -Path $target -Force | Out-Null
$oldLocal = $env:LOCALAPPDATA
try {
    $env:LOCALAPPDATA = $fixture
    Copy-Item -LiteralPath "$PSScriptRoot/../scripts/Cleanup-FolderLauncher.ps1" -Destination $target
    Set-Content (Join-Path $target 'DirTrail.FolderLauncher.exe') 'test placeholder'
    Set-Content (Join-Path $target 'recovery.bin') 'test placeholder'
    Set-Content (Join-Path $target 'keep.txt') 'unrelated file'
    function Get-AppxPackage { [pscustomobject]@{ PackageFamilyName='Test_Family' } }
    & (Join-Path $target 'Cleanup-FolderLauncher.ps1') -ParentProcessId 2147483647 -ParentCreationTime 0 -PackageFamily 'Test_Family'
    if (!(Test-Path (Join-Path $target 'DirTrail.FolderLauncher.exe'))) { throw 'Reinstalled package was not preserved.' }
    function Get-AppxPackage { @() }
    # Never depend on the machine's real Explorer registration for the deletion test.
    $text = Get-Content (Join-Path $target 'Cleanup-FolderLauncher.ps1') -Raw
    $text = $text.Replace('Software\Classes\Directory\shell\$verb\command', 'Software\DirTrail\Tests\CleanupMissingKey\$verb\command')
    Set-Content (Join-Path $target 'Cleanup-FolderLauncher.ps1') $text
    $parent = Start-Process pwsh -ArgumentList '-NoProfile -Command "Start-Sleep -Seconds 2"' -WindowStyle Hidden -PassThru
    try {
        & (Join-Path $target 'Cleanup-FolderLauncher.ps1') -ParentProcessId $parent.Id -ParentCreationTime $parent.StartTime.ToFileTimeUtc() -PackageFamily 'Test_Family'
        if (!$parent.HasExited) { throw 'Deleted files before the parent exited.' }
    } finally { $parent.Dispose() }
    if (Test-Path (Join-Path $target 'DirTrail.FolderLauncher.exe')) { throw 'Helper was not deleted.' }
    if (Test-Path (Join-Path $target 'recovery.bin')) { throw 'State was not deleted.' }
    if (!(Test-Path (Join-Path $target 'keep.txt'))) { throw 'Unrelated file was deleted.' }
    'PASS: reinstallation cancels cleanup; exited process permits cleanup; unrelated files preserved.'
} finally { $env:LOCALAPPDATA = $oldLocal }
