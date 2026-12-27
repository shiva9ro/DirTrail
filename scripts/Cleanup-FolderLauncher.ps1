param(
    [Parameter(Mandatory)][int]$ParentProcessId,
    [Parameter(Mandatory)][long]$ParentCreationTime,
    [Parameter(Mandatory)][string]$PackageFamily
)
$ErrorActionPreference = 'Stop'
try {
    $expected = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'DirTrail\ShellIntegration'))
    $actual = [IO.Path]::GetFullPath($PSScriptRoot)
    if (-not [string]::Equals($expected, $actual, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected cleanup directory.' }
    # A PID can be reused. Wait only for the original process, with a bounded timeout.
    $parent = Get-Process -Id $ParentProcessId -ErrorAction SilentlyContinue
    if ($parent) {
        try {
            if ($parent.StartTime.ToFileTimeUtc() -eq $ParentCreationTime -and -not $parent.WaitForExit(60000)) { throw 'Launcher did not exit.' }
        } finally { $parent.Dispose() }
    }
    # A reinstall or new registration cancels cleanup.
    if (Get-AppxPackage -ErrorAction Stop | Where-Object PackageFamilyName -EQ $PackageFamily) { return }
    foreach ($keyPath in @(
        'Software\Classes\Directory\shell\open\command', 'Software\Classes\Directory\shell\explore\command',
        'Software\Classes\Folder\shell\open\command', 'Software\Classes\Folder\shell\explore\command',
        'Software\Classes\CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell\open\command')) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($keyPath)
        if ($key) {
            try {
                $command = [string]$key.GetValue('')
                if ($command.IndexOf('DirTrail.FolderLauncher.exe', [StringComparison]::OrdinalIgnoreCase) -ge 0) { return }
            } finally { $key.Dispose() }
        }
    }
    # Explicit files only; never recurse or remove the DirTrail/Tools directories.
    foreach ($name in @('DirTrail.FolderLauncher.exe','shell-registration.json','shell-open-backup.json','recovery.bin','launcher.log','Cleanup-FolderLauncher.ps1')) {
        $path = Join-Path $actual $name
        if ([IO.File]::Exists($path)) { Remove-Item -LiteralPath $path -Force -ErrorAction Stop }
    }
    if ([IO.Directory]::Exists($actual) -and [IO.Directory]::GetFileSystemEntries($actual).Length -eq 0) {
        [IO.Directory]::Delete($actual, $false)
    }
} catch {
    # Leave the remaining files available for diagnosis and a later retry.
    try { Add-Content -LiteralPath (Join-Path $PSScriptRoot 'launcher.log') -Value "Cleanup failed: $($_.Exception.Message)" } catch {}
    exit 1
}
