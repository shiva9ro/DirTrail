[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$BackupPath)
$ErrorActionPreference = 'Stop'
# Developer-only recovery. Run with -WhatIf first. Never terminates DirTrail or Explorer.
$state = Get-Content -LiteralPath $BackupPath -Raw | ConvertFrom-Json
$allowed = @('Software\Classes\Directory\shell\open\command', 'Software\Classes\Directory\shell\explore\command')
if (@($state.Entries).Count -ne 2 -or @(Compare-Object $allowed @($state.Entries.Key)).Count) { throw 'Unexpected backup keys.' }
foreach ($entry in $state.Entries) {
    foreach ($value in @($entry.Command, $entry.Delegate)) {
        if ($null -eq $value -or ($value.Present -and [int]$value.Kind -notin @(1,2))) { throw 'Invalid saved registry value.' }
    }
}
foreach ($entry in $state.Entries) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($entry.Key, $true)
    if ($null -eq $key) { Write-Warning "Missing key: $($entry.Key)"; continue }
    $restored = $false
    try {
        $current = $key.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($current -notin @($state.AppliedCommands) -or $key.GetValue('DelegateExecute') -cne '') {
            Write-Warning "Changed by another application; skipped: $($entry.Key)"; continue
        }
        if ($PSCmdlet.ShouldProcess('HKCU\' + $entry.Key, 'Restore saved folder-open settings')) {
            foreach ($pair in @(@('', $entry.Command), @('DelegateExecute', $entry.Delegate))) {
                if ($pair[1].Present) { $key.SetValue($pair[0], [string]$pair[1].Text, [Microsoft.Win32.RegistryValueKind][int]$pair[1].Kind) }
                else { $key.DeleteValue($pair[0], $false) }
            }
            $restored = $true
            Write-Output "Restored: $($entry.Key)"
        }
    } finally { $key.Dispose() }
    if ($restored -and -not $entry.KeyExisted) {
        $empty = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($entry.Key)
        try { $remove = $null -ne $empty -and $empty.ValueCount -eq 0 -and $empty.SubKeyCount -eq 0 }
        finally { if ($null -ne $empty) { $empty.Dispose() } }
        if ($remove) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($entry.Key, $false) }
    }
}
# Retain the backup for inspection and safe retries; unrelated values/keys are never deleted.
