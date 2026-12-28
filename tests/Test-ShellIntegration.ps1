#requires -Version 7.0
using namespace System.Windows.Automation

[CmdletBinding()]
param(
    [switch]$RunInteractive,
    [switch]$ToggleRegistration,
    [switch]$RecycleTest,
    [ValidateSet('Single','Multiple','Reuse')][string]$RevealTest,
    [string]$WorkRoot = ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults'))
)
$ErrorActionPreference = 'Stop'
if ($ToggleRegistration -and $RevealTest) { throw '-RevealTest cannot be combined with -ToggleRegistration.' }
if ($RecycleTest -and ($ToggleRegistration -or $RevealTest)) { throw '-RecycleTest must be run separately.' }
if (!$RunInteractive -or !$IsWindows -or ![Environment]::UserInteractive -or
    [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run from an unlocked Windows desktop with pwsh -STA and -RunInteractive.'
}
$runRoot = Join-Path $WorkRoot ('DirTrail-ShellIntegration-' + [guid]::NewGuid().ToString('N'))
$evidence = Join-Path $runRoot 'evidence'
[void][IO.Directory]::CreateDirectory($evidence)
$report = [ordered]@{
    CaseId = $(if ($ToggleRegistration) { 'ShellIntegrationToggles' } elseif ($RecycleTest) { 'ShellIntegrationRecycle' } elseif ($RevealTest) { "ShellIntegrationReveal$RevealTest" } else { 'ShellIntegration' }); Driver = 'UIAutomation'; Result = 'Blocked'
    Operation = 'NotRun'; Verification = 'NotRun'; Package = $null
    Cases = @(); Error = $null
}
$caseResults = [Collections.Generic.List[object]]::new()
$script:stage = 'Preflight'
$script:observations = @{}
$script:runStarted = [DateTimeOffset]::Now
$script:launcherPath = Join-Path $env:LOCALAPPDATA 'DirTrail\ShellIntegration\launcher.log'
$script:launcherStartLength = $null
$script:appLogDirectory = $null
function Write-Report {
    $report.Cases = @($caseResults.ToArray())
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $evidence 'run.json') -Encoding utf8
}
function Write-Step([string]$Message) {
    $line = "$(Get-Date -Format o) $Message"
    Add-Content -LiteralPath (Join-Path $evidence 'steps.log') -Value $line
    Write-Host $line
}
function Set-Stage([string]$Name, [string]$Detail = '') {
    $script:stage = $Name
    Write-Step "stage=$Name $Detail"
}
function Trace-Observation([string]$Key, [string]$Detail) {
    if (!$script:observations.ContainsKey($Key) -or $script:observations[$Key] -ne $Detail) {
        $script:observations[$Key] = $Detail
        Write-Step "stage=$script:stage observation=$Key $Detail"
    }
}
function Get-ErrorDetail($Record) {
    $chain = @()
    $exception = $Record.Exception
    while ($exception) {
        $chain += [pscustomobject]@{
            Type = $exception.GetType().FullName
            HResult = ('0x{0:X8}' -f $exception.HResult)
            Message = $exception.Message
            StackTrace = $exception.StackTrace
        }
        $exception = $exception.InnerException
    }
    [pscustomobject]@{
        Exceptions = $chain
        ErrorId = $Record.FullyQualifiedErrorId
        ScriptStackTrace = $Record.ScriptStackTrace
        Position = $Record.InvocationInfo.PositionMessage
    }
}
function Invoke-Case([string]$Name, [scriptblock]$Body) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $started = [DateTimeOffset]::Now
    $script:observations = @{}
    $status = 'Pass'; $detail = ''; $errorDetail = $null
    $failureKind = $null
    Set-Stage 'Start' "case=$Name"
    try { & $Body }
    catch {
        $detail = $_.Exception.Message
        $errorDetail = Get-ErrorDetail $_
        $messages = @($errorDetail.Exceptions.Message)
        if (@($messages | Where-Object { $_.StartsWith('Blocked:') }).Count) {
            $status = 'Blocked'; $failureKind = 'Precondition'
        } elseif (@($messages | Where-Object { $_.StartsWith('Product:') }).Count) {
            $status = 'Fail'; $failureKind = 'ObservedProductMismatch'
        } elseif (@($errorDetail.Exceptions | Where-Object Type -eq 'System.TimeoutException').Count) {
            $status = 'Fail'; $failureKind = 'ObservationTimeout'
        } else {
            $status = 'TestError'; $failureKind = 'HarnessOrApiError'
        }
        Write-Step "case=$Name failed-stage=$script:stage kind=$failureKind"
        foreach ($exception in $errorDetail.Exceptions) {
            Write-Step "exception=$($exception.Type) HRESULT=$($exception.HResult) message=$($exception.Message)"
        }
        Write-Step "script-stack=$($errorDetail.ScriptStackTrace)"
    }
    $caseResults.Add([pscustomobject]@{
        Name = $Name; Result = $status; Detail = $detail; DurationMs = $watch.ElapsedMilliseconds
        Started = $started.ToString('o'); Ended = [DateTimeOffset]::Now.ToString('o')
        Stage = $script:stage; FailureKind = $failureKind; Observations = $script:observations
        Error = $errorDetail
    })
    Write-Step "$Name : $status $detail"
    Write-Report
}
function Wait-For([string]$Description, [scriptblock]$Check, [int]$Seconds = 12) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { $result = & $Check; if ($result) { return $result } }
        catch [ElementNotAvailableException], [Runtime.InteropServices.ExternalException] {
            Trace-Observation 'wait-transient' "$($_.Exception.GetType().Name): $($_.Exception.Message)"
        }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt $Seconds)
    throw [TimeoutException]::new("Timed out after $($watch.ElapsedMilliseconds) ms: $Description")
}
function Find-Control([AutomationElement]$Root, [string]$Id) {
    $condition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $Id)
    $Root.FindFirst([TreeScope]::Descendants, $condition)
}
function Get-ExplorerWindows {
    foreach ($item in [AutomationElement]::RootElement.FindAll([TreeScope]::Children, [Condition]::TrueCondition)) {
        try {
            if ($item.Current.ClassName -in 'CabinetWClass','ExploreWClass') {
                [pscustomobject]@{ Handle = $item.Current.NativeWindowHandle; Title = $item.Current.Name }
            }
        } catch [ElementNotAvailableException] { }
    }
}
function Get-DirTrailWindow {
    $processes = @(Get-Process -Name DirTrail -ErrorAction SilentlyContinue)
    if (!$processes.Count) { Trace-Observation 'processes' 'No DirTrail process'; return }
    $candidates = @()
    foreach ($process in $processes) {
        try {
            $handle = $process.MainWindowHandle
            $pidValue = $process.Id
            $path = $process.Path
            $candidates += "PID=$pidValue HWND=$($handle.ToInt64()) path=$path"
            if ($handle -eq [IntPtr]::Zero -or $path -ne $script:installedExe) { continue }
            $root = [AutomationElement]::FromHandle($handle)
            if ($root.Current.ProcessId -eq $process.Id -and
                ((Find-Control $root 'Pane.Left.PaneTabs') -or (Find-Control $root 'Pane.Right.PaneTabs'))) {
                Trace-Observation 'window' "PID=$pidValue HWND=$($handle.ToInt64()) title=$($root.Current.Name)"
                $root
            }
        } catch [ElementNotAvailableException], [Runtime.InteropServices.ExternalException], [InvalidOperationException] {
            $candidates += "PID=$($process.Id) transient=$($_.Exception.Message)"
        }
        finally { $process.Dispose() }
    }
    Trace-Observation 'processes' ($candidates -join ' | ')
}
function Get-Panes([AutomationElement]$Root) {
    $tabCondition = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::TabItem)
    foreach ($id in 'Pane.Left','Pane.Right') {
        $tabs = Find-Control $Root "$id.PaneTabs"
        if (!$tabs -or $tabs.Current.IsOffscreen) { continue }
        $items = @($tabs.FindAll([TreeScope]::Descendants, $tabCondition))
        [pscustomobject]@{ Id = $id; Count = $items.Count; Enabled = $tabs.Current.IsEnabled; Names = @($items | ForEach-Object { $_.Current.Name }) }
    }
}
function Get-TabCount([AutomationElement]$Root) {
    $count = 0
    foreach ($pane in @(Get-Panes $Root)) { $count += $pane.Count }
    $count
}
function Get-NewPane([AutomationElement]$Root, [object[]]$Before) {
    foreach ($pane in @(Get-Panes $Root)) {
        $old = @($Before | Where-Object Id -eq $pane.Id)
        if ($old.Count -eq 1 -and $pane.Count -eq ($old[0].Count + 1)) { $pane }
    }
}
function Trace-Tabs([object[]]$Panes, [string]$Key = 'tabs') {
    $summary = @($Panes | ForEach-Object { "$($_.Id) count=$($_.Count) tabs=[$($_.Names -join ', ')]" })
    Trace-Observation $Key ($summary -join ' | ')
}
function Assert-Registration([string[]]$Keys, [string]$Suffix) {
    foreach ($key in $Keys) {
        $entry = [Microsoft.Win32.Registry]::ClassesRoot.OpenSubKey($key)
        try {
            $command = if ($entry) { $entry.GetValue('') -as [string] } else { $null }
            if (!$command -or !$command.Contains('DirTrail.FolderLauncher.exe', [StringComparison]::OrdinalIgnoreCase) -or
                !$command.EndsWith($Suffix, [StringComparison]::OrdinalIgnoreCase) -or $entry.GetValue('DelegateExecute') -cne '') {
                throw "Blocked: Enable the corresponding DirTrail integration setting first ($key)."
            }
            Write-Step "Registration verified: $key = $command"
        } finally { if ($entry) { $entry.Dispose() } }
    }
}
function Get-RowId([string]$Pane, [string]$Path) {
    "$Pane.FileItem." + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Path)))
}
function Read-Address([AutomationElement]$Root, [string]$Pane) {
    Set-Stage 'ReadAddress' "pane=$Pane PID=$($Root.Current.ProcessId) HWND=$($Root.Current.NativeWindowHandle)"
    $button = Find-Control $Root "$Pane.EditAddress"
    if (!$button) { throw "Missing $Pane.EditAddress" }
    ([InvokePattern]$button.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
    try {
        $editor = Wait-For "$Pane address editor" {
            $focused = [AutomationElement]::FocusedElement
            if ($focused -and $focused.Current.ProcessId -eq $Root.Current.ProcessId -and
                $focused.Current.ControlType -eq [ControlType]::Edit -and
                ($focused.Current.AutomationId -in "$Pane.AddressEditor",'PathBox' -or
                 $focused.Current.Name -in 'Address','アドレス')) { $focused }
        } 4
        $value = ([ValuePattern]$editor.GetCurrentPattern([ValuePattern]::Pattern)).Current.Value
        Trace-Observation 'address' "pane=$Pane actual=$value"
        $value
    } finally {
        if ([ShellIntegrationNative]::GetForegroundWindow().ToInt64() -eq $Root.Current.NativeWindowHandle) {
            [ShellIntegrationNative]::Escape()
        }
    }
}
function Assert-NoExplorer([object[]]$Before) {
    $after = @(Get-ExplorerWindows)
    $new = @($after | Where-Object Handle -notin @($Before.Handle))
    $foreground = [ShellIntegrationNative]::GetForegroundWindow().ToInt64()
    Trace-Observation 'explorer-after' "foreground=$foreground windows=$($after | ConvertTo-Json -Compress)"
    if ($new.Count) { throw "Product: Explorer opened instead: $($new.Title -join ', ') (HWND $($new.Handle -join ', '))" }
    $explorer = @($after | Where-Object Handle -eq $foreground)
    if ($explorer.Count) { throw "Product: Explorer is foreground: $($explorer.Title -join ', ')" }
}
function Get-UniqueWindow {
    $windows = @(Get-DirTrailWindow)
    if ($windows.Count -eq 1) { $windows[0] }
}
function Get-ExpectedStartupPanes($Preferences) {
    # Match AppPreferences defaults and Startup_Loaded's pane layout/restore rules.
    $restore = $Preferences.RestoreSession ?? $true
    $dual = $Preferences.DualPane ?? $true
    $leftActive = !$restore -or ($Preferences.LeftActive ?? $true)
    foreach ($side in 'Left','Right') {
        if (!$dual -and (($side -eq 'Left') -ne $leftActive)) { continue }
        $count = 1
        $json = $Preferences."${side}Tabs"
        if ($restore -and ![string]::IsNullOrWhiteSpace($json)) {
            try {
                $saved = $json | ConvertFrom-Json -ErrorAction Stop
                $active = [int]($saved.Active ?? 0)
                if ($null -ne $saved.Tabs -and $saved.Tabs.Count -gt 0 -and $active -ge 0 -and $active -lt $saved.Tabs.Count -and
                    !@($saved.Tabs | Where-Object {
                        [string]::IsNullOrWhiteSpace($_.Path) -or ($_.Path -ne '--recycle' -and
                            ![IO.Path]::IsPathFullyQualified($_.Path) -and !$_.Path.StartsWith('portable://',[StringComparison]::OrdinalIgnoreCase))
                    }).Count) { $count = $saved.Tabs.Count }
            } catch { $count = 1 } # RestoreTabsAsync keeps the initial tab for invalid saved JSON.
        }
        [pscustomobject]@{ Id = "Pane.$side"; Count = $count }
    }
}
function Ensure-DirTrail {
    Set-Stage 'LocateWindow'
    $root = Get-UniqueWindow
    $expected = @()
    if (!$root) {
        if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) {
            try { $root = Wait-For 'existing installed DirTrail visible window' { Get-UniqueWindow } 4 }
            catch [TimeoutException] { throw 'Blocked: a DirTrail process exists without a unique visible installed window. Exit it and retry.' }
        } else {
            # Read the normal profile before launching, so later autosaves cannot
            # change the expected baseline while UI Automation is still rendering tabs.
            $settings = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'DirTrail\settings.json'
            $preferences = if (Test-Path -LiteralPath $settings -PathType Leaf) {
                Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json -ErrorAction Stop
            } else { $null }
            $expected = @(Get-ExpectedStartupPanes $preferences)
            Trace-Observation 'startup-expected' (@($expected | ForEach-Object { "$($_.Id) count=$($_.Count)" }) -join ' | ')
            Set-Stage 'LaunchInstalledApp' "appId=$script:appId"
            [ShellIntegrationNative]::Launch($script:appId)
        }
    }
    # Startup_Loaded disables both panes until it has restored the session and
    # applied the final pane layout. UIA may still expose only part of the restored
    # tab list after IsEnabled becomes true; on cold launch require the saved counts too.
    Set-Stage 'WaitForSessionReady'
    Wait-For 'installed DirTrail session restored and panes enabled' {
        $current = Get-UniqueWindow
        if (!$current) { return }
        $panes = @(Get-Panes $current)
        $state = @($panes | ForEach-Object { "$($_.Id) enabled=$($_.Enabled) count=$($_.Count)" }) -join ' | '
        Trace-Observation 'session-ready' $state
        if (!$panes.Count -or @($panes | Where-Object { !$_.Enabled -or $_.Count -lt 1 }).Count) { return }
        if ($expected.Count) {
            if ($panes.Count -ne $expected.Count) { return }
            foreach ($target in $expected) {
                $actual = @($panes | Where-Object Id -eq $target.Id)
                if ($actual.Count -ne 1 -or $actual[0].Count -ne $target.Count) { return }
            }
        }
        return $current
    }
}
function Select-AlternateIntegrationTab([AutomationElement]$Root, [string]$Pane, [string[]]$ExcludedNames) {
    $tabs = Find-Control $Root "$Pane.PaneTabs"
    $items = @($tabs.FindAll([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::TabItem)))
    # Prefer the test's own folders over arbitrary user tabs (which may be offline UNC paths).
    [array]::Reverse($items)
    foreach ($tab in @($items | Where-Object { $_.Current.Name -in 'local-folder','single-selection','multiple-selection','registered-folder','captured-folder','Recycle Bin','ごみ箱' })) {
        if ($tab.Current.Name -in $ExcludedNames) { continue }
        $selection = [SelectionItemPattern]$tab.GetCurrentPattern([SelectionItemPattern]::Pattern)
        if (!$selection.Current.IsSelected) { $selection.Select() }
        [void](Wait-For 'alternate fixture tab is selected and loaded' {
            $status = Find-Control $Root "$Pane.PaneStatus"
            $selection.Current.IsSelected -and $status -and $status.Current.Name -match '^\d[\d,\.\s]*(/\s*\d[\d,\.\s]*)?( items| 項目)$'
        } 5)
        return
    }
    throw "Blocked: no alternate tab in $Pane for reuse test."
}
function Test-FolderRequest([string]$Name, [string[]]$Selected, [switch]$ExplicitExplorer, [switch]$Reuse, [switch]$KeepActive) {
    Set-Stage 'Registration'
    Assert-Registration @('Directory\shell\open\command','Folder\shell\open\command') ' --open "%1"'
    $root = Ensure-DirTrail
    $reusePane = if ($Reuse) { $script:lastFolderPane } else { $null }
    if ($Reuse) {
        $existing = @(Get-Panes $root | Where-Object { $_.Id -eq $reusePane -and $Name -in $_.Names })
        if ($existing.Count -ne 1) { throw 'Blocked: expected existing fixture tab for reuse.' }
        if (!$KeepActive) { Select-AlternateIntegrationTab $root $reusePane @($Name) }
    }
    $before = @(Get-Panes $root)
    Trace-Tabs $before 'tabs-before'
    if (!$before.Count) { throw 'Blocked: no visible pane with a readable tab list.' }
    $explorerBefore = @(Get-ExplorerWindows)
    Trace-Observation 'explorer-before' ($explorerBefore | ConvertTo-Json -Compress)
    Set-Stage 'CreateFixture' "name=$Name"
    $folder = Join-Path $runRoot $Name
    [void][IO.Directory]::CreateDirectory($folder)
    $names = @('alpha.txt','beta.txt','decoy.txt')
    if (!$Reuse) { foreach ($file in $names) { [IO.File]::WriteAllText((Join-Path $folder $file), $file) } }
    $started = [DateTimeOffset]::Now
    if ($ExplicitExplorer) {
        Set-Stage 'ShellRequest' "API=explorer.exe folder=$folder"
        Start-Process -FilePath "$env:WINDIR\explorer.exe" -ArgumentList ('/n,"' + $folder + '"')
    } elseif ($Selected.Count) {
        $paths = @($Selected | ForEach-Object { Join-Path $folder $_ })
        Set-Stage 'ShellRequest' "API=SHOpenFolderAndSelectItems folder=$folder expected-selection=[$($paths -join ', ')]"
        $hr = [ShellIntegrationNative]::Reveal($folder, [string[]]$paths)
        Write-Step ('API=SHOpenFolderAndSelectItems HRESULT=0x{0:X8}' -f $hr)
    } else {
        Set-Stage 'ShellRequest' "API=ShellExecuteW verb=open folder=$folder"
        $rc = [ShellIntegrationNative]::OpenFolder($folder)
        Write-Step "API=ShellExecuteW return=$rc"
    }
    Set-Stage 'VerifyTabAndSelection'
    $expectedCount = ( $before | Measure-Object Count -Sum ).Sum + $(if ($Reuse) { 0 } else { 1 })
    try {
        $match = Wait-For "$Name target tab and actual selection" {
            $current = Get-UniqueWindow
            if (!$current) { Trace-Observation 'tab-check' 'No unique installed window'; return }
            $panes = @(Get-Panes $current)
            Trace-Tabs $panes
            $count = ($panes | Measure-Object Count -Sum).Sum
            Trace-Observation 'tab-check' "expected=$expectedCount actual=$count"
            if ($count -ne $expectedCount) { return }
            if ($Reuse) {
                foreach ($old in $before) {
                    $now = @($panes | Where-Object Id -eq $old.Id)
                    if ($now.Count -ne 1 -or $now[0].Count -ne $old.Count) { return }
                }
                $pane = $reusePane
            } else {
                $new = @(Get-NewPane $current $before)
                if ($new.Count -ne 1) { Trace-Observation 'new-pane' "expected=1 actual=$($new.Count)"; return }
                $pane = $new[0].Id
            }
            Trace-Observation 'new-pane' $pane
            $list = Find-Control $current "$pane.FileList"
            if (!$list) { Trace-Observation 'rows' "Missing $pane.FileList"; return }
            $found = @()
            foreach ($file in $names) {
                $row = Find-Control $list (Get-RowId $pane (Join-Path $folder $file))
                if ($row) { $found += $file }
            }
            Trace-Observation 'rows' "expected=[$($names -join ', ')] actual=[$($found -join ', ')]"
            if ($found.Count -ne $names.Count) { return }
            if ($Selected.Count -or $Reuse) {
                $selection = ([SelectionPattern]$list.GetCurrentPattern([SelectionPattern]::Pattern)).Current.GetSelection()
                $actualIds = @($selection | ForEach-Object { $_.Current.AutomationId })
                $expectedIds = @($Selected | ForEach-Object { Get-RowId $pane (Join-Path $folder $_) })
                $actualNames = @($selection | ForEach-Object { $_.Current.Name })
                Trace-Observation 'selection' "expected=[$($Selected -join ', ')] actual=[$($actualNames -join ', ')] expectedIds=[$($expectedIds -join ', ')] actualIds=[$($actualIds -join ', ')]"
                if ($actualIds.Count -ne $expectedIds.Count -or @(Compare-Object $expectedIds $actualIds).Count) { return }
            }
            [pscustomobject]@{ Root = $current; Pane = $pane }
        }
    } catch {
        Assert-NoExplorer $explorerBefore
        throw
    }
    Assert-NoExplorer $explorerBefore
    if ($ToggleRegistration) {
        Confirm-RequestLog $root.Current.ProcessId $started $folder -Capture:$ExplicitExplorer
    }
    if ($Reuse) {
        [void](Wait-For 'reuse request applied to existing tab' {
            Get-IntegrationLog $root.Current.ProcessId $started | Where-Object {
                $_.category -eq 'activation' -and $_.message -like 'reuse-tab id=*' -and
                $_.message.EndsWith(" path=$folder",[StringComparison]::OrdinalIgnoreCase)
            } | Select-Object -First 1
        } 5)
    }
    $actual = Read-Address $match.Root $match.Pane
    if ($actual.TrimEnd('\') -ine $folder.TrimEnd('\')) { throw "Product: Wrong folder: expected=$folder actual=$actual" }
    Write-Step "Verified $($match.Pane): $actual; selection=$($Selected -join ', ')"
    $script:lastFolderPane = $match.Pane
}

# Registration-cycle mode operates on the normal installed profile, not --data-dir.
# Only the product's settings toggle writes registry values. Snapshots are read-only.
$folderKeys = @('Directory\shell\open\command','Directory\shell\explore\command',
    'Folder\shell\open\command','Folder\shell\explore\command',
    'CLSID\{645FF040-5081-101B-9F08-00AA002F954E}\shell\open\command')
function Get-RegistrationSnapshot {
    foreach ($scope in 'User','Effective','Machine') {
        $hive = switch ($scope) {
            User { [Microsoft.Win32.Registry]::CurrentUser }
            Effective { [Microsoft.Win32.Registry]::ClassesRoot }
            Machine { [Microsoft.Win32.Registry]::LocalMachine }
        }
        foreach ($key in @('Directory\shell') + $folderKeys) {
            $path = if ($scope -eq 'Effective') { $key } else { "Software\Classes\$key" }
            $entry = $hive.OpenSubKey($path)
            try {
                $names = if ($key -eq 'Directory\shell') { @('') } else { @('','DelegateExecute') }
                foreach ($name in $names) {
                    $present = $null -ne $entry -and $entry.GetValueNames() -contains $name
                    [pscustomobject]@{ Scope=$scope; Key=$key; Name=$name; Present=$present;
                        Kind=$(if ($present) { [int]$entry.GetValueKind($name) } else { $null });
                        Value=$(if ($present) { $entry.GetValue($name,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) } else { $null }) }
                }
            } finally { if ($entry) { $entry.Dispose() } }
        }
    }
}
function Get-ExpectedCommand([string]$Key) {
    $argument = if ($Key -eq $folderKeys[-1]) { 'shell:RecycleBinFolder' } else { '%1' }
    '"' + (Join-Path (Split-Path $script:launcherPath) 'DirTrail.FolderLauncher.exe') + '" --open "' + $argument + '"'
}
function Test-RegistrationComplete([object[]]$Snapshot) {
    foreach ($row in $Snapshot | Where-Object Scope -in 'User','Effective') {
        $expected = if ($row.Key -eq 'Directory\shell') { 'open' }
            elseif ($row.Name -eq 'DelegateExecute') { '' } else { Get-ExpectedCommand $row.Key }
        if (!$row.Present -or $row.Kind -ne 1 -or $row.Value -cne $expected) { return $false }
    }
    return $true
}
function Convert-RegistrySnapshot([object[]]$Snapshot) {
    ConvertTo-Json -InputObject @($Snapshot) -Depth 8 -Compress
}
function Save-RegistrySnapshot([string]$Name, [object[]]$Snapshot) {
    ConvertTo-Json -InputObject $Snapshot -Depth 8 | Set-Content -LiteralPath (Join-Path $evidence "$Name.json") -Encoding utf8
}
function Get-MenuState {
    $flag = Join-Path (Split-Path $script:appLogDirectory) 'shell-menu.disabled'
    if (Test-Path -LiteralPath $flag -PathType Leaf) { (Get-FileHash -LiteralPath $flag).Hash } else { 'Enabled' }
}
function Assert-MenuUnchanged {
    if ((Get-MenuState) -cne $script:initialMenu) { throw 'Product: context menu registration changed during folder setting test.' }
}
function Get-OffUserBaseline([object[]]$Snapshot, [bool]$InitiallyOn) {
    $rows = @($Snapshot | Where-Object Scope -eq 'User')
    $directory = Split-Path $script:launcherPath
    $defaultPath = Join-Path $directory 'shell-registration.json'
    $openPath = Join-Path $directory 'shell-open-backup.json'
    if ($InitiallyOn) {
        # Do not temporarily take over another file manager's saved registration.
        if (!(Test-Path -LiteralPath $defaultPath) -or !(Test-Path -LiteralPath $openPath) -or
            !(Test-Path -LiteralPath (Join-Path $directory 'recovery.bin'))) { throw 'Blocked: missing registration recovery data.' }
        $default = Get-Content -LiteralPath $defaultPath -Raw | ConvertFrom-Json
        $backup = Get-Content -LiteralPath $openPath -Raw | ConvertFrom-Json
        if (@($backup.Entries).Count -ne $folderKeys.Count) { throw 'Blocked: incomplete registration backup.' }
        foreach ($key in $folderKeys) {
            $entry = @($backup.Entries | Where-Object Key -ceq "Software\Classes\$key")
            if ($entry.Count -ne 1 -or $entry[0].Command.Present -or $entry[0].Delegate.Present -or
                (Get-ExpectedCommand $key) -cnotin @($backup.AppliedCommands)) {
                throw "Blocked: custom or incomplete saved folder registration ($key)."
            }
        }
        $rows = @($rows | ForEach-Object {
            $present = $_.Key -eq 'Directory\shell' -and $default.Present
            [pscustomobject]@{ Scope=$_.Scope; Key=$_.Key; Name=$_.Name; Present=$present;
                Kind=$(if ($present) { [int]$default.Kind } else { $null });
                Value=$(if ($present) { $default.Value } else { $null }) }
        })
    } elseif ((Test-Path -LiteralPath $defaultPath) -or (Test-Path -LiteralPath $openPath)) {
        throw 'Blocked: recovery data remains although the registration is not complete.'
    }
    foreach ($row in $rows) {
        if ($row.Key -eq 'Directory\shell') {
            if ($row.Present -and ($row.Kind -ne 1 -or $row.Value -notin '','open','none')) { throw 'Blocked: nonstandard Directory default verb.' }
        } elseif ($row.Present) { throw "Blocked: existing user folder override ($($row.Key))." }
    }
    $rows
}
function Assert-NoForeignRegistration([object[]]$Snapshot) {
    # During restoration only accept the original off values and our own writes, including partial writes.
    if ((Convert-RegistrySnapshot @($Snapshot | Where-Object Scope -eq 'Machine')) -cne (Convert-RegistrySnapshot $script:initialMachine)) {
        throw 'Blocked: machine folder registration changed during the test.'
    }
    foreach ($row in $Snapshot | Where-Object Scope -eq 'User') {
        $prior = $script:offUser | Where-Object { $_.Key -ceq $row.Key -and $_.Name -ceq $row.Name }
        if ((Convert-RegistrySnapshot @($row)) -ceq (Convert-RegistrySnapshot @($prior))) { continue }
        if (!$row.Present) { continue }
        $expected = if ($row.Key -eq 'Directory\shell') { 'open' }
            elseif ($row.Name -eq 'DelegateExecute') { '' } else { Get-ExpectedCommand $row.Key }
        if ($row.Kind -ne 1 -or $row.Value -cne $expected) { throw "Blocked: foreign registration detected ($($row.Key), $($row.Name)); not overwriting." }
    }
}
function Test-RegistrationOff([object[]]$Snapshot) {
    if ((Convert-RegistrySnapshot @($Snapshot | Where-Object Scope -eq 'User')) -cne (Convert-RegistrySnapshot $script:offUser)) { return $false }
    $effectiveDefault = $Snapshot | Where-Object { $_.Scope -eq 'Effective' -and $_.Key -eq 'Directory\shell' }
    if ($effectiveDefault.Present -and $effectiveDefault.Value -notin '','open','none') { return $false }
    foreach ($row in $Snapshot | Where-Object { $_.Scope -eq 'Effective' -and $_.Key -ne 'Directory\shell' }) {
        $machine = $Snapshot | Where-Object { $_.Scope -eq 'Machine' -and $_.Key -ceq $row.Key -and $_.Name -ceq $row.Name }
        if ($row.Present -ne $machine.Present -or $row.Kind -ne $machine.Kind -or $row.Value -cne $machine.Value) { return $false }
    }
    return $true
}
function Get-IntegrationLog([int]$ProcessId, [DateTimeOffset]$Since) {
    foreach ($file in Get-ChildItem -LiteralPath $script:appLogDirectory -File -Filter "DirTrail-*-p$ProcessId-*.log*" -ErrorAction SilentlyContinue |
        Where-Object LastWriteTime -ge $Since.LocalDateTime) {
        foreach ($line in Select-String -LiteralPath $file.FullName -Pattern '"category":"(activation|explorer-takeover)"') {
            try { $record = $line.Line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
            if ([DateTimeOffset]$record.time -ge $Since -and $record.pid -eq $ProcessId) { $record }
        }
    }
}
function Confirm-RequestLog([int]$ProcessId, [DateTimeOffset]$Since, [string]$Path, [switch]$Capture) {
    $proof = Wait-For "request log for $Path (capture=$Capture)" {
        $records = @(Get-IntegrationLog $ProcessId $Since)
        if (!$Capture) {
            $activation = $records | Where-Object { $_.category -eq 'activation' -and $_.message -like 'open-tab id=*' -and
                $_.message.EndsWith(" path=$Path update=False",[StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if (!$activation) { return }
            if ($records | Where-Object { $_.category -eq 'explorer-takeover' -and $_.message.EndsWith("path=$Path selection=0",[StringComparison]::OrdinalIgnoreCase) }) {
                throw "Product: expected direct shell activation, not Explorer capture ($Path)."
            }
            if ($Path -eq '--recycle') {
                # The launcher sends --recycle without a request ID; capture requests use a GUID.
                if ($activation.message -like 'open-tab id= pane=*') { return $activation }
            } elseif ($activation.message -match '^open-tab id=([0-9a-fA-F-]+) ') {
                $id = [regex]::Escape($Matches[1])
                if (Test-Path -LiteralPath $script:launcherPath -PathType Leaf) {
                    if (Select-String -LiteralPath $script:launcherPath -Pattern "^request=\{?$id\}? shell-registration=" -Quiet) { return $activation }
                }
            }
        } else {
            foreach ($record in $records | Where-Object { $_.category -eq 'explorer-takeover' -and
                $_.message.EndsWith("path=$Path selection=0",[StringComparison]::OrdinalIgnoreCase) }) {
                if ($record.message -notmatch '^id=([\w-]+) (?:launcher=|hwnd=)') { continue }
                $id = $Matches[1]
                $end = if ($record.message.Contains('early terminated accepted=True')) { 'early committed' }
                    elseif ($record.message.Contains('snapshot path=')) { 'closed' } else { continue }
                if ($records | Where-Object { $_.category -eq 'explorer-takeover' -and $_.message -like "id=$id * $end" }) { return $record }
            }
        }
    } 8
    Write-Step "Request evidence: $($proof.message)"
}
function Get-SettingsWindow([int]$ProcessId) {
    [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
        [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$ProcessId)) |
        Where-Object {$_.Current.Name -in 'DirTrail — Settings','DirTrail — 設定'}
}
function Open-IntegrationSettings([AutomationElement]$Root, [int]$ProcessId) {
    $settings = @(Get-SettingsWindow $processId)
    if ($settings.Count -gt 1) { throw 'Blocked: ambiguous settings window.' }
    if (!$settings.Count) {
        if (!$Root) { throw 'Blocked: no main window for opening settings.' }
        $condition = [AndCondition]::new(
            [OrCondition]::new([PropertyCondition]::new([AutomationElement]::NameProperty,'Settings'),
                [PropertyCondition]::new([AutomationElement]::NameProperty,'設定')),
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button),
            [PropertyCondition]::new([AutomationElement]::IsOffscreenProperty,$false))
        $entry = $Root.FindFirst([TreeScope]::Descendants,$condition)
        if (!$entry) {
            $more = Find-Control $Root 'MoreButton'
            if (!$more) { throw 'Blocked: missing Settings command and overflow.' }
            ([InvokePattern]$more.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
            $entry = Wait-For 'Settings overflow entry' {
                foreach ($window in [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
                    [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$processId))) {
                    $button = $window.FindFirst([TreeScope]::Descendants,$condition)
                    if ($button) { return $button }
                }
            } 5
        }
        ([InvokePattern]$entry.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
        $settings = @(Wait-For 'settings window' { Get-SettingsWindow $processId } 5)
    }
    if ($settings.Count -ne 1) { throw 'Blocked: no unique settings window.' }
    $category = Find-Control $settings[0] 'Settings.Category.WindowsIntegration'
    if (!$category) { throw 'Product: missing Windows integration category.' }
    ([SelectionItemPattern]$category.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
    $settings[0]
}
function Close-IntegrationSettings {
    $settings = @(Get-SettingsWindow $script:cycleProcessId)
    if ($settings.Count -gt 1) { throw 'Blocked: ambiguous settings window during cleanup.' }
    if ($settings.Count -eq 1) {
        ([WindowPattern]$settings[0].GetCurrentPattern([WindowPattern]::Pattern)).Close()
        [void](Wait-For 'settings closed' { !(@(Get-SettingsWindow $script:cycleProcessId).Count) } 5)
    }
}
function Set-RealFolderRegistration([bool]$Enabled, [switch]$KeepSettingsOpen) {
    Set-Stage 'RegistrationToggle' "enabled=$Enabled"
    Assert-NoForeignRegistration @(Get-RegistrationSnapshot)
    # On a failed toggle the settings window may still be open; reuse it for restoration.
    $root = $null
    if (!(@(Get-SettingsWindow $script:cycleProcessId).Count)) {
        $root = Ensure-DirTrail
        if ($root.Current.ProcessId -ne $script:cycleProcessId) { throw 'Blocked: app process changed during registration cycle.' }
    }
    $settings = Open-IntegrationSettings $root $script:cycleProcessId
    $toggle = Wait-For 'folder registration toggle ready' {
        $element = Find-Control $settings 'Settings.Page.WindowsIntegration.FirstControl'
        if ($element -and $element.Current.IsEnabled -and !$element.Current.IsOffscreen) { $element }
    } 5
    # An isolated profile has a different label and only changes local preferences.
    if ($toggle.Current.Name -notlike 'Open folders in DirTrail*' -and $toggle.Current.Name -notlike 'フォルダーをDirTrailで開く*') { throw "Blocked: unexpected registration control: $($toggle.Current.Name)" }
    $pattern = [TogglePattern]$toggle.GetCurrentPattern([TogglePattern]::Pattern)
    $started = [DateTimeOffset]::Now
    $changed = ($pattern.Current.ToggleState -eq [ToggleState]::On) -ne $Enabled
    if ($changed) { $script:cycleTouched = $true; $pattern.Toggle() }
    [void](Wait-For "Windows registration enabled=$Enabled" {
        if (!$toggle.Current.IsEnabled -or (($pattern.Current.ToggleState -eq [ToggleState]::On) -ne $Enabled)) { return }
        $snapshot = @(Get-RegistrationSnapshot)
        if ($Enabled) { Test-RegistrationComplete $snapshot } else { Test-RegistrationOff $snapshot }
    } 10)
    if ($changed) {
        [void](Wait-For "both capture hooks enabled=$Enabled" {
            $messages = @(Get-IntegrationLog $script:cycleProcessId $started | Where-Object category -eq 'explorer-takeover' | ForEach-Object message)
            if ($Enabled) { (@($messages | Where-Object {$_ -like 'enabled baseline=*'}).Count -gt 0) -and 'early enabled' -in $messages }
            else { 'disabled' -in $messages -and 'early disabled' -in $messages }
        } 5)
    }
    Assert-MenuUnchanged
    Write-Step "Verified registration and setting enabled=$Enabled changed=$changed"
    if (!$KeepSettingsOpen) {
        Set-Stage 'CloseSettings' "enabled=$Enabled"
        Close-IntegrationSettings
    }
}

function Test-RecycleRegistration([switch]$Reuse) {
    Set-Stage 'RecycleBinDirect'
    Assert-Registration @($folderKeys[-1]) ' --open "shell:RecycleBinFolder"'
    $root = Ensure-DirTrail
    if ($Reuse) { Select-AlternateIntegrationTab $root $script:lastRecyclePane @('Recycle Bin','ごみ箱') }
    $before = @(Get-Panes $root)
    Trace-Tabs $before 'recycle-tabs-before'
    $explorerBefore = @(Get-ExplorerWindows)
    $started = [DateTimeOffset]::Now
    Set-Stage 'RecycleBinRequest'
    [void][ShellIntegrationNative]::OpenFolder('shell:RecycleBinFolder')
    $activation = Wait-For 'Recycle Bin direct request pane' {
        Get-IntegrationLog $root.Current.ProcessId $started | Where-Object {
            $_.category -eq 'activation' -and $_.message -match '^open-tab id= pane=(LeftPane|RightPane) path=--recycle update=False$'
        } | Select-Object -First 1
    } 8
    $pane = if ($activation.message -match 'pane=LeftPane ') { 'Pane.Left' } else { 'Pane.Right' }
    if ($Reuse -and $pane -ne $script:lastRecyclePane) { throw 'Recycle Bin reuse targeted the wrong pane.' }
    $old = @($before | Where-Object Id -eq $pane)
    if ($old.Count -ne 1) { throw 'Recycle Bin request targeted a pane not present before the request.' }
    $delta = if (@($old[0].Names | Where-Object { $_ -in 'Recycle Bin','ごみ箱' }).Count) { 0 } else { 1 }
    if ($Reuse -and $delta -ne 0) { throw 'Missing existing Recycle Bin before reuse.' }
    Set-Stage 'VerifyRecycleTab' "pane=$pane delta=$delta"
    [void](Wait-For 'Recycle Bin tab loaded or reused' {
        $current = Get-UniqueWindow
        if (!$current) { Trace-Observation 'recycle-window' 'No unique installed window'; return }
        Trace-Observation 'recycle-window' "PID=$($current.Current.ProcessId) HWND=$($current.Current.NativeWindowHandle)"
        $panes = @(Get-Panes $current)
        Trace-Tabs $panes 'recycle-tabs-after'
        $countsMatch = $true
        foreach ($previous in $before) {
            $now = @($panes | Where-Object Id -eq $previous.Id)
            $expected = $previous.Count + $(if ($previous.Id -eq $pane) { $delta } else { 0 })
            Trace-Observation "recycle-count-$($previous.Id)" "expected=$expected actual=$($now.Count -eq 1 ? $now[0].Count : 'missing or ambiguous')"
            if ($now.Count -ne 1 -or $now[0].Count -ne $expected) { $countsMatch = $false }
        }
        $tabs = Find-Control $current "$pane.PaneTabs"
        $status = Find-Control $current "$pane.PaneStatus"
        $crumb = Find-Control $current "$pane.AddressCrumbs"
        $statusName = if ($status) { $status.Current.Name } else { '<missing>' }
        $statusReady = $status -and $statusName -match '^\d[\d,\.\s]*(/\s*\d[\d,\.\s]*)?( items| 項目)$'
        Trace-Observation 'recycle-controls' "tabs=$([bool]$tabs) status=$([bool]$status) crumb=$([bool]$crumb) statusName=[$statusName] statusReady=$statusReady"
        if (!$tabs -or !$crumb) { return }
        $names = @($crumb.Current.Name) + @($crumb.FindAll([TreeScope]::Descendants,[Condition]::TrueCondition) | ForEach-Object {$_.Current.Name})
        Trace-Observation 'recycle-crumb' "names=[$($names -join ' | ')]"
        $recycleTabs = @()
        $selectedWithCrumb = $false
        foreach ($tab in $tabs.FindAll([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::TabItem))) {
            if ($tab.Current.Name -notin 'Recycle Bin','ごみ箱') { continue }
            $selection = $null
            $hasPattern = $tab.TryGetCurrentPattern([SelectionItemPattern]::Pattern,[ref]$selection)
            $isSelected = $hasPattern -and $selection.Current.IsSelected
            $crumbMatches = $names -contains $tab.Current.Name
            $recycleTabs += "name=[$($tab.Current.Name)] selected=$isSelected selectionPattern=$hasPattern offscreen=$($tab.Current.IsOffscreen) crumbMatches=$crumbMatches"
            if ($isSelected -and $crumbMatches) { $selectedWithCrumb = $true }
        }
        Trace-Observation 'recycle-selection' "count=$($recycleTabs.Count) $($recycleTabs -join ' | ')"
        if ($countsMatch -and $statusReady -and $selectedWithCrumb) { return $pane }
    } 8)
    if ($delta -eq 0) {
        [void](Wait-For 'Recycle Bin existing tab reuse logged' {
            Get-IntegrationLog $root.Current.ProcessId $started | Where-Object {
                $_.category -eq 'activation' -and $_.message -like 'reuse-tab id=* path=--recycle'
            } | Select-Object -First 1
        } 5)
    }
    Confirm-RequestLog $root.Current.ProcessId $started '--recycle'
    Assert-NoExplorer $explorerBefore
    $script:lastRecyclePane = $pane
}
function Get-ExplorerFixtureHandles([string]$Path) {
    $shell = New-Object -ComObject Shell.Application
    $windows = $null
    try {
        $windows = $shell.Windows()
        foreach ($browser in $windows) {
            try { if ($browser.FullName -match '[\\/]explorer\.exe$' -and $browser.Document.Folder.Self.Path -ieq $Path) { [IntPtr][long]$browser.HWND } }
            catch { }
            finally { if ($browser -and [Runtime.InteropServices.Marshal]::IsComObject($browser)) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($browser) } }
        }
    } finally {
        if ($windows) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($windows) }
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}
function Test-RegistrationDisabled {
    Set-Stage 'DisabledShellRequest'
    $folder = Join-Path $runRoot 'disabled-folder'
    [void][IO.Directory]::CreateDirectory($folder)
    $before = @(Get-ExplorerWindows)
    $root = Ensure-DirTrail
    $count = Get-TabCount $root
    try {
        [void][ShellIntegrationNative]::OpenFolder($folder)
        $handle = Wait-For 'new Explorer window with disabled setting' {
            $handles = @(Get-ExplorerFixtureHandles $folder)
            if ($handles | Where-Object { $_.ToInt64() -in @($before.Handle) }) { throw 'Blocked: Explorer reused an existing window; a new window is needed for this test.' }
            $handles | Where-Object { [ShellIntegrationNative]::IsWindowVisible($_) } | Select-Object -First 1
        } 8
        # Longer than the production capture deadline; prove the window is not intercepted.
        Start-Sleep -Milliseconds 5500
        if (!$handle -or ![ShellIntegrationNative]::IsWindowVisible($handle) -or $handle -notin @(Get-ExplorerFixtureHandles $folder) -or
            (Get-TabCount (Get-UniqueWindow)) -ne $count) { throw 'Product: disabled registration did not preserve Explorer and the DirTrail tab count.' }
        Write-Step "Verified disabled Explorer HWND=$handle"
    } finally {
        $explorer = @(Get-ExplorerWindows)
        foreach ($current in @(Get-ExplorerFixtureHandles $folder)) {
            if ($current.ToInt64() -notin @($before.Handle) -and $current.ToInt64() -in @($explorer.Handle)) {
                [void][ShellIntegrationNative]::CloseWindow($current)
            }
        }
    }
}

function Test-RegistrationCycle {
    Set-Stage 'RegistrationPreflight'
    $initial = @(Get-RegistrationSnapshot)
    Save-RegistrySnapshot 'registration-initial' $initial
    $script:initialMachine = @($initial | Where-Object Scope -eq 'Machine')
    $initiallyOn = Test-RegistrationComplete $initial
    $script:initialMenu = Get-MenuState
    $script:offUser = @(Get-OffUserBaseline $initial $initiallyOn)
    foreach ($row in $initial | Where-Object { $_.Scope -eq 'Machine' -and $_.Key -ne 'Directory\shell' -and $_.Name -eq '' -and $_.Present -and $_.Value }) {
        if ($row.Value -notmatch '(?i)(^|[\\"])explorer\.exe(?:[" ]|$)') { throw "Blocked: non-Explorer machine folder command ($($row.Key))." }
    }
    if (!$initiallyOn -and !(Test-RegistrationOff $initial)) { throw 'Blocked: incompatible effective folder registration.' }
    $root = Ensure-DirTrail
    $script:cycleProcessId = $root.Current.ProcessId
    if (@(Get-SettingsWindow $script:cycleProcessId).Count) { throw 'Blocked: close existing DirTrail settings before running the cycle.' }
    $report.InitialRegistration = if ($initiallyOn) { 'On' } else { 'Off' }
    $report.Restoration = 'Pending'
    $report.SettingsCleanup = 'Pending'
    $script:cycleTouched = $false
    $failedStage = $null
    Write-Report
    try {
        if ($initiallyOn) { Set-RealFolderRegistration $false }
        $off = @(Get-RegistrationSnapshot)
        if (!(Test-RegistrationOff $off)) { throw 'Product: initial OFF did not restore the expected values.' }
        Save-RegistrySnapshot 'registration-off-baseline' $off
        Set-RealFolderRegistration $true
        Save-RegistrySnapshot 'registration-enabled' @(Get-RegistrationSnapshot)
        Test-FolderRequest 'registered-folder' @()
        Test-FolderRequest 'registered-folder' @() -Reuse -KeepActive
        Test-RecycleRegistration
        Test-RecycleRegistration -Reuse
        Test-FolderRequest 'captured-folder' @() -ExplicitExplorer
        Test-FolderRequest 'captured-folder' @() -ExplicitExplorer -Reuse
        Set-RealFolderRegistration $false
        $afterOff = @(Get-RegistrationSnapshot)
        Save-RegistrySnapshot 'registration-disabled' $afterOff
        if ((Convert-RegistrySnapshot $afterOff) -cne (Convert-RegistrySnapshot $off)) { throw 'Product: OFF registry values differ from the baseline.' }
        Test-RegistrationDisabled
        Set-RealFolderRegistration $true
        Save-RegistrySnapshot 'registration-reenabled' @(Get-RegistrationSnapshot)
    } catch {
        $failedStage = $script:stage
        Write-Step "Registration cycle failed: $($_.Exception.Message)"
        throw
    } finally {
        Set-Stage 'RestoreInitialRegistration'
        # Restoration actions, actual registry verification and settings-window cleanup
        # are independent. A UIA close failure must not hide a successful restoration.
        try {
            $current = @(Get-RegistrationSnapshot)
            Assert-NoForeignRegistration $current
            if ($script:cycleTouched) {
                $alreadyRestored = (Convert-RegistrySnapshot $current) -ceq (Convert-RegistrySnapshot $initial)
                # If settings is still open, wait for a possible in-flight change before verifying.
                if (!$alreadyRestored -or @(Get-SettingsWindow $script:cycleProcessId).Count) {
                    # Re-enable a partial registration only via OFF first, never by overwriting a foreign handler.
                    if ($initiallyOn -and !(Test-RegistrationComplete $current) -and !(Test-RegistrationOff $current)) {
                        Set-RealFolderRegistration $false -KeepSettingsOpen
                    }
                    Set-RealFolderRegistration $initiallyOn -KeepSettingsOpen
                }
            }
        } catch {
            $report.RestorationActionError = $_.Exception.Message
            Write-Step "Registration restoration action failed: $($report.RestorationActionError)"
        }
        Set-Stage 'VerifyInitialRegistration'
        try {
            $restored = @(Get-RegistrationSnapshot)
            Save-RegistrySnapshot 'registration-final' $restored
            if ((Convert-RegistrySnapshot $restored) -cne (Convert-RegistrySnapshot $initial)) { throw 'Product: final registration values differ from the initial snapshot.' }
            if ((Convert-RegistrySnapshot @(Get-OffUserBaseline $restored $initiallyOn)) -cne (Convert-RegistrySnapshot $script:offUser)) {
                throw 'Product: final recovery baseline differs from the initial baseline.'
            }
            Assert-MenuUnchanged
            $report.Restoration = 'Pass'
            Write-Step 'Initial registry values and recovery backup verified.'
        } catch {
            $report.Restoration = 'Failed'
            $report.RestorationError = $_.Exception.Message
            Write-Step "Registration restoration verification failed: $($report.RestorationError)"
        }
        Set-Stage 'CloseSettingsAfterRestoration'
        try {
            Close-IntegrationSettings
            $report.SettingsCleanup = 'Pass'
        } catch {
            $report.SettingsCleanup = 'Failed'
            $report.SettingsCleanupError = $_.Exception.Message
            Write-Step "Settings cleanup failed: $($report.SettingsCleanupError)"
        }
        Write-Report
        if ($failedStage) {
            # Preserve the original failure; the separate report fields retain any restoration errors.
            $script:stage = $failedStage
        } elseif ($report.Restoration -ne 'Pass') {
            Set-Stage 'VerifyInitialRegistration'
            throw "Registration restoration failed; check the saved evidence and current setting: $($report.RestorationError)"
        } elseif ($report.RestorationActionError) {
            Set-Stage 'RestoreInitialRegistration'
            throw "Registration restoration action failed: $($report.RestorationActionError)"
        } elseif ($report.SettingsCleanup -ne 'Pass') {
            throw "Settings cleanup failed: $($report.SettingsCleanupError)"
        }
    }
}
function Collect-LogEvidence {
    # Read only the recent, relevant records instead of copying the user's full logs.
    $info = [ordered]@{ Started = $script:runStarted.ToString('o'); Collected = [DateTimeOffset]::Now.ToString('o')
        App = $null; Launcher = $null; Errors = @() }
    if ($script:appLogDirectory) {
        try {
            $files = @(Get-ChildItem -LiteralPath $script:appLogDirectory -Filter 'DirTrail-*.log*' -File |
                Where-Object LastWriteTimeUtc -ge $script:runStarted.UtcDateTime |
                Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 8)
            $records = [Collections.Generic.List[object]]::new()
            foreach ($file in $files) {
                foreach ($line in @(Get-Content -LiteralPath $file.FullName -Tail 6000)) {
                    if ($line -notmatch '"category"\s*:\s*"(activation|shell-registration|explorer-takeover|directory-read|navigation|tab[^"]*)"') { continue }
                    try {
                        $record = $line | ConvertFrom-Json -ErrorAction Stop
                        $when = [DateTimeOffset]$record.time
                        if ($when -lt $script:runStarted) { continue }
                        $records.Add([pscustomobject]@{ Source = $file.Name; Record = $record; When = $when })
                    } catch { continue }
                }
            }
            $out = Join-Path $evidence 'app-activation.jsonl'
            # Retain a bounded chronological sample, newest records first for the limit.
            $chosen = @($records | Sort-Object When -Descending | Select-Object -First 2000 | Sort-Object When)
            [IO.File]::WriteAllLines($out, [string[]]@($chosen | ForEach-Object { $_ | ConvertTo-Json -Depth 12 -Compress }))
            $info.App = [ordered]@{ File = $out; SourceFiles = @($files.Name); Records = $chosen.Count
                MatchingInSample = $records.Count; Limits = '8 recent files; tail 6000 lines per file; 2000 matching records' }
            Write-Step "app evidence=$out records=$($chosen.Count)"
        } catch {
            $info.Errors += "Application log collection: $($_.Exception.Message)"
        }
    }
    if ($null -ne $script:launcherStartLength) {
        try {
            if ([IO.File]::Exists($script:launcherPath)) {
                $stream = [IO.File]::Open($script:launcherPath, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                    ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                try {
                    $length = $stream.Length
                    $reset = $length -lt $script:launcherStartLength
                    $offset = if ($reset) { 0L } else { [long]$script:launcherStartLength }
                    $offset = [Math]::Max($offset, $length - 131072L)
                    [void]$stream.Seek($offset, [IO.SeekOrigin]::Begin)
                    $bytes = [byte[]]::new([int]($length - $offset))
                    $read = 0
                    while ($read -lt $bytes.Length) {
                        $n = $stream.Read($bytes, $read, $bytes.Length - $read)
                        if (!$n) { break }
                        $read += $n
                    }
                    $out = Join-Path $evidence 'launcher-new.log'
                    [IO.File]::WriteAllText($out, [Text.Encoding]::UTF8.GetString($bytes, 0, $read))
                    $info.Launcher = [ordered]@{ File = $out; Bytes = $read; StartOffset = $offset; EndOffset = $offset + $read
                        FileShortened = $reset; LimitBytes = 131072 }
                    Write-Step "launcher evidence=$out appended-bytes=$read start-offset=$offset"
                } finally { $stream.Dispose() }
            } else {
                $info.Launcher = [ordered]@{ Note = 'Launcher log not present at collection time' }
            }
        } catch {
            $info.Errors += "Launcher log collection: $($_.Exception.Message)"
        }
    }
    foreach ($message in $info.Errors) { Write-Step "evidence warning: $message" }
    $report.LogEvidence = $info
}

try {
    Write-Report
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    # UI Automation verifies the result. Only Escape and Shell API calls require native input.
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class ShellIntegrationNative
{
    [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct Mouse { public int x, y; public uint data, flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public Keyboard keyboard; [FieldOffset(0)] public Mouse mouse; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint type; public InputUnion data; }
    [DllImport("user32.dll", SetLastError=true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    public static bool CloseWindow(IntPtr hwnd) => PostMessageW(hwnd,0x0010,IntPtr.Zero,IntPtr.Zero);
    [DllImport("shell32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr ShellExecuteW(IntPtr hwnd, string verb, string file, string args, string directory, int show);
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] static extern IntPtr ILFindLastID(IntPtr pidl);
    [DllImport("shell32.dll")] static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr[] children, uint flags);
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivation { void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string args, uint options, out int pid); }
    static Input Key(ushort vk, bool up) => new Input { type=1, data=new InputUnion { keyboard=new Keyboard { vk=vk, flags=up ? 2u : 0u } } };
    static void Send(Input[] inputs) {
        uint sent=SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length) {
            int error=Marshal.GetLastWin32Error();
            // Do not leave synthetic modifier keys held after partial delivery.
            var release=new[]{Key(0x1B,true)};
            SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
            throw new Win32Exception(error, "SendInput incomplete (possibly UIPI): "+sent+"/"+inputs.Length);
        }
    }
    public static void Escape() => Send(new[]{Key(0x1B,false),Key(0x1B,true)});
    public static long OpenFolder(string path) {
        var rc=ShellExecuteW(IntPtr.Zero,"open",path,null,null,1).ToInt64();
        if(rc<=32) throw new InvalidOperationException("ShellExecute failed: "+rc);
        return rc;
    }
    public static int Reveal(string folder,string[] paths) {
        IntPtr parent=IntPtr.Zero;
        IntPtr[] absolute=new IntPtr[paths.Length], children=new IntPtr[paths.Length];
        try {
            uint attrs;
            Marshal.ThrowExceptionForHR(SHParseDisplayName(folder,IntPtr.Zero,out parent,0,out attrs));
            for(int i=0;i<paths.Length;i++) {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(paths[i],IntPtr.Zero,out absolute[i],0,out attrs));
                children[i]=ILFindLastID(absolute[i]);
            }
            int hr=SHOpenFolderAndSelectItems(parent,(uint)children.Length,children,0);
            Marshal.ThrowExceptionForHR(hr);
            return hr;
        } finally {
            foreach(var p in absolute) if(p!=IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            if(parent!=IntPtr.Zero) Marshal.FreeCoTaskMem(parent);
        }
    }
    public static void Launch(string appId) {
        var manager=(IActivation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"),true));
        try { int pid; manager.ActivateApplication(appId,"",0,out pid); }
        finally { Marshal.ReleaseComObject(manager); }
    }
}
'@
    try { $packages = @(Get-AppxPackage -PackageTypeFilter Main | Where-Object Name -in 'DirTrail','shiva9ro.DirTrail','DirTrail.Validation') }
    catch { throw "Blocked: installed package enumeration failed: $($_.Exception.Message)" }
    if ($packages.Count -ne 1) { throw "Blocked: expected one installed DirTrail package; found $($packages.Count)." }
    $package = $packages[0]
    $script:installedExe = Join-Path $package.InstallLocation 'DirTrail.exe'
    $script:appId = "$($package.PackageFamilyName)!App"
    $script:appLogDirectory = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState\Logs"
    $launcherFile = Get-Item -LiteralPath $script:launcherPath -ErrorAction SilentlyContinue
    if ($launcherFile) { $script:launcherStartLength = $launcherFile.Length }
    else { $script:launcherStartLength = 0L }
    $report.Package = $package.PackageFullName
    Write-Step "Package=$($report.Package)"
    if ($ToggleRegistration) {
        Invoke-Case 'RegistrationCycle' { Test-RegistrationCycle }
        $expectedCases = 1
    } elseif ($RecycleTest) {
        Invoke-Case 'RecycleBinDirect' { Test-RecycleRegistration }
        $expectedCases = 1
    } elseif ($RevealTest) {
        $expectedCases = 1
        switch ($RevealTest) {
            'Single' { Invoke-Case 'RevealSingle' { Test-FolderRequest 'single-selection' @('alpha.txt') } }
            'Multiple' { Invoke-Case 'RevealMultiple' { Test-FolderRequest 'multiple-selection' @('alpha.txt','beta.txt') } }
            'Reuse' {
                $expectedCases = 2
                Invoke-Case 'RevealSingle' { Test-FolderRequest 'multiple-selection' @('alpha.txt') }
                if ($caseResults[0].Result -eq 'Pass') {
                    Invoke-Case 'ReuseWithSelection' { Test-FolderRequest 'multiple-selection' @('decoy.txt') -Reuse -KeepActive }
                }
            }
        }
    } else {
        Invoke-Case 'FolderOpen' { Test-FolderRequest 'local-folder' @() }
        Invoke-Case 'RevealSingle' { Test-FolderRequest 'single-selection' @('alpha.txt') }
        Invoke-Case 'RevealMultiple' { Test-FolderRequest 'multiple-selection' @('alpha.txt','beta.txt') }
        Invoke-Case 'ReuseWithSelection' { Test-FolderRequest 'multiple-selection' @('decoy.txt') -Reuse }
        Invoke-Case 'ReuseWithoutSelection' { Test-FolderRequest 'multiple-selection' @() -Reuse }
        $expectedCases = 5
    }
    $caseResults | Format-Table Name, Result, DurationMs, Detail -Wrap
    if (@($caseResults | Where-Object Result -ne 'Pass').Count -eq 0 -and $caseResults.Count -eq $expectedCases) {
        $report.Result = $report.Operation = $report.Verification = 'Pass'
    } elseif (@($caseResults | Where-Object Result -in 'Fail','TestError').Count) {
        $report.Result = $report.Operation = $report.Verification = 'Fail'
    } else {
        $report.Result = 'Blocked'
    }
} catch {
    $report.Error = $_.Exception.Message
    $report.PreflightErrorDetail = Get-ErrorDetail $_
    Write-Step "Preflight/test error: $($report.Error)"
} finally {
    Collect-LogEvidence
    Write-Report
    Write-Host "Evidence: $evidence"
}
if ($report.Result -ne 'Pass') { exit 1 }
