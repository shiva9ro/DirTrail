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

function Read-DeleteCard([string]$Stage, [string]$ExpectedState, [string]$PreviousId = '') {
    [void](Invoke-WinAppWindow @('invoke', 'StatusCenterButton'))
    try {
        Wait-Step "$Stage deletion card verified" {
            $json = Invoke-WinAppWindow @('inspect', '--depth', '12', '--json')
            Set-Content -LiteralPath (Join-Path $workspace.Evidence "$Stage-uia.json") -Value $json
            $tree = ConvertFrom-Json -InputObject $json
            $cards = @{}
            foreach ($candidate in $tree.windows) { Add-DeleteCardFields $candidate.elements $cards }
            $matches = @($cards.Values | Where-Object {
                $_.Id -ne $PreviousId -and $_.Title -in '削除','Delete' -and $_.State -match $ExpectedState
            })
            if ($matches.Count -eq 1) { [pscustomobject]$matches[0] }
        }
    } finally { Send-DirTrailKeys '{ESC}' }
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
