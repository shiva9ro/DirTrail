param(
    [Parameter(Mandatory)][ValidateSet('Enable','Disable','Status')][string]$Action,
    [Parameter(Mandatory)][string]$PackageFamily,
    [string]$Executable,
    [string]$DataDirectory,
    [string]$ResultPath
)
$ErrorActionPreference = 'Stop'

function Set-DirTrailZoxideProfile {
    param([string]$Path, [string]$Block)
    $exists = [IO.File]::Exists($Path)
    $encoding = [Text.UTF8Encoding]::new($false, $true)
    $original = ''
    if ($exists) {
        $reader = [IO.StreamReader]::new($Path, $encoding, $true)
        try { $original = $reader.ReadToEnd(); $encoding = $reader.CurrentEncoding }
        finally { $reader.Dispose() }
    }
    $body = [regex]::Replace($original, '(?ms)^# >>> DirTrail zoxide >>>\r?\n.*?^# <<< DirTrail zoxide <<<(?:\r?\n|$)', '')
    if ($body -match '(?m)^# (?:>>> DirTrail zoxide >>>|<<< DirTrail zoxide <<<)\r?$') {
        throw 'Incomplete DirTrail zoxide profile block.'
    }
    if ($Block) {
        $newline = if ($body.Contains([string][char]13 + [char]10)) { [string][char]13 + [char]10 } else { [string][char]10 }
        $tokens = $null; $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($body, [ref]$tokens, [ref]$errors)
        if ($errors.Count -or $ast.ParamBlock -or ($ast.EndBlock -and -not $ast.EndBlock.Unnamed)) {
            throw 'Unsupported PowerShell profile layout.'
        }
        $offset = 0
        foreach ($statement in $ast.UsingStatements) {
            $offset = $body.IndexOf([char]10, $statement.Extent.EndOffset)
            if ($offset -lt 0) { throw 'Add a line break after the profile using statement.' }
            $offset++
        }
        if ($offset -eq 0 -and $body.StartsWith('#!')) {
            $offset = $body.IndexOf([char]10) + 1
            if ($offset -eq 0) { throw 'Add a line break after the profile shebang.' }
        }
        $body = $body.Insert($offset, ($Block -replace '\r?\n', $newline) + $newline)
    }
    if ($body -ceq $original) { return }
    if ($original -match '(?m)^# SIG # Begin signature block') {
        throw 'The PowerShell profile is signed.'
    }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, $body, $encoding)
        if ($exists -and [IO.File]::ReadAllText($Path, $encoding) -cne $original) {
            throw 'PowerShell profile changed during editing.'
        }
        if ($exists) { [IO.File]::Replace($temporary, $Path, [NullString]::Value) }
        else { [IO.File]::Move($temporary, $Path) }
    } finally { [IO.File]::Delete($temporary) }
}

$profilePath = $PROFILE.CurrentUserAllHosts
if ($Action -eq 'Status') {
    $body = if ([IO.File]::Exists($profilePath)) { [IO.File]::ReadAllText($profilePath) } else { '' }
    $blocks = [regex]::Matches($body, '(?ms)^# >>> DirTrail zoxide >>>\r?\n.*?^# <<< DirTrail zoxide <<<(?:\r?\n|$)')
    $remaining = [regex]::Replace($body, '(?ms)^# >>> DirTrail zoxide >>>\r?\n.*?^# <<< DirTrail zoxide <<<(?:\r?\n|$)', '')
    if ($blocks.Count -gt 1 -or $remaining -match '(?m)^# (?:>>> DirTrail zoxide >>>|<<< DirTrail zoxide <<<)\r?$') {
        throw 'Incomplete or duplicate DirTrail zoxide profile block.'
    }
    [IO.File]::WriteAllText($ResultPath, [string]($blocks.Count -eq 1))
    return
}
if ($Action -eq 'Disable') {
    Set-DirTrailZoxideProfile $profilePath ''
    return
}
if (-not [IO.File]::Exists($Executable)) { throw 'Bundled zoxide executable is unavailable.' }
function Quote-Literal([string]$Value) { "'" + $Value.Replace("'", "''") + "'" }
$block = @'
# >>> DirTrail zoxide >>>
if (Test-Path -LiteralPath @EXE@ -PathType Leaf) {
    $env:_ZO_DATA_DIR = @DATA@
    $dirTrailZoxideDirectory = [IO.Path]::GetDirectoryName(@EXE@)
    if (($env:PATH -split ';')[0] -ne $dirTrailZoxideDirectory) {
        $env:PATH = $dirTrailZoxideDirectory + ';' + $env:PATH
    }
    @INIT@
    Remove-Variable dirTrailZoxideDirectory -ErrorAction SilentlyContinue
} else {
    try {
        if ((Get-Command Get-AppxPackage -ErrorAction SilentlyContinue) -and
            -not (Get-AppxPackage -ErrorAction Stop | Where-Object PackageFamilyName -EQ @FAMILY@)) {
            & {
                function Set-DirTrailZoxideProfile {
@EDITOR@
                }
                Set-DirTrailZoxideProfile $PROFILE.CurrentUserAllHosts ''
            }
        }
    } catch {
        # Leave the block for a later startup after a failed lookup or edit.
    }
}
# <<< DirTrail zoxide <<<
'@
$existingInit = foreach ($path in @($profilePath, $PROFILE.CurrentUserCurrentHost) | Select-Object -Unique) {
    if ([IO.File]::Exists($path)) {
        $body = [regex]::Replace([IO.File]::ReadAllText($path), '(?ms)^# >>> DirTrail zoxide >>>\r?\n.*?^# <<< DirTrail zoxide <<<(?:\r?\n|$)', '')
        if ($body -match '(?im)^\s*[^#\r\n]*\bzoxide(?:\.exe)?\s+init\s+powershell\b') { $true }
    }
}
$init = if ($existingInit) { '' } else { "(& " + (Quote-Literal $Executable) + " init powershell | Out-String) | Invoke-Expression" }
$block = [regex]::Replace($block, '@(?:EXE|DATA|FAMILY|EDITOR|INIT)@', {
    param($match)
    switch ($match.Value) {
        '@EXE@' { Quote-Literal $Executable }
        '@DATA@' { Quote-Literal $DataDirectory }
        '@FAMILY@' { Quote-Literal $PackageFamily }
        '@EDITOR@' { (Get-Command Set-DirTrailZoxideProfile).Definition }
        '@INIT@' { $init }
    }
})
Set-DirTrailZoxideProfile $profilePath $block
