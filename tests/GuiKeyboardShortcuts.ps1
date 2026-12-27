using namespace System.Windows.Automation

function Send-Shortcut([string]$Name, [ushort[]]$Keys) {
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) {
        throw "DirTrail lost foreground before $Name."
    }
    Write-Step "Shortcut: $Name"
    [DirTrailSmokeDesktop]::SendShortcut($Keys)
}

function Find-ShortcutElement([ControlType]$Type, [string[]]$Names) {
    $owner = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
    $condition = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, $Type)
    foreach ($root in @($window) + @([AutomationElement]::RootElement.FindAll([TreeScope]::Children, $owner))) {
        foreach ($element in $root.FindAll([TreeScope]::Descendants, $condition)) {
            if (!$element.Current.IsOffscreen -and $element.Current.Name -in $Names) { return $element }
        }
    }
}

function Get-ShortcutNames([string]$Key) {
    foreach ($resource in 'Strings.resx','Strings.ja.resx') {
        $xml = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot "../Localization/$resource") -Raw)
        ($xml.root.data | Where-Object name -ceq $Key).value
    }
}

function Get-SavedShortcutViewMode([string]$Folder) {
    $path = Join-Path $profileDirectory 'folder-views.json'
    try {
        $views = Get-Content -LiteralPath $path -Raw -ErrorAction Stop | ConvertFrom-Json -AsHashtable -ErrorAction Stop
        if ($views -and $views.Contains($Folder) -and $null -ne $views[$Folder].ViewMode) {
            return [int]$views[$Folder].ViewMode
        }
    } catch {
        # The app writes this file asynchronously; retry during the existing wait.
    }
}

function Get-ShortcutFocusOwner {
    $element = [AutomationElement]::FocusedElement
    while ($element -and $element.Current.ProcessId -eq $appProcessId) {
        if ($element.Current.AutomationId -match '^Pane\.(Left|Right)(\.FileList)?$') {
            return $element.Current.AutomationId
        }
        $element = [TreeWalker]::RawViewWalker.GetParent($element)
    }
}

function Confirm-ShortcutViewMode([string]$PaneId, [string]$Folder, [string]$Resource, [int]$ExpectedMode,
    [string]$OtherFolder, $OtherExpectedMode) {
    try {
        [void](Wait-Step "$PaneId selected view $Resource (ViewMode=$ExpectedMode)" {
            $actual = Get-SavedShortcutViewMode $Folder
            if ($null -eq $actual -or $actual -ne $ExpectedMode -or
                (Get-SavedShortcutViewMode $OtherFolder) -ne $OtherExpectedMode -or
                (Get-ShortcutFocusOwner) -ne "$PaneId.FileList") { return $false }
            $list = Get-Control "$PaneId.FileList"
            if (!$list) { return $false }
            $rows = @(Get-Rows 'marker.txt' $list)
            $rows.Count -eq 1 -and ([SelectionItemPattern]$rows[0].GetCurrentPattern([SelectionItemPattern]::Pattern)).Current.IsSelected
        } 5)
        Write-Step "$PaneId saved ViewMode: expected=$ExpectedMode actual=$(Get-SavedShortcutViewMode $Folder); focus=$(Get-ShortcutFocusOwner); other=$(Get-SavedShortcutViewMode $OtherFolder)"
    } catch {
        $failure = $_
        $actual = Get-SavedShortcutViewMode $Folder
        $otherActual = Get-SavedShortcutViewMode $OtherFolder
        $focusOwner = Get-ShortcutFocusOwner
        Write-Step "$PaneId view verification failed: folder=$Folder expected=$ExpectedMode actual=$actual otherExpected=$OtherExpectedMode otherActual=$otherActual focus=$focusOwner"
        $diagnostic = [ordered]@{
            Pane = $PaneId; Folder = $Folder; Resource = $Resource
            ExpectedMode = $ExpectedMode; ActualMode = $actual
            OtherFolder = $OtherFolder; OtherExpectedMode = $OtherExpectedMode; OtherActualMode = $otherActual
            FocusOwner = $focusOwner
            ViewControls = @(); DiagnosticError = $null
        }
        $prefix = Join-Path $workspace.Evidence "$PaneId-View-$Resource"
        try {
            $condition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'ViewCommand')
            $diagnostic.ViewControls = @(
                foreach ($control in $window.FindAll([TreeScope]::Descendants, $condition)) {
                    @{ Name = $control.Current.Name; AutomationId = $control.Current.AutomationId
                        IsOffscreen = $control.Current.IsOffscreen; ClassName = $control.Current.ClassName }
                }
            )
            $tree = Invoke-WinAppWindow @('inspect','--depth','12','--json')
            [IO.File]::WriteAllText("$prefix-uia.json", $tree)
        } catch {
            $diagnostic.DiagnosticError = $_.Exception.Message
            Write-Step "View UIA diagnostic failed: $($diagnostic.DiagnosticError)"
        }
        Write-TestEvidence "$prefix.json" $diagnostic
        throw $failure
    }
}

function Confirm-ShortcutAddress([string]$PaneId, [string]$Path, [string]$Name, [ushort[]]$Keys) {
    Send-Shortcut $Name $Keys
    [void](Wait-Step "$PaneId $Name focused correct address" {
        $value = Get-AddressValuePattern "$PaneId.AddressEditor"
        $value -and $value.Current.Value -eq $Path
    } 5)
    Send-DirTrailKeys '{ESC}'
}

function Get-SelectedShortcutTabIndex([string]$PaneId) {
    $tabs = @(Get-PaneTabItems $PaneId)
    $selected = @(for ($i = 0; $i -lt $tabs.Count; $i++) {
        $pattern = $null
        if ($tabs[$i].TryGetCurrentPattern([SelectionItemPattern]::Pattern, [ref]$pattern) -and
            $pattern.Current.IsSelected) { $i }
    })
    if ($selected.Count -eq 1) { return $selected[0] }
}

function Confirm-RelativeTabShortcut([string]$PaneId, [bool]$Previous, [string]$FocusedRowName) {
    $row = Wait-Step "$PaneId relative tab shortcut row available: $FocusedRowName" {
        $list = Get-Control "$PaneId.FileList"
        if (!$list) { return }
        $rows = @(Get-Rows $FocusedRowName $list)
        if ($rows.Count -eq 1) { $rows[0] }
    } 5
    Select-Row $row
    $count = @(Get-PaneTabItems $PaneId).Count
    $before = Get-SelectedShortcutTabIndex $PaneId
    if ($count -lt 2 -or $null -eq $before) { throw "$PaneId could not establish selected tab before relative navigation." }
    $otherPaneId = if ($PaneId -eq 'Pane.Left') { 'Pane.Right' } else { 'Pane.Left' }
    $otherCount = @(Get-PaneTabItems $otherPaneId).Count
    $otherBefore = Get-SelectedShortcutTabIndex $otherPaneId
    if ($otherCount -lt 1 -or $null -eq $otherBefore) { throw "$otherPaneId could not establish selected tab before relative navigation." }
    $name = if ($Previous) { 'Ctrl+PageUp' } else { 'Ctrl+PageDown' }
    $offset = if ($Previous) { -1 } else { 1 }
    $expected = ($before + $offset + $count) % $count
    $key = if ($Previous) { 0x21 } else { 0x22 }
    if ((Get-ShortcutFocusOwner) -ne "$PaneId.FileList") { throw "$PaneId file list is not focused before relative navigation." }
    Write-Step "$PaneId $name scan-code input: before=$before expected=$expected count=$count focus=$(Get-ShortcutFocusOwner) other=$otherBefore"
    Send-Shortcut $name @(0x11,$key)
    try {
        [void](Wait-Step "$PaneId $name selected tab index $expected" {
            $actual = Get-SelectedShortcutTabIndex $PaneId
            $null -ne $actual -and $actual -eq $expected -and @(Get-PaneTabItems $PaneId).Count -eq $count -and
                (Get-SelectedShortcutTabIndex $otherPaneId) -eq $otherBefore -and @(Get-PaneTabItems $otherPaneId).Count -eq $otherCount
        } 5)
    } catch {
        Write-Step "$PaneId $name failed: before=$before expected=$expected actual=$(Get-SelectedShortcutTabIndex $PaneId) focus=$(Get-ShortcutFocusOwner) otherBefore=$otherBefore otherActual=$(Get-SelectedShortcutTabIndex $otherPaneId)"
        throw
    }
}

function Confirm-ShortcutWindow([string]$Name, [ushort[]]$Keys, [string[]]$Titles) {
    Send-Shortcut $Name $Keys
    $opened = Wait-Step "$Name opened matching window" {
        $owner = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
        [AutomationElement]::RootElement.FindAll([TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -in $Titles -and !$_.Current.IsOffscreen } |
            Select-Object -First 1
    } 5
    ([WindowPattern]$opened.GetCurrentPattern([WindowPattern]::Pattern)).Close()
    [void](Wait-Step "$Name secondary window closed" {
        $owner = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
        !(@([AutomationElement]::RootElement.FindAll([TreeScope]::Children, $owner) |
            Where-Object { $_.Current.Name -in $Titles -and !$_.Current.IsOffscreen }).Count)
    } 5)
    [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
    [void](Wait-Step 'Main window foreground restored' { [DirTrailSmokeDesktop]::GetForegroundWindow() -eq $windowHandle } 5)
}

function Confirm-NewItemShortcut([string]$PaneId, [string]$Folder, [string]$Marker, [string]$Label, [ushort]$Key, [string]$Extension) {
    Select-Row @(Get-Rows $Marker (Get-Control "$PaneId.FileList"))[0]
    $before = @(Get-ChildItem -LiteralPath $Folder -Force | ForEach-Object FullName)
    Send-Shortcut 'Alt+N' @(0x12,0x4E)
    [void](Wait-Step "New menu contains $Label" {
        Find-ShortcutElement ([ControlType]::MenuItem) @(Get-ShortcutNames $Label)
    } 5)
    Send-Shortcut "New menu $Label" @($Key)
    if ($Extension -eq '.lnk') {
        $edit = Wait-Step 'Shortcut target edit' { Find-ShortcutElement ([ControlType]::Edit) @(Get-ShortcutNames 'ShortcutTarget') } 5
        ([ValuePattern]$edit.GetCurrentPattern([ValuePattern]::Pattern)).SetValue((Join-Path $Folder $Marker))
        $create = Wait-Step 'Shortcut create button' { Find-ShortcutElement ([ControlType]::Button) @(Get-ShortcutNames 'CreateShortcut') } 5
        ([InvokePattern]$create.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
    }
    $created = Wait-Step "$Label exists on disk" {
        $items = @(Get-ChildItem -LiteralPath $Folder -Force | Where-Object FullName -notin $before)
        if ($items.Count -eq 1 -and (($Extension -eq '' -and $items[0].PSIsContainer) -or
            ($Extension -ne '' -and !$items[0].PSIsContainer -and $items[0].Extension -eq $Extension))) { $items[0] }
    } 5
    [void](Wait-Step "$Label inline editor focused" {
        $focused = [AutomationElement]::FocusedElement
        if ($focused.Current.ProcessId -ne $appProcessId -or $focused.Current.ControlType -ne [ControlType]::Edit) { return }
        for ($parent = $focused; $parent; $parent = [TreeWalker]::RawViewWalker.GetParent($parent)) {
            if ($parent.Current.AutomationId -like "$PaneId.FileItem.*") { return $true }
        }
    } 5)
    # File-name editing must not trigger another creation or switch a tab.
    $tabs = @(Get-PaneTabItems $PaneId).Count
    Send-Shortcut 'Alt+N while renaming (must not create)' @(0x12,0x4E)
    Send-Shortcut 'Ctrl+1 while renaming (must not switch)' @(0x11,0x31)
    if ([AutomationElement]::FocusedElement.Current.ControlType -ne [ControlType]::Edit -or
        @(Get-PaneTabItems $PaneId).Count -ne $tabs) { throw 'Shortcut interrupted inline name editing.' }
    Send-DirTrailKeys '{ENTER}'
    [void](Wait-Step "$Label name editing completed" {
        @(Get-Rows $created.Name (Get-Control "$PaneId.FileList")).Count -eq 1 -and
        [AutomationElement]::FocusedElement.Current.ControlType -ne [ControlType]::Edit
    } 5)
    if (@(Get-ChildItem -LiteralPath $Folder -Force | Where-Object FullName -notin $before).Count -ne 1) {
        throw "$Label created unexpected additional files."
    }
}

function Confirm-AdditionalKeyboardShortcuts {
    $left = Join-Path $fixture 'Shortcut-Left'
    $right = Join-Path $fixture 'Shortcut-Right'
    foreach ($dir in $left,$right) {
        [void][IO.Directory]::CreateDirectory($dir)
        [IO.File]::WriteAllText((Join-Path $dir 'marker.txt'), $dir)
        [IO.File]::WriteAllText((Join-Path $dir 'hidden.txt'), 'hidden')
        [IO.File]::SetAttributes((Join-Path $dir 'hidden.txt'), [IO.FileAttributes]::Hidden)
    }
    [IO.File]::WriteAllText((Join-Path $left 'copy-key.txt'), 'copy-key fixture')
    [IO.File]::WriteAllText((Join-Path $right 'move-key.txt'), 'move-key fixture')
    [IO.File]::WriteAllText((Join-Path $right 'copy-back.txt'), 'copy-back fixture')
    [IO.File]::WriteAllText((Join-Path $left 'move-back.txt'), 'move-back fixture')
    Set-PaneFolder 'Pane.Left' $left 'marker.txt'
    Set-PaneFolder 'Pane.Right' $right 'marker.txt'

    foreach ($paneId in 'Pane.Left','Pane.Right') {
        $folder = if ($paneId -eq 'Pane.Left') { $left } else { $right }
        Select-Row @(Get-Rows 'marker.txt' (Get-Control "$paneId.FileList"))[0]
        Confirm-ShortcutAddress $paneId $folder 'Alt+D' @(0x12,0x44)
        Confirm-ShortcutAddress $paneId $folder 'F4' @(0x73)
        $initialHidden = @(Get-Rows 'hidden.txt' (Get-Control "$paneId.FileList")).Count
        Send-Shortcut 'Ctrl+H' @(0x11,0x48)
        [void](Wait-Step "$paneId hidden file visibility changed" {
            @(Get-Rows 'hidden.txt' (Get-Control "$paneId.FileList")).Count -ne $initialHidden
        } 5)
        Send-Shortcut 'Ctrl+H restore' @(0x11,0x48)
        [void](Wait-Step "$paneId hidden file visibility restored" {
            @(Get-Rows 'hidden.txt' (Get-Control "$paneId.FileList")).Count -eq $initialHidden
        } 5)
        $otherFolder = if ($paneId -eq 'Pane.Left') { $right } else { $left }
        $otherExpectedMode = Get-SavedShortcutViewMode $otherFolder
        foreach ($mode in @(
            @{ Key=0x31; Resource='ExtraLargeIcons'; ViewMode=4 }, @{ Key=0x32; Resource='LargeIcons'; ViewMode=3 },
            @{ Key=0x33; Resource='MediumIcons'; ViewMode=2 }, @{ Key=0x35; Resource='List'; ViewMode=1 },
            @{ Key=0x36; Resource='Details'; ViewMode=0 }
        )) {
            Send-Shortcut "Ctrl+Shift+$($mode.Resource)" @(0x11,0x10,$mode.Key)
            Confirm-ShortcutViewMode $paneId $folder $mode.Resource $mode.ViewMode $otherFolder $otherExpectedMode
        }
        Select-Row @(Get-Rows 'marker.txt' (Get-Control "$paneId.FileList"))[0]
        foreach ($key in @(@{ Name='Shift+F10'; Keys=@(0x10,0x79) }, @{ Name='Menu'; Keys=@(0x5D) })) {
            Send-Shortcut $key.Name $key.Keys
            [void](Wait-Step "$paneId context menu opened by $($key.Name)" {
                Find-ShortcutElement ([ControlType]::MenuItem) @('New','新規作成','Properties (Alt+Enter)','プロパティ (Alt+Enter)')
            } 5)
            Send-DirTrailKeys '{ESC}'
            $selected = @(Get-Rows 'marker.txt' (Get-Control "$paneId.FileList"))[0]
            if (!([SelectionItemPattern]$selected.GetCurrentPattern([SelectionItemPattern]::Pattern)).Current.IsSelected) {
                throw "$($key.Name) changed selected file."
            }
            Select-Row $selected
        }
        # More than one tab already exists from the original navigation regression.
        Send-Shortcut 'Ctrl+1' @(0x11,0x31)
        Set-PaneFolder $paneId $fixture 'Shortcut-Left'
        Send-Shortcut 'Ctrl+2' @(0x11,0x32)
        Set-PaneFolder $paneId $folder 'marker.txt'
        Send-Shortcut 'Ctrl+1' @(0x11,0x31)
        Confirm-ShortcutAddress $paneId $fixture 'Alt+D after first tab' @(0x12,0x44)
        Send-Shortcut 'Ctrl+2' @(0x11,0x32)
        Confirm-ShortcutAddress $paneId $folder 'Alt+D after second tab' @(0x12,0x44)
        Send-Shortcut 'Ctrl+9' @(0x11,0x39)
        Set-PaneFolder $paneId $folder 'marker.txt'
        Send-Shortcut 'Ctrl+1' @(0x11,0x31)
        Confirm-ShortcutAddress $paneId $fixture 'Alt+D after Ctrl+1' @(0x12,0x44)
        Confirm-RelativeTabShortcut $paneId $true 'Shortcut-Left'
        Confirm-ShortcutAddress $paneId $folder 'Alt+D after wrapping to last tab' @(0x12,0x44)
        Confirm-RelativeTabShortcut $paneId $false 'marker.txt'
        Confirm-ShortcutAddress $paneId $fixture 'Alt+D after wrapping to first tab' @(0x12,0x44)
        Send-Shortcut 'Ctrl+9' @(0x11,0x39)
        Confirm-ShortcutAddress $paneId $folder 'Alt+D after Ctrl+9' @(0x12,0x44)
        $tabs = @(Get-PaneTabItems $paneId).Count
        Send-Shortcut 'Ctrl+F4' @(0x11,0x73)
        [void](Wait-Step "$paneId Ctrl+F4 closed one tab" { @(Get-PaneTabItems $paneId).Count -eq $tabs-1 } 5)
        Set-PaneFolder $paneId $folder 'marker.txt'
    }

    Select-Row @(Get-Rows 'copy-key.txt' (Get-Control 'Pane.Left.FileList'))[0]
    $hash = (Get-FileHash -LiteralPath (Join-Path $left 'copy-key.txt')).Hash
    Send-Shortcut 'Alt+C' @(0x12,0x43)
    [void](Wait-Step 'Copy exists in both panes with expected hash' {
        (Test-FileHash (Join-Path $right 'copy-key.txt') $hash) -and (Test-FileHash (Join-Path $left 'copy-key.txt') $hash)
    } 5)
    Select-Row @(Get-Rows 'move-key.txt' (Get-Control 'Pane.Right.FileList'))[0]
    $hash = (Get-FileHash -LiteralPath (Join-Path $right 'move-key.txt')).Hash
    Send-Shortcut 'Alt+M' @(0x12,0x4D)
    [void](Wait-Step 'Move removed source and preserved destination hash' {
        !(Test-Path -LiteralPath (Join-Path $right 'move-key.txt')) -and (Test-FileHash (Join-Path $left 'move-key.txt') $hash)
    } 5)
    Select-Row @(Get-Rows 'copy-back.txt' (Get-Control 'Pane.Right.FileList'))[0]
    $hash = (Get-FileHash -LiteralPath (Join-Path $right 'copy-back.txt')).Hash
    Send-Shortcut 'Alt+C right to left' @(0x12,0x43)
    [void](Wait-Step 'Reverse copy preserves both hashes' {
        (Test-FileHash (Join-Path $left 'copy-back.txt') $hash) -and (Test-FileHash (Join-Path $right 'copy-back.txt') $hash)
    } 5)
    Select-Row @(Get-Rows 'move-back.txt' (Get-Control 'Pane.Left.FileList'))[0]
    $hash = (Get-FileHash -LiteralPath (Join-Path $left 'move-back.txt')).Hash
    Send-Shortcut 'Alt+M left to right' @(0x12,0x4D)
    [void](Wait-Step 'Reverse move preserves hash and removes source' {
        !(Test-Path -LiteralPath (Join-Path $left 'move-back.txt')) -and (Test-FileHash (Join-Path $right 'move-back.txt') $hash)
    } 5)
    foreach ($item in @(
        @{ Label='NewFolderShortcut'; Key=0x46; Extension='' },
        @{ Label='NewShellShortcut'; Key=0x53; Extension='.lnk' },
        @{ Label='TextDocument'; Key=0x54; Extension='.txt' },
        @{ Label='ExcelWorkbook'; Key=0x58; Extension='.xlsx' },
        @{ Label='WordDocument'; Key=0x57; Extension='.docx' },
        @{ Label='PowerPointPresentation'; Key=0x50; Extension='.pptx' }
    )) {
        Confirm-NewItemShortcut 'Pane.Left' $left 'marker.txt' $item.Label $item.Key $item.Extension
    }
    Confirm-NewItemShortcut 'Pane.Right' $right 'marker.txt' 'TextDocument' 0x54 '.txt'
    Select-Row @(Get-Rows 'marker.txt' (Get-Control 'Pane.Left.FileList'))[0]
    $preview = Get-Control 'PreviewCommand'
    $initial = ([TogglePattern]$preview.GetCurrentPattern([TogglePattern]::Pattern)).Current.ToggleState
    Send-Shortcut 'Alt+P' @(0x12,0x50)
    [void](Wait-Step 'Preview toggled' {
        ([TogglePattern](Get-Control 'PreviewCommand').GetCurrentPattern([TogglePattern]::Pattern)).Current.ToggleState -ne $initial
    } 5)
    Send-Shortcut 'Alt+P restore' @(0x12,0x50)
    [void](Wait-Step 'Preview restored' {
        ([TogglePattern](Get-Control 'PreviewCommand').GetCurrentPattern([TogglePattern]::Pattern)).Current.ToggleState -eq $initial
    } 5)
    function Get-RefreshCount {
        $logs = @(Get-ChildItem -LiteralPath (Join-Path $profileDirectory 'Logs') -File -Filter "DirTrail-*-p${appProcessId}-*.log*")
        @(foreach ($entry in $logs) {
            Select-String -LiteralPath $entry.FullName -Pattern 'action=read-end pane=LeftPane .*caller=LoadDirectory requested=.*outcome=(success|unchanged)'
        }).Count
    }
    $beforeRefresh = Get-RefreshCount
    Send-Shortcut 'Ctrl+R' @(0x11,0x52)
    [void](Wait-Step 'Ctrl+R completed foreground refresh (existing diagnostic log)' {
        (Get-RefreshCount) -gt $beforeRefresh
    } 5)
    Confirm-ShortcutAddress 'Pane.Left' $left 'Alt+D after Ctrl+R' @(0x12,0x44)
    Send-Shortcut 'Ctrl+Tab existing pane switch' @(0x11,0x09)
    Confirm-ShortcutAddress 'Pane.Right' $right 'Alt+D after Ctrl+Tab' @(0x12,0x44)
    Send-Shortcut 'Ctrl+Tab return' @(0x11,0x09)
    Confirm-ShortcutAddress 'Pane.Left' $left 'Alt+D after Ctrl+Tab return' @(0x12,0x44)
    Confirm-ShortcutWindow 'Ctrl+E' @(0x11,0x45) @(Get-ShortcutNames 'SearchTitle')
    Confirm-ShortcutWindow 'F3' @(0x72) @(Get-ShortcutNames 'SearchTitle')
    Confirm-ShortcutWindow 'Ctrl+comma' @(0x11,0xBC) @('DirTrail — Settings','DirTrail — 設定')
    Write-TestEvidence (Join-Path $workspace.Evidence 'additional-shortcuts.json') @{
        Left=$left; Right=$right; Result='Pass'; Copy=(Join-Path $right 'copy-key.txt'); Move=(Join-Path $left 'move-key.txt')
    }
}
