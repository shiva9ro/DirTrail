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

function Click-SelectedPaneTab([string]$PaneId, [switch]$Right) {
    $tab = Wait-Step "$PaneId selected tab visible" {
        $selected = Get-SelectedPaneTab $PaneId
        if ($selected -and !$selected.Current.IsOffscreen) { $selected }
    }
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
    $selectedNow = Get-SelectedPaneTab $PaneId
    if (!$selectedNow -or !$selectedNow.Equals($tab) -or $selectedNow.Current.IsOffscreen -or
        !$selectedNow.Current.BoundingRectangle.Equals($bounds) -or
        [DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle -or
        [DirTrailTabScrollDesktop]::RootWindowAtPoint([int]$chosen.X, [int]$chosen.Y) -ne $windowHandle) {
        throw "Target changed before clicking $PaneId selected tab."
    }
    $command = @('click', '--at', "$($chosen.X),$($chosen.Y)")
    if ($Right) { $command += '--right' }
    Write-Step "$PaneId selected tab click: right=$Right point=$chosen method=$method"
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
}
