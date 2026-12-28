# Requires PowerShell 7 and Git. Counts physical lines in the current working tree.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$extensions = @('.cs', '.xaml', '.cpp', '.h', '.ps1', '.psm1', '.py', '.cmd', '.bat', '.resx')

# Include tracked and non-ignored untracked source files; exclude generated artifacts.
$files = @(git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard)
if ($LASTEXITCODE -ne 0) { throw 'Failed to enumerate Git working tree files.' }

$rows = @(foreach ($file in ($files | Sort-Object -Unique)) {
    $extension = [IO.Path]::GetExtension($file).ToLowerInvariant()
    if ($extension -notin $extensions) { continue }
    $path = Join-Path $root $file
    if (![IO.File]::Exists($path)) { continue }

    $lines = 0
    $nonBlank = 0
    foreach ($line in [IO.File]::ReadLines($path)) {
        $lines++
        if (![string]::IsNullOrWhiteSpace($line)) { $nonBlank++ }
    }
    [pscustomobject]@{
        Scope = if ($file -match '^tests/') { 'Tests' } else { 'App / tools' }
        Extension = $extension
        File = $file
        Lines = $lines
        NonBlank = $nonBlank
    }
})

function Get-SizeSummary([object[]]$Items, [string]$Name) {
    [pscustomobject]@{
        Category = $Name
        Files = $Items.Count
        Lines = [long](($Items | Measure-Object Lines -Sum).Sum)
        NonBlank = [long](($Items | Measure-Object NonBlank -Sum).Sum)
    }
}

Write-Host "DirTrail code size: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
Write-Host 'Physical lines (including comments and blank lines).'
Write-Host "`nBy scope and extension:"
$rows | Group-Object Scope, Extension | Sort-Object Name | ForEach-Object {
    Get-SizeSummary $_.Group $_.Name
} | Format-Table -AutoSize

Write-Host 'Totals:'
$summary = @(
    Get-SizeSummary @($rows | Where-Object { $_.Scope -eq 'App / tools' }) 'App / tools'
    Get-SizeSummary @($rows | Where-Object { $_.Scope -eq 'Tests' }) 'Tests'
    Get-SizeSummary $rows 'Total'
    Get-SizeSummary @($rows | Where-Object { $_.Scope -eq 'App / tools' -and $_.Extension -in '.cs', '.xaml' }) 'C# + XAML (excl. tests)'
)
$summary | Format-Table -AutoSize

Write-Host 'Largest source files (C# / XAML, excluding tests):'
$rows | Where-Object { $_.Scope -eq 'App / tools' -and $_.Extension -in '.cs', '.xaml' } |
    Sort-Object Lines -Descending | Select-Object -First 10 File, Lines, NonBlank | Format-Table -AutoSize
