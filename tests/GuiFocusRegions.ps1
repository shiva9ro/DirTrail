using namespace System.Windows.Automation

function Get-RegionFocusSnapshot {
    $focused = [AutomationElement]::FocusedElement
    if (!$focused -or $focused.Current.ProcessId -ne $appProcessId) { return }
    $ids = @(for ($node = $focused; $node -and $node.Current.ProcessId -eq $appProcessId;
        $node = [TreeWalker]::RawViewWalker.GetParent($node)) {
        $id = $node.Current.AutomationId
        if ($id) { $id }
    })
    $region = if ($ids -match '^Sidebar\.Places\.') { 'Places' }
        elseif ($ids -match '^Sidebar\.History\.') { 'History' }
        elseif ($ids -match '^Pane\.(Left|Right)\.(AddressEditor|AddressCrumbs|EditAddress|BackButton|ForwardButton|ParentButton|RefreshButton|ToggleFilterButton|FilterBox|ClosePaneButton)$') {
            if ($ids -match '^Pane\.Left\.') { 'Left.Address' } else { 'Right.Address' }
        } elseif ($ids -match '^Pane\.(Left|Right)\.(FileList|FileItem\.)') {
            if ($ids -match '^Pane\.Left\.') { 'Left.FileList' } else { 'Right.FileList' }
        } elseif ($ids -match '^(SharedCommands|NewCommand|CutCommand|CopyCommand|PasteCommand|RenameCommand|DeleteCommand|CopyPathCommand|FolderPathCommand|CompareCommand|FolderAppCommand|SidebarCommand|PaneModeCommand|PreviewCommand|ViewCommand|StatusCenterButton)$') { 'Toolbar' }
        else { 'Other' }
    [pscustomobject]@{
        Region = $region; Ids = $ids; Name = $focused.Current.Name
        RuntimeId = $focused.GetRuntimeId() -join ','
    }
}

function Confirm-RegionKey([bool]$Reverse, [string]$Expected) {
    $name = if ($Reverse) { 'Shift+F6' } else { 'F6' }
    $keys = if ($Reverse) { @(0x10,0x75) } else { @(0x75) }
    Send-Shortcut "$name -> $Expected" $keys
    try {
        $snapshot = Wait-Step "$name reached $Expected" {
            $state = Get-RegionFocusSnapshot
            if ($state.Region -eq $Expected) { $state }
        } 3
        Write-Step "Focus: $($snapshot.Name); $($snapshot.Ids -join ' > ')"
    } catch {
        Write-Step "Unexpected focus: $((Get-RegionFocusSnapshot | ConvertTo-Json -Compress -Depth 4))"
        throw
    }
}

function Confirm-RegionSelections($Markers, $TabCounts) {
    foreach ($paneId in 'Pane.Left','Pane.Right') {
        $list = Get-Control "$paneId.FileList"
        if (!$list) { throw "$paneId list is missing." }
        $rows = @(Get-Rows $Markers[$paneId] $list)
        if ($rows.Count -ne 1 -or !([SelectionItemPattern]$rows[0].GetCurrentPattern([SelectionItemPattern]::Pattern)).Current.IsSelected -or
            @(Get-PaneTabItems $paneId).Count -ne $TabCounts[$paneId]) {
            throw "$paneId selection, location or tab count changed during focus-only navigation."
        }
    }
}

function Confirm-TabReachability {
    # Observe the native Tab route; no UIA SetFocus or programmatic focus bypass.
    $required = 'Toolbar','Places','History','Left.Address','Left.FileList','Right.Address','Right.FileList'
    $seen = [Collections.Generic.HashSet[string]]::new()
    $trace = [Collections.Generic.List[object]]::new()
    $before = Get-RegionFocusSnapshot
    $firstId = $before.RuntimeId
    $stalled = 0
    try {
        for ($i = 0; $i -lt 100; $i++) {
            if ($before) {
                [void]$seen.Add($before.Region)
                $trace.Add($before)
            }
            if (!@($required | Where-Object { !$seen.Contains($_) }).Count) { break }
            if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) { throw 'Focus left the DirTrail window during Tab traversal.' }
            [DirTrailSmokeDesktop]::SendShortcut(@(0x09))
            $watch = [Diagnostics.Stopwatch]::StartNew()
            do {
                Start-Sleep -Milliseconds 50
                try { $after = Get-RegionFocusSnapshot }
                catch [ElementNotAvailableException], [Runtime.InteropServices.ExternalException] { $after = $null }
            } while (($null -eq $after -or $after.RuntimeId -eq $before.RuntimeId) -and $watch.ElapsedMilliseconds -lt 500)
            if (!$after -or $after.RuntimeId -eq $before.RuntimeId) {
                if (++$stalled -ge 3) { break }
            } else {
                $stalled = 0
                if ($after.RuntimeId -eq $firstId) { break }
                $before = $after
            }
        }
        $missing = @($required | Where-Object { !$seen.Contains($_) })
        if ($missing.Count) { throw "Tab did not reach: $($missing -join ', ')" }
        Write-Step "Tab reached all main regions in $($trace.Count) stops."
    } finally {
        Write-TestEvidence (Join-Path $workspace.Evidence 'tab-focus-route.json') @{
            Required = $required; Seen = @($seen); Stops = @($trace.ToArray())
        }
    }
}

function Confirm-FocusRegions {
    $markers = @{ 'Pane.Left' = 'left-focus.txt'; 'Pane.Right' = 'right-focus.txt' }
    $tabCounts = @{}
    foreach ($paneId in 'Pane.Left','Pane.Right') {
        $directory = [IO.Directory]::CreateDirectory((Join-Path $fixture "$paneId-focus")).FullName
        [IO.File]::WriteAllText((Join-Path $directory $markers[$paneId]), 'focus fixture')
        Set-PaneFolder $paneId $directory $markers[$paneId]
        Select-Row (@(Get-Rows $markers[$paneId] (Get-Control "$paneId.FileList"))[0])
        $tabCounts[$paneId] = @(Get-PaneTabItems $paneId).Count
    }

    foreach ($paneId in 'Pane.Left','Pane.Right') {
        $side = $paneId.Split('.')[1]
        Select-Row (@(Get-Rows $markers[$paneId] (Get-Control "$paneId.FileList"))[0])
        foreach ($target in 'Places','History',"$side.Address",'Toolbar',"$side.FileList") {
            Confirm-RegionKey $false $target
        }
        Confirm-RegionSelections $markers $tabCounts
        foreach ($target in 'Toolbar',"$side.Address",'History','Places',"$side.FileList") {
            Confirm-RegionKey $true $target
        }
        Confirm-RegionSelections $markers $tabCounts
    }

    # Collapsed sidebar sections must not be entered by F6 in either direction.
    [void](Invoke-WinAppWindow @('invoke','Sidebar.Places.Heading'))
    [void](Invoke-WinAppWindow @('invoke','Sidebar.History.Heading'))
    Select-Row (@(Get-Rows $markers['Pane.Right'] (Get-Control 'Pane.Right.FileList'))[0])
    Confirm-RegionKey $false 'Right.Address'
    Confirm-RegionKey $true 'Right.FileList'
    [void](Invoke-WinAppWindow @('invoke','Sidebar.Places.Heading'))
    [void](Invoke-WinAppWindow @('invoke','Sidebar.History.Heading'))
    Confirm-RegionSelections $markers $tabCounts

    # A focused-only row must not become selected just by cycling the regions.
    Set-PaneFolder 'Pane.Right' $fixture 'Pane.Right-focus'
    Select-Row (@(Get-Rows 'Pane.Right-focus' (Get-Control 'Pane.Right.FileList'))[0])
    Send-DirTrailKeys '{ENTER}'
    Confirm-UnselectedFocusRow 'Pane.Right' $markers['Pane.Right']
    Confirm-RegionKey $false 'Places'
    Confirm-RegionKey $true 'Right.FileList'
    $rightList = Get-Control 'Pane.Right.FileList'
    if (([SelectionPattern]$rightList.GetCurrentPattern([SelectionPattern]::Pattern)).Current.GetSelection().Count) {
        throw 'F6 selected a previously unselected row.'
    }

    # Start the Tab audit from the toolbar; it should reach the existing focus stops.
    Select-Row (@(Get-Rows $markers['Pane.Right'] (Get-Control 'Pane.Right.FileList'))[0])
    Confirm-RegionKey $true 'Toolbar'
    Confirm-TabReachability
}
