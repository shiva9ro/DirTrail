#requires -Version 7.0
using namespace System.Windows.Automation

[CmdletBinding(DefaultParameterSetName = 'Package')]
param(
    [Parameter(ParameterSetName = 'Package')][string]$PackageName,
    [Parameter(ParameterSetName = 'Package')][version]$ExpectedVersion,
    [Parameter(Mandatory, ParameterSetName = 'Executable')][string]$ExecutablePath,
    [string]$WorkRoot = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults')),
    [switch]$RunInteractive,
    [switch]$KeyboardNavigation,
    [switch]$FocusRegions,
    [switch]$SidebarToggle,
    [switch]$FullScreen,
    [switch]$SettingsAutosave,
    [switch]$PaneDragDrop,
    [switch]$ExplorerInterop,
    [switch]$RenameFocus,
    [switch]$RenameFocusNoReorder,
    [switch]$TabScroll,
    [switch]$FileDialogNavigation,
    [switch]$ExplorerTakeover,
    [switch]$HistoryCleanup,
    [switch]$LocationRecovery,
    [switch]$PaneLayout,
    [ValidateSet('BulkRenameExtension','LockedDeleteRetry','DeleteShortcuts','ReadOnlyCopy')][string]$FileOperationRegression,
    [string]$UncTestRoot,
    [switch]$UseTestProfile,
    [string]$WinApp
)

$ErrorActionPreference = 'Stop'
if ($UncTestRoot -and ($FileOperationRegression -ne 'ReadOnlyCopy' -or
    $UncTestRoot -notmatch '^\\\\[^?.\\][^\\]*\\[^\\]+' -or ![IO.Directory]::Exists($UncTestRoot))) {
    throw 'ReadOnlyCopy requires an existing UNC test directory when -UncTestRoot is specified.'
}
if (@($KeyboardNavigation, $FocusRegions, $SidebarToggle, $FullScreen, $SettingsAutosave, $PaneDragDrop, $ExplorerInterop, $RenameFocus, $RenameFocusNoReorder, $TabScroll, $FileDialogNavigation, $ExplorerTakeover, $HistoryCleanup, $LocationRecovery, $PaneLayout, $FileOperationRegression).Where({ $_ }).Count -gt 1) {
    throw 'Select only one GUI test scenario.'
}
if (!$RunInteractive) {
    throw 'Use -RunInteractive on a test desktop. This test launches DirTrail, replaces the clipboard, and undoes and redoes a test file copy.'
}
if (!$IsWindows -or ![Environment]::UserInteractive -or
    [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run from an unlocked Windows test desktop using pwsh -STA.'
}
if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) {
    throw 'Exit all running DirTrail instances, including the notification-area instance, before testing.'
}

function Resolve-SmokePackage {
        $installed = @(Get-AppxPackage -PackageTypeFilter Main)
        $packages = @(
            if ($PackageName) {
                $installed | Where-Object { $_.Name -eq $PackageName -or $_.PackageFamilyName -eq $PackageName }
            } else {
                $installed | Where-Object { $_.Name -in 'DirTrail', 'shiva9ro.DirTrail', 'DirTrail.Validation' }
            }
        )
        $matching = @($packages | Where-Object { !$ExpectedVersion -or [version]$_.Version -eq $ExpectedVersion })
        if ($matching.Count -ne 1) {
            $candidates = @($installed | Where-Object { $_.Name -like '*DirTrail*' -or $packages -contains $_ })
            $details = ($candidates | ForEach-Object { "$($_.Name) $($_.Version) [$($_.PackageFamilyName)]" }) -join ', '
            if (!$details) { $details = '(none for the current Windows user)' }
            $requested = if ($PackageName) { $PackageName } else { 'automatic DirTrail detection' }
            if ($ExpectedVersion) { $requested += " version $ExpectedVersion" }
            throw "Found $($matching.Count) matching main packages for '${requested}'. Installed candidates: $details. Select one with -PackageName (name or package family name) and, if needed, -ExpectedVersion."
    }
    return $matching[0]
}

if ($ExecutablePath) {
    $ExecutablePath = (Resolve-Path -LiteralPath $ExecutablePath).ProviderPath
    if (![IO.File]::Exists($ExecutablePath) -or [IO.Path]::GetFileName($ExecutablePath) -ne 'DirTrail.exe') {
        throw "Expected an existing DirTrail.exe: $ExecutablePath"
    }
    $assemblyPath = [IO.Path]::ChangeExtension($ExecutablePath, '.dll')
    $exeHash = (Get-FileHash -LiteralPath $ExecutablePath).Hash
    $assemblyHash = (Get-FileHash -LiteralPath $assemblyPath).Hash
} else {
    $package = Resolve-SmokePackage
    $appId = "$($package.PackageFamilyName)!App"
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class DirTrailSmokeDesktop
{
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out int processId);
    }

    public static int Launch(string appId, string folder, string dataDirectory)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"), true);
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
        try
        {
            string arguments = (String.IsNullOrEmpty(folder) ? "" : "--open \"" + folder + "\" ") + "--data-dir \"" + dataDirectory + "\"";
            manager.ActivateApplication(appId, arguments, 0, out int processId);
            return processId;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr window);

    [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct Mouse { public int x, y; public uint data, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public Keyboard keyboard; [FieldOffset(0)] public Mouse mouse; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint type; public InputUnion data; }
    [DllImport("user32.dll", SetLastError=true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    static Input Key(ushort vk, bool up)
    {
        // Dedicated PageUp/PageDown/Delete scan codes (E0 49 / E0 51 / E0 53), independent of NumLock.
        if(vk==0x21 || vk==0x22 || vk==0x2E)
            return new Input { type=1, data=new InputUnion { keyboard=new Keyboard {
                scan=(ushort)(vk==0x21 ? 0x49 : vk==0x22 ? 0x51 : 0x53), flags=8u | 1u | (up ? 2u : 0u) } } };
        return new Input { type=1, data=new InputUnion { keyboard=new Keyboard {
            vk=vk, flags=(up ? 2u : 0u) | (vk==0x5D ? 1u : 0u) } } };
    }
    public static void SendShortcut(ushort[] keys)
    {
        var inputs=new Input[keys.Length*2];
        for(int i=0;i<keys.Length;i++) {
            inputs[i]=Key(keys[i],false);
            inputs[inputs.Length-1-i]=Key(keys[i],true);
        }
        uint sent=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>());
        if(sent!=(uint)inputs.Length) {
            int error=Marshal.GetLastWin32Error();
            var release=new Input[keys.Length];
            for(int i=0;i<keys.Length;i++) release[i]=Key(keys[keys.Length-1-i],true);
            SendInput((uint)release.Length,release,Marshal.SizeOf<Input>());
            throw new System.ComponentModel.Win32Exception(error,"Incomplete keyboard input");
        }
    }
}
'@

$workDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkRoot)
[void][IO.Directory]::CreateDirectory($workDirectory)
Import-Module (Join-Path $PSScriptRoot 'FileOperationTestSupport.psm1')
$caseId = if ($SettingsAutosave) { 'SettingsAutosave' } elseif ($KeyboardNavigation) { 'KeyboardNavigation' } elseif ($PaneDragDrop) { 'PaneDragDrop' } elseif ($ExplorerInterop) { 'ExplorerInterop' } elseif ($RenameFocus) { 'RenameFocus' } else { 'PS-024' }
if ($RenameFocusNoReorder) { $caseId = 'RenameFocusNoReorder' }
if ($FocusRegions) { $caseId = 'FocusRegions' }
if ($SidebarToggle) { $caseId = 'SidebarToggle' }
if ($FullScreen) { $caseId = 'FullScreen' }
if ($TabScroll) { $caseId = 'TabScroll' }
if ($FileDialogNavigation) { $caseId = 'FileDialogNavigation' }
if ($ExplorerTakeover) { $caseId = 'ExplorerTakeover' }
if ($HistoryCleanup) { $caseId = 'HistoryCleanup' }
if ($LocationRecovery) { $caseId = 'LocationRecovery' }
if ($PaneLayout) { $caseId = 'PaneLayout' }
if ($FileOperationRegression) { $caseId = $FileOperationRegression }
$runPrefix = if ($FileDialogNavigation) { 'DirTrail-FDN' }
elseif ($caseId -ne 'PS-024') { "DirTrail-TestRun-$caseId-WinApp" }
else { "DirTrail-TestRun-InstalledSmoke-WinApp" }
$workspace = New-TestWorkspace $workDirectory $runPrefix
Write-Host "Results: $($workspace.Root)"
$fixture = $workspace.Data
$profileDirectory = Join-Path $workspace.Root 'profile'
$copyFixture = New-CopyTestFixture $workspace
$source = $copyFixture.Source
$target = $copyFixture.Target
$fileName = $copyFixture.SelectedName
$unselectedName = $copyFixture.UnselectedName
$markerName = $copyFixture.MarkerName
$sourceFile = Join-Path $source $fileName
$unselectedFile = Join-Path $source $unselectedName
$copiedFile = Join-Path $target $fileName
$sourceHash = (Get-FileHash -LiteralPath $sourceFile).Hash
$unselectedHash = (Get-FileHash -LiteralPath $unselectedFile).Hash
$markerHash = (Get-FileHash -LiteralPath (Join-Path $target $markerName)).Hash
$log = Join-Path $workspace.Evidence 'smoke.log'
$run = [ordered]@{
    CaseId=$caseId
    Variant=$(if ($ExecutablePath) { 'development_exe' } else { 'installed_msix' })
    Driver='WinApp'; RunId=$workspace.Id; Mode='GUI'; Time=(Get-Date -Format o)
    Requirements=$(if ($SettingsAutosave) { @('SET-008','SET-009') } else { @('FILE-01-01','FILE-01-03','FILE-06-01','FILE-06-02') })
    OS=[Environment]::OSVersion.VersionString; PowerShell=$PSVersionTable.PSVersion.ToString()
    Architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    Build=$null; Operation='NotRun'; Verification='NotRun'; Result='Error'
    Evidence=$workspace.Evidence; Cleanup='Retained'; ProcessCleanup='NotStarted'
}
$winappSequence = [ref]0

. (Join-Path $PSScriptRoot 'GuiTestSupport.ps1')
if ($KeyboardNavigation -or $FocusRegions -or $SidebarToggle -or $FullScreen) { . (Join-Path $PSScriptRoot 'GuiKeyboardShortcuts.ps1') }
if ($FocusRegions -or $SidebarToggle) { . (Join-Path $PSScriptRoot 'GuiFocusRegions.ps1') }
if ($SidebarToggle) { . (Join-Path $PSScriptRoot 'GuiSidebarToggle.ps1') }
if ($FullScreen) { . (Join-Path $PSScriptRoot 'GuiFullScreen.ps1') }
if ($SettingsAutosave -or $FileDialogNavigation -or $ExplorerTakeover) { . (Join-Path $PSScriptRoot 'GuiSettingsAutosave.ps1') }
if ($FileDialogNavigation) { . (Join-Path $PSScriptRoot 'GuiFileDialogNavigation.ps1') }
if ($ExplorerTakeover) { . (Join-Path $PSScriptRoot 'GuiExplorerTakeover.ps1') }
if ($HistoryCleanup) { . (Join-Path $PSScriptRoot 'GuiHistoryCleanup.ps1') }
if ($LocationRecovery) { . (Join-Path $PSScriptRoot 'GuiLocationRecovery.ps1') }
if ($PaneLayout) { . (Join-Path $PSScriptRoot 'GuiPaneLayout.ps1') }
if ($PaneDragDrop -or $ExplorerInterop) { . (Join-Path $PSScriptRoot 'GuiPaneDragDrop.ps1') }
if ($ExplorerInterop) { . (Join-Path $PSScriptRoot 'GuiExplorerInterop.ps1') }
if ($RenameFocus -or $RenameFocusNoReorder) { . (Join-Path $PSScriptRoot 'GuiRenameFocus.ps1') }
if ($TabScroll) { . (Join-Path $PSScriptRoot 'GuiTabScroll.ps1') }
if ($FileOperationRegression) { . (Join-Path $PSScriptRoot 'GuiFileOperationRegression.ps1') }

function Test-FileHash([string]$Path, [string]$ExpectedHash) {
    if (![IO.File]::Exists($Path)) { return $false }
    try { return (Get-FileHash -LiteralPath $Path).Hash -eq $ExpectedHash }
    catch [IO.IOException] { return $false }
}

function Test-ClipboardSource([string]$ExpectedPath = $sourceFile) {
    $clipboardFiles = [System.Windows.Forms.Clipboard]::GetFileDropList()
    return $clipboardFiles.Count -eq 1 -and $clipboardFiles[0] -eq $ExpectedPath
}

function Confirm-FixtureState([string]$Stage, [bool]$ExpectCopy) {
    $expectedTargetCount = 1 + [int]$ExpectCopy
    if (@(Get-ChildItem -LiteralPath $source -File -Force).Count -ne 2 -or
        @(Get-ChildItem -LiteralPath $target -Force).Count -ne $expectedTargetCount -or
        !(Test-FileHash $sourceFile $sourceHash) -or
        !(Test-FileHash $unselectedFile $unselectedHash) -or
        !(Test-FileHash (Join-Path $target $markerName) $markerHash) -or
        ($ExpectCopy -and !(Test-FileHash $copiedFile $sourceHash)) -or
        (!$ExpectCopy -and (Test-Path -LiteralPath $copiedFile))) {
        $run.Verification = 'Fail'
        throw "Fail: $Stage did not preserve the expected file set and hashes. Inspect '$fixture'."
    }
    Write-Step "$Stage file sets and SHA-256 verified"
}

function Get-OperationCards {
    $condition = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId)
    $roots = @($window) + @([AutomationElement]::RootElement.FindAll([TreeScope]::Children, $condition) |
        Where-Object { !$_.Equals($window) })
    $cards = @{}
    foreach ($root in $roots) {
        foreach ($element in $root.FindAll([TreeScope]::Descendants, [Condition]::TrueCondition)) {
            if ($element.Current.IsOffscreen -or
                $element.Current.AutomationId -notmatch '^StatusCenter\.Operation\.([0-9a-f]{32})\.(Title|State|Summary)$') { continue }
            $id = $Matches[1]
            if (!$cards.ContainsKey($id)) { $cards[$id] = [ordered]@{ Id=$id; Title=''; State=''; Summary='' } }
            $cards[$id][$Matches[2]] = $element.Current.Name
        }
    }
    foreach ($card in $cards.Values) { [pscustomobject]$card }
}

function Read-OperationEvidence([string]$Stage, [string[]]$Previous, [string[]]$Title, [string]$TargetName) {
    [void](Wait-Step 'Status center button visible' { Get-Control 'StatusCenterButton' })
    [void](Invoke-WinAppWindow @('invoke', 'StatusCenterButton'))
    $cards = @()
    try {
        if ($Stage -eq 'Before') {
            [void](Wait-Step 'Status center opened' {
                $openCondition = [AndCondition]::new(
                    [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $appProcessId),
                    [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'StatusCenter.ClearCompleted'))
                [AutomationElement]::RootElement.FindFirst([TreeScope]::Descendants, $openCondition)
            })
            $cards = @(Get-OperationCards)
            return $cards
        }
        try {
            $matched = Wait-Step "$Stage operation reached a terminal state" {
                $observedCards = @(Get-OperationCards)
                Write-TestEvidence (Join-Path $workspace.Evidence "$Stage-operations.json") $observedCards
                $new = @($observedCards | Where-Object {
                    $_.Id -notin $Previous -and $_.Title -in $Title -and $_.Summary -like "*$TargetName"
                })
                if ($new.Count -gt 1) { throw 'Inconclusive: multiple operation cards matched this action.' }
                if ($new.Count -eq 1 -and $new[0].State -match '^(完了|一部失敗|一部未完了|失敗|中断|キャンセル|Completed|Partially failed|Partially incomplete|Failed|Canceled)( |$)') {
                    $new[0]
                }
            }
        } catch {
            if ($_.Exception.Message -like 'Timed out waiting for*') {
                $run.Operation = 'Inconclusive'
                throw "Inconclusive: $Stage had no uniquely identifiable terminal operation card."
            }
            throw
        }
        $cards = @(Get-OperationCards)
        if ($matched.State -notin '完了','Completed') {
            $run.Operation = 'Fail'
            throw "Fail: $Stage operation $($matched.Id) ended as '$($matched.State)'."
        }
        Write-Step "$Stage operation verified: $($matched.Id) $($matched.Title) $($matched.State)"
        return $matched
    } finally {
        if ($Stage -eq 'Before' -or $cards.Count) { Write-TestEvidence (Join-Path $workspace.Evidence "$Stage-operations.json") $cards }
        $tree = Invoke-WinAppWindow @('inspect','--depth','12','--json')
        [IO.File]::WriteAllText((Join-Path $workspace.Evidence "$Stage-uia.json"), $tree)
        Send-DirTrailKeys '{ESC}'
    }
}

function Confirm-EmptyPanePaste([string]$FromPane, [string]$ToPane, [string]$Name, [string]$Hash) {
    $folder = "Empty-$ToPane"
    $destination = Join-Path $fixture $folder
    [void](New-Item -ItemType Directory -Path $destination -ErrorAction Stop)
    Set-PaneFolder $FromPane $source $Name
    Set-PaneFolder $ToPane $fixture $folder
    Select-Row @(Get-Rows $folder (Get-Control "$ToPane.FileList"))[0]
    Send-DirTrailKeys '{ENTER}'
    [void](Wait-Step "$ToPane left the parent folder" {
        $list = Get-Control "$ToPane.FileList"
        $list -and @(Get-Rows $folder $list).Count -eq 0
    })
    Confirm-PaneAddress $ToPane $destination
    Select-Row @(Get-Rows $Name (Get-Control "$FromPane.FileList"))[0]
    Send-DirTrailKeys '^c'
    $original = Join-Path $source $Name
    [void](Wait-Step "$FromPane copied the selected file" { Test-ClipboardSource $original })
    [void](Invoke-WinAppWindow @('click', "$ToPane.FileList"))
    $focus = [AutomationElement]::FocusedElement
    if (!$focus -or $focus.Current.ProcessId -ne $appProcessId -or !(Test-ClipboardSource $original)) {
        throw 'Blocked: focus left DirTrail or clipboard changed before paste.'
    }
    Write-Step "Empty $ToPane clicked, focus=$($focus.Current.AutomationId)"
    $owner = $focus
    while ($owner -and $owner.Current.ProcessId -eq $appProcessId -and
        $owner.Current.AutomationId -ne "$ToPane.FileList") {
        $owner = [TreeWalker]::RawViewWalker.GetParent($owner)
    }
    $focusedList = $owner -and $owner.Current.AutomationId -eq "$ToPane.FileList"
    Send-DirTrailKeys '^v'
    [void](Wait-Step "$ToPane received the only copy with the expected hash" {
        Test-FileHash (Join-Path $destination $Name) $Hash
    })
    Confirm-FixtureState "After $FromPane to $ToPane paste" $false
    if (!$focusedList) { throw "Fail: $ToPane received the copy but its list did not receive focus." }
    if (@(Get-ChildItem -LiteralPath $destination -Force).Count -ne 1) {
        throw "Fail: unexpected extra items in $destination."
    }
}

function Confirm-KeyboardNavigation([string]$PaneId) {
    $folderName = [IO.Path]::GetFileName($source)
    Set-PaneFolder $PaneId $fixture $folderName
    $initialItems = @(Get-PaneTabItems $PaneId)
    $initialTabs = $initialItems.Count
    if (!$initialTabs) { throw "Blocked: no UI Automation tab items for $PaneId." }
    $originalIndex = -1
    for ($i = 0; $i -lt $initialTabs; $i++) {
        if (([SelectionItemPattern]$initialItems[$i].GetCurrentPattern([SelectionItemPattern]::Pattern)).Current.IsSelected) { $originalIndex = $i; break }
    }
    if ($originalIndex -lt 0) { throw "No selected original tab in $PaneId." }
    $other = if ($PaneId -eq 'Pane.Left') { 'Pane.Right' } else { 'Pane.Left' }
    $otherCount = @(Get-PaneTabItems $other).Count

    foreach ($step in @(
        @{ Name = 'Enter'; Keys = '{ENTER}'; Select = $folderName; Row = $fileName; Path = $source; Tabs = $initialTabs }
        @{ Name = 'Backspace'; Keys = '{BACKSPACE}'; Select = $fileName; Row = $folderName; Path = $fixture; Tabs = $initialTabs }
        @{ Name = 'Ctrl+Enter'; Keys = '^{ENTER}'; Select = $folderName; Row = $fileName; Path = $source; Tabs = $initialTabs + 1 }
    )) {
        $row = Wait-Step "$PaneId row listed for $($step.Name)" {
            $list = Get-Control "$PaneId.FileList"
            if ($list) {
                $rows = @(Get-Rows $step.Select $list)
                if ($rows.Count -eq 1) { $rows[0] }
            }
        }
        Select-Row $row
        Send-DirTrailKeys $step.Keys
        [void](Wait-Step "$PaneId $($step.Name) displayed expected row and tab count" {
            $list = Get-Control "$PaneId.FileList"
            $list -and @(Get-Rows $step.Row $list).Count -eq 1 -and
                @(Get-PaneTabItems $PaneId).Count -eq $step.Tabs -and @(Get-PaneTabItems $other).Count -eq $otherCount
        })
        Confirm-PaneAddress $PaneId $step.Path
        Write-TestEvidence (Join-Path $workspace.Evidence "$PaneId-$($step.Name).json") @{
            Pane = $PaneId; Key = $step.Name; Path = $step.Path; TabCount = $step.Tabs
        }
    }
    # Both panes run this fixture independently. Returning to the parent in the
    # original tab and opening the same child again must not add or move tabs.
    $original = @(Get-PaneTabItems $PaneId)[$originalIndex]
    ([SelectionItemPattern]$original.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    $row = Wait-Step "$PaneId row for Ctrl+Enter reuse" { $list = Get-Control "$PaneId.FileList"; if ($list) { Get-Rows $folderName $list } }
    Select-Row $row
    Send-DirTrailKeys '^{ENTER}'
    [void](Wait-Step "$PaneId Ctrl+Enter reused existing child" {
        $list = Get-Control "$PaneId.FileList"
        $list -and @(Get-Rows $fileName $list).Count -eq 1 -and
            @(Get-PaneTabItems $PaneId).Count -eq ($initialTabs+1) -and @(Get-PaneTabItems $other).Count -eq $otherCount
    })
    Confirm-PaneAddress $PaneId $source
    Write-TestEvidence (Join-Path $workspace.Evidence "$PaneId-Ctrl+EnterReuse.json") @{
        Pane=$PaneId; Path=$source; TabCount=$initialTabs+1; OtherPaneTabCount=$otherCount
    }
}

function Confirm-UnselectedFocusRow([string]$PaneId, [string]$Name) {
    [void](Wait-Step "$PaneId focused but unselected: $Name" {
        $list = Get-Control "$PaneId.FileList"
        if (!$list) { return $false }
        $rows = @(Get-Rows $Name $list)
        if ($rows.Count -ne 1 -or !$rows[0].Current.HasKeyboardFocus) { return $false }
        $pattern = [SelectionPattern]$list.GetCurrentPattern([SelectionPattern]::Pattern)
        $pattern.Current.GetSelection().Count -eq 0
    } 5)
}

function Confirm-FocusedOnlyNavigation([string]$PaneId) {
    $root = Join-Path $workspace.Root "keyboard-focus-$PaneId"
    $entry = Join-Path $root 'entry'
    $first = Join-Path $entry 'a-first'
    $second = Join-Path $entry 'b-second'
    [void][IO.Directory]::CreateDirectory($first)
    [void][IO.Directory]::CreateDirectory($second)
    [IO.File]::WriteAllText((Join-Path $first 'first-marker.txt'), 'first')
    [IO.File]::WriteAllText((Join-Path $second 'second-marker.txt'), 'second')
    $other = if ($PaneId -eq 'Pane.Left') { 'Pane.Right' } else { 'Pane.Left' }
    $otherCount = @(Get-PaneTabItems $other).Count
    Set-PaneFolder $PaneId $root 'entry'
    $initialTabs = @(Get-PaneTabItems $PaneId).Count
    Select-Row @(Get-Rows 'entry' (Get-Control "$PaneId.FileList"))[0]
    Send-DirTrailKeys '{ENTER}'
    Confirm-UnselectedFocusRow $PaneId 'a-first'
    $preview = Get-Control 'PreviewCommand'
    $previewWasOn = ([TogglePattern]$preview.GetCurrentPattern([TogglePattern]::Pattern)).Current.ToggleState -eq [ToggleState]::On
    if (!$previewWasOn) { Send-Shortcut 'Alt+P (show focused-only preview)' @(0x12,0x50) }
    [void](Wait-Step "$PaneId preview shows unselected first folder" {
        $title = Get-Control 'PreviewItemTitle'
        $title -and $title.Current.Name -eq 'a-first'
    } 5)
    Confirm-UnselectedFocusRow $PaneId 'a-first'
    # No click, selection, or address-editor round trip between these actions.
    Send-DirTrailKeys '{ENTER}'
    Confirm-UnselectedFocusRow $PaneId 'first-marker.txt'
    Send-DirTrailKeys '{BACKSPACE}'
    Confirm-UnselectedFocusRow $PaneId 'a-first'
    Send-Shortcut 'Ctrl+Down (focus only)' @(0x11,0x28)
    Confirm-UnselectedFocusRow $PaneId 'b-second'
    [void](Wait-Step "$PaneId preview follows unselected second folder" {
        $title = Get-Control 'PreviewItemTitle'
        $title -and $title.Current.Name -eq 'b-second'
    } 5)
    if (!$previewWasOn) { Send-Shortcut 'Alt+P (restore preview)' @(0x12,0x50) }
    Confirm-UnselectedFocusRow $PaneId 'b-second'
    Send-DirTrailKeys '{DELETE}'
    Confirm-UnselectedFocusRow $PaneId 'b-second'
    if (![IO.File]::Exists((Join-Path $second 'second-marker.txt'))) { throw 'Unselected focused folder was modified by Delete.' }
    Send-DirTrailKeys '{ENTER}'
    Confirm-UnselectedFocusRow $PaneId 'second-marker.txt'
    Send-DirTrailKeys '{BACKSPACE}'
    Confirm-UnselectedFocusRow $PaneId 'b-second'
    Send-DirTrailKeys '^{ENTER}'
    [void](Wait-Step "$PaneId focused-only Ctrl+Enter opened second folder in new tab" {
        $list = Get-Control "$PaneId.FileList"
        $list -and @(Get-Rows 'second-marker.txt' $list).Count -eq 1 -and
            @(Get-PaneTabItems $PaneId).Count -eq ($initialTabs + 1) -and
            @(Get-PaneTabItems $other).Count -eq $otherCount
    } 5)
    Confirm-PaneAddress $PaneId $second
    Write-TestEvidence (Join-Path $workspace.Evidence "$PaneId-FocusedOnlyNavigation.json") @{
        Pane=$PaneId; First=$first; Second=$second; SelectionCount=0; OtherPaneTabCount=$otherCount
    }
    # Leave the same number of tabs as before the additional fixture.
    Send-Shortcut 'Ctrl+W (close focused-only test tab)' @(0x11,0x57)
    [void](Wait-Step "$PaneId focus test tab closed" { @(Get-PaneTabItems $PaneId).Count -eq $initialTabs } 5)
}

$testAppProcess = $null
try {
    Write-Step "OS=$([Environment]::OSVersion.Version); fixture=$fixture"
    try {
        $WinApp = Resolve-WinAppExecutable $WinApp
        $run.WinAppVersion = Invoke-WinApp @('--version')
        [void](Invoke-WinApp @('ui','--help'))
    } catch { throw "Blocked: WinApp CLI preflight failed. $($_.Exception.Message)" }
    if ($TabScroll -or $FileDialogNavigation -or $KeyboardNavigation -or $FocusRegions -or $SidebarToggle -or $FullScreen -or $HistoryCleanup -or $LocationRecovery -or $PaneLayout) {
        # Seed only the new isolated test profile, never the real user profile.
        [void](New-Item -ItemType Directory -Path $profileDirectory -ErrorAction Stop)
        $initialSettings = @{ DetailedLogging = $true }
        if ($FocusRegions) { $initialSettings.DualPane = $true; $initialSettings.PreviewVisible = $false; $initialSettings.ZoxideEnabled = $false }
        if ($SidebarToggle) {
            $initialSettings.DualPane = $true; $initialSettings.SidebarVisible = $true; $initialSettings.SidebarWidth = 260
            $initialSettings.PreviewVisible = $false; $initialSettings.PreviewWidth = 320
            $initialSettings.LeaveAppRunning = $false; $initialSettings.RestoreSession = $true; $initialSettings.ZoxideEnabled = $false
        }
        if ($FullScreen) {
            $initialSettings.DualPane = $true; $initialSettings.SidebarVisible = $true
            $initialSettings.PreviewVisible = $false; $initialSettings.LeaveAppRunning = $false
            $initialSettings.RestoreWindow = $true; $initialSettings.RestoreSession = $true; $initialSettings.ZoxideEnabled = $false
        }
        if ($TabScroll) { $initialSettings.LeaveAppRunning = $false; $initialSettings.RestoreSession = $true }
        if ($HistoryCleanup) { $initialSettings.ZoxideEnabled = $false; $initialSettings.RecordHistory = $false; Initialize-HistoryCleanupFixture }
        if ($LocationRecovery -or $PaneLayout) {
            $initialSettings.LeaveAppRunning = $false
            $initialSettings.RestoreSession = $true
            $initialSettings.ZoxideEnabled = $false
            $initialSettings.RecordHistory = $false
            $initialSettings.ShowFileExtensions = $true
        }
        if ($PaneLayout) { $initialSettings.DualPane = $false; $initialSettings.PreviewVisible = $false; $initialSettings.PreviewWidth = 320 }
        Write-TestEvidence (Join-Path $profileDirectory 'settings.json') $initialSettings
        Write-Step "Enabled detailed logging for the isolated $caseId profile: $profileDirectory"
    }
    if ($ExecutablePath) {
        Write-Step "Executable=$ExecutablePath; SHA256=$exeHash; Assembly=$assemblyPath; SHA256=$assemblyHash"
        $startInfo = [Diagnostics.ProcessStartInfo]::new($ExecutablePath)
        $startInfo.WorkingDirectory = [IO.Path]::GetDirectoryName($ExecutablePath)
        $startInfo.ArgumentList.Add('--open')
        $startInfo.ArgumentList.Add($fixture)
        $startInfo.ArgumentList.Add('--data-dir')
        $startInfo.ArgumentList.Add($profileDirectory)
        $testAppProcess = [Diagnostics.Process]::Start($startInfo)
        $appProcessId = $testAppProcess.Id
    } else {
        Write-Step "Package=$($package.PackageFullName)"
        $appProcessId = [DirTrailSmokeDesktop]::Launch($appId, $fixture, $profileDirectory)
        $testAppProcess = [Diagnostics.Process]::GetProcessById($appProcessId)
    }
    $run.ProcessCleanup = 'Pending'
    Write-TestEvidence (Join-Path $workspace.Evidence 'process.json') @{
        Pid = $appProcessId; StartUtcTicks = $testAppProcess.StartTime.ToUniversalTime().Ticks.ToString()
    }
    $mainWindow = Wait-DirTrailWindow $appProcessId
    if (![IO.Directory]::Exists($profileDirectory)) {
        throw 'Blocked: this DirTrail build did not initialize the isolated --data-dir. Install or specify a build that supports it.'
    }
    if ($TabScroll -or $KeyboardNavigation -or $FocusRegions -or $SidebarToggle -or $FullScreen -or $HistoryCleanup -or $LocationRecovery -or $PaneLayout) {
        # This profile was pre-created for diagnostics, so directory existence alone
        # no longer establishes isolation. Verify a log emitted by this exact PID.
        [void](Wait-Step "$caseId process initialized isolated detailed logs" {
            $logs = @(Get-ChildItem -LiteralPath (Join-Path $profileDirectory 'Logs') -File -Filter "DirTrail-*-p${appProcessId}-*.log*" -ErrorAction SilentlyContinue)
            foreach ($entry in $logs) {
                if (Select-String -LiteralPath $entry.FullName -SimpleMatch '"category":"tab-detail"' -Quiet -ErrorAction SilentlyContinue) { return $true }
            }
        })
    }
    $run.ProfileDirectory = $profileDirectory
    $windowHandle = $mainWindow.Handle
    $window = $mainWindow.Element
    if ($ExecutablePath) {
        $runningPath = (Get-Process -Id $appProcessId -ErrorAction Stop).Path
        if ($runningPath -ne $ExecutablePath) { throw "Expected process '$ExecutablePath', got '$runningPath'." }
        Write-Step "Verified running executable: $runningPath (PID $appProcessId)"
    }
    $runningPath = (Get-Process -Id $appProcessId -ErrorAction Stop).Path
    $runningDll = [IO.Path]::ChangeExtension($runningPath, '.dll')
    $run.Build = @{
        Package=$(if (!$ExecutablePath) { $package.PackageFullName }); Executable=$runningPath
        ExecutableSHA256=(Get-FileHash -LiteralPath $runningPath).Hash
        Assembly=$runningDll; AssemblySHA256=(Get-FileHash -LiteralPath $runningDll).Hash
        PID=$appProcessId; HWND=$windowHandle.ToInt64()
    }
    if ($ExecutablePath -and ($run.Build.ExecutableSHA256 -ne $exeHash -or $run.Build.AssemblySHA256 -ne $assemblyHash)) {
        throw 'The development build changed between preflight and launch.'
    }
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) {
        [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
    }

    [void](Wait-Step 'Startup folder contents listed' {
        foreach ($id in 'Pane.Left.FileList', 'Pane.Right.FileList') {
            $list = Get-Control $id
            if ($list -and @(Get-Rows ([IO.Path]::GetFileName($source)) $list).Count -eq 1 -and
                @(Get-Rows ([IO.Path]::GetFileName($target)) $list).Count -eq 1) {
                return $true
            }
        }
    })
    if ($FocusRegions) {
        Confirm-FocusRegions
        $run.Operation = $run.Verification = $run.Result = 'Pass'
        Write-Step 'PASS: keyboard focus regions and Tab reachability.'
        return
    }
    if ($SidebarToggle) {
        Confirm-SidebarToggle
        $run.Operation = $run.Verification = $run.Result = 'Pass'
        Write-Step 'PASS: sidebar toggle, layout, focus, persistence and reveal current location.'
        return
    }
    if ($FullScreen) {
        Confirm-FullScreen
        $run.Operation = $run.Verification = $run.Result = 'Pass'
        Write-Step 'PASS: fullscreen shortcut, menu, window bounds, maximize and restart restoration.'
        return
    }
    if ($ExplorerTakeover) {
        Confirm-ExplorerTakeover
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: new Explorer folder/selection transfer, source closure, existing window preservation, setting OFF.'
        return
    }
    if ($HistoryCleanup) {
        Confirm-HistoryCleanup
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: sidebar history cleanup cancellation, local-only deletion, UI refresh and empty result.'
        return
    }
    if ($LocationRecovery -or $PaneLayout) {
        if ($LocationRecovery) { Confirm-LocationRecovery }
        else { Confirm-PaneLayout }
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step "PASS: $caseId."
        return
    }
    if ($FileDialogNavigation) {
        Confirm-FileDialogNavigation
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: external file-dialog navigation, cancellation, contextual Ctrl+G and settings OFF.'
        return
    }
    if ($FileOperationRegression) {
        if ($FileOperationRegression -eq 'BulkRenameExtension') { Confirm-BulkRenameExtension }
        elseif ($FileOperationRegression -eq 'ReadOnlyCopy') { Confirm-ReadOnlyCopy }
        elseif ($FileOperationRegression -eq 'DeleteShortcuts') { Confirm-DeleteShortcuts }
        else { Confirm-LockedDeleteRetry }
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step "PASS: $FileOperationRegression."
        return
    }
    if ($RenameFocus -or $RenameFocusNoReorder) {
        if ($RenameFocusNoReorder) { Confirm-RenameFocus 'bbb.txt' -CheckOrderUnchanged }
        else { Confirm-RenameFocus }
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: rename retained selection and keyboard focus; second F2 edited the renamed file.'
        return
    }
    if ($ExplorerInterop) {
        Confirm-ExplorerInterop
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: bidirectional Explorer clipboard copy, clipboard move and drag copy.'
        return
    }
    if (!(Get-Control 'Pane.Left.FileList') -or !(Get-Control 'Pane.Right.FileList')) {
        [void](Wait-Step 'Pane mode button visible' { Get-Control 'PaneModeCommand' })
        [void](Invoke-WinAppWindow @('invoke','PaneModeCommand'))
        [void](Wait-Step 'Both file panes visible after switching layout' {
            (Get-Control 'Pane.Left.FileList') -and (Get-Control 'Pane.Right.FileList')
        })
    }
    if ($TabScroll) {
        Confirm-TabScroll
        $expectedTabs = Get-RecycleSessionSnapshot
        Write-TestEvidence (Join-Path $workspace.Evidence 'recycle-session-before.json') $expectedTabs
        # Normal app close must persist the real tab state. The isolated profile
        # has LeaveAppRunning disabled, so this is not a tray hide or a process kill.
        $testAppProcess.Refresh()
        if ($testAppProcess.HasExited -or $testAppProcess.Id -ne $appProcessId -or
            $testAppProcess.MainWindowHandle -ne $windowHandle -or
            [AutomationElement]::FromHandle($windowHandle).Current.ProcessId -ne $appProcessId) {
            throw 'The window to close does not belong to the isolated DirTrail test process.'
        }
        if (!$testAppProcess.CloseMainWindow()) { throw 'Could not request normal closure of the DirTrail test window.' }
        if (!$testAppProcess.WaitForExit(15000)) { throw 'DirTrail did not exit normally for Recycle Bin session restoration.' }
        $oldProcessId = $appProcessId
        $testAppProcess.Dispose()
        $testAppProcess = $null
        $saved = Get-Content -LiteralPath (Join-Path $profileDirectory 'settings.json') -Raw | ConvertFrom-Json
        Confirm-RecycleSessionSettings $expectedTabs $saved
        Write-Step "Recycle Bin session saved by exited process PID $oldProcessId."
        # Launch without --open: passing a folder would override the restored session.
        if ($ExecutablePath) {
            $startInfo = [Diagnostics.ProcessStartInfo]::new($ExecutablePath)
            $startInfo.WorkingDirectory = [IO.Path]::GetDirectoryName($ExecutablePath)
            $startInfo.ArgumentList.Add('--data-dir')
            $startInfo.ArgumentList.Add($profileDirectory)
            $testAppProcess = [Diagnostics.Process]::Start($startInfo)
            $appProcessId = $testAppProcess.Id
        } else {
            $appProcessId = [DirTrailSmokeDesktop]::Launch($appId, '', $profileDirectory)
            $testAppProcess = [Diagnostics.Process]::GetProcessById($appProcessId)
        }
        Write-TestEvidence (Join-Path $workspace.Evidence 'process.json') @{
            Pid=$appProcessId; StartUtcTicks=$testAppProcess.StartTime.ToUniversalTime().Ticks.ToString()
        }
        if ($appProcessId -eq $oldProcessId) { throw 'Session restoration did not start a new process.' }
        $mainWindow = Wait-DirTrailWindow $appProcessId
        $windowHandle = $mainWindow.Handle
        $window = $mainWindow.Element
        if ($testAppProcess.Path -ne $run.Build.Executable -or (Get-FileHash -LiteralPath $testAppProcess.Path).Hash -ne $run.Build.ExecutableSHA256) {
            throw 'Restart did not use the same DirTrail executable.'
        }
        [void](Wait-Step 'Restarted process initialized isolated detailed logs' {
            Get-ChildItem -LiteralPath (Join-Path $profileDirectory 'Logs') -File -Filter "DirTrail-*-p${appProcessId}-*.log*" -ErrorAction SilentlyContinue |
                Where-Object { Select-String -LiteralPath $_.FullName -SimpleMatch '"category":"tab-detail"' -Quiet -ErrorAction SilentlyContinue } | Select-Object -First 1
        })
        [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
        Confirm-RecycleSessionRestored $expectedTabs $saved
        Write-TestEvidence (Join-Path $workspace.Evidence 'recycle-session-restart.json') @{ OldPid=$oldProcessId; NewPid=$appProcessId; HWND=$windowHandle.ToInt64(); Profile=$profileDirectory; Restored=$expectedTabs }
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: independent pane tab reset, reopen, folder/tab scroll, Recycle Bin tabs, bidirectional tab movement and session restoration.'
        return
    }
    if ($KeyboardNavigation -or $SettingsAutosave) {
        if ($SettingsAutosave) {
            Confirm-SettingsAutosave
            $successMessage = 'PASS: all settings categories display their controls, and context-menu and external-app settings autosave.'
        } else {
            Confirm-KeyboardNavigation 'Pane.Left'
            Confirm-KeyboardNavigation 'Pane.Right'
            Confirm-FocusedOnlyNavigation 'Pane.Left'
            Confirm-FocusedOnlyNavigation 'Pane.Right'
            Confirm-EmptyPanePaste 'Pane.Left' 'Pane.Right' $fileName $sourceHash
            Confirm-EmptyPanePaste 'Pane.Right' 'Pane.Left' $unselectedName $unselectedHash
            Confirm-AdditionalKeyboardShortcuts
            $successMessage = 'PASS: keyboard navigation, paste into an empty folder and additional shortcuts verified.'
        }
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step $successMessage
        return
    }
    Set-PaneFolder 'Pane.Left' $source $fileName
    Set-PaneFolder 'Pane.Right' $target $markerName
    $sourceList = Wait-Step 'Left file list visible' { Get-Control 'Pane.Left.FileList' }
    $destinationList = Wait-Step 'Right file list visible' { Get-Control 'Pane.Right.FileList' }
    Confirm-FixtureState 'Before copy' $false
    Confirm-CopyTestState $workspace Initial
    $previous = @(Read-OperationEvidence Before | ForEach-Object Id)
    $sourceRow = Wait-Step 'Source file listed on the left' { Get-Rows $fileName $sourceList }
    if ($PaneDragDrop) {
        $markerRow = Wait-Step 'Destination marker listed on the right' { Get-Rows $markerName $destinationList }
        Invoke-PaneCopyDrag $sourceRow $markerRow
        [void](Read-OperationEvidence Copy $previous @('コピー','Copy') ([IO.Path]::GetFileName($target)))
        [void](Wait-Step 'Dropped file listed in the right pane' {
            @(Get-Rows $fileName $destinationList).Count -eq 1 -and (Test-FileHash $copiedFile $sourceHash)
        })
        Confirm-FixtureState 'Drop' $true
        Confirm-CopyTestState $workspace Copy
        $run.Operation = $run.Verification = 'Pass'
        $run.Result = 'Pass'
        Write-Step 'PASS: left-to-right Ctrl+drag copy and file integrity.'
        return
    }
    Select-Row $sourceRow
    Send-DirTrailKeys '^c'
    [void](Wait-Step 'Clipboard contains exactly the test source file' { Test-ClipboardSource })

    $markerRow = Wait-Step 'Destination marker listed on the right' { Get-Rows $markerName $destinationList }
    Select-Row $markerRow
    if (!(Test-ClipboardSource)) { throw 'The clipboard changed before paste.' }
    Send-DirTrailKeys '^v'
    $copy = Read-OperationEvidence Copy $previous @('コピー','Copy') ([IO.Path]::GetFileName($target))
    $copiedRow = Wait-Step 'Paste produced one matching file in the right pane' {
        $rows = @(Get-Rows $fileName $destinationList)
        if ($rows.Count -eq 1 -and (Test-FileHash $copiedFile $sourceHash)) { $rows[0] }
    }
    Confirm-FixtureState 'Paste' $true
    Confirm-CopyTestState $workspace Copy

    Select-Row $copiedRow
    Write-Step 'Starting Undo of the test copy. A Windows Shell prompt may prevent completion.'
    Send-DirTrailKeys '^z'
    $undo = Read-OperationEvidence Undo ($previous + $copy.Id) @('削除','Delete') $fileName
    [void](Wait-Step 'Undo removed the copy from disk and from the file list' {
        ![IO.File]::Exists($copiedFile) -and @(Get-Rows $fileName $destinationList).Count -eq 0
    })
    Confirm-FixtureState 'Undo' $false
    Confirm-CopyTestState $workspace Undo

    $markerRow = Wait-Step 'Destination marker still listed after Undo' { Get-Rows $markerName $destinationList }
    Select-Row $markerRow
    Send-DirTrailKeys '^y'
    [void](Read-OperationEvidence Redo ($previous + $copy.Id + $undo.Id) @('コピー','Copy') ([IO.Path]::GetFileName($target)))
    [void](Wait-Step 'Redo restored one matching file in the right pane' {
        @(Get-Rows $fileName $destinationList).Count -eq 1 -and (Test-FileHash $copiedFile $sourceHash)
    })
    Confirm-FixtureState 'Redo' $true
    Confirm-CopyTestState $workspace Redo
    $run.Operation = $run.Verification = 'Pass'
    $run.Result = 'Pass'
    Write-Step 'PASS: package launch, left-to-right copy, undo, redo, and file integrity.'
} catch {
    if ($_.Exception.Message -match '^(Blocked|Inconclusive|Fail):') { $run.Result = $Matches[1] }
    Write-Step "FAIL: $($_.Exception.Message)"
    if (($HistoryCleanup -or $LocationRecovery -or $PaneLayout -or $SidebarToggle -or $FullScreen) -and $windowHandle -and $testAppProcess -and !$testAppProcess.HasExited) {
        try { [void](Invoke-WinAppWindow @('inspect','--depth','14','--json')) }
        catch { Write-Step "$caseId UI evidence unavailable: $($_.Exception.Message)" }
    }
    throw
} finally {
    try {
        if ($testAppProcess) {
            $run.ProcessCleanup = 'Failed'
            if (!$testAppProcess.HasExited) {
                try { $testAppProcess.Kill() }
                catch { if (!$testAppProcess.HasExited) { throw } }
            }
            if (!$testAppProcess.WaitForExit(10000)) {
                throw "DirTrail test process PID $appProcessId did not exit."
            }
            $run.ProcessCleanup = 'Exited'
            Write-Step "DirTrail test process PID $appProcessId exited."
        }
        if ($run.Result -eq 'Pass') {
            $run.Cleanup = 'CleanupFailed'
            $run.Cleanup = Remove-TestWorkspaceData $workspace $workDirectory
        }
    } catch {
        if ($run.Result -eq 'Pass') { $run.Result = 'Error'; throw }
        Write-Step "FAIL: cleanup: $($_.Exception.Message)"
    } finally {
        if ($testAppProcess) { $testAppProcess.Dispose() }
        Write-TestEvidence (Join-Path $workspace.Evidence 'run.json') $run
    }
}
