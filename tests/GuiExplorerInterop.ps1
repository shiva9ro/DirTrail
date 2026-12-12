using namespace System.Windows.Automation

Add-Type -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class DirTrailExplorerTestDesktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);

    private static string DescribeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return "none";

        GetWindowThreadProcessId(hwnd, out uint pid);
        var title = new StringBuilder(256);
        GetWindowText(hwnd, title, title.Capacity);
        return $"hwnd=0x{hwnd.ToInt64():X} pid={pid} title=\"{title}\"";
    }

    public static string CaptureInput()
    {
        var cursor = GetCursorPos(out Point point)
            ? $"cursor={point.X},{point.Y} hit=[{DescribeWindow(GetAncestor(WindowFromPoint(point), 2))}]"
            : "cursor=unavailable";
        bool leftDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
        bool controlDown = (GetAsyncKeyState(0x11) & 0x8000) != 0;
        return $"{cursor} leftDown={leftDown} ctrlDown={controlDown} foreground=[{DescribeWindow(GetForegroundWindow())}]";
    }

    private static string CaptureKeys()
    {
        var keys = new StringBuilder();
        for (int key = 8; key <= 254; key++)
        {
            if ((GetAsyncKeyState(key) & 0x8000) == 0)
                continue;

            if (keys.Length > 0)
                keys.Append(',');
            keys.Append($"0x{key:X2}");
        }
        return keys.Length == 0 ? "none" : keys.ToString();
    }

    public sealed class DragTrace
    {
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly ConcurrentQueue<string> samples = new ConcurrentQueue<string>();
        private readonly Timer timer;

        public DragTrace()
        {
            Mark("before input");
            timer = new Timer(_ => Mark("sample"), null, 0, 20);
        }

        public void Mark(string stage)
        {
            samples.Enqueue($"{elapsed.ElapsedMilliseconds} ms {stage}: {CaptureInput()} keys={CaptureKeys()}");
        }

        public string[] Stop()
        {
            using (var stopped = new ManualResetEvent(false))
            {
                timer.Dispose(stopped);
                stopped.WaitOne();
            }
            Mark("after input");
            return samples.ToArray();
        }
    }

    public static bool IsWindowAtPoint(IntPtr hwnd, int x, int y)
    {
        var point = new Point { X = x, Y = y };
        return GetAncestor(WindowFromPoint(point), 2) == hwnd;
    }

    public static bool ClickVisibleWindow(IntPtr hwnd, int x, int y)
    {
        if (!IsWindowAtPoint(hwnd, x, y) || !SetCursorPos(x, y) || !IsWindowAtPoint(hwnd, x, y))
            return false;

        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        return true;
    }

    [DllImport("user32.dll")]
    public static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);
}
'@

function Invoke-InteropWinApp([IntPtr]$Handle, [string[]]$Command) {
    Invoke-WinApp (@('ui') + $Command + @('-w', "0x$($Handle.ToInt64().ToString('X'))"))
}

function Write-InteropCodeProcessEvidence([int[]]$Before, [string]$Path) {
    $after = @(Get-Process -Name Code -ErrorAction SilentlyContinue)
    $newProcesses = @(foreach ($process in $after) {
        if ($process.Id -in $Before) { continue }

        $details = [ordered]@{ Pid = $process.Id }
        try {
            $entry = Get-CimInstance Win32_Process -Filter "ProcessId=$($process.Id)" -ErrorAction Stop
            if (!$entry) { throw 'Process exited before its launch details could be read.' }
            $details.ParentPid = $entry.ParentProcessId
            $details.CommandLine = $entry.CommandLine
            $details.ParentName = (Get-Process -Id $entry.ParentProcessId -ErrorAction SilentlyContinue).ProcessName
        } catch {
            $details.LookupError = $_.Exception.Message
        }
        $details
    })
    Write-TestEvidence $Path @{
        BeforePids = @($Before)
        AfterPids = @($after | ForEach-Object Id)
        NewProcesses = $newProcesses
    }
}

function Wait-InteropRow([AutomationElement]$Scope, [string]$Name) {
    Wait-Step "Interop row visible: $Name" {
        $rows = @(Get-Rows $Name $Scope)
        if ($rows.Count -eq 1) { $rows[0] }
    }
}

function Get-InteropPoint([AutomationElement]$Element, [switch]$Blank, [switch]$AllowDirTrailActivation, [switch]$DragSource,
    [IntPtr]$DirTrailDropWindow = [IntPtr]::Zero) {
    $bounds = $Element.Current.BoundingRectangle
    if ($bounds.IsEmpty -or $bounds.Width -lt 8 -or $bounds.Height -lt 8) {
        throw 'Blocked: an interop element has no usable screen bounds.'
    }
    $points = [Collections.Generic.List[System.Windows.Point]]::new()
    if ($DragSource) {
        $nameCondition = [PropertyCondition]::new([AutomationElement]::NameProperty, $Element.Current.Name)
        foreach ($label in $Element.FindAll([TreeScope]::Descendants, $nameCondition)) {
            $labelBounds = $label.Current.BoundingRectangle
            if ($label.Current.IsOffscreen -or $labelBounds.IsEmpty) { continue }
            $point = [System.Windows.Point]::new(
                [Math]::Round($labelBounds.Left + $labelBounds.Width / 2),
                [Math]::Round($labelBounds.Top + $labelBounds.Height / 2))
            if ($bounds.Contains($point)) { $points.Add($point) }
        }
    } elseif (!$Blank) {
        $clickable = [System.Windows.Point]::new(0, 0)
        $hasClickablePoint = $false
        try {
            $hasClickablePoint = $Element.TryGetClickablePoint([ref]$clickable)
        } catch [System.Management.Automation.MethodInvocationException] {
            Write-Step "UI Automation clickable-point query failed: $($_.Exception.GetBaseException().Message)"
        }
        if ($hasClickablePoint) {
            $points.Add([System.Windows.Point]::new([Math]::Round($clickable.X), [Math]::Round($clickable.Y)))
        }
    }
    $offsets = if ($Blank) { @(0.9, 0.75, 0.6, 0.45) }
        elseif ($DragSource) { @(0.15, 0.35, 0.5) }
        else { @(0.03, 0.08, 0.15, 0.35, 0.5, 0.75, 0.9) }
    foreach ($x in $offsets) {
        foreach ($y in $(if ($Blank) { @(0.9, 0.75, 0.6) } elseif ($DragSource) { 0.5 } else { @(0.5, 0.25, 0.75) })) {
            $points.Add([System.Windows.Point]::new(
                [Math]::Round($bounds.Left + $bounds.Width * $x),
                [Math]::Round($bounds.Top + $bounds.Height * $y)))
        }
    }
    $hits = [Collections.Generic.List[string]]::new()
    $activationPoint = $null
    $allowHostPaneDrop = $Blank -and $DirTrailDropWindow -ne [IntPtr]::Zero
    if ($allowHostPaneDrop) {
        $occupiedTypes = [OrCondition]::new(
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::ListItem),
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::DataItem),
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::ScrollBar))
        $occupiedBounds = @(
            foreach ($item in $Element.FindAll([TreeScope]::Descendants, $occupiedTypes)) {
                $item.Current.BoundingRectangle
            }
        )
    }
    foreach ($point in $points) {
        $hit = [AutomationElement]::FromPoint($point)
        if ($hit) {
            $hits.Add("$point => $($hit.Current.ControlType.ProgrammaticName) '$($hit.Current.Name)' id='$($hit.Current.AutomationId)' pid=$($hit.Current.ProcessId)")
            if ($AllowDirTrailActivation -and !$Blank -and !$activationPoint -and
                $hit.Current.ProcessId -eq $Element.Current.ProcessId -and
                $hit.Current.ControlType -eq [ControlType]::Pane -and !$hit.Current.AutomationId -and
                $bounds.Contains($point)) {
                $activationPoint = "$($point.X),$($point.Y)"
            }
            if ($allowHostPaneDrop -and $hit.Current.ProcessId -eq $Element.Current.ProcessId -and
                $hit.Current.ControlType -eq [ControlType]::Pane -and !$hit.Current.AutomationId -and
                $bounds.Contains($point) -and
                !($occupiedBounds.Where({ $_.Contains($point) }, 'First')) -and
                [DirTrailExplorerTestDesktop]::IsWindowAtPoint($DirTrailDropWindow, [int]$point.X, [int]$point.Y)) {
                Write-Step "Verified blank DirTrail drop point $point in window $DirTrailDropWindow (list bounds=$bounds)."
                return "$($point.X),$($point.Y)"
            }
        }
        while ($hit) {
            if ($hit.Equals($Element)) { return "$($point.X),$($point.Y)" }
            if ($Blank -and $hit.Current.ControlType -in @([ControlType]::ListItem, [ControlType]::DataItem, [ControlType]::ScrollBar)) { break }
            $hit = [TreeWalker]::RawViewWalker.GetParent($hit)
        }
    }
    if ($activationPoint) {
        Write-Step "DirTrail row hit test exposed its host pane. Trying window activation at $activationPoint with a native window ownership check."
        return $activationPoint
    }
    Write-Step "Interop hit test failed (bounds=$bounds, target PID=$($Element.Current.ProcessId)): $($hits -join ' | ')"
    throw "Blocked: no unobstructed interop point for '$($Element.Current.Name)' (blank=$Blank)."
}

function Select-InteropRow([IntPtr]$Handle, [AutomationElement]$Row) {
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $Handle) {
        if ([DirTrailTestDragInput]::InputBusy()) {
            throw 'Blocked: release the mouse button and modifiers before switching interop windows.'
        }
        $point = Get-InteropPoint $Row -AllowDirTrailActivation:($Handle -eq $windowHandle)
        $x, $y = $point.Split(',')
        Write-Step "Activating interop window $Handle by clicking the verified row '$($Row.Current.Name)' at $point."
        if (![DirTrailExplorerTestDesktop]::ClickVisibleWindow($Handle, [int]$x, [int]$y)) {
            throw "Blocked: interop activation point $point is not available on window $Handle."
        }
        $selection = [SelectionItemPattern]$Row.GetCurrentPattern([SelectionItemPattern]::Pattern)
        [void](Wait-Step "Interop window $Handle foreground" {
            [DirTrailSmokeDesktop]::GetForegroundWindow() -eq $Handle
        })
        if ($selection.Current.IsSelected -and $Row.Current.HasKeyboardFocus) {
            Write-Step "Interop row '$($Row.Current.Name)' selected and focused."
            return
        }
    }
    if ($Handle -eq $windowHandle) {
        Select-Row $Row
    } else {
        [void](Invoke-InteropWinApp $Handle @('click', '--at', (Get-InteropPoint $Row)))
        $selection = [SelectionItemPattern]$Row.GetCurrentPattern([SelectionItemPattern]::Pattern)
        if (!$selection.Current.IsSelected -or !$Row.Current.HasKeyboardFocus) {
            throw "Could not select and focus Explorer row '$($Row.Current.Name)'."
        }
    }
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $Handle) {
        throw 'Blocked: the selected interop window did not take focus.'
    }
}

function Send-InteropKeys([IntPtr]$Handle, [string]$Keys) {
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $Handle) {
        throw "Blocked: the interop window lost focus before $Keys."
    }
    [void](Invoke-InteropWinApp $Handle @('send-keys', $Keys, '--via', 'send-input'))
}

function Test-InteropFileSet([string]$Directory, [hashtable]$Expected) {
    $entries = @(Get-ChildItem -LiteralPath $Directory -Force)
    if ($entries.Count -ne $Expected.Count) { return $false }
    foreach ($entry in $entries) {
        if ($entry.PSIsContainer -or !$Expected.ContainsKey($entry.Name) -or
            !(Test-FileHash $entry.FullName $Expected[$entry.Name])) { return $false }
    }
    return $true
}

function Confirm-ExplorerInterop {
    $directories = @{
        Explorer = [IO.Directory]::CreateDirectory((Join-Path $fixture 'Explorer interop')).FullName
        DirTrail = [IO.Directory]::CreateDirectory((Join-Path $fixture 'DirTrail interop')).FullName
    }
    $expected = @{ Explorer = @{}; DirTrail = @{} }
    $markers = @{ Explorer = 'Explorer destination.txt'; DirTrail = 'DirTrail destination.txt' }
    $cases = foreach ($from in 'Explorer', 'DirTrail') {
        $to = if ($from -eq 'Explorer') { 'DirTrail' } else { 'Explorer' }
        foreach ($operation in 'ClipboardCopy', 'ClipboardMove', 'DragCopy') {
            @{ From=$from; To=$to; Operation=$operation; Name="$from $operation 日本語.txt" }
        }
    }
    foreach ($side in 'Explorer', 'DirTrail') {
        foreach ($name in @($markers[$side]) + @($cases | Where-Object { $_.From -eq $side } | ForEach-Object { $_.Name })) {
            $path = Join-Path $directories[$side] $name
            [IO.File]::WriteAllText($path, "$($workspace.Id) $name")
            $expected[$side][$name] = (Get-FileHash -LiteralPath $path).Hash
        }
    }
    Set-PaneFolder 'Pane.Left' $directories.DirTrail $markers.DirTrail
    $shell = New-Object -ComObject Shell.Application
    $priorHandles = @($shell.Windows() | ForEach-Object { $_.HWND })
    $explorer = $null
    try {
        Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('/n,"{0}"' -f $directories.Explorer)
        $explorer = Wait-Step 'Dedicated Explorer fixture window' {
            foreach ($candidate in $shell.Windows()) {
                try {
                    if ($candidate.HWND -and $candidate.HWND -notin $priorHandles -and
                        [IO.Path]::GetFileName($candidate.FullName) -ieq 'explorer.exe' -and
                        $candidate.Document.Folder.Self.Path -eq $directories.Explorer) { return $candidate }
                } catch [Runtime.InteropServices.COMException] { }
            }
        }
        $handles = @{ Explorer = [IntPtr]$explorer.HWND; DirTrail = $windowHandle }
        $area = [System.Windows.Forms.Screen]::FromHandle($windowHandle).WorkingArea
        $half = [int][Math]::Floor($area.Width / 2)
        foreach ($side in 'Explorer', 'DirTrail') {
            [void][DirTrailExplorerTestDesktop]::ShowWindowAsync($handles[$side], 9)
        }
        [void](Wait-Step 'Arrange interop windows side by side' {
            $left = [DirTrailExplorerTestDesktop]::MoveWindow($windowHandle, $area.Left, $area.Top, $half, $area.Height, $true)
            $right = [DirTrailExplorerTestDesktop]::MoveWindow($handles.Explorer, ($area.Left + $half), $area.Top, ($area.Width - $half), $area.Height, $true)
            $left -and $right
        })
        $explorerRoot = [AutomationElement]::FromHandle($handles.Explorer)
        Write-Step "Interop geometry: work area=$area; DirTrail=$($window.Current.BoundingRectangle); Explorer=$($explorerRoot.Current.BoundingRectangle); foreground=$([DirTrailSmokeDesktop]::GetForegroundWindow())."
        $list = Wait-InteropRow $explorerRoot $markers.Explorer
        while ($list -and $list.Current.ControlType -ne [ControlType]::List) {
            $list = [TreeWalker]::RawViewWalker.GetParent($list)
        }
        if (!$list) { throw 'Blocked: Explorer file list was not exposed through UI Automation.' }
        $lists = @{ Explorer=$list; DirTrail=(Get-Control 'Pane.Left.FileList') }
        if (!$lists.DirTrail) { throw 'Blocked: DirTrail left file list is unavailable after arranging windows.' }

        foreach ($case in $cases) {
            $from = $case.From
            $to = $case.To
            $name = $case.Name
            $stage = "$from-to-$to-$($case.Operation)"
            Write-Step "Starting $stage"
            if ($case.Operation -eq 'DragCopy') {
                $codeBefore = @(Get-Process -Name Code -ErrorAction SilentlyContinue | ForEach-Object Id)
                Write-Step "Before selecting drag source: $([DirTrailExplorerTestDesktop]::CaptureInput())"
            }
            $row = Wait-InteropRow $lists[$from] $name
            Select-InteropRow $handles[$from] $row
            $selectionFinishedAt = [System.Diagnostics.Stopwatch]::GetTimestamp()
            $sourcePath = Join-Path $directories[$from] $name
            $hash = $expected[$from][$name]
            if ($case.Operation -eq 'DragCopy') {
                if ([DirTrailTestDragInput]::InputBusy()) { throw 'Blocked: release mouse buttons and modifiers before dragging.' }
                $dropWindow = if ($to -eq 'DirTrail') { $windowHandle } else { [IntPtr]::Zero }
                $end = Get-InteropPoint $lists[$to] -Blank -DirTrailDropWindow $dropWindow
                # A second press on the selected row within this interval can open the file.
                $doubleClickMs = [DirTrailExplorerTestDesktop]::GetDoubleClickTime()
                $selectionElapsedMs = [System.Diagnostics.Stopwatch]::GetElapsedTime($selectionFinishedAt).TotalMilliseconds
                $remainingMs = [int][Math]::Ceiling($doubleClickMs + 1 - $selectionElapsedMs)
                if ($remainingMs -gt 0) {
                    Write-Step "Waiting ${remainingMs}ms before dragging (Windows double-click interval: ${doubleClickMs}ms)."
                    Start-Sleep -Milliseconds $remainingMs
                }
                $row = Wait-InteropRow $lists[$from] $name
                $selection = [SelectionItemPattern]$row.GetCurrentPattern([SelectionItemPattern]::Pattern)
                if (!$selection.Current.IsSelected -or !$row.Current.HasKeyboardFocus) {
                    throw "Blocked: drag source '$name' is no longer selected and focused."
                }
                $start = Get-InteropPoint $row -DragSource -AllowDirTrailActivation:($from -eq 'DirTrail')
                $startX, $startY = $start.Split(',')
                if ([DirTrailTestDragInput]::InputBusy() -or
                    [DirTrailSmokeDesktop]::GetForegroundWindow() -ne $handles[$from] -or
                    ![DirTrailExplorerTestDesktop]::IsWindowAtPoint($handles[$from], [int]$startX, [int]$startY)) {
                    throw 'Blocked: drag source lost focus or input changed before dragging.'
                }
                if ([IO.File]::Exists((Join-Path $directories[$to] $name))) {
                    throw "Blocked: the drag destination already contains '$name'."
                }
                Write-Step "Drag source '$name' id='$($row.Current.AutomationId)' bounds=$($row.Current.BoundingRectangle) start=$start end=$end."
                $tracePath = Join-Path $workspace.Evidence "$stage-input.log"
                $trace = [DirTrailExplorerTestDesktop+DragTrace]::new()
                try {
                    [DirTrailTestDragInput]::Control($true)
                    [void](Invoke-InteropWinApp $handles[$from] @('drag', $start, $end, '--dwell-ms', '350', '--json'))
                } finally {
                    [DirTrailTestDragInput]::Control($false)
                    $samples = $trace.Stop()
                    @("Expected start=$start end=$end source HWND=$($handles[$from]) destination HWND=$($handles[$to])") +
                        $samples | Set-Content -LiteralPath $tracePath -Encoding utf8
                    Write-Step "Drag input trace: $tracePath"
                    Write-InteropCodeProcessEvidence $codeBefore (Join-Path $workspace.Evidence "$stage-code-processes.json")
                }
            } else {
                $key = if ($case.Operation -eq 'ClipboardMove') { 'ctrl+x' } else { 'ctrl+c' }
                Send-InteropKeys $handles[$from] $key
                [void](Wait-Step "$stage clipboard contains only the source file" { Test-ClipboardSource $sourcePath })
                $marker = Wait-InteropRow $lists[$to] $markers[$to]
                Select-InteropRow $handles[$to] $marker
                if (!(Test-ClipboardSource $sourcePath)) { throw 'The clipboard changed before the interop paste.' }
                Send-InteropKeys $handles[$to] 'ctrl+v'
            }
            $expected[$to][$name] = $hash
            if ($case.Operation -eq 'ClipboardMove') { $expected[$from].Remove($name) }
            [void](Wait-Step "$stage verified both file sets and SHA-256" {
                (Test-InteropFileSet $directories[$from] $expected[$from]) -and
                (Test-InteropFileSet $directories[$to] $expected[$to])
            })
            if ($case.Operation -eq 'ClipboardMove' -and $from -eq 'DirTrail') {
                # Explorer moves the file first; DirTrail's watcher removes the row later.
                # Wait for the rows to shift before the next coordinate-based operation.
                [void](Wait-Step "$stage source row removed from the DirTrail list" {
                    $sourceList = Get-Control 'Pane.Left.FileList'
                    $sourceList -and @(Get-Rows $name $sourceList).Count -eq 0
                })
            }
            Write-TestEvidence (Join-Path $workspace.Evidence "$stage.json") @{
                Case=$stage; Result='Pass'; FileName=$name; SHA256=$hash
                SourceRetained=$expected[$from].ContainsKey($name)
                ExpectedFiles=$expected
            }
        }
    } finally {
        if ($explorer) {
            $explorer.Quit()
            [void](Wait-Step 'Dedicated Explorer fixture window closed' {
                $handles.Explorer.ToInt64() -notin @($shell.Windows() | ForEach-Object { $_.HWND })
            })
        }
    }
}
