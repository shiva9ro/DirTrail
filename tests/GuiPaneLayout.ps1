using namespace System.Windows.Automation

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DirTrailLayoutDesktop {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; }
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    public static IntPtr RootAt(int x,int y) => GetAncestor(WindowFromPoint(new POINT { X=x,Y=y }),2);
}
'@

function Get-LayoutScale {
    $dpi = [DirTrailLayoutDesktop]::GetDpiForWindow($windowHandle)
    if (!$dpi) { throw 'Could not read the test window DPI.' }
    $dpi / 96.0
}

function Get-LayoutElement([string]$Id, [string[]]$Names) {
    $element = Get-Control $Id
    if ($element) { return $element }
    # The built-in WinUI Thumb and header buttons can expose their localized
    # Name instead of their XAML name. Require a unique visible control.
    $matches = @($window.FindAll([TreeScope]::Descendants,[Condition]::TrueCondition) |
        Where-Object { !$_.Current.IsOffscreen -and $_.Current.Name -in $Names })
    if ($matches.Count -eq 1) { $matches[0] }
}

function Get-LayoutSnapshot([string]$Marker) {
    $list = Get-Control 'Pane.Left.FileList'
    if (!$list) { return }
    $rows = @(Get-Rows $Marker $list)
    if ($rows.Count -ne 1) { return }
    $modified = Get-LayoutElement 'ModifiedSortButton' @('Date modified','Modified','更新日時')
    $type = Get-LayoutElement 'TypeSortButton' @('Type','種類')
    $size = Get-LayoutElement 'SizeSortButton' @('Size','サイズ')
    if (!$modified -or !$type -or !$size) { return }
    $scale = Get-LayoutScale
    $listRect = $list.Current.BoundingRectangle
    $rowRect = $rows[0].Current.BoundingRectangle
    $modRect = $modified.Current.BoundingRectangle
    $typeRect = $type.Current.BoundingRectangle
    $sizeRect = $size.Current.BoundingRectangle
    if ($listRect.IsEmpty -or $rowRect.IsEmpty -or $sizeRect.IsEmpty) { return }
    [pscustomobject]@{
        Scale=$scale; ListWidth=$listRect.Width/$scale; RowWidth=$rowRect.Width/$scale
        Gutter=($listRect.Right-$rowRect.Right)/$scale
        ModifiedWidth=$modRect.Width/$scale; TypeWidth=$typeRect.Width/$scale; SizeWidth=$sizeRect.Width/$scale
        HeaderRight=$sizeRect.Right; ListRect=$listRect; RowRect=$rowRect
    }
}

function Confirm-LayoutPoint([int]$X, [int]$Y) {
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle -or
        [DirTrailLayoutDesktop]::RootAt($X,$Y) -ne $windowHandle) {
        throw 'Blocked: layout pointer target does not belong to the foreground test window.'
    }
}

function Get-PreviewGeometry {
    $splitter = Get-LayoutElement 'PreviewSplitter' @('Preview width','プレビューの幅')
    if (!$splitter) { return }
    $rect = $splitter.Current.BoundingRectangle
    if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) { return }
    $scale = Get-LayoutScale
    $winRect = $window.Current.BoundingRectangle
    [pscustomobject]@{ Rect=$rect; Scale=$scale; Width=($winRect.Right-$rect.Right)/$scale }
}

function Confirm-PaneLayout {
    Set-PaneFolder 'Pane.Left' $target $markerName
    if (Get-Control 'Pane.Right.FileList') { throw 'Expected the isolated single-pane layout.' }
    $windowPattern = [WindowPattern]$window.GetCurrentPattern([WindowPattern]::Pattern)
    $windowPattern.SetWindowVisualState([WindowVisualState]::Normal)
    # Use the widest available display for this particular isolated window, so
    # a laptop with a wide external monitor can run the >800 DIP case.
    $currentScreen = [System.Windows.Forms.Screen]::FromHandle($windowHandle)
    $wideScreen = [System.Windows.Forms.Screen]::AllScreens | Sort-Object { $_.WorkingArea.Width } -Descending | Select-Object -First 1
    if ($wideScreen.DeviceName -ne $currentScreen.DeviceName -and $wideScreen.WorkingArea.Width -gt $currentScreen.WorkingArea.Width) {
        $transform = $null
        if ($window.TryGetCurrentPattern([TransformPattern]::Pattern,[ref]$transform) -and $transform.Current.CanMove) {
            $area = $wideScreen.WorkingArea
            $transform.Move($area.Left+40,$area.Top+40)
            [void](Wait-Step 'Test window moved to the wider display' {
                [System.Windows.Forms.Screen]::FromHandle($windowHandle).DeviceName -eq $wideScreen.DeviceName
            } 5)
        }
    }
    $narrow = Wait-Step 'Normal window detail layout measured' { Get-LayoutSnapshot $markerName } 8
    $windowPattern.SetWindowVisualState([WindowVisualState]::Maximized)
    [void](Wait-Step 'Window maximized' { $windowPattern.Current.WindowVisualState -eq [WindowVisualState]::Maximized } 5)
    try {
        $wide = Wait-Step 'Wide window detail layout measured' {
            $layout = Get-LayoutSnapshot $markerName
            if ($layout -and $layout.ListWidth -gt ($narrow.ListWidth+100)) { $layout }
        } 8
    } catch {
        $layout = Get-LayoutSnapshot $markerName
        if ($layout -and $layout.ListWidth -le ($narrow.ListWidth+100)) {
            throw 'Blocked: maximized display has insufficient width change to test adaptive columns.'
        }
        throw
    }
    if ($wide.ListWidth -lt 1000) { throw 'Blocked: display is too narrow to verify detail-column gutter at wide width.' }
    if ($wide.ModifiedWidth -gt 205 -or $wide.TypeWidth -gt 145 -or $wide.SizeWidth -gt 125 -or $wide.Gutter -lt 100 -or
        [Math]::Abs($wide.HeaderRight-$wide.RowRect.Right) -gt 35*$wide.Scale) {
        throw 'Wide detail columns or row/header alignment exceeded the expected bounds.'
    }
    if ($narrow.Gutter -lt 40 -or $narrow.RowWidth -gt $narrow.ListWidth -or $narrow.ModifiedWidth -le 0 -or
        $narrow.TypeWidth -le 0 -or $narrow.SizeWidth -le 0) { throw 'Normal-size window detail layout is invalid.' }
    $windowPattern.SetWindowVisualState([WindowVisualState]::Normal)
    $shrunk = Wait-Step 'Window shrunk and detail layout restored' {
        $layout = Get-LayoutSnapshot $markerName
        if ($layout -and [Math]::Abs($layout.ListWidth-$narrow.ListWidth) -lt 25 -and
            $layout.Gutter -ge 40 -and $layout.ModifiedWidth -gt 0 -and $layout.TypeWidth -gt 0 -and
            $layout.SizeWidth -gt 0 -and $layout.RowWidth -le $layout.ListWidth) { $layout }
    } 8
    Write-TestEvidence (Join-Path $workspace.Evidence 'pane-layout-geometry.json') @{ Normal=$narrow; Wide=$wide; Shrunk=$shrunk }
    $windowPattern.SetWindowVisualState([WindowVisualState]::Maximized)
    [void](Wait-Step 'Wide layout restored for paste' {
        $layout = Get-LayoutSnapshot $markerName
        $layout -and [Math]::Abs($wide.ListWidth-$layout.ListWidth) -lt 25
    } 8)

    # Verify that the measured whitespace is not part of a selectable file row,
    # and that a real paste lands in exactly the displayed destination.
    Set-PaneFolder 'Pane.Left' $source $fileName
    Select-Row @(Get-Rows $fileName (Get-Control 'Pane.Left.FileList'))[0]
    Send-DirTrailKeys '^c'
    [void](Wait-Step 'Layout paste test source copied' { Test-ClipboardSource $sourceFile } 5)
    Set-PaneFolder 'Pane.Left' $target $markerName
    Select-Row @(Get-Rows $markerName (Get-Control 'Pane.Left.FileList'))[0]
    $gutter = Wait-Step 'Destination row and real gutter measured' { Get-LayoutSnapshot $markerName } 5
    if ($gutter.Gutter -lt 100) { throw 'Wide layout has no usable horizontal background for paste.' }
    $x = [int](($gutter.RowRect.Right+$gutter.ListRect.Right)/2)
    $y = [int](($gutter.RowRect.Top+$gutter.RowRect.Bottom)/2)
    Confirm-LayoutPoint $x $y
    $hit = [AutomationElement]::FromPoint([System.Windows.Point]::new($x,$y))
    for ($node=$hit; $node -and $node.Current.ProcessId -eq $appProcessId; $node=[TreeWalker]::RawViewWalker.GetParent($node)) {
        if ($node.Current.ControlType -eq [ControlType]::ListItem) { throw 'Measured horizontal gutter still belongs to a file row.' }
    }
    [void](Invoke-WinAppWindow @('click', '--at', "$x,$y"))
    [void](Wait-Step 'Gutter click clears selection' {
        $list = Get-Control 'Pane.Left.FileList'
        $list -and ([SelectionPattern]$list.GetCurrentPattern([SelectionPattern]::Pattern)).Current.GetSelection().Count -eq 0
    } 5)
    if (!(Test-ClipboardSource $sourceFile)) { throw 'Test clipboard changed before paste.' }
    Send-DirTrailKeys '^v'
    [void](Wait-Step 'Paste from horizontal gutter produced exact file' {
        (Test-FileHash $copiedFile $sourceHash) -and (Test-FileHash $sourceFile $sourceHash) -and
            @(Get-Rows $fileName (Get-Control 'Pane.Left.FileList')).Count -eq 1
    } 8)

    [void](Invoke-WinAppWindow @('send-keys','alt+p','--via','send-input'))
    $beforePreview = Wait-Step 'Preview splitter visible' { Get-PreviewGeometry } 5
    $list = Get-Control 'Pane.Left.FileList'
    # The normal view starts at 320 DIP. Leave enough room for the pane to
    # remain usable after extending the preview past the old 800 DIP cap.
    $delta = 900 - $beforePreview.Width
    if ($delta -le 0 -or ($list.Current.BoundingRectangle.Width/$beforePreview.Scale-$delta) -lt 300) {
        throw 'Blocked: display cannot show a preview wider than 800 DIP with a usable file pane.'
    }
    $x = [int](($beforePreview.Rect.Left+$beforePreview.Rect.Right)/2)
    $y = [int](($beforePreview.Rect.Top+$beforePreview.Rect.Bottom)/2)
    $endX = [int]($x-$delta*$beforePreview.Scale)
    Confirm-LayoutPoint $x $y
    Confirm-LayoutPoint $endX $y
    [void](Invoke-WinAppWindow @('drag', "$x,$y", "$endX,$y", '--dwell-ms','350','--json'))
    $expanded = Wait-Step 'Preview actually expanded beyond former 800 DIP limit' {
        $geometry = Get-PreviewGeometry
        if ($geometry -and $geometry.Width -gt 825 -and $geometry.Width -gt ($beforePreview.Width+300)) { $geometry }
    } 8
    $settingsPath = Join-Path $profileDirectory 'settings.json'
    $savedWidth = Wait-Step 'Expanded preview width saved' {
        try { $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json }
        catch { return }
        if ($settings.PreviewVisible -and $settings.PreviewWidth -gt 800) { $settings.PreviewWidth }
    } 8
    Stop-GuiRegressionApp
    Start-GuiRegressionApp
    $restored = Wait-Step 'Expanded preview visibly restored after restart' {
        $geometry = Get-PreviewGeometry
        if ($geometry -and $geometry.Width -gt 825 -and [Math]::Abs($geometry.Width-$expanded.Width) -lt 35) { $geometry }
    } 8
    $saved = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    if ([Math]::Abs($saved.PreviewWidth-$savedWidth) -gt 1) { throw 'Restart changed the saved preview width.' }
    Write-TestEvidence (Join-Path $workspace.Evidence 'preview-layout-restart.json') @{
        Before=$beforePreview; Expanded=$expanded; SavedWidth=$savedWidth; Restored=$restored; RestartPid=$appProcessId
    }
}
