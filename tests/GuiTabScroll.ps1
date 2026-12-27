using namespace System.Windows.Automation

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class DirTrailTabScrollDesktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    public static IntPtr RootWindowAtPoint(int x, int y)
    {
        return GetAncestor(WindowFromPoint(new Point { X = x, Y = y }), 2);
    }
}
'@

function Get-TabScrollPattern([string]$PaneId) {
    $list = Get-Control "$PaneId.FileList"
    if (!$list) { return }
    $candidates = @($list) + @($list.FindAll([TreeScope]::Descendants, [Condition]::TrueCondition))
    foreach ($element in $candidates) {
        $pattern = $null
        if (!$element.Current.IsOffscreen -and $element.TryGetCurrentPattern([ScrollPattern]::Pattern, [ref]$pattern) -and
            $pattern.Current.VerticallyScrollable) { return [ScrollPattern]$pattern }
    }
}

function Get-SelectedPaneTab([string]$PaneId) {
    foreach ($tab in @(Get-PaneTabItems $PaneId)) {
        $pattern = $null
        if ($tab.TryGetCurrentPattern([SelectionItemPattern]::Pattern, [ref]$pattern) -and $pattern.Current.IsSelected) { return $tab }
    }
}

function Select-VisibleScrollRow([string]$PaneId) {
    $row = Wait-Step "$PaneId visible folder for pane activation" {
        $list = Get-Control "$PaneId.FileList"
        if ($list) {
            $rows = @($list.FindAll([TreeScope]::Descendants,
                [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::ListItem)) |
                Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -match '^scroll-\d{3}$' -and
                    $_.Current.AutomationId -cmatch "^$([regex]::Escape($PaneId))\.FileItem\.[A-F0-9]{64}$" })
            if ($rows.Count) { $rows[[int][Math]::Floor($rows.Count / 2)] }
        }
    }
    Select-Row $row
}

function Get-SelectedTabIdentity([string]$PaneId) {
    $tabs = @(Get-PaneTabItems $PaneId)
    $selected = @(for ($i = 0; $i -lt $tabs.Count; $i++) {
        $pattern = $null
        if ($tabs[$i].TryGetCurrentPattern([SelectionItemPattern]::Pattern,[ref]$pattern) -and $pattern.Current.IsSelected) {
            [pscustomobject]@{ Tab=$tabs[$i]; Index=$i; Count=$tabs.Count; Name=$tabs[$i].Current.Name }
        }
    })
    if ($selected.Count -eq 1) { return $selected[0] }
}

function Resolve-SelectedPaneTabPoint([string]$PaneId, $Expected) {
    $tab = Wait-Step "$PaneId selected tab visible" {
        $selected = Get-SelectedTabIdentity $PaneId
        if ($selected -and !$selected.Tab.Current.IsOffscreen) { $selected }
    }
    if ($tab.Index -ne $Expected.Index -or $tab.Count -ne $Expected.Count -or $tab.Name -cne $Expected.Name) {
        throw "$PaneId selected tab changed before coordinate acquisition: expected index=$($Expected.Index) count=$($Expected.Count) name='$($Expected.Name)', actual index=$($tab.Index) count=$($tab.Count) name='$($tab.Name)'."
    }
    $tab = $tab.Tab
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) {
        throw "DirTrail lost foreground focus before clicking $PaneId tab."
    }
    $bounds = $tab.Current.BoundingRectangle
    if ($bounds.IsEmpty -or $bounds.Width -lt 8 -or $bounds.Height -lt 8) {
        throw "No usable bounds for $PaneId selected tab."
    }
    $tabView = Get-Control "$PaneId.PaneTabs"
    if (!$tabView) { throw "No visible tab view for $PaneId." }
    $viewBounds = $tabView.Current.BoundingRectangle
    $occupied = @(
        foreach ($other in @(Get-PaneTabItems $PaneId)) {
            if (!$other.Equals($tab) -and !$other.Current.IsOffscreen) { $other.Current.BoundingRectangle }
        }
        foreach ($button in $tabView.FindAll([TreeScope]::Descendants,
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button))) {
            if (!$button.Current.IsOffscreen) { $button.Current.BoundingRectangle }
        }
    )
    Write-Step "$PaneId selected tab '$($tab.Current.Name)' bounds=$bounds tabView=$viewBounds excludedBounds=$($occupied -join '; ')"
    # Prefer UIA's clickable point and verify the actual hit. WinUI can expose only
    # its host Pane at screen coordinates, even when the tab is in the UIA tree.
    $points = [Collections.Generic.List[System.Windows.Point]]::new()
    $clickable = [System.Windows.Point]::new(0, 0)
    try {
        if ($tab.TryGetClickablePoint([ref]$clickable)) {
            $points.Add([System.Windows.Point]::new([Math]::Round($clickable.X), [Math]::Round($clickable.Y)))
        }
    } catch [System.Management.Automation.MethodInvocationException] {
        Write-Step "$PaneId tab clickable-point query failed: $($_.Exception.GetBaseException().Message)"
    }
    foreach ($fraction in 0.25, 0.5, 0.15, 0.35) {
        $points.Add([System.Windows.Point]::new(
            [Math]::Round($bounds.Left + $bounds.Width * $fraction),
            [Math]::Round($bounds.Top + $bounds.Height / 2)))
    }
    $chosen = $null
    $fallback = $null
    foreach ($point in $points) {
        if (!$bounds.Contains($point) -or !$viewBounds.Contains($point) -or
            @($occupied | Where-Object { $_.Contains($point) }).Count -gt 0) {
            Write-Step "$PaneId tab point=$point rejected by geometry."
            continue
        }
        $root = [DirTrailTabScrollDesktop]::RootWindowAtPoint([int]$point.X, [int]$point.Y)
        $hit = [AutomationElement]::FromPoint($point)
        $description = if ($hit) { "$($hit.Current.ControlType.ProgrammaticName) '$($hit.Current.Name)' id='$($hit.Current.AutomationId)' pid=$($hit.Current.ProcessId)" } else { 'none' }
        Write-Step "$PaneId tab point=$point nativeRoot=$root expectedRoot=$windowHandle expectedPid=$appProcessId hit=$description"
        if ($root -ne $windowHandle) { continue }
        # The anonymous host Pane can report a different UIA process even when
        # the native root HWND is exactly DirTrail's window. Only this generic
        # hit may use the already-verified native window and tab geometry.
        $hostHit = $hit -and (
            ($hit.Current.ControlType -eq [ControlType]::Pane -and !$hit.Current.AutomationId -and !$hit.Current.Name) -or
            ($hit.Current.ProcessId -eq $appProcessId -and ($hit.Equals($tabView) -or $hit.Equals($window))))
        while ($hit -and $hit.Current.ProcessId -eq $appProcessId) {
            if ($hit.Current.ControlType -eq [ControlType]::Button) { break }
            if ($hit.Equals($tab)) {
                $chosen = $point
                break
            }
            if ($hit.Current.ControlType -eq [ControlType]::TabItem) { break }
            $hit = [TreeWalker]::RawViewWalker.GetParent($hit)
        }
        if ($null -ne $chosen) { break }
        # With no exact tab hit, restrict the fallback to the header's left half
        # as well as the tab, tab view, excluded controls and native window.
        if ($hostHit -and $null -eq $fallback -and $point.X -le $bounds.Left + $bounds.Width / 2) {
            $fallback = $point
        }
    }
    $method = 'UIA tab hit'
    if ($null -eq $chosen) { $chosen = $fallback; $method = 'verified host geometry' }
    if ($null -eq $chosen) {
        throw "No unobstructed clickable point on $PaneId selected tab '$($tab.Current.Name)'."
    }
    $selectedNow = Get-SelectedTabIdentity $PaneId
    $foreground = [DirTrailSmokeDesktop]::GetForegroundWindow()
    $rootNow = [DirTrailTabScrollDesktop]::RootWindowAtPoint([int]$chosen.X, [int]$chosen.Y)
    if ($foreground -ne $windowHandle -or $rootNow -ne $windowHandle) {
        throw "$PaneId click blocked: foreground=$foreground pointRoot=$rootNow expectedRoot=$windowHandle point=$chosen."
    }
    if (!$selectedNow -or $selectedNow.Index -ne $Expected.Index -or $selectedNow.Count -ne $Expected.Count -or $selectedNow.Name -cne $Expected.Name) {
        throw "$PaneId click blocked: selection changed: expected index=$($Expected.Index) count=$($Expected.Count) name='$($Expected.Name)', actual index=$($selectedNow.Index) count=$($selectedNow.Count) name='$($selectedNow.Name)'."
    }
    $sameElement = $selectedNow.Tab.Equals($tab)
    $newBounds = $selectedNow.Tab.Current.BoundingRectangle
    $offscreen = $selectedNow.Tab.Current.IsOffscreen
    if (!$sameElement -or $offscreen -or !$newBounds.Equals($bounds)) {
        throw "RetryTabGeometry: $PaneId index=$($Expected.Index) name='$($Expected.Name)' sameElement=$sameElement offscreen=$offscreen oldBounds=$bounds newBounds=$newBounds point=$chosen."
    }
    # Re-check the other tabs/buttons as well: a neighboring close button can
    # move during layout even when the selected tab's own rectangle is unchanged.
    $viewNow = Get-Control "$PaneId.PaneTabs"
    if (!$viewNow -or !$viewNow.Current.BoundingRectangle.Equals($viewBounds)) {
        throw "RetryTabGeometry: $PaneId tab view changed before click: oldBounds=$viewBounds newBounds=$($viewNow.Current.BoundingRectangle)."
    }
    $blockedNow = @(
        foreach ($other in @(Get-PaneTabItems $PaneId)) {
            if (!$other.Equals($selectedNow.Tab) -and !$other.Current.IsOffscreen -and $other.Current.BoundingRectangle.Contains($chosen)) { $other }
        }
        foreach ($button in $viewNow.FindAll([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button))) {
            if (!$button.Current.IsOffscreen -and $button.Current.BoundingRectangle.Contains($chosen)) { $button }
        }
    )
    if ($blockedNow.Count) { throw "RetryTabGeometry: $PaneId point=$chosen now overlaps another tab or button." }
    return [pscustomobject]@{ Point="$($chosen.X),$($chosen.Y)"; Method=$method }
}

function Click-SelectedPaneTab([string]$PaneId, [switch]$Right, [switch]$PointOnly) {
    $expected = Wait-Step "$PaneId selected tab identity" { Get-SelectedTabIdentity $PaneId }
    $geometry = $null
    # Layout can settle after adding/removing a tab. Never reuse stale points;
    # retry only coordinate acquisition for the same logical tab, not the click.
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            $geometry = Resolve-SelectedPaneTabPoint $PaneId $expected
            break
        } catch {
            if ($_.Exception.Message -notlike 'RetryTabGeometry:*') { throw }
            Write-Step "Tab coordinate retry $attempt/5: $($_.Exception.Message)"
            if ($attempt -eq 5) { throw }
            Start-Sleep -Milliseconds 150
        }
    }
    if ($PointOnly) { return $geometry.Point }
    $command = @('click', '--at', $geometry.Point)
    if ($Right) { $command += '--right' }
    Write-Step "$PaneId selected tab click: right=$Right point=$($geometry.Point) method=$($geometry.Method)"
    [void](Invoke-WinAppWindow $command)
}

function Get-TabScrollMenuItem([string]$Id, [string[]]$Names) {
    $processCondition = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
    $roots = @($window) + @([AutomationElement]::RootElement.FindAll([TreeScope]::Children, $processCondition) |
        Where-Object { !$_.Equals($window) })
    foreach ($root in $roots) {
        $condition = if ($Id) { [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $Id) }
            else { [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::MenuItem) }
        foreach ($item in $root.FindAll([TreeScope]::Descendants, $condition)) {
            if (!$item.Current.IsOffscreen -and $item.Current.IsEnabled -and ($Id -or $item.Current.Name -cin $Names)) { return $item }
        }
    }
}

function Set-TabScrollView([string]$Key) {
    $names = @(foreach ($resource in 'Strings.resx', 'Strings.ja.resx') {
        $xml = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot "../Localization/$resource") -Raw)
        ($xml.root.data | Where-Object name -ceq $Key).value
    })
    [void](Invoke-WinAppWindow @('invoke', 'ViewCommand'))
    $item = Wait-Step "View menu: $Key" { Get-TabScrollMenuItem '' $names }
    $pattern = $null
    if ($item.TryGetCurrentPattern([InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() }
    elseif ($item.TryGetCurrentPattern([TogglePattern]::Pattern, [ref]$pattern)) { $pattern.Toggle() }
    else { throw "No supported view command pattern: $Key" }
}

function Click-TabScrollNavigation([string]$PaneId, [ValidateSet('BackButton','ForwardButton','ParentButton','RefreshButton')][string]$Button) {
    $id = "$PaneId.$Button"
    [void](Wait-Step "$id enabled and visible" {
        $control = Get-Control $id
        $control -and $control.Current.IsEnabled -and $control.Current.ProcessId -eq $appProcessId
    })
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) {
        throw "DirTrail lost foreground focus before clicking $id."
    }
    Write-Step "Physical navigation click: $id"
    [void](Invoke-WinAppWindow @('click', $id))
}

function Confirm-TabScrollPosition([string]$PaneId, [double]$Expected, [string]$RowName, [string]$Stage, [string]$ExpectedPath) {
    try {
        $actual = Wait-Step "$PaneId $Stage restored scroll ($Expected percent) and visible row $RowName" {
            $pattern = Get-TabScrollPattern $PaneId
            $list = Get-Control "$PaneId.FileList"
            if ($pattern -and $list -and [Math]::Abs($pattern.Current.VerticalScrollPercent - $Expected) -le 3 -and
                @(Get-Rows $RowName $list).Count -eq 1) { @{ Percent = $pattern.Current.VerticalScrollPercent } }
        }
    } catch {
        $failure = $_
        $snapshot = [ordered]@{
            Pane = $PaneId; Stage = $Stage; ExpectedPath = $ExpectedPath; ActualAddress = $null; SavedSessionPath = $null
            ExpectedPercent = $Expected; ActualPercent = $null; VerticalViewSize = $null
            ExpectedRow = $RowName; ExpectedRowVisibleCount = $null; VisibleRows = @(); DiagnosticErrors = @()
        }
        # Sample the list before opening the address editor (which can alter focus/scroll).
        try {
            $pattern = Get-TabScrollPattern $PaneId
            if ($pattern) {
                $snapshot.ActualPercent = $pattern.Current.VerticalScrollPercent
                $snapshot.VerticalViewSize = $pattern.Current.VerticalViewSize
            }
            $list = Get-Control "$PaneId.FileList"
            if ($list) {
                $snapshot.VisibleRows = @($list.FindAll([TreeScope]::Descendants,
                    [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::ListItem)) |
                    Where-Object { !$_.Current.IsOffscreen } | ForEach-Object { $_.Current.Name })
                $snapshot.ExpectedRowVisibleCount = @(Get-Rows $RowName $list).Count
            }
        } catch { $snapshot.DiagnosticErrors += "List: $($_.Exception.Message)" }
        try {
            $saved = Get-Content -LiteralPath (Join-Path $profileDirectory 'settings.json') -Raw | ConvertFrom-Json
            $snapshot.SavedSessionPath = if ($PaneId -eq 'Pane.Left') { $saved.LastLeft } else { $saved.LastRight }
        } catch { $snapshot.DiagnosticErrors += "Session: $($_.Exception.Message)" }
        try {
            $address = Open-AddressEditor $PaneId
            try { $snapshot.ActualAddress = $address.Current.Value }
            finally { Send-DirTrailKeys '{ESC}' }
        } catch { $snapshot.DiagnosticErrors += "Address: $($_.Exception.Message)" }
        Write-TestEvidence (Join-Path $workspace.Evidence "$PaneId-$Stage-failure.json") $snapshot
        Write-Step "$PaneId $Stage failure: expectedScroll=$Expected actualScroll=$($snapshot.ActualPercent) expectedRow=$RowName visibleCount=$($snapshot.ExpectedRowVisibleCount) actualAddress=$($snapshot.ActualAddress) savedPath=$($snapshot.SavedSessionPath) visibleRows=$($snapshot.VisibleRows -join ', ')"
        throw $failure
    }
    Write-TestEvidence (Join-Path $workspace.Evidence "$PaneId-$Stage.json") @{
        Pane = $PaneId; Stage = $Stage; ExpectedPercent = $Expected; ActualPercent = $actual.Percent; VisibleRow = $RowName
    }
}

function Find-VisibleRecycleSidebarItem([string]$PaneId) {
    $tree = Get-Control ('Sidebar.Places.' + $PaneId.Split('.')[-1])
    $scope = if ($tree) { $tree } else { $window }
    $condition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'Sidebar.Places.Item.RecycleBin')
    $matches = @($scope.FindAll([TreeScope]::Descendants,$condition) | Where-Object { !$_.Current.IsOffscreen })
    if ($matches.Count -eq 1) { return $matches[0] }
    if ($matches.Count -ne 0 -or !$tree) { return }
    # WinUI can expose the label even when the TreeViewItem with its ID is
    # absent from the UIA tree. Restrict this fallback to the active places
    # tree and the exact text element (not its identically named parent).
    $labelCondition = [AndCondition]::new(
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Text),
        [OrCondition]::new(
            [PropertyCondition]::new([AutomationElement]::NameProperty,'Recycle Bin'),
            [PropertyCondition]::new([AutomationElement]::NameProperty,'ごみ箱')))
    $treeBounds = $tree.Current.BoundingRectangle
    $labels = @($tree.FindAll([TreeScope]::Descendants,$labelCondition) | Where-Object {
        !$_.Current.IsOffscreen -and !$_.Current.BoundingRectangle.IsEmpty -and
        $treeBounds.Contains($_.Current.BoundingRectangle)
    })
    if ($labels.Count -eq 1) { return $labels[0] }
}

function Open-RecycleSidebarTab([string]$PaneId) {
    $heading = Get-Control 'Sidebar.Places.Heading'
    if ($heading -and $heading.Current.Name -in 'Expand Places','場所を展開する') {
        Invoke-GuiButton 'Sidebar.Places.Heading'
    }
    $entry = Find-VisibleRecycleSidebarItem $PaneId
    if (!$entry) {
        # An expanded hierarchy may virtualize the last root (Recycle Bin).
        $history = Get-Control 'Sidebar.History.Heading'
        if ($history -and $history.Current.Name -in 'Collapse History','履歴を折りたたむ') {
            Invoke-GuiButton 'Sidebar.History.Heading'
        }
        $collapse = Get-Control 'Sidebar.Places.ToggleBranches'
        if ($collapse -and $collapse.Current.Name -match '^(Collapse all branches in )|の枝をすべて折りたたむ$') {
            Invoke-GuiButton 'Sidebar.Places.ToggleBranches'
        }
        $tree = Get-Control ('Sidebar.Places.' + $PaneId.Split('.')[-1])
        if ($tree) {
            foreach ($candidate in @($tree) + @($tree.FindAll([TreeScope]::Descendants,[Condition]::TrueCondition))) {
                $pattern = $null
                if (!$candidate.Current.IsOffscreen -and
                    $candidate.TryGetCurrentPattern([ScrollPattern]::Pattern,[ref]$pattern) -and $pattern.Current.VerticallyScrollable) {
                    $pattern.SetScrollPercent([ScrollPattern]::NoScroll,100)
                    break
                }
            }
        }
    }
    try {
        $entry = Wait-Step "$PaneId realized Recycle Bin sidebar item" { Find-VisibleRecycleSidebarItem $PaneId }
    } catch {
        $nodes = @($window.FindAll([TreeScope]::Descendants,[Condition]::TrueCondition) |
            Where-Object {$_.Current.AutomationId -like 'Sidebar.*' -or $_.Current.Name -in 'Recycle Bin','ごみ箱'} |
            ForEach-Object {@{Id=$_.Current.AutomationId; Name=$_.Current.Name; Offscreen=$_.Current.IsOffscreen; Bounds=$_.Current.BoundingRectangle.ToString()}})
        Write-TestEvidence (Join-Path $workspace.Evidence 'recycle-sidebar-failure.json') $nodes
        throw
    }
    $bounds = $entry.Current.BoundingRectangle
    $point = [System.Windows.Point]::new([Math]::Round($bounds.Left + $bounds.Width/2),[Math]::Round($bounds.Top + $bounds.Height/2))
    if ($bounds.IsEmpty -or $bounds.Width -lt 8 -or $bounds.Height -lt 8 -or
        [DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle -or
        [DirTrailTabScrollDesktop]::RootWindowAtPoint([int]$point.X,[int]$point.Y) -ne $windowHandle) {
        throw 'Recycle Bin sidebar item has no unobstructed point in the target window.'
    }
    Write-Step "$PaneId Recycle Bin sidebar id=$($entry.Current.AutomationId) bounds=$bounds point=$point"
    [void](Invoke-WinAppWindow @('click','--at',"$($point.X),$($point.Y)"))
}

function Test-RecycleTabSelected([string]$PaneId) {
    $tab = Get-SelectedPaneTab $PaneId
    if (!$tab -or $tab.Current.Name -notin 'Recycle Bin','ごみ箱') { return $false }
    $crumb = Get-Control "$PaneId.AddressCrumbs"
    $status = Get-Control "$PaneId.PaneStatus"
    if (!$crumb -or !$status -or $status.Current.Name -notmatch '^\d[\d,\.\s]*( items| 項目)$') { return $false }
    $names = @($crumb.Current.Name) + @($crumb.FindAll([TreeScope]::Descendants,[Condition]::TrueCondition) | ForEach-Object {$_.Current.Name})
    return ($names -contains $tab.Current.Name)
}

function Get-RecycleTabCount([string]$PaneId) {
    @(Get-PaneTabItems $PaneId | Where-Object {$_.Current.Name -in 'Recycle Bin','ごみ箱'}).Count
}

function Move-RecycleTabBetweenPanes([string]$From,[string]$To) {
    [void](Wait-Step "$From selected Recycle Bin loaded before drag" { Test-RecycleTabSelected $From })
    $fromCount = @(Get-PaneTabItems $From).Count
    $toCount = @(Get-PaneTabItems $To).Count
    $fromRecycle = Get-RecycleTabCount $From
    $toRecycle = Get-RecycleTabCount $To
    if ($fromCount -lt 2 -or !$fromRecycle) { throw 'Recycle Bin drag requires a second tab in the source pane.' }
    $normalBefore = @($From,$To | ForEach-Object {
        $pane = $_; Get-PaneTabItems $pane | Where-Object {$_.Current.Name -notin 'Recycle Bin','ごみ箱'} | ForEach-Object { "$pane|$($_.Current.Name)" }
    })
    $start = Click-SelectedPaneTab $From -PointOnly
    $end = Click-SelectedPaneTab $To -PointOnly
    [void](Invoke-WinAppWindow @('drag',$start,$end,'--dwell-ms','350','--json'))
    [void](Wait-Step "Recycle Bin moved $From -> $To" {
        @(Get-PaneTabItems $From).Count -eq ($fromCount-1) -and @(Get-PaneTabItems $To).Count -eq ($toCount+1) -and
        (Get-RecycleTabCount $From) -eq ($fromRecycle-1) -and (Get-RecycleTabCount $To) -eq ($toRecycle+1) -and
        (Test-RecycleTabSelected $To)
    })
    $normalAfter = @($From,$To | ForEach-Object {
        $pane = $_; Get-PaneTabItems $pane | Where-Object {$_.Current.Name -notin 'Recycle Bin','ごみ箱'} | ForEach-Object { "$pane|$($_.Current.Name)" }
    })
    if (@(Compare-Object ($normalBefore | Sort-Object) ($normalAfter | Sort-Object)).Count) { throw 'Moving Recycle Bin changed the normal tabs.' }
    Write-TestEvidence (Join-Path $workspace.Evidence "recycle-move-$From-$To-$([guid]::NewGuid().ToString('N')).json") @{
        From=$From; To=$To; FromCount=$fromCount-1; ToCount=$toCount+1; FromRecycle=$fromRecycle-1; ToRecycle=$toRecycle+1; Start=$start; End=$end
    }
}

function Get-RecycleSessionSnapshot {
    $snapshot = @{}
    $userHomePath = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    $folder = Join-Path $fixture 'scroll-fixture'
    foreach ($side in 'Left','Right') {
        $tabs = @(Get-PaneTabItems "Pane.$side")
        $active = [Array]::IndexOf($tabs,(Get-SelectedPaneTab "Pane.$side"))
        if ($active -lt 0) { throw "Missing selected $side tab before restart." }
        $paths = @(foreach ($tab in $tabs) {
            if ($tab.Current.Name -in 'Recycle Bin','ごみ箱') {'--recycle'}
            elseif ($tab.Current.Name -eq (Split-Path -Leaf $folder)) {$folder}
            elseif ($tab.Current.Name -eq (Split-Path -Leaf $userHomePath)) {$userHomePath}
            else {throw "Unexpected $side tab '$($tab.Current.Name)' before restart."}
        })
        $snapshot[$side] = @{ Names=@($tabs | ForEach-Object {$_.Current.Name}); Paths=$paths; Active=$active }
    }
    return $snapshot
}

function Confirm-RecycleSessionSettings($Expected,$Saved) {
    if (!$Saved.RestoreSession -or !$Saved.DualPane -or !$Saved.LeftActive) { throw 'Saved session did not preserve dual panes and active left pane.' }
    foreach ($side in 'Left','Right') {
        $actual = $Saved."${side}Tabs" | ConvertFrom-Json
        $paths = @($actual.Tabs | ForEach-Object Path)
        $expectedPane = $Expected[$side]
        if ($actual.Active -ne $expectedPane.Active -or $paths.Count -ne $expectedPane.Paths.Count -or
            ($paths -join '|') -cne ($expectedPane.Paths -join '|') -or $Saved."Last$side" -ne $paths[$actual.Active]) {
            throw "Saved $side tab paths, order or active tab differed from the GUI. Actual=$($paths -join ', ') Active=$($actual.Active)"
        }
    }
}

function Confirm-RecycleSessionRestored($Expected,$Saved) {
    [void](Wait-Step 'Restart restored exact tab titles, order and active tab in both panes' {
        foreach ($side in 'Left','Right') {
            $tabs = @(Get-PaneTabItems "Pane.$side")
            $expectedPane = $Expected[$side]
            $selected = Get-SelectedPaneTab "Pane.$side"
            if (!$selected -or [Array]::IndexOf($tabs,$selected) -ne $expectedPane.Active -or
                (@($tabs | ForEach-Object {$_.Current.Name}) -join '|') -cne ($expectedPane.Names -join '|')) { return $false }
        }
        return (Test-RecycleTabSelected 'Pane.Left')
    })
    Confirm-PaneAddress 'Pane.Right' $Saved.LastRight
    # The inactive right Recycle Bin must also become a functional virtual location.
    $rightRecycle = @(Get-PaneTabItems 'Pane.Right' | Where-Object {$_.Current.Name -in 'Recycle Bin','ごみ箱'})
    if ($rightRecycle.Count -ne 1) { throw 'Expected one restored inactive Recycle Bin on the right.' }
    ([SelectionItemPattern]$rightRecycle[0].GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    [void](Wait-Step 'Restored inactive right Recycle Bin loaded' { Test-RecycleTabSelected 'Pane.Right' })
    $rightNormal = @(Get-PaneTabItems 'Pane.Right')[$Expected.Right.Active]
    ([SelectionItemPattern]$rightNormal.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    Confirm-PaneAddress 'Pane.Right' $Saved.LastRight
    $leftNormal = @(Get-PaneTabItems 'Pane.Left' | Where-Object {$_.Current.Name -eq 'scroll-fixture'})
    if ($leftNormal.Count -ne 1) { throw 'Expected the original restored left normal folder.' }
    ([SelectionItemPattern]$leftNormal[0].GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    Confirm-PaneAddress 'Pane.Left' (Join-Path $fixture 'scroll-fixture')
    $leftRecycle = @(Get-PaneTabItems 'Pane.Left')[$Expected.Left.Active]
    ([SelectionItemPattern]$leftRecycle.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    [void](Wait-Step 'Restored active left Recycle Bin still functional after switching' { Test-RecycleTabSelected 'Pane.Left' })
}

function Confirm-TabScroll {
    $parent = Join-Path $fixture 'scroll-fixture'
    for ($i = 0; $i -lt 240; $i++) {
        $child = Join-Path $parent ('scroll-{0:D3}' -f $i)
        [void][IO.Directory]::CreateDirectory($child)
        [IO.File]::WriteAllText((Join-Path $child 'child-marker.txt'), 'DirTrail scroll regression')
    }
    Set-PaneFolder 'Pane.Right' $target $markerName
    $otherPath = $target
    foreach ($paneId in 'Pane.Left', 'Pane.Right') {
        $other = if ($paneId -eq 'Pane.Left') { 'Pane.Right' } else { 'Pane.Left' }
        $otherTabs = @(Get-PaneTabItems $other).Count
        Set-PaneFolder $paneId $parent 'scroll-000'
        foreach ($mode in 'Details', 'List', 'MediumIcons') {
            Select-VisibleScrollRow $paneId
            Set-TabScrollView $mode
            $pattern = Wait-Step "$paneId $mode vertical scroll pattern" { Get-TabScrollPattern $paneId }
            $pattern.SetScrollPercent([ScrollPattern]::NoScroll, 60)
            $row = Wait-Step "$paneId $mode visible middle folder" {
                $current = Get-TabScrollPattern $paneId
                if (!$current -or [Math]::Abs($current.Current.VerticalScrollPercent - 60) -gt 4) { return }
                $list = Get-Control "$paneId.FileList"
                if ($list) {
                    $rows = @($list.FindAll([TreeScope]::Descendants,
                        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::ListItem)) |
                        Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -match '^scroll-\d{3}$' })
                    if ($rows.Count -gt 2) { $rows[[int][Math]::Floor($rows.Count / 2)] }
                }
            }
            $name = $row.Current.Name
            Select-Row $row
            $before = (Get-TabScrollPattern $paneId).Current.VerticalScrollPercent
            if ($before -lt 20 -or $before -gt 90) { throw "Scroll precondition failed: $before" }
            Send-DirTrailKeys '{ENTER}'
            [void](Wait-Step "$paneId $mode child loaded" { $list = Get-Control "$paneId.FileList"; $list -and @(Get-Rows 'child-marker.txt' $list).Count -eq 1 })
            Confirm-PaneAddress $paneId (Join-Path $parent $name)
            Click-TabScrollNavigation $paneId BackButton
            Confirm-TabScrollPosition $paneId $before $name "$mode-back" $parent
            Confirm-PaneAddress $paneId $parent
            Click-TabScrollNavigation $paneId ForwardButton
            [void](Wait-Step "$paneId $mode forward child loaded" { $list = Get-Control "$paneId.FileList"; $list -and @(Get-Rows 'child-marker.txt' $list).Count -eq 1 })
            Confirm-PaneAddress $paneId (Join-Path $parent $name)
            Click-TabScrollNavigation $paneId ParentButton
            Confirm-TabScrollPosition $paneId $before $name "$mode-up" $parent
            Click-TabScrollNavigation $paneId RefreshButton
            [void](Wait-Step "$paneId $mode refresh settled" { !(Get-Control "$paneId.LoadingIndicator") })
            Confirm-TabScrollPosition $paneId $before $name "$mode-refresh" $parent
        }

        # Open a child in a second tab, then switch back to the original tab.
        $original = Get-SelectedPaneTab $paneId
        if (!$original) { throw "No selected tab in $paneId" }
        $tabs = @(Get-PaneTabItems $paneId)
        $tabCount = $tabs.Count
        $originalIndex = [Array]::IndexOf($tabs, $original)
        if ($originalIndex -lt 0) { throw "Selected tab not found in $paneId" }
        $row = Wait-Step "$paneId parent row for new tab" { $list = Get-Control "$paneId.FileList"; if ($list) { Get-Rows $name $list } }
        Select-Row $row
        $before = (Get-TabScrollPattern $paneId).Current.VerticalScrollPercent
        Send-DirTrailKeys '^{ENTER}'
        [void](Wait-Step "$paneId new child tab loaded" { $list = Get-Control "$paneId.FileList"; $list -and @(Get-Rows 'child-marker.txt' $list).Count -eq 1 -and @(Get-PaneTabItems $paneId).Count -eq ($tabCount+1) })
        $original = @(Get-PaneTabItems $paneId)[$originalIndex]
        ([SelectionItemPattern]$original.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
        Confirm-TabScrollPosition $paneId $before $name 'tab-switch' $parent

        # Ctrl+Enter on the same child must select the existing tab, not create another.
        $row = Wait-Step "$paneId row for child tab reuse" { $list = Get-Control "$paneId.FileList"; if ($list) { Get-Rows $name $list } }
        Select-Row $row
        Send-DirTrailKeys '^{ENTER}'
        [void](Wait-Step "$paneId child tab reused" {
            $list = Get-Control "$paneId.FileList"
            $selected = Get-SelectedPaneTab $paneId
            $list -and $selected -and $selected.Current.Name -eq $name -and
                @(Get-Rows 'child-marker.txt' $list).Count -eq 1 -and
                @(Get-PaneTabItems $paneId).Count -eq ($tabCount+1)
        })
        Confirm-PaneAddress $paneId (Join-Path $parent $name)
        $original = @(Get-PaneTabItems $paneId)[$originalIndex]
        ([SelectionItemPattern]$original.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
        Confirm-TabScrollPosition $paneId $before $name 'tab-reuse' $parent

        # The same path in a different tab must not use the original tab's offset.
        $row = Wait-Step "$paneId visible restored folder for new tab" { $list = Get-Control "$paneId.FileList"; if ($list) { Get-Rows $name $list } }
        Select-Row $row
        [void](Invoke-WinAppWindow @('send-keys', 'ctrl+t', '--via', 'send-input'))
        [void](Wait-Step "$paneId another tab created" { @(Get-PaneTabItems $paneId).Count -eq ($tabCount+2) })
        Set-PaneFolder $paneId $parent 'scroll-000'
        $different = Wait-Step "$paneId independent folder begins at top" {
            $pattern = Get-TabScrollPattern $paneId
            if ($pattern -and $pattern.Current.VerticalScrollPercent -le 3) { $pattern }
        }
        $different.SetScrollPercent([ScrollPattern]::NoScroll, 25)
        [void](Wait-Step "$paneId independent tab position" {
            $pattern = Get-TabScrollPattern $paneId
            $pattern -and [Math]::Abs($pattern.Current.VerticalScrollPercent - 25) -le 4
        })
        $original = @(Get-PaneTabItems $paneId)[$originalIndex]
        ([SelectionItemPattern]$original.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
        Confirm-TabScrollPosition $paneId $before $name 'same-folder-independent' $parent

        Click-SelectedPaneTab $paneId -Right
        $reset = Wait-Step "$paneId reset context menu" { Get-TabScrollMenuItem "$paneId.ResetTabs" @() }
        ([InvokePattern]$reset.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
        [void](Wait-Step "$paneId exactly one Home tab" { @(Get-PaneTabItems $paneId).Count -eq 1 })
        Confirm-PaneAddress $paneId ([Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile))
        if (@(Get-PaneTabItems $other).Count -ne $otherTabs) { throw 'Reset changed the other pane tab count.' }
        Confirm-PaneAddress $other $otherPath
        Click-SelectedPaneTab $paneId
        [void](Invoke-WinAppWindow @('send-keys', 'ctrl+shift+t', '--via', 'send-input'))
        [void](Wait-Step "$paneId reopened tab" { @(Get-PaneTabItems $paneId).Count -eq 2 })
        Confirm-TabScrollPosition $paneId $before $name 'reopened' $parent
        Confirm-PaneAddress $paneId $parent
        $otherPath = $parent
    }

    # The virtual Recycle Bin must be a real tab, without changing the normal folder.
    # This test only reads the Recycle Bin; it never deletes or restores user files.
    $paneId = 'Pane.Right'
    Select-VisibleScrollRow $paneId
    $original = Get-SelectedPaneTab $paneId
    $tabs = @(Get-PaneTabItems $paneId)
    $originalIndex = [Array]::IndexOf($tabs, $original)
    if ($originalIndex -lt 0) { throw 'Normal tab not found before Recycle Bin test.' }
    $oldCount = $tabs.Count
    $otherCount = @(Get-PaneTabItems 'Pane.Left').Count
    Open-RecycleSidebarTab $paneId
    [void](Wait-Step 'Recycle Bin independent selected tab' {
        $tab = Get-SelectedPaneTab $paneId
        @(Get-PaneTabItems $paneId).Count -eq ($oldCount+1) -and (Test-RecycleTabSelected $paneId)
    })
    $original = @(Get-PaneTabItems $paneId)[$originalIndex]
    ([SelectionItemPattern]$original.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    Confirm-PaneAddress $paneId $parent
    [void](Wait-Step 'Normal directory retained after Recycle Bin switch' {
        $list = Get-Control "$paneId.FileList"
        $list -and @(Get-Rows $name $list).Count -eq 1
    })
    Open-RecycleSidebarTab $paneId
    [void](Wait-Step 'Recycle Bin sidebar reuses existing tab' {
        $tab = Get-SelectedPaneTab $paneId
        (Test-RecycleTabSelected $paneId) -and @(Get-PaneTabItems $paneId).Count -eq ($oldCount+1)
    })
    Click-SelectedPaneTab $paneId -Right
    $duplicate = Wait-Step 'Recycle Bin duplicate command' { Get-TabScrollMenuItem '' @('Duplicate tab','タブを複製') }
    ([InvokePattern]$duplicate.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
    [void](Wait-Step 'Recycle Bin duplicated as virtual tab' {
        @(Get-PaneTabItems $paneId | Where-Object {$_.Current.Name -in 'Recycle Bin','ごみ箱'}).Count -eq 2 -and
        @(Get-PaneTabItems $paneId).Count -eq ($oldCount+2) -and
        (Test-RecycleTabSelected $paneId)
    })
    Click-SelectedPaneTab $paneId
    [void](Invoke-WinAppWindow @('send-keys','ctrl+f4','--via','send-input'))
    [void](Wait-Step 'Duplicate Recycle Bin closed' { @(Get-PaneTabItems $paneId).Count -eq ($oldCount+1) })
    Click-SelectedPaneTab $paneId
    [void](Invoke-WinAppWindow @('send-keys','ctrl+shift+t','--via','send-input'))
    [void](Wait-Step 'Recycle Bin reopened as virtual tab' {
        @(Get-PaneTabItems $paneId).Count -eq ($oldCount+2) -and
        (Test-RecycleTabSelected $paneId)
    })
    if (@(Get-PaneTabItems 'Pane.Left').Count -ne $otherCount) { throw 'Recycle Bin changed the other pane.' }
    Write-Step 'Verified independent Recycle Bin tab, switching, duplicate, close and reopen.'
    Move-RecycleTabBetweenPanes 'Pane.Right' 'Pane.Left'
    Move-RecycleTabBetweenPanes 'Pane.Left' 'Pane.Right'
    Move-RecycleTabBetweenPanes 'Pane.Right' 'Pane.Left'
    # Leave an active Recycle Bin on the left and an inactive one on the right.
    $normal = @(Get-PaneTabItems 'Pane.Right' | Where-Object {$_.Current.Name -eq 'scroll-fixture'})
    if ($normal.Count -ne 1) { throw 'Expected exactly one original right folder tab.' }
    ([SelectionItemPattern]$normal[0].GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    Confirm-PaneAddress 'Pane.Right' $parent
    Click-SelectedPaneTab 'Pane.Left'
    [void](Wait-Step 'Active and inactive Recycle Bin tabs prepared for restart' {
        (Test-RecycleTabSelected 'Pane.Left') -and (Get-RecycleTabCount 'Pane.Left') -eq 1 -and (Get-RecycleTabCount 'Pane.Right') -eq 1 -and
        (Get-SelectedPaneTab 'Pane.Right').Current.Name -eq 'scroll-fixture'
    })
}
