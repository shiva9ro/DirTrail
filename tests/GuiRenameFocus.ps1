using namespace System.Windows.Automation

function Get-RenameRowId([AutomationElement]$Element = [AutomationElement]::FocusedElement) {
    while ($element -and $element.Current.ProcessId -eq $appProcessId) {
        if ($element.Current.AutomationId -like 'Pane.Left.FileItem.*') {
            return $element.Current.AutomationId
        }
        $element = [TreeWalker]::RawViewWalker.GetParent($element)
    }
}

function Wait-RenameEditor([string]$Stage, [string]$DiagnosticEditorName) {
    $diagnosticClock = [Diagnostics.Stopwatch]::StartNew()
    $nextSnapshotMs = [ref]0L
    Wait-Step "$Stage filename editor focused" {
        $elapsedMs = $diagnosticClock.ElapsedMilliseconds
        if ($DiagnosticEditorName -and $elapsedMs -ge $nextSnapshotMs.Value) {
            $nextSnapshotMs.Value = $elapsedMs + 500
            try { Write-RenameEditorDiagnostics $DiagnosticEditorName "Second F2 +${elapsedMs}ms" }
            catch { Write-Step "Second F2 diagnostics failed: $($_.Exception.Message)" }
        }
        $element = [AutomationElement]::FocusedElement
        if ($element -and $element.Current.ProcessId -eq $appProcessId -and
            $element.Current.ControlType -eq [ControlType]::Edit -and (Get-RenameRowId $element)) {
            $element
        }
    }
}

function Write-RenameEditorDiagnostics([string]$EditorName, [string]$Stage) {
    $foreground = [DirTrailSmokeDesktop]::GetForegroundWindow()
    Write-Step "$Stage window: foreground=$foreground; DirTrail=$windowHandle"
    $focused = [AutomationElement]::FocusedElement
    if ($focused) {
        Write-Step "$Stage focus: pid=$($focused.Current.ProcessId); type=$($focused.Current.ControlType.ProgrammaticName); name='$($focused.Current.Name)'; id='$($focused.Current.AutomationId)'; row=$(Get-RenameRowId $focused)"
    } else {
        Write-Step "$Stage focus: no focused UI Automation element."
    }
    $condition = [AndCondition]::new(
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Edit),
        [PropertyCondition]::new([AutomationElement]::NameProperty, $EditorName),
        [PropertyCondition]::new([AutomationElement]::IsOffscreenProperty, $false))
    $editors = $window.FindAll([TreeScope]::Descendants, $condition)
    Write-Step "$Stage visible filename editors=$($editors.Count)"
    foreach ($candidate in $editors) {
        $pattern = $null
        $name = if ($candidate.TryGetCurrentPattern([ValuePattern]::Pattern, [ref]$pattern)) {
            $pattern.Current.Value
        }
        Write-Step "$Stage visible filename editor: value='$name'; row=$(Get-RenameRowId $candidate); focused=$($candidate.Current.HasKeyboardFocus)"
    }
}

function Get-RenameRowOrder([AutomationElement]$Row, [AutomationElement]$List) {
    $neighbors = @(Get-Rows 'middle.txt' $List)
    if ($neighbors.Count -ne 1) { throw 'Could not identify the visible neighbor for the order check.' }
    $rowBounds = $Row.Current.BoundingRectangle
    $neighborBounds = $neighbors[0].Current.BoundingRectangle
    if ($rowBounds.IsEmpty -or $neighborBounds.IsEmpty -or $rowBounds.Top -eq $neighborBounds.Top) {
        throw 'Could not determine the vertical order of the two rows.'
    }
    $rowBounds.Top -lt $neighborBounds.Top
}

function Confirm-RenameFocus([string]$NewName = 'zzz.txt', [switch]$CheckOrderUnchanged) {
    $directory = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Rename focus')).FullName
    $original = Join-Path $directory 'aaa.txt'
    $neighbor = Join-Path $directory 'middle.txt'
    $renamed = Join-Path $directory $NewName
    [IO.File]::WriteAllText($original, 'rename test')
    [IO.File]::WriteAllText($neighbor, 'untouched')
    $originalHash = (Get-FileHash -LiteralPath $original).Hash
    $neighborHash = (Get-FileHash -LiteralPath $neighbor).Hash
    Set-PaneFolder 'Pane.Left' $directory 'aaa.txt'
    $list = Get-Control 'Pane.Left.FileList'
    $row = @(Get-Rows 'aaa.txt' $list)[0]
    if ($CheckOrderUnchanged) { $startedBeforeNeighbor = Get-RenameRowOrder $row $list }
    Select-Row $row
    [void](Invoke-WinAppWindow @('send-keys', 'f2', '--via', 'send-input'))
    $editor = Wait-RenameEditor 'First F2'
    $value = [ValuePattern]$editor.GetCurrentPattern([ValuePattern]::Pattern)
    if ($value.Current.Value -cne 'aaa.txt') { throw "First F2 opened '$($value.Current.Value)'." }
    $editorName = $editor.Current.Name
    [void](Invoke-WinAppWindow @('set-value', $editorName, $NewName))
    if ($value.Current.Value -cne $NewName) { throw 'Could not enter the new filename.' }
    Send-DirTrailKeys '{ENTER}'
    $newRow = Wait-Step 'Rename committed on disk and refreshed in the list' {
        $rows = @(Get-Rows $NewName $list)
        if ($rows.Count -eq 1 -and ![IO.File]::Exists($original) -and (Test-FileHash $renamed $originalHash)) { $rows[0] }
    }
    $expectedId = $newRow.Current.AutomationId
    $selected = ([SelectionItemPattern]$newRow.GetCurrentPattern([SelectionItemPattern]::Pattern)).Current.IsSelected
    $focusedId = Get-RenameRowId
    Write-Step "After Enter: renamed row=$expectedId; selected=$selected; focused row=$focusedId"
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) { throw 'DirTrail lost foreground focus before second F2.' }
    [void](Invoke-WinAppWindow @('send-keys', 'f2', '--via', 'send-input'))
    if ($CheckOrderUnchanged) {
        $endedBeforeNeighbor = Get-RenameRowOrder $newRow $list
        Write-Step "Row order relative to middle.txt: before rename=$startedBeforeNeighbor; after rename=$endedBeforeNeighbor (True means above)."
        if ($startedBeforeNeighbor -ne $endedBeforeNeighbor) {
            throw 'The renamed row changed position; this run did not exercise the no-reorder case.'
        }
    }
    try {
        $secondEditor = Wait-RenameEditor 'Second F2' $editorName
    } catch {
        try { Write-RenameEditorDiagnostics $editorName 'Second F2 timeout' }
        catch { Write-Step "Second F2 diagnostics failed: $($_.Exception.Message)" }
        throw
    }
    $secondName = ([ValuePattern]$secondEditor.GetCurrentPattern([ValuePattern]::Pattern)).Current.Value
    $secondId = Get-RenameRowId $secondEditor
    Write-Step "Second F2: editor value='$secondName'; editor row=$secondId"
    Send-DirTrailKeys '{ESC}'
    if (!$expectedId -or !$selected -or $focusedId -cne $expectedId -or
        $secondId -cne $expectedId -or $secondName -cne $NewName -or !(Test-FileHash $neighbor $neighborHash)) {
        throw 'Rename regression: selection, keyboard focus or the second F2 target did not match the renamed file.'
    }
}
