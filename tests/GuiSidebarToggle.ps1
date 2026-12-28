using namespace System.Windows.Automation

function Get-SidebarSnapshot {
    $command = Get-Control 'SidebarCommand'
    $left = Get-Control 'Pane.Left.FileList'
    if (!$command -or !$left) { return }
    $right = Get-Control 'Pane.Right.FileList'
    $places = Get-Control 'Sidebar.Places.Heading'
    $history = Get-Control 'Sidebar.History.Heading'
    $splitter = Get-Control 'SidebarSplitter'
    $preview = Get-Control 'PreviewCommand'
    [pscustomobject]@{
        Checked = ([TogglePattern]$command.GetCurrentPattern([TogglePattern]::Pattern)).Current.ToggleState -eq [ToggleState]::On
        Places = $null -ne $places; History = $null -ne $history; Splitter = $null -ne $splitter
        HistoryBody = $null -ne (Get-Control 'Sidebar.History.Search')
        LeftWidth = $left.Current.BoundingRectangle.Width
        RightWidth = if ($right) { $right.Current.BoundingRectangle.Width } else { 0 }
        PreviewChecked = $preview -and ([TogglePattern]$preview.GetCurrentPattern([TogglePattern]::Pattern)).Current.ToggleState -eq [ToggleState]::On
        PreviewShown = $null -ne (Get-Control 'PreviewSplitter')
    }
}

function Confirm-SidebarState([bool]$Visible) {
    Wait-Step "Sidebar visible=$Visible (toggle, controls and splitter)" {
        $state = Get-SidebarSnapshot
        if ($state -and $state.Checked -eq $Visible -and $state.Places -eq $Visible -and
            $state.History -eq $Visible -and $state.Splitter -eq $Visible) { $state }
    } 5
}

function Confirm-SidebarToggle {
    $markers = @{ 'Pane.Left' = 'left-sidebar.txt'; 'Pane.Right' = 'right-sidebar.txt' }
    $paths = @{}
    $tabCounts = @{}
    foreach ($paneId in 'Pane.Left','Pane.Right') {
        $paths[$paneId] = [IO.Directory]::CreateDirectory((Join-Path $fixture "$paneId-sidebar")).FullName
        [IO.File]::WriteAllText((Join-Path $paths[$paneId] $markers[$paneId]), 'sidebar fixture')
        Set-PaneFolder $paneId $paths[$paneId] $markers[$paneId]
        Select-Row (@(Get-Rows $markers[$paneId] (Get-Control "$paneId.FileList"))[0])
        $tabCounts[$paneId] = @(Get-PaneTabItems $paneId).Count
    }
    [void](Invoke-WinAppWindow @('invoke','Sidebar.History.Heading'))
    [void](Wait-Step 'History section collapsed' { !(Get-Control 'Sidebar.History.Search') } 5)
    Select-Row (@(Get-Rows $markers['Pane.Left'] (Get-Control 'Pane.Left.FileList'))[0])
    $shown = Confirm-SidebarState $true
    Confirm-RegionKey $false 'Places'
    Send-Shortcut 'Ctrl+B from sidebar' @(0x11,0x42)
    $hidden = Confirm-SidebarState $false
    [void](Wait-Step 'Focus returned to the same pane file list' { (Get-RegionFocusSnapshot).Region -eq 'Left.FileList' } 3)
    if ($hidden.LeftWidth -le $shown.LeftWidth -or $hidden.RightWidth -le $shown.RightWidth) {
        throw 'Hiding the sidebar did not widen both file lists.'
    }
    Confirm-RegionSelections $markers $tabCounts
    Confirm-RegionKey $false 'Left.Address'
    Confirm-RegionKey $true 'Left.FileList'

    [void](Invoke-WinAppWindow @('click','SidebarCommand'))
    $restored = Confirm-SidebarState $true
    if ([Math]::Abs($shown.LeftWidth-$restored.LeftWidth) -gt 10 -or
        [Math]::Abs($shown.RightWidth-$restored.RightWidth) -gt 10 -or $restored.HistoryBody) {
        throw 'Showing the sidebar did not restore width or the collapsed history section.'
    }
    Confirm-RegionSelections $markers $tabCounts

    Select-Row (@(Get-Rows $markers['Pane.Left'] (Get-Control 'Pane.Left.FileList'))[0])
    Send-Shortcut 'Ctrl+Shift+S (single pane)' @(0x11,0x10,0x53)
    [void](Wait-Step 'Single left pane' { !(Get-Control 'Pane.Right.FileList') -and (Get-Control 'Pane.Left.FileList') } 5)
    Send-Shortcut 'Alt+P (show preview)' @(0x12,0x50)
    $singleShown = Wait-Step 'Preview requested with sidebar visible' {
        $state = Get-SidebarSnapshot
        if ($state.Checked -and $state.PreviewChecked) { $state }
    } 5
    Send-Shortcut 'Ctrl+B (single pane with preview)' @(0x11,0x42)
    $singleHidden = Confirm-SidebarState $false
    if (!$singleHidden.PreviewChecked -or ($singleShown.PreviewShown -and !$singleHidden.PreviewShown)) {
        throw 'Toggling the sidebar unexpectedly disabled preview.'
    }
    $settingsPath = Join-Path $profileDirectory 'settings.json'
    $saved = Wait-Step 'Hidden sidebar state and independent widths saved' {
        try { $prefs = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json -ErrorAction Stop } catch { return }
        if ($prefs.SidebarVisible -eq $false -and $prefs.SidebarWidth -eq 260 -and
            $prefs.PreviewVisible -and $prefs.PreviewWidth -eq 320 -and $prefs.DualPane -eq $false) { $prefs }
    } 5
    Stop-GuiRegressionApp
    Start-GuiRegressionApp
    $afterRestart = Confirm-SidebarState $false
    if (!$afterRestart.PreviewChecked -or $afterRestart.RightWidth) { throw 'Single-pane or preview state not restored.' }
    [void](Wait-Step 'Restored left location' { $list=Get-Control 'Pane.Left.FileList'; if ($list) { Get-Rows $markers['Pane.Left'] $list } } 5)

    # Use the existing background context-menu command, not a test-only API.
    Set-PaneFolder 'Pane.Left' $fixture ([IO.Path]::GetFileName($paths['Pane.Left']))
    Select-Row (@(Get-Rows ([IO.Path]::GetFileName($paths['Pane.Left'])) (Get-Control 'Pane.Left.FileList'))[0])
    Send-DirTrailKeys '{ENTER}'
    Confirm-UnselectedFocusRow 'Pane.Left' $markers['Pane.Left']
    [void](Confirm-SidebarState $false)
    Send-Shortcut 'Shift+F10 (background context menu)' @(0x10,0x79)
    $reveal = Wait-Step 'Show current location in tree menu item' {
        Find-ShortcutElement ([ControlType]::MenuItem) @(Get-ShortcutNames 'MenuRevealTree')
    } 5
    ([InvokePattern]$reveal.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
    $revealed = Confirm-SidebarState $true
    if ($revealed.HistoryBody -or !$revealed.PreviewChecked) { throw 'Reveal changed history layout or preview state.' }
    Write-TestEvidence (Join-Path $workspace.Evidence 'sidebar-toggle.json') @{
        Shown=$shown; Hidden=$hidden; Restored=$restored; SingleShown=$singleShown; SingleHidden=$singleHidden
        SavedWidth=$saved.SidebarWidth; AfterRestart=$afterRestart; Revealed=$revealed; RestartPid=$appProcessId
    }
}
