using namespace System.Windows.Automation

$fileOperationLabels = @(
    foreach ($resource in 'Strings.resx', 'Strings.ja.resx') {
        [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot "../Localization/$resource") -Raw)
    }
)

function Get-FileOperationLabels([string]$Key) {
    foreach ($resource in $fileOperationLabels) {
        ($resource.root.data | Where-Object name -ceq $Key).value
    }
}

function Get-FileOperationControl([string]$Key, [ControlType]$Type) {
    $typeCondition = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, $Type)
    $names = @(Get-FileOperationLabels $Key)
    $id = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
    $roots = @($window) + @([AutomationElement]::RootElement.FindAll([TreeScope]::Children, $id) |
        Where-Object { !$_.Equals($window) })
    foreach ($root in $roots) {
        foreach ($element in $root.FindAll([TreeScope]::Descendants, $typeCondition)) {
            if (!$element.Current.IsOffscreen -and $element.Current.Name -cin $names) { $element }
        }
    }
}

function Invoke-FileOperationButton([string]$Key) {
    $button = Wait-Step "Unique dialog button: $Key" {
        $buttons = @(Get-FileOperationControl $Key ([ControlType]::Button))
        if ($buttons.Count -eq 1 -and $buttons[0].Current.IsEnabled) { $buttons[0] }
    }
    [void](Invoke-WinAppWindow @('invoke', $button.Current.Name, '--type', 'Button', '--action', 'invoke'))
}

function Select-FileOperationFixtures([string]$Directory, [string[]]$Names) {
    Set-PaneFolder 'Pane.Left' $Directory $Names[0]
    $list = Get-Control 'Pane.Left.FileList'
    $first = @(Get-Rows $Names[0] $list)[0]
    Select-Row $first
    [void](Invoke-WinAppWindow @('send-keys', 'ctrl+a', '--via', 'send-input'))
    [void](Wait-Step 'Both fixture files are selected' {
        foreach ($name in $Names) {
            $rows = @(Get-Rows $name $list)
            if ($rows.Count -ne 1 -or
                !([SelectionItemPattern]$rows[0].GetCurrentPattern([SelectionItemPattern]::Pattern)).Current.IsSelected) {
                return $false
            }
        }
        return $true
    })
}

function Confirm-BulkRenameExtension {
    $directory = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Bulk rename extension')).FullName
    $names = 'first.txt', 'second.txt'
    $hashes = @{}
    foreach ($name in $names) {
        $path = Join-Path $directory $name
        [IO.File]::WriteAllText($path, $name)
        $hashes[$name] = (Get-FileHash -LiteralPath $path).Hash
    }
    foreach ($approve in $false, $true) {
        Select-FileOperationFixtures $directory $names
        [void](Invoke-WinAppWindow @('send-keys', 'f2', '--via', 'send-input'))
        foreach ($field in @(@{Key='RenameFind'; Value='.txt'}, @{Key='RenameReplace'; Value='.log'})) {
            $editor = Wait-Step "Bulk rename input: $($field.Key)" {
                $editors = @(Get-FileOperationControl $field.Key ([ControlType]::Edit))
                if ($editors.Count -eq 1) { $editors[0] }
            }
            [void](Invoke-WinAppWindow @('set-value', $editor.Current.Name, $field.Value, '--type', 'Edit'))
        }
        Invoke-FileOperationButton 'Change'
        [void](Wait-Step 'One batch extension confirmation is visible' {
            @(Get-FileOperationControl 'OperationExtensionTitle' ([ControlType]::Text)).Count -eq 1
        })
        foreach ($name in $names) {
            if (!(Test-FileHash (Join-Path $directory $name) $hashes[$name])) { throw "Changed before approval: $name" }
        }
        if ($approve) { Invoke-FileOperationButton 'Rename' }
        else { Invoke-FileOperationButton 'Cancel' }
        $expected = if ($approve) { 'first.log', 'second.log' } else { $names }
        [void](Wait-Step "Expected names after confirmation (approved=$approve)" {
            $files = @(Get-ChildItem -LiteralPath $directory -Force)
            if ((($files.Name | Sort-Object) -join '|') -cne (($expected | Sort-Object) -join '|')) { return $false }
            for ($index = 0; $index -lt $names.Count; $index++) {
                if (!(Test-FileHash (Join-Path $directory $expected[$index]) $hashes[$names[$index]])) { return $false }
            }
            return $true
        })
        if (@(Get-FileOperationControl 'OperationExtensionTitle' ([ControlType]::Text)).Count) {
            throw 'An extension confirmation remains after the decision.'
        }
    }
}

function Add-DeleteCardFields($Elements, [hashtable]$Cards) {
    foreach ($element in $Elements) {
        if (!$element.isOffscreen -and $element.automationId -match '^StatusCenter\.Operation\.([0-9a-f]{32})\.(Title|State|Summary)$') {
            $id = $Matches[1]
            if (!$Cards.ContainsKey($id)) { $Cards[$id] = @{Id=$id; Title=''; State=''; Summary=''} }
            $Cards[$id][$Matches[2]] = $element.name
        }
        if ($element.children) { Add-DeleteCardFields $element.children $Cards }
    }
}

function Read-DeleteCard([string]$Stage, [string]$ExpectedState, [string[]]$PreviousId = @()) {
    [void](Invoke-WinAppWindow @('invoke', 'StatusCenterButton'))
    try {
        Wait-Step "$Stage deletion card verified" {
            $json = Invoke-WinAppWindow @('inspect', '--depth', '12', '--json')
            Set-Content -LiteralPath (Join-Path $workspace.Evidence "$Stage-uia.json") -Value $json
            $tree = ConvertFrom-Json -InputObject $json
            $cards = @{}
            foreach ($candidate in $tree.windows) { Add-DeleteCardFields $candidate.elements $cards }
            $matches = @($cards.Values | Where-Object {
                $_.Id -notin $PreviousId -and $_.Title -in '削除','Delete' -and $_.State -match $ExpectedState
            })
            if ($matches.Count -eq 1) { [pscustomobject]$matches[0] }
        }
    } finally { Send-DirTrailKeys '{ESC}' }
}

function Confirm-ReadOnlyCopy {
    $destinationRoot = $fixture
    $run.PermanentDelete = 'NotRun (requires UNC)'
    if ($UncTestRoot) {
        $remote = New-TestWorkspace $UncTestRoot 'DirTrail-ReadOnly'
        $destinationRoot = $remote.Data
        $run.UncWorkspace = $remote.Root
        $run.PermanentDelete = 'Pending'
        Write-Step "UNC fixture: $destinationRoot"
    }
    foreach ($case in 'Normal','ReadOnly','ReadOnlyLarge') {
        $from = [IO.Directory]::CreateDirectory((Join-Path $fixture "src-$case")).FullName
        $to = [IO.Directory]::CreateDirectory((Join-Path $destinationRoot "dst-$case")).FullName
        $marker = "marker-$case.txt"
        [IO.File]::WriteAllText((Join-Path $to $marker), $case)
        $names = @("a-$case.txt","b-$case.txt")
        [IO.File]::WriteAllText((Join-Path $from $names[0]), $case)
        $size = if ($case -eq 'ReadOnlyLarge') { 19969148 } else { 128 }
        $bytes = [byte[]]::new($size)
        [Random]::new(42).NextBytes($bytes)
        [IO.File]::WriteAllBytes((Join-Path $from $names[1]), $bytes)
        $paths = @($names | ForEach-Object { Join-Path $from $_ })
        $hashes = @(Get-FileHash -LiteralPath $paths | ForEach-Object Hash)
        $initial = [IO.File]::GetAttributes($from)
        $expected = if ($case -eq 'Normal') { $initial -band (-bnot [IO.FileAttributes]::ReadOnly) }
                    else { $initial -bor [IO.FileAttributes]::ReadOnly }
        [IO.File]::SetAttributes($from, $expected)
        try {
            $prior = @(Read-OperationEvidence Before | ForEach-Object Id)
            Set-PaneFolder 'Pane.Right' $to $marker
            Select-FileOperationFixtures $from $names
            Send-DirTrailKeys '^c'
            $sameFiles = {
                $files = [System.Windows.Forms.Clipboard]::GetFileDropList()
                $files.Count -eq 2 -and $files.Contains($paths[0]) -and $files.Contains($paths[1])
            }
            [void](Wait-Step "$case clipboard contains only both fixtures" $sameFiles)
            Select-Row @(Get-Rows $marker (Get-Control 'Pane.Right.FileList'))[0]
            if (!(& $sameFiles)) { throw 'Clipboard changed before paste.' }
            Send-DirTrailKeys '^v'
            $card = Read-OperationEvidence $case $prior @('コピー','Copy') "dst-$case"
            [void](Wait-Step "$case both copies visible" {
                $list = Get-Control 'Pane.Right.FileList'
                foreach ($name in $names) {
                    if (@(Get-Rows $name $list).Count -ne 1) { return $false }
                }
                return $true
            })
            $entries = [IO.Directory]::GetFileSystemEntries($to)
            if ($entries.Count -ne 3 -or ![IO.File]::Exists((Join-Path $to $marker)) -or
                [IO.Directory]::GetFileSystemEntries($from).Count -ne 2 -or [IO.File]::GetAttributes($from) -ne $expected) {
                throw "Fail: $case unexpected staging residue, contents or attributes. Destination: $entries"
            }
            for ($i = 0; $i -lt 2; $i++) {
                if (!(Test-FileHash $paths[$i] $hashes[$i]) -or !(Test-FileHash (Join-Path $to $names[$i]) $hashes[$i])) {
                    throw "Fail: $case file mismatch: $($names[$i])"
                }
            }
            Write-TestEvidence (Join-Path $workspace.Evidence "$case-disk.json") @{
                Operation=$card.Id; SourceAttributes=$expected.ToString(); Entries=$entries; SHA256=$hashes; Bytes=$size
            }
        } finally { [IO.File]::SetAttributes($from, $initial) }
    }
    if (!$UncTestRoot) { Write-Step 'SKIP: permanent deletion requires -UncTestRoot'; return }
    foreach ($case in 'Empty','Nested','Protected') {
        Confirm-ReadOnlyPermanentDelete $destinationRoot $case
    }
    $run.PermanentDelete = 'Pass'
    Set-PaneFolder 'Pane.Left' $source $fileName
    Set-PaneFolder 'Pane.Right' $target $markerName
    $run.UncCleanup = Remove-TestWorkspaceData $remote $UncTestRoot
    [IO.Directory]::Delete($remote.Evidence)
    [IO.File]::Delete((Join-Path $remote.Root '.dirtrail-test-owner'))
    [IO.Directory]::Delete($remote.Root)
}

function Confirm-ReadOnlyPermanentDelete([string]$Base, [string]$Case) {
    $parent = Join-Path $Base "delete-$Case"
    $name = "$Case-$([guid]::NewGuid().ToString('N'))"
    $victim = Join-Path $parent $name
    $leaf = if ($Case -eq 'Empty') { $victim } else { Join-Path $victim '0' }
    [void][IO.Directory]::CreateDirectory($leaf)
    $protected = Join-Path $leaf 'protected.txt'
    if ($Case -eq 'Protected') {
        [IO.File]::WriteAllText($protected, $name)
        $digest = (Get-FileHash -LiteralPath $protected).Hash
        [IO.File]::SetAttributes($protected, [IO.FileAttributes]::ReadOnly)
    }
    $original = [IO.File]::GetAttributes($leaf)
    [IO.File]::SetAttributes($leaf, ($original -bor [IO.FileAttributes]::ReadOnly))
    $prior = @(Read-OperationEvidence Before | ForEach-Object Id)
    Set-PaneFolder 'Pane.Left' $parent $name
    Select-Row @(Get-Rows $name (Get-Control 'Pane.Left.FileList'))[0]
    Send-DirTrailKeys '{DELETE}'
    [void](Wait-Step "$Case permanent delete prompt lists unique fixture" {
        $prompt = @(Get-FileOperationControl 'OperationPermanentDeleteTitle' ([ControlType]::Text))
        $prompt.Count -eq 1 -and $window.FindFirst([TreeScope]::Descendants,
            [PropertyCondition]::new([AutomationElement]::NameProperty, $parent))
    })
    Invoke-FileOperationButton 'PermanentDelete'
    if ($Case -eq 'Protected') {
        [void](Read-DeleteCard $Case '失敗|未完了|failed|incomplete' $prior)
        if (!(Test-FileHash $protected $digest) -or !([IO.File]::GetAttributes($protected) -band [IO.FileAttributes]::ReadOnly)) {
            throw 'Fail: protected file was changed or removed.'
        }
        [IO.File]::SetAttributes($leaf, $original)
    } else {
        [void](Read-DeleteCard $Case '^(完了|Completed)$' $prior)
        if ([IO.Directory]::GetFileSystemEntries($parent).Count) { throw "Fail: $victim still present." }
    }
}

function Confirm-LockedDeleteRetry {
    $directory = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Locked delete retry')).FullName
    $names = 'aaa-free.txt', 'zzz-locked.txt'
    $free = Join-Path $directory $names[0]
    $locked = Join-Path $directory $names[1]
    [IO.File]::WriteAllText($free, 'free')
    [IO.File]::WriteAllText($locked, 'locked')
    $hash = (Get-FileHash -LiteralPath $locked).Hash
    $lock = [IO.File]::Open($locked, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        Select-FileOperationFixtures $directory $names
        [void](Invoke-WinAppWindow @('send-keys', 'delete', '--via', 'send-input'))
        $firstRetry = Wait-Step 'Locked file retry dialog after unlocked file was removed' {
            $buttons = @(Get-FileOperationControl 'OperationRetry' ([ControlType]::Button))
            if ($buttons.Count -eq 1 -and ![IO.File]::Exists($free) -and (Test-FileHash $locked $hash)) { $buttons[0] }
        }
        $firstId = $firstRetry.GetRuntimeId() -join ','
        Invoke-FileOperationButton 'OperationRetry'
        [void](Wait-Step 'A new retry dialog is shown while the file is still locked' {
            $buttons = @(Get-FileOperationControl 'OperationRetry' ([ControlType]::Button))
            $buttons.Count -eq 1 -and ($buttons[0].GetRuntimeId() -join ',') -ne $firstId
        })
        Invoke-FileOperationButton 'Cancel'
        [void](Wait-Step 'Canceled retry settled without an unreviewed failure warning' {
            $button = Get-Control 'StatusCenterButton'
            $button -and $button.Current.Name -notmatch '失敗\s+\d+件|\d+\s+failed|待機|処理中|確認待ち|awaiting confirmation|in progress|running' -and
                !@(Get-FileOperationControl 'ShowDetails' ([ControlType]::Button)).Count -and
                !@(Get-FileOperationControl 'OperationRetry' ([ControlType]::Button)).Count
        })
        if (!(Test-FileHash $locked $hash) -or [IO.File]::Exists($free)) { throw 'Unexpected disk state after canceling retry.' }
        $reviewed = Read-DeleteCard 'ReviewedFailure' '失敗|未完了|failed|incomplete'
        Set-PaneFolder 'Pane.Left' $directory $names[1]
        $list = Get-Control 'Pane.Left.FileList'
        Select-Row (@(Get-Rows $names[1] $list)[0])
        [void](Invoke-WinAppWindow @('send-keys', 'delete', '--via', 'send-input'))
        [void](Wait-Step 'Retry is available for the remaining locked file' {
            @(Get-FileOperationControl 'OperationRetry' ([ControlType]::Button)).Count -eq 1
        })
        $lock.Dispose()
        Invoke-FileOperationButton 'OperationRetry'
        [void](Wait-Step 'Retry removed the remaining file' {
            @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0
        })
        [void](Read-DeleteCard 'RetryCompleted' '^(完了|Completed)$' $reviewed.Id)
    } finally {
        $lock.Dispose()
    }
}

function Confirm-DeleteShortcuts {
    $directory = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Delete shortcuts')).FullName
    $victimName = 'aaa-' + [guid]::NewGuid().ToString('N') + '.txt'
    $markerName = 'zzz-keep.txt'
    $victim = Join-Path $directory $victimName
    $marker = Join-Path $directory $markerName
    [IO.File]::WriteAllText($victim, 'delete shortcut fixture')
    [IO.File]::WriteAllText($marker, 'must not be deleted')
    $hash = (Get-FileHash -LiteralPath $victim).Hash
    $markerHash = (Get-FileHash -LiteralPath $marker).Hash

    function Send-DeleteShortcut([string]$Name, [ushort[]]$Keys) {
        if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) { throw "Lost foreground before $Name." }
        Write-Step "Shortcut: $Name"
        [DirTrailSmokeDesktop]::SendShortcut($Keys)
    }
    function Assert-VictimUnchanged([string]$Stage) {
        # Observe the negative case briefly, including asynchronous confirmation.
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            if (!(Test-FileHash $victim $hash) -or
                @(Get-FileOperationControl 'OperationPermanentDeleteTitle' ([ControlType]::Text)).Count) {
                throw "$Stage unexpectedly deleted the fixture or opened confirmation."
            }
            Start-Sleep -Milliseconds 100
        } while ($watch.ElapsedMilliseconds -lt 500)
        Write-Step "$Stage preserved the fixture."
    }

    Set-PaneFolder 'Pane.Left' $fixture 'Delete shortcuts'
    Select-Row (@(Get-Rows 'Delete shortcuts' (Get-Control 'Pane.Left.FileList'))[0])
    Send-DirTrailKeys '{ENTER}'
    Confirm-UnselectedFocusRow 'Pane.Left' $victimName
    Send-DeleteShortcut 'Ctrl+D (focus only)' @(0x11,0x44)
    Assert-VictimUnchanged 'Ctrl+D with no selection'
    Send-DeleteShortcut 'Shift+Delete (focus only)' @(0x10,0x2E)
    Assert-VictimUnchanged 'Shift+Delete with no selection'

    Select-Row (@(Get-Rows $victimName (Get-Control 'Pane.Left.FileList'))[0])
    [void](Open-AddressEditor 'Pane.Left')
    Send-DeleteShortcut 'Ctrl+D (address editor)' @(0x11,0x44)
    Assert-VictimUnchanged 'Ctrl+D during text input'
    Send-DeleteShortcut 'Shift+Delete (address editor)' @(0x10,0x2E)
    Assert-VictimUnchanged 'Shift+Delete during text input'
    Send-DirTrailKeys '{ESC}'

    Select-Row (@(Get-Rows $victimName (Get-Control 'Pane.Left.FileList'))[0])
    Send-DeleteShortcut 'Ctrl+D' @(0x11,0x44)
    [void](Wait-Step 'Ctrl+D removed selected file, preserved marker' {
        ![IO.File]::Exists($victim) -and (Test-FileHash $marker $markerHash)
    } 10)
    $recycled = Read-DeleteCard 'CtrlD' '^(完了|Completed)$'
    Select-Row (@(Get-Rows $markerName (Get-Control 'Pane.Left.FileList'))[0])
    Send-DirTrailKeys '^z'
    [void](Wait-Step 'Undo restored the recycled file with original contents' {
        $list = Get-Control 'Pane.Left.FileList'
        $list -and (Test-FileHash $victim $hash) -and @(Get-Rows $victimName $list).Count -eq 1
    } 10)

    Set-PaneFolder 'Pane.Right' $directory $victimName
    Select-Row (@(Get-Rows $victimName (Get-Control 'Pane.Right.FileList'))[0])
    Send-DeleteShortcut 'Shift+Delete (cancel)' @(0x10,0x2E)
    [void](Wait-Step 'Permanent deletion confirmation before any change' {
        @(Get-FileOperationControl 'OperationPermanentDeleteTitle' ([ControlType]::Text)).Count -eq 1 -and (Test-FileHash $victim $hash)
    } 5)
    Invoke-FileOperationButton 'Cancel'
    [void](Wait-Step 'Canceled confirmation closed' {
        !@(Get-FileOperationControl 'OperationPermanentDeleteTitle' ([ControlType]::Text)).Count
    } 5)
    Assert-VictimUnchanged 'Canceled permanent deletion'

    Select-Row (@(Get-Rows $victimName (Get-Control 'Pane.Right.FileList'))[0])
    Send-DeleteShortcut 'Shift+Delete (confirm)' @(0x10,0x2E)
    [void](Wait-Step 'Permanent deletion confirmation shown again' {
        @(Get-FileOperationControl 'OperationPermanentDeleteTitle' ([ControlType]::Text)).Count -eq 1 -and (Test-FileHash $victim $hash)
    } 5)
    Invoke-FileOperationButton 'PermanentDelete'
    [void](Wait-Step 'Permanent deletion removed only selected fixture' {
        ![IO.File]::Exists($victim) -and (Test-FileHash $marker $markerHash)
    } 10)
    # The unique fixture must not exist in the Windows Recycle Bin.
    $shell = New-Object -ComObject Shell.Application
    $bin = $shell.NameSpace(10)
    if (!$bin) { throw 'Could not inspect the Windows Recycle Bin.' }
    foreach ($item in $bin.Items()) {
        if ($item.Name -eq $victimName -or $item.Name -eq [IO.Path]::GetFileNameWithoutExtension($victimName)) {
            throw 'Shift+Delete recycled the fixture instead of permanently deleting it.'
        }
    }
    Write-TestEvidence (Join-Path $workspace.Evidence 'delete-shortcuts.json') @{
        CtrlD = 'Recycled and restored'; ShiftDelete = 'Canceled and permanently deleted';
        FocusOnly = 'Preserved'; TextInput = 'Preserved'; UnselectedMarker = 'Preserved'; RecycleOperationId = $recycled.Id
    }
}
