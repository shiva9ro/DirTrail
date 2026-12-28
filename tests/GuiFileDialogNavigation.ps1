using namespace System.Windows.Automation

function Test-DialogUiaFocus([AutomationElement]$Element,[IntPtr]$Handle,[int]$Owner,[string]$Stage) {
    if(!$Element -or [DirTrailDialogRegressionNative]::Owner($Handle) -ne $Owner -or
        [DirTrailDialogRegressionNative]::InputBusy()){return $false}
    try {
        $current=$Element.Current
        if($current.ProcessId -ne $Owner -or $current.IsOffscreen -or !$current.IsEnabled -or
            !$current.IsKeyboardFocusable){return $false}
        $Element.SetFocus()
        $actual=[DirTrailSmokeDesktop]::GetForegroundWindow()
        Write-Step "$Stage UIA SetFocus actual=$actual target=$Handle"
        return [DirTrailDialogRegressionNative]::MatchesForeground($Handle,$Owner,$actual)
    } catch {
        Write-Step "$Stage UIA SetFocus unavailable: $($_.Exception.Message)"
        return $false
    }
}

function Set-DialogTestForeground([IntPtr]$Handle,[int]$Owner,[string]$Stage) {
    $foregroundWatch=[Diagnostics.Stopwatch]::StartNew()
    if([DirTrailDialogRegressionNative]::Owner($Handle) -ne $Owner){throw "Blocked: $Stage window identity mismatch."}
    $before=[DirTrailSmokeDesktop]::GetForegroundWindow()
    if([DirTrailDialogRegressionNative]::MatchesForeground($Handle,$Owner,$before)){Write-Step "$Stage already foreground HWND=$before target=$Handle PID=$Owner";return}
    $requested=[DirTrailSmokeDesktop]::SetForegroundWindow($Handle)
    $actual=[DirTrailSmokeDesktop]::GetForegroundWindow()
    Write-Step "$Stage foreground request=$requested before=$before actual=$actual target=$Handle PID=$Owner"
    if(![DirTrailDialogRegressionNative]::MatchesForeground($Handle,$Owner,$actual)){
        # Expose only the verified target temporarily; neither the Notepad
        # document nor the application's topmost preference is changed.
        $wasTopmost=[DirTrailDialogRegressionNative]::IsTopmost($Handle)
        $raised=[DirTrailDialogRegressionNative]::Expose($Handle,$Owner,$true)
        Write-Step "$Stage temporary exposure=$raised actual=$([DirTrailSmokeDesktop]::GetForegroundWindow())"
        $inputState=@{ Keys=''; Attempts=0; Raised=$raised }
        try {
        $point=Wait-Step "$Stage verified activation click" {
            if([DirTrailDialogRegressionNative]::Owner($Handle) -ne $Owner){throw 'Target window disappeared before clicking.'}
            $pressed=[DirTrailDialogRegressionNative]::PressedInputKeys()
            if($pressed -ne $inputState.Keys){
                $inputState.Keys=$pressed
                if($pressed){Write-Step "$Stage waiting for input release: $pressed"}
                else{Write-Step "$Stage input released"}
            }
            if($pressed){return}
            if([DirTrailDialogRegressionNative]::IsTargetForeground($Handle,$Owner)){return 'already foreground'}
            $remainingMs=[int][Math]::Max(0,[Math]::Floor(5000-$foregroundWatch.Elapsed.TotalMilliseconds))
            if($remainingMs -le 0){return}
            $inputState.Attempts++
            if($inputState.Attempts -eq 2){
                # The previous failure recovered immediately after restoring and
                # exposing the same HWND again. Retry once within the same deadline.
                if(!$wasTopmost -and $inputState.Raised){
                    $reset=[DirTrailDialogRegressionNative]::Expose($Handle,$Owner,$false)
                    Write-Step "$Stage temporary exposure retry reset=$reset"
                }
                $retry=[DirTrailDialogRegressionNative]::Expose($Handle,$Owner,$true)
                $inputState.Raised=$inputState.Raised -or $retry
                Write-Step "$Stage temporary exposure retry=$retry actual=$([DirTrailSmokeDesktop]::GetForegroundWindow())"
                if([DirTrailDialogRegressionNative]::IsTargetForeground($Handle,$Owner)){return 'exposure retry'}
            }
            $root=[AutomationElement]::FromHandle($Handle)
            if($foregroundWatch.ElapsedMilliseconds -lt 5000 -and
                (Test-DialogUiaFocus $root $Handle $Owner $Stage)){return 'UIA window focus'}
            # Do not spend the whole five-second budget scanning one caption.
            $remainingMs=[int][Math]::Max(0,[Math]::Floor(5000-$foregroundWatch.Elapsed.TotalMilliseconds))
            if($remainingMs -le 0){return}
            $clicked=[DirTrailDialogRegressionNative]::ClickCaption($Handle,$Owner,[Math]::Min(500,$remainingMs))
            if($clicked){return $clicked}
            if($foregroundWatch.ElapsedMilliseconds -ge 5000){return}
            # WinUI custom title bars may expose client area instead of HTCAPTION.
            # Only the isolated test folder row is a safe fallback in DirTrail.
            if($Handle -eq $windowHandle){
                $list=Get-Control 'Pane.Left.FileList'
                if($list){
                    $rows=@(Get-Rows 'DTProof' $list)
                    if($rows.Count -eq 1 -and !$rows[0].Current.IsOffscreen){
                        if($foregroundWatch.ElapsedMilliseconds -lt 5000 -and
                            (Test-DialogUiaFocus $rows[0] $Handle $Owner $Stage)){return 'UIA test row focus'}
                        $bounds=$rows[0].Current.BoundingRectangle
                        if(!$bounds.IsEmpty -and $bounds.Width -gt 0 -and $bounds.Height -gt 0){
                            $x=[int]($bounds.Left+$bounds.Width/2);$y=[int]($bounds.Top+$bounds.Height/2)
                            $hit=[AutomationElement]::FromPoint([System.Windows.Point]::new($x,$y))
                            while($hit){
                                if($hit.Equals($rows[0])){
                                    if($foregroundWatch.ElapsedMilliseconds -lt 5000 -and [DirTrailDialogRegressionNative]::ClickVisibleWindow($Handle,$Owner,$x,$y)){return "verified test row $x,$y"}
                                    break
                                }
                                $hit=[TreeWalker]::RawViewWalker.GetParent($hit)
                            }
                        }
                    }
                }
            } else {
                # Notepad's custom title bar may not report HTCAPTION. A click
                # in a verified document or dialog edit is non-destructive.
                $condition=[OrCondition]::new(
                    [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Document),
                    [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Edit))
                foreach($element in $root.FindAll([TreeScope]::Descendants,$condition)){
                    $current=$element.Current
                    if($current.ProcessId -ne $Owner -or $current.IsOffscreen -or !$current.IsEnabled){continue}
                    if($foregroundWatch.ElapsedMilliseconds -ge 5000){return}
                    if(Test-DialogUiaFocus $element $Handle $Owner $Stage){return 'UIA editor focus'}
                    $bounds=$current.BoundingRectangle
                    if($bounds.IsEmpty -or $bounds.Width -le 0 -or $bounds.Height -le 0){continue}
                    $x=[int]($bounds.Left+$bounds.Width/2);$y=[int]($bounds.Top+$bounds.Height/2)
                    $hit=[AutomationElement]::FromPoint([System.Windows.Point]::new($x,$y))
                    while($hit){
                        if($hit.Equals($element)){
                            if($foregroundWatch.ElapsedMilliseconds -lt 5000 -and [DirTrailDialogRegressionNative]::ClickVisibleWindow($Handle,$Owner,$x,$y)){return "verified editor $x,$y"}
                            break
                        }
                        $hit=[TreeWalker]::RawViewWalker.GetParent($hit)
                    }
                }
            }
        } -TimeoutSeconds (5-$foregroundWatch.Elapsed.TotalSeconds)
            [void](Wait-Step "$Stage activated while exposed" {
                [DirTrailDialogRegressionNative]::IsTargetForeground($Handle,$Owner)
            } -TimeoutSeconds (5-$foregroundWatch.Elapsed.TotalSeconds))
        } catch {
            Write-Step "$Stage activation click failed target=$Handle actual=$([DirTrailSmokeDesktop]::GetForegroundWindow()) owner=$([DirTrailDialogRegressionNative]::Owner($Handle)) pressedKeys=$([DirTrailDialogRegressionNative]::PressedInputKeys()) reason=$($_.Exception.Message)"
            throw
        } finally {
            if(!$wasTopmost -and $inputState.Raised){
                $restored=[DirTrailDialogRegressionNative]::Expose($Handle,$Owner,$false)
                Write-Step "$Stage temporary exposure restored=$restored"
            }
        }
        Write-Step "$Stage activation method=$point; foreground=$([DirTrailSmokeDesktop]::GetForegroundWindow())"
    }
    [void](Wait-Step "$Stage foreground confirmed (target HWND=$Handle)" {
        [DirTrailDialogRegressionNative]::IsTargetForeground($Handle,$Owner)
    } -TimeoutSeconds (5-$foregroundWatch.Elapsed.TotalSeconds))
}

function Set-FileDialogAutoShow([bool]$Enabled) {
    Set-DialogTestForeground $windowHandle $appProcessId 'Settings activation'
    $condition=[AndCondition]::new(
        [OrCondition]::new([PropertyCondition]::new([AutomationElement]::NameProperty,'Settings'),
            [PropertyCondition]::new([AutomationElement]::NameProperty,'設定')),
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button),
        [PropertyCondition]::new([AutomationElement]::IsOffscreenProperty,$false))
    $entry=Wait-Step 'Settings command or overflow visible' {
        $direct=$window.FindFirst([TreeScope]::Descendants,$condition)
        if($direct){return $direct}
        Get-Control 'MoreButton'
    }
    if($entry.Current.AutomationId -eq 'MoreButton'){
        Invoke-GuiButton 'MoreButton'
        $entry=Wait-Step 'Settings overflow entry' {
            foreach($root in [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
                [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId))){
                $button=$root.FindFirst([TreeScope]::Descendants,$condition)
                if($button){return $button}
            }
        }
    }
    ([InvokePattern]$entry.GetCurrentPattern([InvokePattern]::Pattern)).Invoke()
    $settings=Wait-Step 'Settings window opened' {
        [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
            [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId)) |
            Where-Object {$_.Current.Name -in 'DirTrail — Settings','DirTrail — 設定'}
    }
    try {
        [void](Invoke-WinAppWindow @('invoke','Settings.Category.WindowsIntegration','--action','select') $settings)
        $toggle=Wait-Step 'File dialog auto-show toggle' {
            $element=$settings.FindFirst([TreeScope]::Descendants,
                [PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'Settings.WindowsIntegration.FileDialogAutoShow'))
            if($element -and $element.Current.IsEnabled){return $element}
        }
        $pattern=[TogglePattern]$toggle.GetCurrentPattern([TogglePattern]::Pattern)
        if(($pattern.Current.ToggleState -eq [ToggleState]::On) -ne $Enabled){$pattern.Toggle()}
        [void](Wait-Step "FileDialogAutoShowEnabled saved=$Enabled" {
            $saved=Read-SettingsFile (Join-Path $profileDirectory 'settings.json')
            [bool]$saved.FileDialogAutoShowEnabled -eq $Enabled
        })
    } finally {
        ([WindowPattern]$settings.GetCurrentPattern([WindowPattern]::Pattern)).Close()
    }
    [void](Wait-Step 'Settings closed' {
        !(@([AutomationElement]::RootElement.FindAll([TreeScope]::Children,
            [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId)) |
            Where-Object {$_.Current.Name -in 'DirTrail — Settings','DirTrail — 設定'}).Count)
    })
}

function Get-DialogPicker {
    foreach($root in [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
        [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$appProcessId))){
        if($root.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileDialogPicker.Query'))){return $root}
    }
}

function Assert-HotkeyFree([string]$Stage) {
    # Windows accepting a temporary reservation independently proves release.
    # Never probe while waiting for a positive registration.
    [void](Wait-Step "$Stage Ctrl+G is available" {
        $errorCode=[DirTrailDialogRegressionNative]::ProbeFree()
        if($errorCode -eq 0){return $true}
        if($errorCode -ne 1409){throw "RegisterHotKey probe failed: Win32 $errorCode"}
        return $false
    } -TimeoutSeconds 5)
    if(Get-DialogPicker){throw "Fail: unexpected picker during $Stage"}
}

function Wait-DialogRegistration([IntPtr]$Handle,[datetimeoffset]$Since) {
    $needle="hotkey registered Ctrl+G target=0x$($Handle.ToInt64().ToString('X')) "
    # Synchronize with the real registration; actual UI and destination
    # verification below, not this log, determine functional success.
    [void](Wait-Step "DirTrail registered Ctrl+G for $Handle" {
        foreach($file in Get-ChildItem (Join-Path $profileDirectory 'Logs') -Filter "DirTrail-*-p$appProcessId-*.log*" -File -ErrorAction SilentlyContinue){
            foreach($line in Get-Content $file.FullName -Tail 200 -ErrorAction SilentlyContinue){
                try {
                    $entry=$line|ConvertFrom-Json
                    if($entry.pid -eq $appProcessId -and $entry.category -eq 'file-dialog' -and
                        ([string]$entry.message).Contains($needle) -and [datetimeoffset]$entry.time -ge $Since){return $true}
                } catch {}
            }
        }
    } -TimeoutSeconds 5)
}

function Get-NotepadFixtureWindow([string]$Token,[switch]$AnyTab) {
    foreach($process in @(Get-Process -Name Notepad -ErrorAction SilentlyContinue)){
        try {
            foreach($root in [AutomationElement]::RootElement.FindAll([TreeScope]::Children,
                [PropertyCondition]::new([AutomationElement]::ProcessIdProperty,$process.Id))){
                $handle=[IntPtr]$root.Current.NativeWindowHandle
                if($handle -eq [IntPtr]::Zero -or [DirTrailDialogRegressionNative]::ClassName($handle) -eq '#32770'){continue}
                # Match the unique document title, not a pre-existing Notepad PID.
                if($root.Current.Name -like "*$Token*"){
                    return [pscustomobject]@{Handle=$handle; Pid=$process.Id; Title=$root.Current.Name}
                }
                foreach($tab in $root.FindAll([TreeScope]::Descendants,
                    [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::TabItem))){
                    if($tab.Current.Name -notlike "*$Token*"){continue}
                    $selection=$null
                    if($AnyTab -or ($tab.TryGetCurrentPattern([SelectionItemPattern]::Pattern,[ref]$selection) -and
                       ([SelectionItemPattern]$selection).Current.IsSelected)){
                        return [pscustomobject]@{Handle=$handle; Pid=$process.Id; Title=$root.Current.Name}
                    }
                }
            }
        } finally { $process.Dispose() }
    }
}

function Test-OwnedNotepadDialog([IntPtr]$Handle,$Identity) {
    $Handle -ne [IntPtr]::Zero -and [DirTrailDialogRegressionNative]::Owner($Handle) -eq $Identity.Pid -and
        [DirTrailDialogRegressionNative]::ClassName($Handle) -eq '#32770' -and
        [DirTrailDialogRegressionNative]::RootOwner($Handle) -eq $Identity.Handle
}

function Confirm-NotepadDocument($Identity,[string]$Token) {
    $current=Get-NotepadFixtureWindow $Token
    if(!$current -or $current.Handle -ne $Identity.Handle -or $current.Pid -ne $Identity.Pid){
        throw 'Blocked: the unique Notepad test document is no longer the active document.'
    }
}

function Get-NotepadGoToControls([IntPtr]$Handle,[int]$Owner) {
    if(![DirTrailDialogRegressionNative]::IsWindow($Handle) -or
       [DirTrailDialogRegressionNative]::Owner($Handle) -ne $Owner){
        return [pscustomobject]@{Headings=@(); Cancels=@()}
    }
    $root=[AutomationElement]::FromHandle($Handle)
    $names=@('行に移動','行へ移動','行番号','Go to line','Go to','Line number','キャンセル','Cancel')
    $conditions=[Condition[]]@($names | ForEach-Object {
        [PropertyCondition]::new([AutomationElement]::NameProperty,$_ ,[PropertyConditionFlags]::IgnoreCase)
    })
    $elements=@($root)+@($root.FindAll([TreeScope]::Descendants,[OrCondition]::new($conditions)))
    $headings=@();$cancels=@()
    foreach($element in $elements){
        $current=$element.Current
        if($current.ProcessId -ne $Owner -or $current.IsOffscreen){continue}
        if($current.Name -in '行に移動','行へ移動','行番号','Go to line','Go to','Line number' -and
           $current.ControlType -ne [ControlType]::Button){$headings += $element}
        if($current.Name -in 'キャンセル','Cancel' -and $current.ControlType -eq [ControlType]::Button){$cancels += $element}
    }
    [pscustomobject]@{Headings=$headings; Cancels=$cancels}
}

function Invoke-NotepadTestButton([AutomationElement]$Button,[IntPtr]$Handle,[int]$Owner) {
    $current=$Button.Current
    if($current.ProcessId -ne $Owner -or $current.IsOffscreen -or !$current.IsEnabled -or
       ![DirTrailDialogRegressionNative]::IsTargetForeground($Handle,$Owner)){
        throw 'The verified Notepad button is no longer available.'
    }
    $pattern=$null
    if($Button.TryGetCurrentPattern([InvokePattern]::Pattern,[ref]$pattern)){
        ([InvokePattern]$pattern).Invoke()
        Write-Step "Invoked Notepad UIA button '$($current.Name)'"
        return
    }
    $point=[System.Windows.Point]::new(0,0)
    if(!$Button.TryGetClickablePoint([ref]$point)){throw 'Notepad button has no InvokePattern or clickable point.'}
    $hit=[AutomationElement]::FromPoint($point)
    while($hit){
        if($hit.Equals($Button)){
            if([DirTrailDialogRegressionNative]::ClickVisibleWindow($Handle,$Owner,[int]$point.X,[int]$point.Y)){
                Write-Step "Clicked verified Notepad UIA button '$($current.Name)' at $point"
                return
            }
            break
        }
        $hit=[TreeWalker]::RawViewWalker.GetParent($hit)
    }
    throw 'Notepad button is not reachable at the verified point.'
}

function Close-NotepadGoTo([IntPtr]$Handle,[int]$Owner,[string]$EvidenceRoot) {
    # XAML ContentDialog can appear within the same top-level HWND. Finding
    # the heading and button is necessary; a foreground HWND check alone
    # cannot establish that Ctrl+G opened or dismissed the dialog.
    $state=Wait-Step 'Notepad Go To line heading and Cancel visible' {
        $fg=[DirTrailSmokeDesktop]::GetForegroundWindow()
        if([DirTrailDialogRegressionNative]::Owner($fg) -ne $Owner -or
           ($fg -ne $Handle -and [DirTrailDialogRegressionNative]::RootOwner($fg) -ne $Handle)){
            throw 'Unexpected foreground after normal Notepad Ctrl+G.'
        }
        # A document editor child can be the reported foreground HWND; the
        # Go To controls still belong to the verified Notepad root window.
        $scope=if([DirTrailDialogRegressionNative]::MatchesForeground($Handle,$Owner,$fg)){$Handle}else{$fg}
        $controls=Get-NotepadGoToControls $scope $Owner
        if($controls.Headings.Count -ge 1 -and $controls.Cancels.Count -eq 1){
            [pscustomobject]@{Handle=$scope; Foreground=$fg; Heading=$controls.Headings[0]; Cancel=$controls.Cancels[0]}
        }
    }
    Write-TestEvidence (Join-Path $EvidenceRoot 'normal-ctrl-g.json') @{
        InputSent=$true; Foreground=$state.Foreground.ToInt64(); PID=$Owner
        NotepadDialogOpened=$true; SameWindow=($state.Handle -eq $Handle)
        Heading=$state.Heading.Current.Name; Cancel=$state.Cancel.Current.Name
    }
    if(![DirTrailDialogRegressionNative]::IsTargetForeground($state.Handle,$Owner) -or
       !$state.Cancel.Current.IsEnabled -or $state.Cancel.Current.IsOffscreen){
        throw 'Notepad Go To Cancel is no longer available.'
    }
    Invoke-NotepadTestButton $state.Cancel $state.Handle $Owner
    [void](Wait-Step 'Notepad Go To controls disappeared and document foreground restored' {
        if(![DirTrailDialogRegressionNative]::IsTargetForeground($Handle,$Owner)){return $false}
        $dialog=Get-NotepadGoToControls $state.Handle $Owner
        $main=Get-NotepadGoToControls $Handle $Owner
        $dialog.Headings.Count -eq 0 -and $dialog.Cancels.Count -eq 0 -and
            $main.Headings.Count -eq 0 -and $main.Cancels.Count -eq 0
    })
    Write-Step 'Notepad Go To Cancel invoked; heading and button no longer visible.'
}

function Close-NotepadTestTab($Identity,[string]$Token) {
    Confirm-NotepadDocument $Identity $Token
    $root=[AutomationElement]::FromHandle($Identity.Handle)
    $goTo=Get-NotepadGoToControls $Identity.Handle $Identity.Pid
    if($goTo.Headings.Count -or $goTo.Cancels.Count){throw 'Notepad modal controls still visible; test tab will not be closed.'}
    $tabs=@($root.FindAll([TreeScope]::Descendants,
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::TabItem)) |
        Where-Object {$_.Current.Name -like "*$Token*"})
    if($tabs.Count -eq 1){
        $buttons=@($tabs[0].FindAll([TreeScope]::Descendants,
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button)) |
            Where-Object {$_.Current.IsEnabled -and !$_.Current.IsOffscreen -and
                ($_.Current.Name -in 'Close','閉じる' -or $_.Current.Name -like 'Close tab*' -or
                 $_.Current.Name -like 'タブを閉じる*' -or
                 $_.Current.AutomationId -in 'CloseButton','CloseTabButton','TabCloseButton')})
        if($buttons.Count -eq 1){
            Write-Step "Invoking close button of verified test tab $Token"
            Invoke-NotepadTestButton $buttons[0] $Identity.Handle $Identity.Pid
            return
        }
    }
    # The active document has been matched by its unique token and no Go To
    # controls remain. Use the documented tab shortcut if its button is not
    # exposed by UI Automation.
    if(![DirTrailDialogRegressionNative]::IsTargetForeground($Identity.Handle,$Identity.Pid)){throw 'Notepad lost foreground before closing test tab.'}
    Write-Step "Closing verified test document $Token with Ctrl+W"
    [Windows.Forms.SendKeys]::SendWait('^w')
}

function Invoke-DialogFixture([string]$Case,[string]$Mode,[string]$Initial,[scriptblock]$Action) {
    Write-Step "$Case started (Notepad)"
    $hostRoot=Join-Path $workspace.Evidence $Case
    [void][IO.Directory]::CreateDirectory($hostRoot)
    $caseFolderName=switch($Case){
        'NormalEnabled' {'n'}
        'NavigateOpen' {'o'}
        'NavigateSave' {'s'}
        'CancelPicker' {'c'}
        'ManualAfterAuto' {'d'}
        'AutoTabsSave' {'a'}
        'AutoHistorySave' {'h'}
        default {throw "Unknown file dialog case: $Case"}
    }
    $caseFolder=Join-Path $Initial $caseFolderName
    [void][IO.Directory]::CreateDirectory($caseFolder)
    $token='DT-'+[guid]::NewGuid().ToString('N').Substring(0,10)
    $document=Join-Path $caseFolder "$token.txt"
    Write-Step "$Case Notepad document path=$document length=$($document.Length)"
    if($document.Length -ge 260){throw "Blocked: Notepad fixture path length $($document.Length) exceeds the conventional Windows path limit. Use a shorter -ResultsRoot."}
    [IO.File]::WriteAllText($document,'DirTrail regression fixture; do not edit.')
    $hash=(Get-FileHash -LiteralPath $document).Hash
    $identity=$null; $handle=[IntPtr]::Zero; $launcher=$null
    $started=[datetimeoffset]::Now
    try {
        $psi=[Diagnostics.ProcessStartInfo]::new('notepad.exe')
        $psi.UseShellExecute=$true
        $psi.ArgumentList.Add($document)
        $launcher=[Diagnostics.Process]::Start($psi)
        Write-Step "$Case launched Notepad for unique document=$token launcherPID=$(if($launcher){$launcher.Id})"
        $identity=Wait-Step "$Case unique Notepad document opened" {Get-NotepadFixtureWindow $token}
        Write-TestEvidence (Join-Path $hostRoot 'notepad.json') @{
            Document=$document; Token=$token; PID=$identity.Pid; Handle=$identity.Handle.ToInt64()
            Title=$identity.Title; Mode=$Mode; LauncherPID=$(if($launcher){$launcher.Id})
        }
        Set-DialogTestForeground $identity.Handle $identity.Pid "$Case Notepad"
        Confirm-NotepadDocument $identity $token
        $handle=$identity.Handle
        if($Mode -ne 'Normal'){
            # Use the production application shortcuts, not a synthetic dialog.
            if(![DirTrailDialogRegressionNative]::IsTargetForeground($identity.Handle,$identity.Pid)){throw 'Notepad lost foreground before opening its dialog.'}
            $started=[datetimeoffset]::Now
            $keys=if($Mode -eq 'Open'){'^o'}else{'^+s'}
            [Windows.Forms.SendKeys]::SendWait($keys)
            $handle=Wait-Step "$Case Notepad $Mode dialog created" {
                $fg=[DirTrailSmokeDesktop]::GetForegroundWindow()
                if(Test-OwnedNotepadDialog $fg $identity){return $fg}
                $found=[DirTrailDialogRegressionNative]::FindOwnedDialog($identity.Handle,$identity.Pid)
                if($found -ne [IntPtr]::Zero){return $found}
            }
            Set-DialogTestForeground $handle $identity.Pid "$Case Notepad $Mode dialog"
            Write-TestEvidence (Join-Path $hostRoot 'dialog.json') @{
                Mode=$Mode; PID=$identity.Pid; Handle=$handle.ToInt64()
                Owner=$identity.Handle.ToInt64(); Title=[AutomationElement]::FromHandle($handle).Current.Name
            }
        }
        & $Action $handle $identity.Pid $hostRoot $started
        if($Mode -ne 'Normal'){
            if(!(Test-OwnedNotepadDialog $handle $identity)){throw 'Notepad file dialog was closed unexpectedly.'}
            if(![DirTrailDialogRegressionNative]::PostMessage($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Could not cancel Notepad file dialog.'}
            [void](Wait-Step "$Case file dialog closed" {![DirTrailDialogRegressionNative]::IsWindow($handle)})
            $handle=[IntPtr]::Zero
        }
        Confirm-NotepadDocument $identity $token
        if((Get-FileHash -LiteralPath $document).Hash -ne $hash -or @(Get-ChildItem -LiteralPath $caseFolder -Force).Count -ne 1){
            throw 'Notepad test document or folder was modified.'
        }
    } catch {
        $fg=[DirTrailSmokeDesktop]::GetForegroundWindow()
        Write-Step "$Case failure foreground=$fg PID=$([DirTrailDialogRegressionNative]::Owner($fg)) class=$([DirTrailDialogRegressionNative]::ClassName($fg)) root=$([DirTrailDialogRegressionNative]::Root($fg)) rootOwner=$([DirTrailDialogRegressionNative]::RootOwner($fg)) expectedNotepad=$($identity.Handle) expectedDialog=$handle"
        $run.FileDialogCases += @{Name=$Case; Result='Fail'; Error=$_.Exception.Message}
        throw
    } finally {
        if($launcher){$launcher.Dispose()}
        # Modern Notepad may reuse a process or restore other user tabs.
        # Never terminate Notepad or close its whole window. Close only the
        # tracked file dialog and the verified unique, unmodified test tab.
        if($identity){
            try {
                if($Mode -ne 'Normal' -and (Test-OwnedNotepadDialog $handle $identity)){
                    [void][DirTrailDialogRegressionNative]::PostMessage($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero)
                    [void](Wait-Step "$Case cleanup dialog closed" {![DirTrailDialogRegressionNative]::IsWindow($handle)})
                }
                Confirm-NotepadDocument $identity $token
                Set-DialogTestForeground $identity.Handle $identity.Pid "$Case close test tab"
                Confirm-NotepadDocument $identity $token
                if(![DirTrailDialogRegressionNative]::IsTargetForeground($identity.Handle,$identity.Pid)){throw 'Notepad lost foreground before closing test tab.'}
                Close-NotepadTestTab $identity $token
                [void](Wait-Step "$Case unique test tab closed" {!(Get-NotepadFixtureWindow $token -AnyTab)})
            } catch {
                Write-Step "$Case cleanup incomplete; Notepad left untouched: $($_.Exception.Message)"
                # Retain the test document on failure; never forcibly kill Notepad.
                if(!($run.FileDialogCases | Where-Object {$_.Name -eq $Case -and $_.Result -eq 'Fail'})){
                    $run.FileDialogCases += @{Name=$Case; Result='Fail'; Error=$_.Exception.Message}
                    throw
                }
            }
        }
    }
    $run.FileDialogCases += @{Name=$Case; Result='Pass'}
    Write-Step "$Case passed"
}
function Invoke-DialogNavigationProbe([string]$Case,[string]$Mode,[IntPtr]$Handle,[int]$Owner,[string]$Root,[string]$Destination,[string]$Marker,[switch]$Cancel,[ValidateSet('Tabs','History')][string]$AutoColumn,[string]$MarkerFilePrefix) {
    $argsList=@('-NoProfile','-STA','-File',(Join-Path $PSScriptRoot 'Test-FileDialogNavigation.ps1'),'-App','Notepad','-Mode',$Mode,'-RunInteractive',
        '-DialogHandle',$Handle.ToInt64(),'-DialogProcessId',$Owner,'-DirTrailProcessId',$appProcessId,'-TargetPath',$Destination,'-MarkerFolder',$Marker,'-WorkRoot',$Root)
    if($AutoColumn){$argsList += @('-UseDirTrailAutoPicker','-PickerColumn',$AutoColumn)}else{$argsList += '-UseDirTrailPicker'}
    if($MarkerFilePrefix){$argsList += @('-MarkerFilePrefix',$MarkerFilePrefix)}
    if($Cancel){$argsList += '-CancelPicker'}
    & (Join-Path $PSHOME 'pwsh.exe') @argsList
    if($LASTEXITCODE -ne 0){throw "$Case navigation probe failed: exit $LASTEXITCODE"}
    $reports=@(Get-ChildItem $Root -Directory | ForEach-Object { Join-Path $_.FullName 'evidence/run.json' } | Where-Object {Test-Path $_})
    if($reports.Count -ne 1){throw "$Case missing navigation evidence"}
    $detail=Get-Content $reports[0] -Raw|ConvertFrom-Json
    $listingVerified=$detail.MarkerSeen -or ($MarkerFilePrefix -and $detail.ListingProofKind -eq 'File' -and
        $detail.ListingProofName -and $detail.ListingProofName.StartsWith($MarkerFilePrefix,[StringComparison]::OrdinalIgnoreCase))
    if($detail.Result -ne 'Pass' -or !$detail.FilenamePreserved -or (!$Cancel -and !$listingVerified) -or $detail.ProcessId -ne $Owner){
        throw "$Case invalid navigation evidence"
    }
}

function Assert-HotkeyFreeAfterSwitch([IntPtr]$Dialog,[int]$Owner,[switch]$AutoShow) {
    Set-DialogTestForeground $windowHandle $appProcessId 'Switch to DirTrail while dialog remains open'
    Assert-HotkeyFree 'Switch away from open dialog'
    $since=[datetimeoffset]::Now
    Set-DialogTestForeground $Dialog $Owner 'Switch back to original dialog'
    Wait-DialogRegistration $Dialog $since
    if([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $Dialog){throw 'Reactivated dialog lost focus.'}
    $autoHandle=0
    if($AutoShow){
        $automatic=Wait-Step 'Automatic picker restored without activation' {
            if([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $Dialog){throw 'Automatic picker stole foreground.'}
            Get-DialogPicker
        }
        $autoHandle=$automatic.Current.NativeWindowHandle
    }
    [Windows.Forms.SendKeys]::SendWait('^g')
    $picker=Wait-Step 'Ctrl+G opens picker again after switching back' {
        $candidate=Get-DialogPicker
        if($candidate -and [DirTrailSmokeDesktop]::GetForegroundWindow().ToInt64() -eq $candidate.Current.NativeWindowHandle){return $candidate}
    }
    if($AutoShow -and $picker.Current.NativeWindowHandle -ne $autoHandle){throw 'Ctrl+G opened a different window instead of activating the automatic picker.'}
    $query=$picker.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'FileDialogPicker.Query'))
    $query.SetFocus()
    if([DirTrailSmokeDesktop]::GetForegroundWindow().ToInt64() -ne $picker.Current.NativeWindowHandle){throw 'Reopened picker lost focus.'}
    [Windows.Forms.SendKeys]::SendWait('{ESC}')
    [void](Wait-Step 'Reopened picker closes and restores original dialog' {
        [DirTrailSmokeDesktop]::GetForegroundWindow() -eq $Dialog -and !(Get-DialogPicker)
    })
}

function Confirm-FileDialogNavigation {
    $run.FileDialogCases=@()
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DirTrailDialogRegressionNative {
 [StructLayout(LayoutKind.Sequential)] private struct Point {public int X,Y;}
 [StructLayout(LayoutKind.Sequential)] private struct Rect {public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h,out Rect r);
 [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
 [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h,uint flags);
 [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent,IntPtr child);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr h,System.Text.StringBuilder text,int count);
 [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h,int index);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
 [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
 private delegate bool EnumWindow(IntPtr h,IntPtr state);
 [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback,IntPtr state);
 [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
 [DllImport("user32.dll")] private static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
 [DllImport("user32.dll",SetLastError=true)] private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int cx,int cy,uint flags);
 [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
 [DllImport("user32.dll",SetLastError=true)] private static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,UIntPtr w,IntPtr l,uint flags,uint timeout,out UIntPtr result);
 [DllImport("user32.dll",SetLastError=true)] private static extern bool RegisterHotKey(IntPtr h,int id,uint m,uint k);
 [DllImport("user32.dll",SetLastError=true)] private static extern bool UnregisterHotKey(IntPtr h,int id);
 [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
 public static uint Owner(IntPtr h){GetWindowThreadProcessId(h,out uint p);return p;}
 public static IntPtr Root(IntPtr h)=>GetAncestor(h,2);
 public static IntPtr RootOwner(IntPtr h)=>GetAncestor(h,3);
 public static bool IsTargetForeground(IntPtr target,int pid)=>MatchesForeground(target,pid,GetForegroundWindow());
 public static bool MatchesForeground(IntPtr target,int pid,IntPtr actual){
    if(target==IntPtr.Zero||actual==IntPtr.Zero||Owner(target)!=pid||Owner(actual)!=pid)return false;
    if(actual==target)return true;
    // Modern Notepad can report a child RichEdit HWND as foreground. Accept
    // only a genuine child of this Notepad root, not an owned top-level dialog.
    return ClassName(target)=="Notepad"&&Root(actual)==target&&IsChild(target,actual);
 }
 public static string ClassName(IntPtr h){
    var text=new System.Text.StringBuilder(256);GetClassName(h,text,text.Capacity);return text.ToString();
 }
 public static IntPtr FindOwnedDialog(IntPtr owner,int pid){
    IntPtr found=IntPtr.Zero;int count=0;
    EnumWindows((h,_)=>{
        if(Owner(h)==pid&&IsWindowVisible(h)&&ClassName(h)=="#32770"&&RootOwner(h)==owner){
            found=h;count++;
        }
        return true;
    },IntPtr.Zero);
    return count==1?found:IntPtr.Zero;
 }
 private static readonly int[] InputKeys={1,2,4,0x10,0x11,0x12,0x5B,0x5C};
 private static readonly string[] InputKeyNames={"LeftMouse","RightMouse","MiddleMouse","Shift","Ctrl","Alt","LeftWin","RightWin"};
 public static bool InputBusy(){
    foreach(int key in InputKeys)
        if(GetAsyncKeyState(key)<0)return true;
    return false;
 }
 public static string PressedInputKeys(){
    var pressed=new System.Collections.Generic.List<string>();
    for(int i=0;i<InputKeys.Length;i++)
        if(GetAsyncKeyState(InputKeys[i])<0)pressed.Add(InputKeyNames[i]);
    return string.Join(", ",pressed);
 }
 public static bool IsTopmost(IntPtr h)=>(GetWindowLong(h,-20)&8)!=0;
 public static bool Expose(IntPtr h,int owner,bool topmost){
    // HWND_TOPMOST / HWND_NOTOPMOST, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE.
    return Owner(h)==owner && SetWindowPos(h,new IntPtr(topmost?-1:-2),0,0,0,0,0x13);
 }
 private static bool IsWindowAtPoint(IntPtr h,int x,int y) =>
    GetAncestor(WindowFromPoint(new Point{X=x,Y=y}),2)==h;
 private static bool ClickWindow(IntPtr h,int owner,int x,int y,bool caption){
    if(Owner(h)!=owner||InputBusy()||!IsWindowAtPoint(h,x,y)||!SetCursorPos(x,y)||
       Owner(h)!=owner||!IsWindowAtPoint(h,x,y)||InputBusy())return false;
    if(caption&&!IsCaption(h,x,y))return false;
    if(!IsWindowAtPoint(h,x,y)||Owner(h)!=owner)return false;
    mouse_event(0x0002,0,0,0,UIntPtr.Zero);
    mouse_event(0x0004,0,0,0,UIntPtr.Zero);
    return true;
 }
 public static bool ClickVisibleWindow(IntPtr h,int owner,int x,int y)=>ClickWindow(h,owner,x,y,false);
 private static bool IsCaption(IntPtr h,int x,int y){
    if(!IsWindowAtPoint(h,x,y))return false;
    // WM_NCHITTEST must identify HTCAPTION, not a window button or client area.
    int packed=unchecked((y<<16)|(x&0xffff));
    return SendMessageTimeout(h,0x84,UIntPtr.Zero,new IntPtr(packed),2,100,out UIntPtr hit)!=IntPtr.Zero
        && hit.ToUInt64()==2;
 }
 public static string ClickCaption(IntPtr h,int owner,int maxMs){
    var watch=System.Diagnostics.Stopwatch.StartNew();
    if(Owner(h)!=owner||InputBusy()||!GetWindowRect(h,out Rect r))return null;
    int dpi=(int)Math.Max(96u,GetDpiForWindow(h));
    int step=Math.Max(4,6*dpi/96), height=Math.Min(r.Bottom-r.Top,64*dpi/96);
    int width=r.Right-r.Left;
    if(width<=0||height<=0)return null;
    foreach(int percent in new[]{50,35,65,20,80})
        for(int y=r.Top+step;y<r.Top+height;y+=step){
            if(watch.ElapsedMilliseconds>=maxMs)return null;
            int x=r.Left+width*percent/100;
            if(IsCaption(h,x,y)&&watch.ElapsedMilliseconds<maxMs&&ClickWindow(h,owner,x,y,true))return $"caption {x},{y}";
        }
    return null;
 }
 public static int ProbeFree(){
    if(!RegisterHotKey(IntPtr.Zero,0x4456,0x4002,0x47))return Marshal.GetLastWin32Error();
    if(!UnregisterHotKey(IntPtr.Zero,0x4456))return Marshal.GetLastWin32Error();
    return 0;
 }
}
'@
    $initial=Join-Path $fixture 'src'
    $destination=Join-Path $fixture 'dst-o'
    $marker='DTProof'
    [void][IO.Directory]::CreateDirectory($initial)
    [void][IO.Directory]::CreateDirectory((Join-Path $destination $marker))
    Set-PaneFolder 'Pane.Left' $destination $marker
    Set-FileDialogAutoShow $false
    Assert-HotkeyFree 'Enabled ordinary window'
    Invoke-DialogFixture 'NormalEnabled' Normal $initial {
        param($h,$owner,$root,$since)
        Assert-HotkeyFree 'Ordinary external window'
        if(![DirTrailDialogRegressionNative]::IsTargetForeground($h,$owner)){throw 'Normal fixture lost foreground.'}
        [Windows.Forms.SendKeys]::SendWait('^g')
        Close-NotepadGoTo $h $owner $root
        Assert-HotkeyFree 'Ordinary Notepad after Ctrl+G'
    }
    $destinations=@($destination)
    foreach($mode in 'Open','Save'){
        if($mode -eq 'Save'){
            $destination=Join-Path $fixture 'dst-s'
            [void][IO.Directory]::CreateDirectory((Join-Path $destination $marker))
            $destinations+= $destination
            Set-DialogTestForeground $windowHandle $appProcessId 'Prepare Save destination'
            Set-PaneFolder 'Pane.Left' $destination $marker
        }
        Invoke-DialogFixture "Navigate$mode" $mode $initial {
            param($h,$owner,$root,$since)
            Wait-DialogRegistration $h $since
            if(Get-DialogPicker){throw 'Picker displayed with auto-show OFF.'}
            Invoke-DialogNavigationProbe "Navigate$mode" $mode $h $owner $root $destination $marker
            Assert-HotkeyFreeAfterSwitch $h $owner
        }
        Assert-HotkeyFree "Closed $mode dialog"
    }
    $destination=Join-Path $fixture 'dst-c'
    [void][IO.Directory]::CreateDirectory((Join-Path $destination $marker))
    $destinations+= $destination
    Set-DialogTestForeground $windowHandle $appProcessId 'Prepare cancellation destination'
    Set-PaneFolder 'Pane.Left' $destination $marker
    Invoke-DialogFixture 'CancelPicker' Save $initial {
        param($h,$owner,$root,$since)
        Wait-DialogRegistration $h $since
        Invoke-DialogNavigationProbe 'CancelPicker' Save $h $owner $root $destination $marker -Cancel
    }
    Assert-HotkeyFree 'After cancellation and dialog close'
    # A populated destination exercises the asynchronous shell folder load
    # on both automatic tab navigation and the subsequent Ctrl+G case.
    $largeDestination=$destination
    $largeFileCount=1000
    $loadFilePrefix='DT-load-'+[guid]::NewGuid().ToString('N').Substring(0,8)+'-'
    for($i=0;$i -lt $largeFileCount;$i++){
        [IO.File]::WriteAllText((Join-Path $largeDestination ($loadFilePrefix+('{0:D4}.txt' -f $i))), '')
    }
    Write-Step "Populated destination for navigation verification: $largeFileCount files"
    Set-FileDialogAutoShow $true
    Assert-HotkeyFree 'Auto-show enabled ordinary window'
    if(Get-DialogPicker){throw 'Picker displayed in ordinary window.'}
    Invoke-DialogFixture 'AutoTabsSave' Save $initial {
        param($h,$owner,$root,$since)
        Wait-DialogRegistration $h $since
        $picker=Wait-Step 'Unified picker visible without activation' {
            if([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $h){throw 'Picker stole foreground.'}
            Get-DialogPicker
        }
        foreach($id in 'Results','History','Query','Close'){
            if(!$picker.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,"FileDialogPicker.$id"))){throw "Missing picker control $id"}
        }
        Invoke-DialogNavigationProbe 'AutoTabsSave' Save $h $owner $root $destination $marker -AutoColumn Tabs -MarkerFilePrefix $loadFilePrefix
        Assert-HotkeyFreeAfterSwitch $h $owner -AutoShow
    }
    [void](Wait-Step 'Picker hidden after dialog closes' {!(Get-DialogPicker)})
    $historyDestination=Join-Path $fixture 'dst-s'
    Invoke-DialogFixture 'AutoHistorySave' Save $initial {
        param($h,$owner,$root,$since)
        Wait-DialogRegistration $h $since
        Invoke-DialogNavigationProbe 'AutoHistorySave' Save $h $owner $root $historyDestination $marker -AutoColumn History
    }
    Set-FileDialogAutoShow $false
    Invoke-DialogFixture 'ManualAfterAuto' Save $initial {
        param($h,$owner,$root,$since)
        Wait-DialogRegistration $h $since
        if(Get-DialogPicker){throw 'Picker displayed with auto-show OFF.'}
        Invoke-DialogNavigationProbe 'ManualAfterAuto' Save $h $owner $root $destination $marker -MarkerFilePrefix $loadFilePrefix
    }
    if(@(Get-ChildItem $initial -Force).Count -ne 7){throw 'Unexpected Notepad fixture folders.'}
    foreach($path in $destinations){
        $expectedCount=if($path -eq $largeDestination){$largeFileCount+1}else{1}
        if(@(Get-ChildItem $path -Force).Count -ne $expectedCount -or
            !(Test-Path (Join-Path $path $marker) -PathType Container)){throw 'Destination fixture was modified by file dialog operations.'}
        if($path -eq $largeDestination){
            for($i=0;$i -lt $largeFileCount;$i++){
                $file=Get-Item -LiteralPath (Join-Path $path ($loadFilePrefix+('{0:D4}.txt' -f $i)))
                if($file.PSIsContainer -or $file.Length -ne 0){throw 'Populated destination fixture was modified.'}
            }
        }
    }
    $run.FileDialogCases += @{Name='WindowSwitch'; Result='Pass'}
}
