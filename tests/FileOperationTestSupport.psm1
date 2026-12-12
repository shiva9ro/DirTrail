Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-PlainTestDirectory([string]$Path) {
    for ($current = [IO.DirectoryInfo]::new([IO.Path]::GetFullPath($Path)); $current; $current = $current.Parent) {
        $attributes = [IO.File]::GetAttributes($current.FullName)
        if (!($attributes -band [IO.FileAttributes]::Directory) -or $attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Unsafe test directory: $($current.FullName)"
        }
    }
}

function New-TestWorkspace([string]$Parent, [ValidatePattern('^DirTrail-[a-zA-Z0-9-]+$')][string]$Prefix) {
    $parentPath = (Resolve-Path -LiteralPath $Parent).ProviderPath
    Assert-PlainTestDirectory $parentPath
    $id = [guid]::NewGuid().ToString('N')
    $root = Join-Path $parentPath "$Prefix-$id"
    [void](New-Item -ItemType Directory -Path $root -ErrorAction Stop)
    $data = Join-Path $root 'data'
    $evidence = Join-Path $root 'evidence'
    [void][IO.Directory]::CreateDirectory($data)
    [void][IO.Directory]::CreateDirectory($evidence)
    [IO.File]::WriteAllText((Join-Path $root '.dirtrail-test-owner'), $id)
    [pscustomobject]@{ Id = $id; Root = $root; Data = $data; Evidence = $evidence }
}

function Remove-TestWorkspaceData($Workspace, [string]$AllowedParent) {
    $parent = (Resolve-Path -LiteralPath $AllowedParent).ProviderPath
    $root = [IO.Path]::GetFullPath($Workspace.Root)
    $data = Join-Path $root 'data'
    if ($Workspace.Id -cnotmatch '^[0-9a-f]{32}$' -or
        [IO.Path]::GetDirectoryName($root) -ne [IO.Path]::TrimEndingDirectorySeparator($parent) -or
        [IO.Path]::GetFileName($root) -cnotmatch "^DirTrail-[a-zA-Z0-9-]+-$($Workspace.Id)$" -or
        $Workspace.Data -ne $data) { throw 'Workspace is outside its allowed parent or has an invalid identity.' }
    Assert-PlainTestDirectory $data
    $marker = Join-Path $root '.dirtrail-test-owner'
    if ([IO.File]::GetAttributes($marker) -band ([IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReparsePoint) -or
        [IO.File]::ReadAllText($marker) -cne $Workspace.Id) { throw 'Workspace ownership marker mismatch.' }
    $snapshot = Get-TestSnapshot $data -NoHash
    if ($snapshot.Errors.Count -or @($snapshot.Entries | Where-Object Kind -eq 'ReparsePoint').Count) {
        throw 'Workspace data could not be verified or contains a reparse point. Data retained.'
    }
    foreach ($entry in ($snapshot.Entries | Sort-Object { $_.Path.Length } -Descending)) {
        $path = Join-Path $data $entry.Path
        Assert-PlainTestDirectory ([IO.Path]::GetDirectoryName($path))
        $attributes = [IO.File]::GetAttributes($path)
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Entry changed to a reparse point: $path" }
        if ($entry.Kind -eq 'Directory') { [IO.Directory]::Delete($path, $false) }
        else {
            if ($attributes -band [IO.FileAttributes]::Directory) { throw "Entry changed to a directory: $path" }
            if ($attributes -band [IO.FileAttributes]::ReadOnly) {
                [IO.File]::SetAttributes($path, ($attributes -band (-bnot [IO.FileAttributes]::ReadOnly)))
            }
            [IO.File]::Delete($path)
        }
    }
    Assert-PlainTestDirectory $data
    [IO.Directory]::Delete($data, $false)
    return 'DataRemoved'
}

function Get-TestSnapshot([string]$Root, [switch]$NoHash, [switch]$IncludeAcl) {
    $rootPath = [IO.Path]::GetFullPath($Root)
    $entries = [Collections.Generic.List[object]]::new()
    $errors = [Collections.Generic.List[object]]::new()
    function Read-Directory([string]$Path) {
        try {
            if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Directory changed to a reparse point.'
            }
            $children = @([IO.Directory]::GetFileSystemEntries($Path) | Sort-Object -CaseSensitive)
            foreach ($child in $children) {
                $relative = [IO.Path]::GetRelativePath($rootPath, $child)
                try {
                    $info = Get-Item -LiteralPath $child -Force
                    $attrs = $info.Attributes
                    $reparse = [bool]($attrs -band [IO.FileAttributes]::ReparsePoint)
                    $directory = [bool]($attrs -band [IO.FileAttributes]::Directory)
                    $kind = if ($reparse) { 'ReparsePoint' } elseif ($directory) { 'Directory' } else { 'File' }
                    $size = if ($kind -eq 'File') { $info.Length }
                    $ticks = $info.LastWriteTimeUtc.Ticks
                    $entry = [ordered]@{ Path = $relative; Kind = $kind; Size = $size; SHA256 = $null
                        Attributes = [int]$attrs; WriteTicks = $ticks; Acl = $null; LinkType = $null
                        LinkTarget = $null; Empty = $null }
                    if ($reparse) { $entry.LinkType = $info.LinkType; $entry.LinkTarget = $info.LinkTarget }
                    if ($IncludeAcl -and !$reparse) { $entry.Acl = (Get-Acl -LiteralPath $child).Sddl }
                    if ($kind -eq 'File' -and !$NoHash) {
                        $stream = [IO.File]::Open($child, 'Open', 'Read', 'Read')
                        try { $entry.SHA256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
                        finally { $stream.Dispose() }
                    }
                    if ($kind -eq 'Directory') { $entry.Empty = (Read-Directory $child) -eq 0 }
                    $info.Refresh()
                    if (!$info.Exists -or $info.Attributes -ne $attrs -or $info.LastWriteTimeUtc.Ticks -ne $ticks -or
                        ($kind -eq 'File' -and $info.Length -ne $size)) { throw 'Entry changed while sampled.' }
                    $entries.Add([pscustomobject]$entry)
                } catch { $errors.Add([pscustomobject]@{ Path = $relative; Message = $_.Exception.Message }) }
            }
            $after = @([IO.Directory]::GetFileSystemEntries($Path) | Sort-Object -CaseSensitive)
            if ($children.Count -ne $after.Count -or [string]::Join("`0", $children) -cne [string]::Join("`0", $after)) {
                throw 'Directory membership changed while sampled.'
            }
            return $children.Count
        } catch {
            $errors.Add([pscustomobject]@{ Path = [IO.Path]::GetRelativePath($rootPath, $Path); Message = $_.Exception.Message })
            return -1
        }
    }
    try { Assert-PlainTestDirectory $rootPath; [void](Read-Directory $rootPath) }
    catch { $errors.Add([pscustomobject]@{ Path = '.'; Message = $_.Exception.Message }) }
    [pscustomobject]@{ Entries = $entries.ToArray(); Errors = $errors.ToArray() }
}

function Compare-TestSnapshot($Expected, $Actual, [string[]]$Fields = @('Size','SHA256'),
    [switch]$IgnorePathCase, [int]$AttributeMask = -1, [ValidateRange(0, [long]::MaxValue)][long]$TimeToleranceTicks = 0) {
    $comparer = if ($IgnorePathCase) { [StringComparer]::OrdinalIgnoreCase } else { [StringComparer]::Ordinal }
    $before = [Collections.Generic.Dictionary[string,object]]::new($comparer)
    $after = [Collections.Generic.Dictionary[string,object]]::new($comparer)
    $changes = [Collections.Generic.List[object]]::new()
    function Add-Difference($Kind, $Path, $Field, $Wanted, $Found) {
        $changes.Add([pscustomobject]@{ Kind=$Kind; Path=$Path; Field=$Field; Expected=$Wanted; Actual=$Found })
    }
    foreach ($errorItem in @($Expected.Errors) + @($Actual.Errors)) {
        Add-Difference AcquisitionError $errorItem.Path $null $null $errorItem.Message
    }
    foreach ($entry in $Expected.Entries) {
        if (!$before.TryAdd($entry.Path, $entry)) { Add-Difference AcquisitionError $entry.Path Path 'unique' 'duplicate' }
    }
    foreach ($entry in $Actual.Entries) {
        if (!$after.TryAdd($entry.Path, $entry)) { Add-Difference AcquisitionError $entry.Path Path 'unique' 'duplicate' }
    }
    foreach ($entry in $before.Values) {
        if (!$after.ContainsKey($entry.Path)) { Add-Difference Missing $entry.Path Kind $entry.Kind $null; continue }
        $found = $after[$entry.Path]
        if ($found.Kind -cne $entry.Kind) { Add-Difference Type $entry.Path Kind $entry.Kind $found.Kind; continue }
        foreach ($field in $Fields) {
            $wanted = $entry.$field
            $value = $found.$field
            $kind = switch ($field) {
                'Size' { 'Size' }
                'SHA256' { 'Content' }
                'Attributes' { $wanted = $wanted -band $AttributeMask; $value = $value -band $AttributeMask; 'Attributes' }
                'WriteTicks' { if ([Math]::Abs($wanted - $value) -le $TimeToleranceTicks) { $value = $wanted }; 'Timestamp' }
                default { 'Metadata' }
            }
            if ($wanted -cne $value) { Add-Difference $kind $entry.Path $field $wanted $value }
        }
    }
    foreach ($entry in $after.Values) {
        if (!$before.ContainsKey($entry.Path)) {
            $kind = if ($entry.Path -match '(^|[\\/])\.DirTrail-copy-[0-9a-f]{32}([\\/]|$)') { 'Residual' } else { 'Unexpected' }
            Add-Difference $kind $entry.Path Kind $null $entry.Kind
        }
    }
    [pscustomobject]@{ Match = $changes.Count -eq 0; Differences = $changes.ToArray() }
}

function Write-TestEvidence([string]$Path, $Value) {
    $Value | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $Path -Encoding utf8
}

function New-CopyTestFixture($Workspace, [IO.FileAttributes]$SelectedAttributes, [datetime]$SelectedLastWriteUtc) {
    $sourceName = 'Smoke source'; $targetName = 'Smoke destination'
    $selectedName = '日本語 copy.txt'; $unselectedName = 'Unselected file.txt'; $markerName = 'Destination marker.txt'
    $source = Join-Path $Workspace.Data $sourceName
    $target = Join-Path $Workspace.Data $targetName
    [void][IO.Directory]::CreateDirectory((Join-Path $source 'Nested folder/Empty folder'))
    [void][IO.Directory]::CreateDirectory($target)
    $selected = Join-Path $source $selectedName
    [IO.File]::WriteAllText($selected, 'DirTrail common copy fixture')
    if ($PSBoundParameters.ContainsKey('SelectedLastWriteUtc')) {
        [IO.File]::SetLastWriteTimeUtc($selected, $SelectedLastWriteUtc.ToUniversalTime())
    }
    if ($PSBoundParameters.ContainsKey('SelectedAttributes')) { [IO.File]::SetAttributes($selected, $SelectedAttributes) }
    [IO.File]::WriteAllText((Join-Path $source $unselectedName), 'Keep unselected')
    [IO.File]::WriteAllText((Join-Path $target $markerName), 'Keep destination')
    $initial = Get-TestSnapshot $Workspace.Data
    if ($initial.Errors.Count) { throw 'Failed to capture initial fixture state.' }
    $selectedRelative = Join-Path $sourceName $selectedName
    $copyEntry = $initial.Entries.Where({ $_.Path -ceq $selectedRelative })[0].PSObject.Copy()
    $copyEntry.Path = Join-Path $targetName $selectedName
    $copied = [pscustomobject]@{ Entries = @($initial.Entries) + @($copyEntry); Errors = @() }
    Write-TestEvidence (Join-Path $Workspace.Evidence 'expected-initial.json') $initial
    Write-TestEvidence (Join-Path $Workspace.Evidence 'expected-copy.json') $copied
    [pscustomobject]@{ Source=$source; Target=$target; SelectedName=$selectedName
        UnselectedName=$unselectedName; MarkerName=$markerName }
}

function Confirm-CopyTestState($Workspace, [ValidateSet('Initial','Copy','Undo','Redo')][string]$Stage) {
    $expectedName = if ($Stage -in 'Initial','Undo') { 'expected-initial.json' } else { 'expected-copy.json' }
    $expected = Get-Content -LiteralPath (Join-Path $Workspace.Evidence $expectedName) -Raw | ConvertFrom-Json
    $actual = Get-TestSnapshot $Workspace.Data
    $result = Compare-TestSnapshot $expected $actual
    Write-TestEvidence (Join-Path $Workspace.Evidence "$Stage.json") @{ Snapshot=$actual; Comparison=$result }
    if (!$result.Match) {
        $category = if ($actual.Errors.Count) { 'Error' } else { 'Fail' }
        throw "${category}: $Stage snapshot differs. See $($Workspace.Evidence)."
    }
}

Export-ModuleMember -Function New-TestWorkspace, Remove-TestWorkspaceData, Get-TestSnapshot, Compare-TestSnapshot,
    Write-TestEvidence, New-CopyTestFixture, Confirm-CopyTestState
