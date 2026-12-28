using namespace System.Windows.Automation

function Resolve-WinAppExecutable([string]$Requested) {
    if (!$Requested) {
        $candidates = @(Get-ChildItem -Path (Join-Path $PSScriptRoot '../artifacts/winapp-0.8.0-arm64-*/bin/winapp.exe') -File -ErrorAction SilentlyContinue)
        if ($candidates.Count -gt 1) { throw 'Several standalone WinApp binaries found. Specify -WinApp explicitly.' }
        $Requested = if ($candidates.Count -eq 1) { $candidates[0].FullName } else { 'winapp' }
    }
    (Get-Command $Requested -CommandType Application -ErrorAction Stop).Source
}

function Invoke-WinApp([string[]]$Command) {
    $winappSequence.Value++
    $base = Join-Path $workspace.Evidence ('winapp-{0:D3}' -f $winappSequence.Value)
    Write-TestEvidence "$base-command.json" @{ Executable=$WinApp; Arguments=$Command }
    $start = [Diagnostics.ProcessStartInfo]::new($WinApp)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    foreach ($argument in $Command) { $start.ArgumentList.Add($argument) }
    try {
        $process = [Diagnostics.Process]::Start($start)
        try {
            $stdout = $process.StandardOutput.ReadToEndAsync()
            $stderr = $process.StandardError.ReadToEndAsync()
            if (!$process.WaitForExit(10000)) { $process.Kill(); $process.WaitForExit(); throw 'WinApp command timed out.' }
        } finally {
            [IO.File]::WriteAllText("$base.stdout.txt", $stdout.GetAwaiter().GetResult())
            [IO.File]::WriteAllText("$base.stderr.txt", $stderr.GetAwaiter().GetResult())
            $code = $process.ExitCode
            $process.Dispose()
        }
    } catch {
        [IO.File]::WriteAllText("$base.error.txt", $_.Exception.Message)
        throw
    }
    if ($code -ne 0) { throw "WinApp exited with $code. See $base.stderr.txt." }
    [IO.File]::ReadAllText("$base.stdout.txt")
}

function Invoke-WinAppWindow([string[]]$Command, [AutomationElement]$TargetWindow = $window) {
    $handle = $windowHandle
    if (!$TargetWindow.Equals($window)) {
        $handle = [IntPtr]$TargetWindow.Current.NativeWindowHandle
    }
    # MainWindowHandle can point to Settings while the original window is still alive.
    if ($testAppProcess.HasExited -or $handle -eq [IntPtr]::Zero -or
        [AutomationElement]::FromHandle($handle).Current.ProcessId -ne $appProcessId) {
        throw 'The target window does not belong to the launched DirTrail process.'
    }
    Invoke-WinApp (@('ui') + $Command + @('-w', "0x$($handle.ToInt64().ToString('X'))"))
}

function Invoke-GuiButton([string]$Selector, [AutomationElement]$TargetWindow = $window) {
    [void](Invoke-WinAppWindow @('invoke', $Selector, '--action', 'invoke') $TargetWindow)
}

function Write-Step([string]$Message) {
    $line = "$(Get-Date -Format o) $Message"
    Add-Content -LiteralPath $log -Value $line
    Write-Host $line
}

function Wait-Step([string]$Description, [scriptblock]$Check, [double]$TimeoutSeconds = 20) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    if ($TimeoutSeconds -le 0) { throw "Timed out waiting for ${Description}." }
    do {
        try {
            $result = & $Check
            if ($result) {
                Write-Step "$Description ($($watch.ElapsedMilliseconds) ms)"
                return $result
            }
        } catch [ElementNotAvailableException], [Runtime.InteropServices.ExternalException] {
            $lastError = $_.Exception.Message
        }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    throw "Timed out waiting for ${Description}. $lastError"
}

function Get-Rows([string]$Name, [AutomationElement]$Scope) {
    $nameProperty = [AutomationElement]::NameProperty
    $condition = [PropertyCondition]::new($nameProperty, $Name)
    if ($Name.EndsWith('.txt', [StringComparison]::OrdinalIgnoreCase)) {
        # The installed app may be configured to hide file extensions.
        $condition = [OrCondition]::new($condition,
            [PropertyCondition]::new($nameProperty, [IO.Path]::GetFileNameWithoutExtension($Name)))
    }
    $rows = [Collections.Generic.List[AutomationElement]]::new()
    foreach ($element in $Scope.FindAll([TreeScope]::Descendants, $condition)) {
        $row = $element
        while ($null -ne $row -and !$row.Equals($Scope)) {
            if ($row.Current.ControlType -eq [ControlType]::ListItem -and !$row.Current.IsOffscreen) {
                if (!$rows.Contains($row)) { $rows.Add($row) }
                break
            }
            $row = [TreeWalker]::RawViewWalker.GetParent($row)
        }
    }
    $rows
}

function Get-Control([string]$Id) {
    $condition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $Id)
    $matches = $window.FindAll([TreeScope]::Descendants, $condition)
    if ($matches.Count -eq 1 -and !$matches[0].Current.IsOffscreen) { $matches[0] }
}

function Select-Row([AutomationElement]$Row) {
    $id = $Row.Current.AutomationId
    if ($id -cnotmatch '^Pane\.(Left|Right)\.FileItem\.[A-F0-9]{64}$') { throw "Missing stable row selector: $id" }
    [void](Invoke-WinAppWindow @('click', $id))
    $selection = [SelectionItemPattern]$Row.GetCurrentPattern([SelectionItemPattern]::Pattern)
    if (!$selection.Current.IsSelected -or !$Row.Current.HasKeyboardFocus) {
        throw "Could not select and focus '$($Row.Current.Name)'."
    }
}

function Send-DirTrailKeys([string]$Keys) {
    $foreground = [DirTrailSmokeDesktop]::GetForegroundWindow()
    if ($foreground -ne $windowHandle) {
        throw "DirTrail lost foreground focus before '$Keys' (expected HWND=$windowHandle, foreground HWND=$foreground)."
    }
    $key = @{ '^c'='ctrl+c'; '^v'='ctrl+v'; '^z'='ctrl+z'; '^y'='ctrl+y'; '{ENTER}'='enter'; '{BACKSPACE}'='backspace'; '^{ENTER}'='ctrl+enter'; '{ESC}'='esc'; '{DELETE}'='delete' }[$Keys]
    if (!$key) { throw "Unsupported WinApp key: $Keys" }
    [void](Invoke-WinAppWindow @('send-keys', $key, '--via', 'send-input'))
}

function Get-AddressValuePattern([string]$ExpectedAutomationId) {
    $focused = [AutomationElement]::FocusedElement
    if ($null -eq $focused -or $focused.Current.ProcessId -ne $appProcessId -or
        $focused.Current.ControlType -ne [ControlType]::Edit) {
        return
    }

    $id = $focused.Current.AutomationId
    if ($ExpectedAutomationId) {
        if ($id -cne $ExpectedAutomationId) { return }
    } elseif ($id -cnotin 'Pane.Left.AddressEditor', 'Pane.Right.AddressEditor', 'PathBox' -and
        $focused.Current.Name -notin 'Address', 'アドレス') {
        return
    }
    return [ValuePattern]$focused.GetCurrentPattern([ValuePattern]::Pattern)
}

function Open-AddressEditor([string]$PaneId) {
    [void](Wait-Step "$PaneId address button visible" { Get-Control "$PaneId.EditAddress" })
    [void](Invoke-WinAppWindow @('invoke', "$PaneId.EditAddress"))
    Wait-Step "$PaneId address editor focused" { Get-AddressValuePattern "$PaneId.AddressEditor" }
}

function Set-PaneFolder([string]$PaneId, [string]$Path, [string]$ExpectedRowName) {
    [void](Open-AddressEditor $PaneId)
    [void](Invoke-WinAppWindow @('set-value', "$PaneId.AddressEditor", $Path))
    [void](Wait-Step "$PaneId address input verified" {
        $editor = Get-AddressValuePattern "$PaneId.AddressEditor"
        $null -ne $editor -and $editor.Current.Value -eq $Path
    })
    $foreground = [DirTrailSmokeDesktop]::GetForegroundWindow()
    if ($foreground -ne $windowHandle) {
        Write-Step "Restoring DirTrail foreground before submitting $PaneId address (foreground HWND=$foreground)."
        [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
        [void](Wait-Step "$PaneId address editor ready to submit" {
            if ([DirTrailSmokeDesktop]::GetForegroundWindow() -eq $windowHandle) {
                $editor = Get-AddressValuePattern "$PaneId.AddressEditor"
                $null -ne $editor -and $editor.Current.Value -eq $Path
            }
        })
    }
    Write-Step "Submitting $PaneId address: $Path"
    Send-DirTrailKeys '{ENTER}'
    [void](Wait-Step "$PaneId destination row listed: $ExpectedRowName" {
        $list = Get-Control "$PaneId.FileList"
        if ($list) { @(Get-Rows $ExpectedRowName $list).Count -eq 1 }
    })

    Confirm-PaneAddress $PaneId $Path
}

function Confirm-PaneAddress([string]$PaneId, [string]$Path) {
    $address = Open-AddressEditor $PaneId
    try {
        if ($address.Current.Value -ne $Path) { throw "Expected '$Path' in $PaneId, got '$($address.Current.Value)'." }
        Write-Step "$PaneId committed address verified: $Path"
    } finally { Send-DirTrailKeys '{ESC}' }
}

function Get-PaneTabItems([string]$PaneId) {
    $tabs = Get-Control "$PaneId.PaneTabs"
    if ($tabs) {
        $condition = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::TabItem)
        foreach ($item in $tabs.FindAll([TreeScope]::Descendants, $condition)) { $item }
    }
}

function Wait-DirTrailWindow([int]$appProcessId) {
    $handle = Wait-Step 'DirTrail main window' {
        $process = Get-Process -Id $appProcessId -ErrorAction SilentlyContinue
        if ($process -and $process.MainWindowHandle -ne [IntPtr]::Zero) { $process.MainWindowHandle }
    }
    $element = [AutomationElement]::FromHandle($handle)
    if ($element.Current.ProcessId -ne $appProcessId) { throw 'The target window does not belong to the launched process.' }
    [pscustomobject]@{ Handle = $handle; Element = $element }
}

# Used by session/placement regression cases. Never close an unrelated process
# and never supply --open on the restart, since that would override restoration.
function Stop-GuiRegressionApp {
    $testAppProcess.Refresh()
    if ($testAppProcess.HasExited -or $testAppProcess.Id -ne $appProcessId -or
        $testAppProcess.MainWindowHandle -ne $windowHandle -or
        [AutomationElement]::FromHandle($windowHandle).Current.ProcessId -ne $appProcessId) {
        throw 'The window to close does not belong to the isolated DirTrail test process.'
    }
    if (!$testAppProcess.CloseMainWindow() -or !$testAppProcess.WaitForExit(10000)) {
        throw 'DirTrail did not close normally for the regression restart.'
    }
    $testAppProcess.Dispose()
    $script:testAppProcess = $null
    Write-Step "Isolated DirTrail PID $appProcessId exited normally."
}

function Start-GuiRegressionApp {
    if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) { throw 'Blocked: another DirTrail process is running before restart.' }
    if ($ExecutablePath) {
        $startInfo = [Diagnostics.ProcessStartInfo]::new($ExecutablePath)
        $startInfo.WorkingDirectory = [IO.Path]::GetDirectoryName($ExecutablePath)
        $startInfo.ArgumentList.Add('--data-dir')
        $startInfo.ArgumentList.Add($profileDirectory)
        $script:testAppProcess = [Diagnostics.Process]::Start($startInfo)
        $script:appProcessId = $testAppProcess.Id
    } else {
        $script:appProcessId = [DirTrailSmokeDesktop]::Launch($appId, '', $profileDirectory)
        $script:testAppProcess = [Diagnostics.Process]::GetProcessById($appProcessId)
    }
    Write-TestEvidence (Join-Path $workspace.Evidence 'process.json') @{
        Pid=$appProcessId; StartUtcTicks=$testAppProcess.StartTime.ToUniversalTime().Ticks.ToString()
    }
    $mainWindow = Wait-DirTrailWindow $appProcessId
    $script:windowHandle = $mainWindow.Handle
    $script:window = $mainWindow.Element
    $testAppProcess.Refresh()
    if ($testAppProcess.Path -ne $run.Build.Executable -or
        (Get-FileHash -LiteralPath $testAppProcess.Path).Hash -ne $run.Build.ExecutableSHA256 -or
        (Get-FileHash -LiteralPath ([IO.Path]::ChangeExtension($testAppProcess.Path, '.dll'))).Hash -ne $run.Build.AssemblySHA256) {
        throw 'Restart did not use the same DirTrail build.'
    }
    [void](Wait-Step 'Restarted process initialized isolated detailed logs' {
        Get-ChildItem -LiteralPath (Join-Path $profileDirectory 'Logs') -File -Filter "DirTrail-*-p${appProcessId}-*.log*" -ErrorAction SilentlyContinue |
            Where-Object { Select-String -LiteralPath $_.FullName -SimpleMatch '"category":"tab-detail"' -Quiet -ErrorAction SilentlyContinue } | Select-Object -First 1
    } 10)
    [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
    [void](Wait-Step 'Restarted process is foreground' { [DirTrailSmokeDesktop]::GetForegroundWindow() -eq $windowHandle } 5)
}
