using namespace System.Windows.Automation

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ExplorerTakeoverTestNative {
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
}
"@

function Set-ExplorerTakeoverIntegration([bool]$Enabled) {
    [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
    $condition=[AndCondition]::new(
        [OrCondition]::new([PropertyCondition]::new([AutomationElement]::NameProperty,'Settings'),
            [PropertyCondition]::new([AutomationElement]::NameProperty,'設定')),
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button),
        [PropertyCondition]::new([AutomationElement]::IsOffscreenProperty,$false))
    $entry=Wait-Step 'Settings command or overflow visible' {
        $direct=$window.FindFirst([TreeScope]::Descendants,$condition)
        if($direct){return $direct}
        Get-Control 'MoreButton'
    } -TimeoutSeconds 5
    if($entry.Current.AutomationId -eq 'MoreButton'){
        Invoke-GuiButton 'MoreButton'
        $entry=Wait-Step 'Settings overflow entry' {
            foreach($root in [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
                [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId))){
                $button=$root.FindFirst([TreeScope]::Descendants,$condition)
                if($button){return $button}
            }
        } -TimeoutSeconds 5
    }
    ([InvokePattern]$entry.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
    $settings=Wait-Step 'Settings window opened' {
        [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
            [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId)) |
            Where-Object {$_.Current.Name -in 'DirTrail — Settings','DirTrail — 設定'}
    } -TimeoutSeconds 5
    try {
        [void](Invoke-WinAppWindow @('invoke','Settings.Category.WindowsIntegration','--action','select') $settings)
        $toggle=Wait-Step 'Explorer takeover integration toggle' {
            $settings.FindFirst([TreeScope]::Descendants,
                [PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'Settings.Page.WindowsIntegration.FirstControl'))
        } -TimeoutSeconds 5
        $pattern=[TogglePattern]$toggle.GetCurrentPattern([TogglePattern]::Pattern)
        if(($pattern.Current.ToggleState -eq [ToggleState]::On) -ne $Enabled){$pattern.Toggle()}
        [void](Wait-Step "ExplorerTakeoverEnabled saved=$Enabled" {
            $saved=Read-SettingsFile (Join-Path $profileDirectory 'settings.json')
            $null -ne $saved.ExplorerTakeoverEnabled -and $saved.ExplorerTakeoverEnabled -eq $Enabled
        } -TimeoutSeconds 5)
    } finally {
        ([WindowPattern]$settings.GetCurrentPattern([WindowPattern]::Pattern)).Close()
    }
    [void](Wait-Step 'Settings closed' {
        !(@([AutomationElement]::RootElement.FindAll([TreeScope]::Children,
            [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId)) |
            Where-Object {$_.Current.Name -in 'DirTrail — Settings','DirTrail — 設定'}).Count)
    } -TimeoutSeconds 5)
}

# Read actual Shell window locations; never close an Explorer by title or PID alone.
function Get-ExplorerFixtureWindows([string]$Path) {
    $shell=New-Object -ComObject Shell.Application
    $windows=$null
    try {
        $windows=$shell.Windows()
        foreach($browser in $windows) {
            try {
                $actual=$browser.Document.Folder.Self.Path
                if($actual -eq $Path){[IntPtr][long]$browser.HWND}
            } catch { }
            finally { if($browser -and [Runtime.InteropServices.Marshal]::IsComObject($browser)){[void][Runtime.InteropServices.Marshal]::ReleaseComObject($browser)} }
        }
    } finally {
        if($windows){[void][Runtime.InteropServices.Marshal]::ReleaseComObject($windows)}
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}
function Start-ExplorerFixture([string]$Path,[switch]$SelectFile) {
    $argument=if($SelectFile){'/select,"'+$Path+'"'}else{'/n,"'+$Path+'"'}
    Write-Step "Explorer launch $argument"
    Start-Process -FilePath "$env:WINDIR\explorer.exe" -ArgumentList $argument
}
function Get-TakeoverMessages {
    foreach($file in Get-ChildItem -LiteralPath (Join-Path $profileDirectory 'Logs') -Filter 'DirTrail-*.log*' -File -ErrorAction SilentlyContinue){
        foreach($line in Get-Content -LiteralPath $file.FullName -ErrorAction SilentlyContinue){
            try{$record=$line|ConvertFrom-Json -ErrorAction Stop}catch{continue}
            if($record.category -eq 'explorer-takeover' -and $record.pid -eq $appProcessId){$record.message}
        }
    }
}
function Get-TakeoverTabCount {
    @(Get-PaneTabItems 'Pane.Left').Count + @(Get-PaneTabItems 'Pane.Right').Count
}
function Confirm-ExplorerTransfer([string]$Path,[string]$Name,[bool]$Selected,[int]$Tabs) {
    $proof=Wait-Step "Explorer intercepted or closed after transfer of $Path" {
        $messages=@(Get-TakeoverMessages)
        $snapshot=$messages | Where-Object { $_.EndsWith("snapshot path=$Path selection=$(if($Selected){1}else{0})") } | Select-Object -Last 1
        if($snapshot -match '^id=([\w-]+) hwnd=0x([0-9A-F]+) '){
            $id=$Matches[1];$handle=[IntPtr][Convert]::ToInt64($Matches[2],16)
            if($snapshot -notmatch " selection=$(if($Selected){1}else{0})$"){throw "Unexpected Explorer selection: $snapshot"}
            if(($messages|Where-Object { $_ -like "id=$id * closed" }) -and
                ![ExplorerTakeoverTestNative]::IsWindow($handle)){return @{Id=$id;Handle=$handle.ToInt64();Snapshot=$snapshot;Mode='Late'}}
        }
        $early=$messages | Where-Object { $_.Contains('early terminated accepted=True') -and $_.EndsWith("path=$Path selection=$(if($Selected){1}else{0})") } | Select-Object -Last 1
        if($early -match '^id=([\w-]+) launcher=(\d+) '){
            $id=$Matches[1];$launcherPid=[int]$Matches[2]
            if(($messages|Where-Object { $_ -like "id=$id * early committed" }) -and
                !(@(Get-ExplorerFixtureWindows $Path).Count)){
                return @{Id=$id;LauncherPid=$launcherPid;Snapshot=$early;Mode='Early'}
            }
        }
    } -TimeoutSeconds 8
    $pane=Wait-Step "Transferred folder and row displayed: $Name" {
        if((Get-TakeoverTabCount) -ne $Tabs){return}
        foreach($paneId in 'Pane.Left','Pane.Right'){
            $list=Get-Control "$paneId.FileList"
            if(!$list){continue}
            $rows=@(Get-Rows $Name $list)
            if($rows.Count -ne 1){continue}
            $pattern=[SelectionItemPattern]$rows[0].GetCurrentPattern([SelectionItemPattern]::Pattern)
            if($pattern.Current.IsSelected -eq $Selected){return $paneId}
        }
    } -TimeoutSeconds 8
    Confirm-PaneAddress $pane $Path
    if(@(Get-ExplorerFixtureWindows $Path).Count){throw 'An Explorer fixture window remains after takeover.'}
    Write-TestEvidence (Join-Path $workspace.Evidence "takeover-$($proof.Id).json") @{
        Path=$Path; Name=$Name; Selected=$Selected; Pane=$pane; Tabs=$Tabs; Explorer=$proof
    }
}
function Confirm-ExplorerTakeover {
    $paths=@()
    foreach($label in 'existing','folder','selection','disabled'){
        $path=Join-Path $fixture "DT-Takeover-$label-$([guid]::NewGuid().ToString('N').Substring(0,8))"
        [void][IO.Directory]::CreateDirectory($path)
        $name="DT-$label.txt"
        [IO.File]::WriteAllText((Join-Path $path $name),'Explorer takeover regression fixture')
        $paths+=$path
    }
    $enabled=$false
    try {
        $initialTabs=Get-TakeoverTabCount
        Start-ExplorerFixture $paths[0]
        $existing=Wait-Step 'Existing Explorer visible while default OFF' {
            Get-ExplorerFixtureWindows $paths[0] | Where-Object { [ExplorerTakeoverTestNative]::IsWindowVisible($_) } | Select-Object -First 1
        }
        Set-ExplorerTakeoverIntegration $true
        $enabled=$true
        [void](Wait-Step 'Explorer hook installed' { Get-TakeoverMessages | Where-Object {$_ -like 'enabled baseline=*'} | Select-Object -Last 1 } -TimeoutSeconds 5)
        [void](Wait-Step 'Early Explorer hook installed' { Get-TakeoverMessages | Where-Object {$_ -eq 'early enabled'} | Select-Object -Last 1 } -TimeoutSeconds 5)
        Start-ExplorerFixture $paths[1]
        Confirm-ExplorerTransfer $paths[1] 'DT-folder.txt' $false ($initialTabs+1)
        Start-ExplorerFixture (Join-Path $paths[2] 'DT-selection.txt') -SelectFile
        Confirm-ExplorerTransfer $paths[2] 'DT-selection.txt' $true ($initialTabs+2)
        # These requests target the two existing tabs, with changed selection.
        # Their path/selection combinations are new, so old capture logs cannot satisfy them.
        Start-ExplorerFixture (Join-Path $paths[1] 'DT-folder.txt') -SelectFile
        Confirm-ExplorerTransfer $paths[1] 'DT-folder.txt' $true ($initialTabs+2)
        Start-ExplorerFixture $paths[2]
        Confirm-ExplorerTransfer $paths[2] 'DT-selection.txt' $false ($initialTabs+2)
        if(![ExplorerTakeoverTestNative]::IsWindowVisible($existing) -or $existing -notin @(Get-ExplorerFixtureWindows $paths[0])){
            throw 'Pre-existing Explorer was modified or closed.'
        }
        Set-ExplorerTakeoverIntegration $false
        $enabled=$false
        [void](Wait-Step 'Explorer hook disabled' {Get-TakeoverMessages|Where-Object{$_ -eq 'disabled'}|Select-Object -Last 1} -TimeoutSeconds 5)
        [void](Wait-Step 'Early Explorer hook disabled' {Get-TakeoverMessages|Where-Object{$_ -eq 'early disabled'}|Select-Object -Last 1} -TimeoutSeconds 5)
        Start-ExplorerFixture $paths[3]
        $disabled=Wait-Step 'New Explorer visible while OFF' {
            Get-ExplorerFixtureWindows $paths[3] | Where-Object { [ExplorerTakeoverTestNative]::IsWindowVisible($_) } | Select-Object -First 1
        }
        Start-Sleep -Milliseconds 5500
        if(![ExplorerTakeoverTestNative]::IsWindowVisible($disabled) -or $disabled -notin @(Get-ExplorerFixtureWindows $paths[3]) -or
            (Get-TakeoverTabCount) -ne ($initialTabs+2)){throw 'OFF did not preserve Explorer and tab count.'}
        Write-Step "Verified existing HWND=$existing; disabled HWND=$disabled; tabs=$($initialTabs+2)"
    } finally {
        if($enabled){
            try {Set-ExplorerTakeoverIntegration $false} catch {Write-Step "Failed to disable takeover: $($_.Exception.Message)"; Start-Sleep -Seconds 6}
        }
        # Only close newly created fixture locations. Never terminate Explorer.
        foreach($path in $paths){
            foreach($handle in @(Get-ExplorerFixtureWindows $path)){
                if([ExplorerTakeoverTestNative]::IsWindowVisible($handle)){
                    [void][ExplorerTakeoverTestNative]::PostMessage($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
                }
            }
        }
    }
}
