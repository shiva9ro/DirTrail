#requires -Version 7.0
using namespace System.Windows.Automation

[CmdletBinding()]
param(
    [string]$App = 'Auto',
    [Parameter(Mandatory)][ValidateSet('Open','Save')][string]$Mode,
    [switch]$RunInteractive,
    [switch]$InspectOnly,
    [switch]$UseDirTrailPicker,
    [Alias('UseDirTrailBar')][switch]$UseDirTrailAutoPicker,
    [ValidateSet('Tabs','History')][string]$PickerColumn = 'Tabs',
    [switch]$CancelPicker,
    [long]$DialogHandle,
    [int]$DialogProcessId,
    [int]$DirTrailProcessId,
    [string]$TargetPath,
    [string]$MarkerFolder,
    [string]$MarkerFilePrefix,
    [ValidateRange(3,60)][int]$CountdownSeconds = 10,
    [ValidateRange(3,30)][int]$TimeoutSeconds = 10,
    [string]$WorkRoot = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults'))
)

$ErrorActionPreference = 'Stop'
if (!$RunInteractive -or !$IsWindows -or ![Environment]::UserInteractive -or
    [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run on an unlocked Windows desktop using pwsh -STA -RunInteractive (see example in final output).'
}
if ($MarkerFolder -and !$TargetPath) { throw '-MarkerFolder requires -TargetPath.' }
if ($MarkerFilePrefix -and (!$TargetPath -or !$MarkerFolder -or $InspectOnly -or $CancelPicker -or $MarkerFilePrefix -notmatch '^[A-Za-z0-9_-]+$')) {
    throw '-MarkerFilePrefix requires a target, folder marker and a navigation test; use a literal fixture prefix.'
}
if ($UseDirTrailPicker -and (!$TargetPath -or $InspectOnly)) { throw '-UseDirTrailPicker requires -TargetPath and a navigation test.' }
if ($UseDirTrailAutoPicker -and (!$TargetPath -or $InspectOnly -or $UseDirTrailPicker -or !$DirTrailProcessId)) { throw '-UseDirTrailAutoPicker requires -TargetPath and -DirTrailProcessId, without -UseDirTrailPicker or -InspectOnly.' }

if ($CancelPicker -and !$UseDirTrailPicker) { throw '-CancelPicker requires -UseDirTrailPicker.' }
if (($DialogHandle -ne 0) -ne ($DialogProcessId -ne 0)) { throw 'Specify both DialogHandle and DialogProcessId for automatic acquisition.' }

$runId = [guid]::NewGuid().ToString('N')
$runRoot = Join-Path $WorkRoot "DirTrail-FileDialogNavigation-$runId"
$evidence = Join-Path $runRoot 'evidence'
[void][IO.Directory]::CreateDirectory($evidence)
$log = Join-Path $evidence 'steps.log'
$watch = [Diagnostics.Stopwatch]::StartNew()
$report = [ordered]@{
    CaseId = 'FileDialogNavigation'; RunId = $runId; App = $App; Mode = $Mode
    InspectOnly = [bool]$InspectOnly; UseDirTrailPicker = [bool]$UseDirTrailPicker; UseDirTrailAutoPicker = [bool]$UseDirTrailAutoPicker; PickerColumn = $PickerColumn; Result = 'Blocked'; Stage = 'Preflight'
    TargetPath = $null; MarkerFolder = $null; Handle = $null; ProcessId = $null
    ProcessName = $null; WindowName = $null; WindowClass = $null
    BeforePath = $null; AfterPath = $null; BeforeFileName = $null; AfterFileName = $null
    FilenameBackend = $null; FilenameLayout = $null; AddressBackend = $null
    MarkerSeen = $null; MarkerFilePrefix = $MarkerFilePrefix; ListingProofKind = $null; ListingProofName = $null
    FilenamePreserved = $null; AddressEditExited = $null
    PickerError = $null; Error = $null; DurationMs = $null
}
$script:capturedDialogHandle = [IntPtr]::Zero
$script:capturedDialogProcessId = 0
$script:lastFocus = ''
$script:markerFileNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

function Write-Step([string]$Message) {
    $line = "$(Get-Date -Format o) elapsedMs=$($watch.ElapsedMilliseconds) stage=$($report.Stage) $Message"
    Add-Content -LiteralPath $log -Value $line -Encoding utf8
    Write-Host $line
}
function Set-Stage([string]$Stage) {
    $report.Stage = $Stage
    Write-Step 'begin'
}
function Block([string]$Message) { throw [InvalidOperationException]::new("Blocked: $Message") }

function Normalize-Path([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value) -or ![IO.Path]::IsPathFullyQualified($Value) -or
        $Value.StartsWith('\\?\') -or $Value.StartsWith('\\.\')) { return $null }
    [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Value))
}
function Same-Path([string]$First, [string]$Second) {
    $a = Normalize-Path $First; $b = Normalize-Path $Second
    $null -ne $a -and $null -ne $b -and [string]::Equals($a,$b,[StringComparison]::OrdinalIgnoreCase)
}
function Wait-For([string]$Description,[scriptblock]$Check) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { $found = & $Check; if ($found) { return $found } }
        catch [ElementNotAvailableException], [Runtime.InteropServices.COMException] { }
        Start-Sleep -Milliseconds 150
    } while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    throw [TimeoutException]::new("Timed out: $Description ($($timer.ElapsedMilliseconds) ms)")
}
function Get-Dialog {
    $root = [AutomationElement]::FromHandle($script:capturedDialogHandle)
    if ($root.Current.ProcessId -ne $script:capturedDialogProcessId -or $root.Current.ClassName -ne '#32770') {
        Block 'The original standard dialog is no longer available.'
    }
    $root
}
function Assert-Foreground {
    if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow() -ne $script:capturedDialogHandle) {
        Block 'Focus left the selected dialog; no further input will be sent.'
    }
    [void](Get-Dialog)
}
function Find-Class([AutomationElement]$Root,[string]$Class) {
    $condition = [PropertyCondition]::new([AutomationElement]::ClassNameProperty,$Class)
    $Root.FindFirst([TreeScope]::Descendants,$condition)
}
function Get-Value([AutomationElement]$Element) {
    $pattern = $null
    try {
        if ($null -ne $Element -and $Element.TryGetCurrentPattern([ValuePattern]::Pattern,[ref]$pattern)) {
            return [ValuePattern]$pattern
        }
    } catch [ElementNotAvailableException], [Runtime.InteropServices.COMException], [InvalidOperationException] {
        Write-Step "ValuePattern unavailable: $($_.Exception.Message)"
    }
}
function Get-EditValue([AutomationElement]$Element,[IntPtr]$Handle) {
    $pattern = Get-Value $Element
    if ($null -ne $pattern) {
        return [pscustomobject]@{ Pattern=$pattern; Value=$pattern.Current.Value; Handle=$Handle
            ReadOnly=$pattern.Current.IsReadOnly; Backend='UIA.ValuePattern' }
    }
    if ($Handle -ne [IntPtr]::Zero -and [DirTrailFileDialogProbe.Native]::IsChild($script:capturedDialogHandle,$Handle) -and
        [DirTrailFileDialogProbe.Native]::ClassName($Handle) -eq 'Edit') {
        return [pscustomobject]@{ Pattern=$null; Value=[DirTrailFileDialogProbe.Native]::ReadEdit($Handle); Handle=$Handle
            ReadOnly=![DirTrailFileDialogProbe.Native]::IsWritableEdit($Handle); Backend='Win32.WM_GETTEXT' }
    }
}
function Get-NativeAddressEditor([IntPtr]$Handle) {
    if (![DirTrailFileDialogProbe.Native]::IsAddressEdit($script:capturedDialogHandle,$Handle)) { return }
    if (![DirTrailFileDialogProbe.Native]::IsWritableEdit($Handle)) { return }
    $element = $null
    try { $element = [AutomationElement]::FromHandle($Handle) }
    catch [ElementNotAvailableException], [Runtime.InteropServices.COMException] { }
    $value = Get-EditValue $element $Handle
    if ($value -and !$value.ReadOnly) { return $value }
}
function Get-AddressEditor {
    # Windows 11 may expose native Edit controls as UIA Pane. Prefer the actual
    # focus HWND and validate its parent chain before trusting any edit control.
    $nativeFocus = [DirTrailFileDialogProbe.Native]::FocusedWindow($script:capturedDialogHandle)
    $signature = "0x$($nativeFocus.ToInt64().ToString('X')) class=$([DirTrailFileDialogProbe.Native]::ClassName($nativeFocus))"
    if ($signature -ne $script:lastFocus) {
        $script:lastFocus = $signature
        Write-Step "nativeFocus=$signature parents=$([DirTrailFileDialogProbe.Native]::ParentClasses($nativeFocus))"
    }
    $native = Get-NativeAddressEditor $nativeFocus
    if ($native) { return $native }
    $focused = [AutomationElement]::FocusedElement
    if ($null -eq $focused -or $focused.Current.ProcessId -ne $script:capturedDialogProcessId -or
        $focused.Current.ControlType -ne [ControlType]::Edit) { return }
    $node = $focused; $inAddress = $false; $inDialog = $false
    for ($i = 0; $i -lt 24 -and $null -ne $node; $i++) {
        if ($node.Current.ClassName -in 'Address Band Root','Breadcrumb Parent') { $inAddress = $true }
        if ($node.Current.NativeWindowHandle -eq $script:capturedDialogHandle.ToInt64()) { $inDialog = $true; break }
        $node = [TreeWalker]::RawViewWalker.GetParent($node)
    }
    if (!$inAddress -or !$inDialog) { return }
    $value = Get-EditValue $focused ([IntPtr]$focused.Current.NativeWindowHandle)
    if ($value -and !$value.ReadOnly) { return $value }
}
function Open-AddressEditor {
    Assert-Foreground
    $editor = Get-AddressEditor
    if (!$editor) {
        # Alt+D edits the address, never the filename. No input is sent until
        # a standard dialog and its address-band structure have been checked.
        [System.Windows.Forms.SendKeys]::SendWait('%d')
        $editor = Wait-For 'focused writable address editor within address band' {
            Assert-Foreground; Get-AddressEditor
        }
    }
    $editor
}
function Get-FileName([AutomationElement]$Root) {
    # Two observed common-dialog layouts: the legacy 1148 filename combo and
    # FileNameControlHost (AppControlHost) containing a native Edit with ID 1001.
    # The address toolbar may ALSO have ID 1001, so never select by ID alone.
    $editCondition = [PropertyCondition]::new([AutomationElement]::ClassNameProperty,'Edit')
    $edits = $Root.FindAll([TreeScope]::Descendants,$editCondition)
    $hosts = $Root.FindAll([TreeScope]::Descendants,[AndCondition]::new(
        [PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileNameControlHost'),
        [PropertyCondition]::new([AutomationElement]::ClassNameProperty,'AppControlHost')))
    $hostedHandles = [Collections.Generic.HashSet[IntPtr]]::new()
    foreach ($filenameHost in $hosts) {
        $hostHandle = [IntPtr]$filenameHost.Current.NativeWindowHandle
        if ($hostHandle -eq [IntPtr]::Zero -or ![DirTrailFileDialogProbe.Native]::IsChild($script:capturedDialogHandle,$hostHandle)) { continue }
        # UIA can flatten native HWND controls into Pane nodes. Consider both
        # the UIA subtree and the native host/child relationship.
        foreach ($child in $filenameHost.FindAll([TreeScope]::Descendants,$editCondition)) {
            $childHandle = [IntPtr]$child.Current.NativeWindowHandle
            if ($child.Current.AutomationId -eq '1001' -and $childHandle -ne [IntPtr]::Zero) {
                [void]$hostedHandles.Add($childHandle)
            }
        }
        foreach ($child in $edits) {
            $childHandle = [IntPtr]$child.Current.NativeWindowHandle
            if ($child.Current.AutomationId -eq '1001' -and $childHandle -ne [IntPtr]::Zero -and
                [DirTrailFileDialogProbe.Native]::IsChild($hostHandle,$childHandle)) { [void]$hostedHandles.Add($childHandle) }
        }
    }
    $candidates = @{}
    foreach ($element in $edits) {
        $handle = [IntPtr]$element.Current.NativeWindowHandle
        if ($handle -eq [IntPtr]::Zero -or ![DirTrailFileDialogProbe.Native]::IsChild($script:capturedDialogHandle,$handle) -or
            [DirTrailFileDialogProbe.Native]::ClassName($handle) -ne 'Edit' -or
            [DirTrailFileDialogProbe.Native]::IsAddressEdit($script:capturedDialogHandle,$handle)) { continue }
        $layout = if ([DirTrailFileDialogProbe.Native]::IsFilenameEdit($script:capturedDialogHandle,$handle)) { 'Combo1148' }
            elseif ($element.Current.AutomationId -eq '1001' -and $hostedHandles.Contains($handle)) { 'FileNameControlHost1001' }
        if ($layout) { $candidates[$handle] = [pscustomobject]@{ Element=$element; Layout=$layout } }
    }
    if ($candidates.Count -ne 1) {
        Write-Step "filename native edit candidates=$($candidates.Count) filenameHosts=$($hosts.Count) hostedEdits=$($hostedHandles.Count)"
        foreach ($element in $edits) {
            $handle = [IntPtr]$element.Current.NativeWindowHandle
            if ($handle -ne [IntPtr]::Zero) { Write-Step "edit ID=$($element.Current.AutomationId) hwnd=$handle parents=$([DirTrailFileDialogProbe.Native]::ParentClasses($handle))" }
        }
        return
    }
    $candidate = @($candidates.Values)[0]
    $element = $candidate.Element
    $value = Get-EditValue $element ([IntPtr]$element.Current.NativeWindowHandle)
    if ($value) { [pscustomobject]@{ Value=$value.Value; Id=$element.Current.AutomationId
        Class=$element.Current.ClassName; Backend=$value.Backend; Handle=$value.Handle; Layout=$candidate.Layout } }
}
function Find-Marker([AutomationElement]$Root,[string]$Name) {
    if (!$Name) { return }
    $type = [OrCondition]::new(
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::ListItem),
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::DataItem))
    $matches = $Root.FindAll([TreeScope]::Descendants,[AndCondition]::new($type,
        [PropertyCondition]::new([AutomationElement]::NameProperty,$Name)))
    foreach ($item in $matches) {
        if (!$item.Current.IsOffscreen) { return $item }
    }
}
function Get-VisibleDialogListItems([AutomationElement]$Root) {
    $list = $Root.FindFirst([TreeScope]::Descendants,
        [PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'listview'))
    if (!$list) { return }
    $type = [OrCondition]::new(
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::ListItem),
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::DataItem))
    foreach ($item in $list.FindAll([TreeScope]::Descendants,$type)) {
        if (!$item.Current.IsOffscreen) { $item }
    }
}
function Find-ListingProof([AutomationElement]$Root) {
    $marker = Find-Marker $Root $MarkerFolder
    if ($marker) { return [pscustomobject]@{Kind='Folder';Name=$marker.Current.Name} }
    if ($MarkerFilePrefix) {
        foreach ($item in Get-VisibleDialogListItems $Root) {
            $name = $item.Current.Name
            if ($name -and $script:markerFileNames.Contains($name)) {
                return [pscustomobject]@{Kind='File';Name=$name}
            }
        }
    }
}
function Invoke-DirTrailPicker([string]$Path) {
    Set-Stage 'InvokeDirTrailPicker'
    Assert-Foreground
    [System.Windows.Forms.SendKeys]::SendWait('^g')
    $picker = Wait-For 'DirTrail picker foreground with query and list' {
        $hwnd = [DirTrailFileDialogProbe.Native]::GetForegroundWindow()
        if ($hwnd -eq [IntPtr]::Zero -or $hwnd -eq $script:capturedDialogHandle) { return }
        [uint32]$pidValue = 0
        [void][DirTrailFileDialogProbe.Native]::GetWindowThreadProcessId($hwnd,[ref]$pidValue)
        if ($DirTrailProcessId -and $pidValue -ne $DirTrailProcessId) { return }
        if ((Get-Process -Id $pidValue -ErrorAction SilentlyContinue).ProcessName -ne 'DirTrail') { return }
        $root = [AutomationElement]::FromHandle($hwnd)
        $query = $root.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileDialogPicker.Query'))
        $list = $root.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileDialogPicker.Results'))
        if ($query -and $list) { [pscustomobject]@{ Handle=$hwnd; Query=$query; List=$list } }
    }
    Write-Step "picker HWND=$($picker.Handle)"
    if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow() -ne $picker.Handle) { Block 'Picker lost foreground.' }
    if ($CancelPicker) {
        $picker.Query.SetFocus()
        if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow() -ne $picker.Handle) { Block 'Picker lost foreground before cancellation.' }
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        [void](Wait-For 'picker cancelled and original dialog restored' {
            ![DirTrailFileDialogProbe.Native]::IsWindow($picker.Handle) -and
                [DirTrailFileDialogProbe.Native]::GetForegroundWindow() -eq $script:capturedDialogHandle
        })
        return
    }
    $pattern = Get-Value $picker.Query
    if (!$pattern -or $pattern.Current.IsReadOnly) { throw 'Picker query is not writable.' }
    $pattern.SetValue($Path)
    $row = Wait-For 'exact destination row in picker' {
        if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow() -ne $picker.Handle) { Block 'Picker lost foreground.' }
        $rows = $picker.List.FindAll([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::ListItem))
        foreach ($item in $rows) {
            $exact = $item.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::NameProperty,$Path))
            if ($exact -or $item.Current.Name -eq $Path) { return $item }
        }
    }
    $selection = $row.GetCurrentPattern([SelectionItemPattern]::Pattern)
    $selection.Select()
    $picker.Query.SetFocus()
    if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow() -ne $picker.Handle -or
        ![AutomationElement]::FocusedElement.Equals($picker.Query) -or !$selection.Current.IsSelected) {
        Block 'Picker focus/selection was not confirmed; Enter not sent.'
    }
    Set-Stage 'PickerConfirm'
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    [void](Wait-For 'picker closed and original dialog restored' {
        if (![DirTrailFileDialogProbe.Native]::IsWindow($picker.Handle)) {
            return [DirTrailFileDialogProbe.Native]::GetForegroundWindow() -eq $script:capturedDialogHandle
        }
        # The picker stays open on a failed transfer and exposes its error text.
        # Inspect its own UIA status without activating or modifying either window.
        if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow() -eq $picker.Handle) {
            $root = [AutomationElement]::FromHandle($picker.Handle)
            $status = $root.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileDialogPicker.Status'))
            if ($status -and !$status.Current.IsOffscreen -and ![string]::IsNullOrWhiteSpace($status.Current.Name)) {
                $report.PickerError = $status.Current.Name
                Write-Step "picker error: $($report.PickerError)"
                throw [InvalidOperationException]::new("DirTrail picker reported: $($report.PickerError)")
            }
        }
        return $false
    })
    Write-Step 'Picker closed and original dialog restored.'
}
function Save-ControlEvidence([string]$Name) {
    try {
        $root = Get-Dialog
        $types = [ControlType]::Edit,[ControlType]::ComboBox,[ControlType]::ToolBar,[ControlType]::Pane,[ControlType]::Button
        $conditions = [Condition[]]@($types | ForEach-Object {
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,$_)
        })
        $controls = $root.FindAll([TreeScope]::Descendants,[OrCondition]::new($conditions))
        $rows = foreach ($item in ($controls | Select-Object -First 180)) {
            try {
                $c = $item.Current
                [pscustomobject]@{ Id=$c.AutomationId; Name=$c.Name; Class=$c.ClassName
                    Type=$c.ControlType.ProgrammaticName; Handle=$c.NativeWindowHandle
                    Offscreen=$c.IsOffscreen; Focused=$c.HasKeyboardFocus }
            } catch [ElementNotAvailableException] { }
        }
        ConvertTo-Json -InputObject @($rows) -Depth 3 | Set-Content -LiteralPath (Join-Path $evidence "$Name.json") -Encoding utf8
    } catch { Write-Step "control evidence unavailable: $($_.Exception.Message)" }
}

try {
    Set-Stage 'Preflight'
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
namespace DirTrailFileDialogProbe {
    public static class Native {
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] public static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPhysicalPoint(Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        public static IntPtr RootAtPhysicalPoint(int x, int y) => GetAncestor(WindowFromPhysicalPoint(new Point { X=x, Y=y }), 2);
        [DllImport("user32.dll")] private static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
        public static bool ClickToolbar(IntPtr dialog, IntPtr toolbar, uint expectedPid, int x, int y, out string diagnostic) {
            string Check() {
                GetWindowThreadProcessId(toolbar, out uint pid);
                IntPtr foreground = GetForegroundWindow();
                IntPtr hit = WindowFromPhysicalPoint(new Point { X=x, Y=y });
                IntPtr root = GetAncestor(hit, 2);
                var pressed = new System.Collections.Generic.List<string>();
                foreach (int key in new[] { 1, 2, 4, 16, 17, 18, 91, 92 })
                    if (GetAsyncKeyState(key) < 0) pressed.Add($"0x{key:X2}");
                if (pid == expectedPid && foreground == dialog && root == toolbar && pressed.Count == 0) return null;
                return $"pid={pid} expectedPid={expectedPid} foreground=0x{foreground.ToInt64():X} expectedDialog=0x{dialog.ToInt64():X} " +
                    $"hit=0x{hit.ToInt64():X} hitRoot=0x{root.ToInt64():X} expectedPicker=0x{toolbar.ToInt64():X} pressed=[{String.Join(",", pressed)}]";
            }
            string problem = Check();
            if (problem != null) { diagnostic = "before cursor move: " + problem; return false; }
            if (!SetPhysicalCursorPos(x,y)) { diagnostic = "SetPhysicalCursorPos returned false"; return false; }
            problem = Check();
            if (problem != null) { diagnostic = "after cursor move: " + problem; return false; }
            mouse_event(2,0,0,0,UIntPtr.Zero);
            mouse_event(4,0,0,0,UIntPtr.Zero);
            diagnostic = "safe click sent";
            return true;
        }
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder value, int capacity);
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo {
            public uint Size, Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public Rect CaretRect;
        }
        [DllImport("user32.dll", SetLastError=true)] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32.dll", EntryPoint="SendMessageTimeoutW", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern IntPtr SendRead(IntPtr hwnd, uint message, UIntPtr wParam, StringBuilder lParam, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", EntryPoint="SendMessageTimeoutW", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern IntPtr SendWrite(IntPtr hwnd, uint message, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);

        public static string ClassName(IntPtr hwnd) {
            if (hwnd == IntPtr.Zero) return "";
            var buffer = new StringBuilder(256);
            return GetClassName(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "";
        }
        public static string ParentClasses(IntPtr hwnd) {
            var result = new StringBuilder();
            for (int i=0; i<24 && hwnd!=IntPtr.Zero; i++, hwnd=GetParent(hwnd)) {
                if (i>0) result.Append(" > ");
                result.Append(ClassName(hwnd)).Append('(').Append(GetDlgCtrlID(hwnd)).Append(')');
                if (ClassName(hwnd)=="#32770") break;
            }
            return result.ToString();
        }
        public static IntPtr FocusedWindow(IntPtr dialog) {
            uint process;
            uint thread = GetWindowThreadProcessId(dialog, out process);
            var info = new GuiThreadInfo { Size=(uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (thread==0 || !GetGUIThreadInfo(thread, ref info)) return IntPtr.Zero;
            return info.Focus;
        }
        public static bool IsWritableEdit(IntPtr hwnd) {
            return ClassName(hwnd)=="Edit" && IsWindowEnabled(hwnd) && IsWindowVisible(hwnd) && (GetWindowLong(hwnd,-16)&0x0800)==0;
        }
        public static bool IsAddressEdit(IntPtr dialog, IntPtr hwnd) {
            if (ClassName(hwnd)!="Edit" || !IsChild(dialog,hwnd)) return false;
            for (int i=0; i<24 && hwnd!=IntPtr.Zero && hwnd!=dialog; i++, hwnd=GetParent(hwnd)) {
                var cls=ClassName(hwnd);
                if (cls=="Address Band Root" || cls=="Breadcrumb Parent") return true;
            }
            return false;
        }
        public static bool IsFilenameEdit(IntPtr dialog, IntPtr hwnd) {
            if (ClassName(hwnd)!="Edit" || !IsChild(dialog,hwnd) || IsAddressEdit(dialog,hwnd)) return false;
            for (int i=0; i<24 && hwnd!=IntPtr.Zero && hwnd!=dialog; i++, hwnd=GetParent(hwnd)) {
                var cls=ClassName(hwnd);
                if (GetDlgCtrlID(hwnd)==1148 && (cls=="Edit" || cls=="ComboBox" || cls=="ComboBoxEx32")) return true;
            }
            return false;
        }
        public static string ReadEdit(IntPtr hwnd) {
            if (ClassName(hwnd)!="Edit") throw new InvalidOperationException("WM_GETTEXT requires a native Edit control.");
            var buffer=new StringBuilder(32768);
            UIntPtr result;
            if (SendRead(hwnd,0x000D,(UIntPtr)(uint)buffer.Capacity,buffer,0x0003,1000,out result)==IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(),"WM_GETTEXT failed or timed out.");
            if (result.ToUInt64()>=(ulong)buffer.Capacity-1) throw new InvalidOperationException("WM_GETTEXT result may be truncated.");
            return buffer.ToString();
        }
        public static void WriteAddress(IntPtr dialog, IntPtr hwnd, string value) {
            if (GetForegroundWindow()!=dialog || FocusedWindow(dialog)!=hwnd || !IsAddressEdit(dialog,hwnd) || !IsWritableEdit(hwnd))
                throw new InvalidOperationException("Native address editor no longer has the expected focus.");
            UIntPtr result;
            if (SendWrite(hwnd,0x000C,UIntPtr.Zero,value,0x0003,1000,out result)==IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(),"WM_SETTEXT failed or timed out.");
            if (result==UIntPtr.Zero) throw new InvalidOperationException("WM_SETTEXT was rejected by the address editor.");
        }
    }
}
'@
    if (!$InspectOnly) {
        if (!$TargetPath) {
            $TargetPath = Join-Path $runRoot 'fixture'
            $MarkerFolder = "NavigationProof_$($runId.Substring(0,12))"
            [void][IO.Directory]::CreateDirectory((Join-Path $TargetPath $MarkerFolder))
        }
        $TargetPath = Normalize-Path $TargetPath
        if (!$TargetPath -or ![IO.Directory]::Exists($TargetPath)) { Block 'Target must be an existing absolute filesystem folder (local or UNC).' }
        if ($MarkerFolder -and ([IO.Path]::GetFileName($MarkerFolder) -ne $MarkerFolder -or
                $MarkerFolder -in '.','..' -or ![IO.Directory]::Exists((Join-Path $TargetPath $MarkerFolder)))) {
            Block 'MarkerFolder must name an existing immediate child directory of TargetPath.'
        }
        if ($MarkerFilePrefix) {
            foreach ($file in [IO.Directory]::EnumerateFiles($TargetPath)) {
                $name = [IO.Path]::GetFileName($file)
                if ($name.StartsWith($MarkerFilePrefix,[StringComparison]::OrdinalIgnoreCase)) {
                    [void]$script:markerFileNames.Add($name)
                    # The shell may hide known file extensions in its display name.
                    [void]$script:markerFileNames.Add([IO.Path]::GetFileNameWithoutExtension($name))
                }
            }
            if (!$script:markerFileNames.Count) { Block 'No destination fixture files match MarkerFilePrefix.' }
            Write-Step "fixture file evidence prefix=$MarkerFilePrefix accepted display names=$($script:markerFileNames.Count)"
        }
        $report.TargetPath = $TargetPath; $report.MarkerFolder = $MarkerFolder
        Write-Step "target=$TargetPath marker=$MarkerFolder"
    }

    # Auto is the normal mode. An explicit process name is only an optional
    # test guard; retain Edge as a compatible alias for older test commands.
    $expectedProcess = if ($App -eq 'Auto') { $null } elseif ($App -eq 'Edge') { 'msedge' } else { $App }
    Set-Stage 'AcquireDialog'
    $targetDescription = if ($expectedProcess) { "$App $Mode" } else { "$Mode (any application)" }
    if ($DialogHandle) {
        if ([DirTrailFileDialogProbe.Native]::GetForegroundWindow().ToInt64() -ne $DialogHandle) {
            Block 'Expected automatic dialog is not foreground.'
        }
    } else {
        Write-Host "Switch to the $targetDescription file dialog now. Leave it in the foreground."
        if ($Mode -eq 'Save' -and !$InspectOnly) { Write-Host 'Type a test filename in the dialog before starting; the script will never click Save.' }
        for ($i = $CountdownSeconds; $i -gt 0; $i--) { Write-Host "  $i"; Start-Sleep -Seconds 1 }
    }
    $script:capturedDialogHandle = [DirTrailFileDialogProbe.Native]::GetForegroundWindow()
    if ($script:capturedDialogHandle -eq [IntPtr]::Zero) { Block 'No foreground HWND.' }
    [uint32]$owner = 0
    [void][DirTrailFileDialogProbe.Native]::GetWindowThreadProcessId($script:capturedDialogHandle,[ref]$owner)
    if ($DialogProcessId -and $owner -ne $DialogProcessId) { Block 'Automatic dialog PID mismatch.' }
    $script:capturedDialogProcessId = [int]$owner
    $report.Handle = '0x{0:X}' -f $script:capturedDialogHandle.ToInt64(); $report.ProcessId = $owner
    $report.ProcessName = (Get-Process -Id $owner).ProcessName
    $root = [AutomationElement]::FromHandle($script:capturedDialogHandle)
    $report.WindowName = $root.Current.Name; $report.WindowClass = $root.Current.ClassName
    Write-Step "hwnd=$($report.Handle) pid=$owner process=$($report.ProcessName) class=$($report.WindowClass) title=$($report.WindowName)"
    if ($expectedProcess -and $report.ProcessName -ne $expectedProcess) { Block "Expected $expectedProcess in foreground." }
    if ($report.WindowClass -ne '#32770' -or $root.Current.ProcessId -ne $owner) { Block 'Not a standard Win32 dialog owned by the captured process.' }
    Save-ControlEvidence 'before-controls'
    if (!(Find-Class $root 'Address Band Root') -and !(Find-Class $root 'Breadcrumb Parent')) {
        Block 'No standard address band was found. No keystrokes sent.'
    }
    $filename = Get-FileName $root
    if ($filename) {
        $report.BeforeFileName = $filename.Value; $report.FilenameBackend = $filename.Backend; $report.FilenameLayout = $filename.Layout
        Write-Step "filename ID=$($filename.Id) class=$($filename.Class) hwnd=$($filename.Handle) layout=$($filename.Layout) backend=$($filename.Backend) value=$($filename.Value)"
    }
    if (!$filename) { Block 'Could not identify the filename editor; no input sent.' }
    if ($InspectOnly) {
        $report.Result = 'Pass'; Set-Stage 'InspectionComplete'
        Write-Step 'Standard dialog structure found; navigation NOT RUN.'
        return
    }
    if ($Mode -eq 'Save' -and [string]::IsNullOrWhiteSpace($filename.Value)) { Block 'Save test requires a nonempty test filename.' }
    if ($MarkerFolder -and (Find-ListingProof $root)) { Block 'Destination fixture evidence already visible before navigation; use a different starting folder.' }

    Set-Stage 'ReadOriginalAddress'
    $editor = Open-AddressEditor
    $report.BeforePath = $editor.Value
    $report.AddressBackend = $editor.Backend
    Write-Step "before=$($editor.Value) backend=$($editor.Backend) hwnd=$($editor.Handle)"
    if (Same-Path $editor.Value $TargetPath) { Block 'Dialog is already at target; start in a different folder.' }

    if ($UseDirTrailAutoPicker) {
        Set-Stage 'InvokeDirTrailAutoPicker'
        $listId=if($PickerColumn -eq 'Tabs'){'FileDialogPicker.Results'}else{'FileDialogPicker.History'}
        $candidate = Wait-For "visible destination row in automatic $PickerColumn list" {
            Assert-Foreground
            foreach ($window in [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
                [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$DirTrailProcessId))) {
                $list = $window.FindFirst([TreeScope]::Descendants,
                    [PropertyCondition]::new([AutomationElement]::AutomationIdProperty,$listId))
                if(!$list -or $list.Current.IsOffscreen){continue}
                foreach($row in $list.FindAll([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::ListItem))){
                    $exact=$row.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::NameProperty,$TargetPath))
                    if(($exact -or $row.Current.Name -eq $TargetPath) -and !$row.Current.IsOffscreen -and $row.Current.IsEnabled){
                        return [pscustomobject]@{ Row=$row; List=$list; Window=$window; Handle=[IntPtr]$window.Current.NativeWindowHandle }
                    }
                }
            }
        }
        Assert-Foreground
        $bounds=$candidate.Row.Current.BoundingRectangle
        $listBounds=$candidate.List.Current.BoundingRectangle
        $windowBounds=$candidate.Window.Current.BoundingRectangle
        $visible=[System.Windows.Rect]::Intersect([System.Windows.Rect]::Intersect($bounds,$listBounds),$windowBounds)
        if($visible.IsEmpty -or $visible.Width -lt 8 -or $visible.Height -lt 8){
            throw "Automatic picker row has insufficient visible geometry: row=[$bounds] list=[$listBounds] window=[$windowBounds]"
        }
        $uiaPoint=[System.Windows.Point]::new(0,0)
        $points=[Collections.Generic.List[System.Windows.Point]]::new()
        $clickable=$false
        try { $clickable=$candidate.Row.TryGetClickablePoint([ref]$uiaPoint) }
        catch [System.Management.Automation.MethodInvocationException] { Write-Step "UIA clickable-point query failed: $($_.Exception.GetBaseException().Message)" }
        if($clickable){$points.Add([System.Windows.Point]::new([Math]::Round($uiaPoint.X),[Math]::Round($uiaPoint.Y)))}
        Write-Step "automatic picker row bounds=[$bounds] list=[$listBounds] window=[$windowBounds] visible=[$visible] clickable=$clickable point=[$uiaPoint] picker=0x$($candidate.Handle.ToInt64().ToString('X'))"
        # WinUI can omit a clickable point while exposing the visible row bounds.
        # As in TabScroll, try the real screen geometry, excluding other controls.
        foreach($fraction in 0.5,0.25,0.75){
            $points.Add([System.Windows.Point]::new([Math]::Round($visible.Left+$visible.Width*$fraction),[Math]::Round($visible.Top+$visible.Height/2)))
        }
        $blockedCondition=[OrCondition]::new(
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::ListItem),
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button),
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::ScrollBar),
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Thumb))
        function Test-UniquePickerRowPoint([System.Windows.Point]$Point){
            if(!$visible.Contains($Point)){return $false}
            foreach($other in $candidate.List.FindAll([TreeScope]::Descendants,$blockedCondition)){
                if(!$other.Equals($candidate.Row) -and !$other.Current.IsOffscreen -and $other.Current.BoundingRectangle.Contains($Point)){return $false}
            }
            return $true
        }
        $point=$null; $fallback=$null; $method=''
        foreach($p in $points){
            if(!(Test-UniquePickerRowPoint $p)){Write-Step "picker point=[$p] rejected: clipped or overlapping another control";continue}
            $nativeRoot=[DirTrailFileDialogProbe.Native]::RootAtPhysicalPoint([int]$p.X,[int]$p.Y)
            if($nativeRoot -ne $candidate.Handle){Write-Step "picker point=[$p] rejected: nativeRoot=$nativeRoot expected=$($candidate.Handle)";continue}
            $hit=[AutomationElement]::FromPoint($p)
            if(!$hit){Write-Step "picker point=[$p] rejected: no UIA hit";continue}
            Write-Step "picker point=[$p] nativeRoot=$nativeRoot hit=$($hit.Current.ControlType.ProgrammaticName) name=[$($hit.Current.Name)] id=[$($hit.Current.AutomationId)] pid=$($hit.Current.ProcessId)"
            $hostHit=($hit.Current.ControlType -eq [ControlType]::Pane -and !$hit.Current.Name -and !$hit.Current.AutomationId) -or
                ($hit.Current.ProcessId -eq $DirTrailProcessId -and ($hit.Equals($candidate.List) -or $hit.Equals($candidate.Window)))
            while($hit -and $hit.Current.ProcessId -eq $DirTrailProcessId){
                if($hit.Equals($candidate.Row)){$point=$p;$method='UIA row hit';break}
                if($hit.Current.ControlType -in [ControlType]::ListItem,[ControlType]::Button,[ControlType]::ScrollBar,[ControlType]::Thumb){$hostHit=$false;break}
                $hit=[TreeWalker]::RawViewWalker.GetParent($hit)
            }
            if($null -ne $point){break}
            if($hostHit -and $null -eq $fallback){$fallback=$p}
        }
        if($null -eq $point -and $null -ne $fallback){$point=$fallback;$method='verified host geometry'}
        if($null -eq $point){throw 'Automatic picker destination row has no verified unobstructed click point.'}
        # Do not click if the underlying row, list or window moved or changed.
        $exact=$candidate.Row.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::NameProperty,$TargetPath))
        if($candidate.Row.Current.IsOffscreen -or !$candidate.Row.Current.IsEnabled -or
            (!$exact -and $candidate.Row.Current.Name -ne $TargetPath) -or
            !$candidate.Row.Current.BoundingRectangle.Equals($bounds) -or
            !$candidate.List.Current.BoundingRectangle.Equals($listBounds) -or
            !$candidate.Window.Current.BoundingRectangle.Equals($windowBounds) -or
            !(Test-UniquePickerRowPoint $point)){
            throw 'Automatic picker destination row geometry or identity changed before click.'
        }
        Write-Step "automatic picker verified point=[$point] method=$method"
        $clickDiagnostic=''
        $clicked=[DirTrailFileDialogProbe.Native]::ClickToolbar($script:capturedDialogHandle,$candidate.Handle,$DirTrailProcessId,[int]$point.X,[int]$point.Y,[ref]$clickDiagnostic)
        Write-Step "automatic picker click=$clicked diagnostic=$clickDiagnostic"
        if (!$clicked) {
            throw "Automatic picker destination row is not safely clickable: $clickDiagnostic"
        }
        [void](Wait-For 'automatic picker closed and original dialog restored' {
            if(![DirTrailFileDialogProbe.Native]::IsWindow($candidate.Handle)){
                return [DirTrailFileDialogProbe.Native]::GetForegroundWindow() -eq $script:capturedDialogHandle
            }
            $root=[AutomationElement]::FromHandle($candidate.Handle)
            $status=$root.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileDialogPicker.Status'))
            if($status -and !$status.Current.IsOffscreen -and $status.Current.Name){throw "Picker error: $($status.Current.Name)"}
        })
    }
    elseif ($UseDirTrailPicker) { Invoke-DirTrailPicker $TargetPath }
    else {
    Set-Stage 'SetAddress'
    Assert-Foreground
    $editor = Get-AddressEditor
    if (!$editor) { Block 'Address editor lost focus before setting its value.' }
    if ($editor.Pattern) { $editor.Pattern.SetValue($TargetPath) }
    else { [DirTrailFileDialogProbe.Native]::WriteAddress($script:capturedDialogHandle,$editor.Handle,$TargetPath) }
    $editor = Get-AddressEditor
    if (!$editor -or !(Same-Path $editor.Value $TargetPath)) { throw 'Address edit did not accept the requested path.' }
    Write-Step 'Address value verified before navigation.'

    Set-Stage 'Navigate'
    # Never send Enter to the filename field or invoke an Open/Save button.
    Assert-Foreground
    $editor = Get-AddressEditor
    if (!$editor -or !(Same-Path $editor.Value $TargetPath)) { Block 'Address editor lost focus or changed before Enter.' }
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    }

    if ($CancelPicker) {
        Set-Stage 'VerifyCancellation'
        $editor = Open-AddressEditor
        $report.AfterPath = $editor.Value
        $filename = Get-FileName (Get-Dialog)
        if (!$filename) { throw 'Filename editor not found after cancelling picker.' }
        $report.AfterFileName = $filename.Value
        $report.FilenamePreserved = [string]::Equals($report.BeforeFileName,$report.AfterFileName,[StringComparison]::Ordinal)
        if (!(Same-Path $report.BeforePath $report.AfterPath) -or !$report.FilenamePreserved -or
            ($MarkerFolder -and (Find-Marker (Get-Dialog) $MarkerFolder))) { throw 'Cancel changed the original dialog.' }
        $report.Result = 'Pass'; Set-Stage 'Complete'
        Save-ControlEvidence 'after-controls'
        Write-Step 'Cancellation verified: original folder, filename and dialog preserved.'
        return
    }
    Set-Stage 'VerifyNavigation'
    $verified = Wait-For 'destination fixture item displayed or address editor dismissed' {
        Assert-Foreground
        $root = Get-Dialog
        if (!(Get-AddressEditor)) { $report.AddressEditExited = $true }
        if ($MarkerFolder) {
            $proof = Find-ListingProof $root
            if ($proof) {
                $report.MarkerSeen = $proof.Kind -eq 'Folder'
                $report.ListingProofKind = $proof.Kind; $report.ListingProofName = $proof.Name
                return $true
            }
        } elseif ($report.AddressEditExited) { return $true }
    }
    if ($MarkerFolder -and !$report.ListingProofKind) { throw 'No visible destination fixture item found.' }
    if (!$report.AddressEditExited -and (Get-AddressEditor)) {
        # A visible marker independently proves navigation, even if the address editor stays open.
        Write-Step 'Address editor remained focused; independent fixture marker was observed.'
    }
    $editor = Open-AddressEditor
    $report.AfterPath = $editor.Value
    Write-Step "after=$($editor.Value) markerSeen=$($report.MarkerSeen) listingProof=$($report.ListingProofKind):$($report.ListingProofName) addressEditExited=$($report.AddressEditExited)"
    if (!(Same-Path $editor.Value $TargetPath)) { throw 'Observed destination does not match target.' }

    Set-Stage 'VerifyFilename'
    $filename = Get-FileName (Get-Dialog)
    if (!$filename) { throw 'Could not reacquire the filename editor.' }
    $report.AfterFileName = $filename.Value
    $report.FilenamePreserved = [string]::Equals($report.BeforeFileName,$report.AfterFileName,[StringComparison]::Ordinal)
    Write-Step "filename=$($filename.Value) layout=$($filename.Layout) backend=$($filename.Backend) preserved=$($report.FilenamePreserved)"
    if (!$report.FilenamePreserved) { throw 'Filename changed during folder navigation.' }
    Save-ControlEvidence 'after-controls'
    $report.Result = 'Pass'; Set-Stage 'Complete'
    Write-Step 'Destination verified. No Open/Save button was invoked; dialog remains open.'
} catch {
    $report.Result = if ($_.Exception.Message.StartsWith('Blocked:')) { 'Blocked' } else { 'Fail' }
    $report.Error = [ordered]@{ Message=$_.Exception.Message; Type=$_.Exception.GetType().FullName
        HResult=('0x{0:X8}' -f $_.Exception.HResult); ScriptStackTrace=$_.ScriptStackTrace }
    Write-Step "$($report.Result): $($_.Exception.Message) HRESULT=$($report.Error.HResult)"
    if ($script:capturedDialogHandle -ne [IntPtr]::Zero -and $report.ProcessName -and
        (!$expectedProcess -or $report.ProcessName -eq $expectedProcess) -and $report.WindowClass -eq '#32770') {
        Save-ControlEvidence 'failure-controls'
        if ($MarkerFilePrefix) {
            try {
                $rows = @(Get-VisibleDialogListItems (Get-Dialog) | Select-Object -First 40 | ForEach-Object { $_.Current.Name })
                ConvertTo-Json -InputObject $rows | Set-Content -LiteralPath (Join-Path $evidence 'failure-list-items.json') -Encoding utf8
            } catch { Write-Step "list evidence unavailable: $($_.Exception.Message)" }
        }
    }
} finally {
    $report.DurationMs = $watch.ElapsedMilliseconds
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $evidence 'run.json') -Encoding utf8
    Write-Host "Result: $($report.Result)  Evidence: $evidence"
}
if ($report.Result -eq 'Blocked') { exit 2 }
if ($report.Result -ne 'Pass') { exit 1 }
