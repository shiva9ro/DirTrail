using namespace System.Windows.Automation

function Select-RecoveryTab([string]$Name) {
    $tab = Wait-Step "Recovery tab $Name exists" {
        $matches = @(Get-PaneTabItems 'Pane.Left' | Where-Object { $_.Current.Name -eq $Name })
        if ($matches.Count -eq 1) { $matches[0] }
    } 5
    ([SelectionItemPattern]$tab.GetCurrentPattern([SelectionItemPattern]::Pattern)).Select()
}

function Confirm-RecoveryWarning([string]$Path, [string]$Marker) {
    [void](Wait-Step "Unavailable restored location warning: $Path" {
        $warning = Get-Control 'Pane.Left.LocationWarning'
        $retry = Get-Control 'Pane.Left.LocationRetry'
        $list = Get-Control 'Pane.Left.FileList'
        $warning -and $retry -and $retry.Current.IsEnabled -and $list -and
            @(Get-Rows $Marker $list).Count -eq 0
    } 8)
    Confirm-PaneAddress 'Pane.Left' $Path
    [void](Wait-Step 'Status center remains neutral' {
        $button = Get-Control 'StatusCenterButton'
        $button -and $button.Current.Name -in 'Operations','処理状況'
    } 5)
    $cards = @(Read-OperationEvidence Before @() @() '')
    if ($cards.Count) { throw 'Restoration failure was incorrectly registered as an operation.' }
    Write-TestEvidence (Join-Path $workspace.Evidence ("warning-"+[IO.Path]::GetFileName($Path)+".json")) @{
        Location=$Path; WarningVisible=$true; RetryEnabled=$true; OperationCount=$cards.Count; Pid=$appProcessId
    }
}

function Confirm-RecoveredLocation([string]$Path, [string]$Marker) {
    [void](Wait-Step "Recovered listing and dismissed warning: $Path" {
        $list = Get-Control 'Pane.Left.FileList'
        $list -and @(Get-Rows $Marker $list).Count -eq 1 -and
            !(Get-Control 'Pane.Left.LocationWarning') -and !(Get-Control 'Pane.Left.LocationRetry')
    } 8)
    Confirm-PaneAddress 'Pane.Left' $Path
    [void](Wait-Step 'Recovered location leaves status center neutral' {
        $button = Get-Control 'StatusCenterButton'
        $button -and $button.Current.Name -in 'Operations','処理状況'
    } 5)
}

function Confirm-LocationRecovery {
    $names = @('recovery-f5', 'recovery-button')
    $marker = 'recovery-marker.txt'
    $paths = @($names | ForEach-Object { Join-Path $fixture $_ })
    foreach ($path in $paths) {
        [void][IO.Directory]::CreateDirectory($path)
        [IO.File]::WriteAllText((Join-Path $path $marker), 'before restart')
    }
    Set-PaneFolder 'Pane.Left' $fixture $names[0]
    $initialCount = @(Get-PaneTabItems 'Pane.Left').Count
    foreach ($name in $names) {
        $row = Wait-Step "Open $name in a separate tab" { $list=Get-Control 'Pane.Left.FileList'; if($list){Get-Rows $name $list} } 5
        Select-Row $row
        Send-DirTrailKeys '^{ENTER}'
        [void](Wait-Step "$name loaded" { $list=Get-Control 'Pane.Left.FileList'; if($list){Get-Rows $marker $list} } 5)
        Confirm-PaneAddress 'Pane.Left' (Join-Path $fixture $name)
        if ($name -ne $names[-1]) { Select-RecoveryTab ([IO.Path]::GetFileName($fixture)) }
    }
    if (@(Get-PaneTabItems 'Pane.Left').Count -ne ($initialCount + 2)) { throw 'Expected two dedicated recovery tabs.' }
    Stop-GuiRegressionApp
    $saved = Get-Content -LiteralPath (Join-Path $profileDirectory 'settings.json') -Raw | ConvertFrom-Json
    $tabs = $saved.LeftTabs | ConvertFrom-Json
    if ($saved.LastLeft -ne $paths[1] -or $tabs.Tabs[$tabs.Active].Path -ne $paths[1] -or
        $paths[0] -notin $tabs.Tabs.Path -or $tabs.Tabs.Count -ne ($initialCount + 2)) {
        throw 'Expected locations were not saved before restart.'
    }
    foreach ($path in $paths) {
        # Delete only the exact fixture files and now-empty fixture directories.
        [IO.File]::Delete((Join-Path $path $marker))
        [IO.Directory]::Delete($path)
    }
    Start-GuiRegressionApp
    Confirm-RecoveryWarning $paths[1] $marker
    if (@(Get-PaneTabItems 'Pane.Left').Count -ne ($initialCount + 2)) { throw 'Restoration lost a tab.' }

    # Switching away must dismiss the warning. Switching back must restore it.
    Select-RecoveryTab ([IO.Path]::GetFileName($fixture))
    [void](Wait-Step 'Healthy tab does not inherit unavailable warning' {
        $list=Get-Control 'Pane.Left.FileList'
        $list -and !(Get-Control 'Pane.Left.LocationWarning') -and (Get-Rows ([IO.Path]::GetFileName($source)) $list)
    } 8)
    Select-RecoveryTab $names[1]
    Confirm-RecoveryWarning $paths[1] $marker
    [void][IO.Directory]::CreateDirectory($paths[1])
    [IO.File]::WriteAllText((Join-Path $paths[1] $marker), 'button recovered')
    Invoke-GuiButton 'Pane.Left.LocationRetry'
    Confirm-RecoveredLocation $paths[1] $marker

    # The other saved tab was inactive at startup and must use the same policy.
    Select-RecoveryTab $names[0]
    Confirm-RecoveryWarning $paths[0] $marker
    [void][IO.Directory]::CreateDirectory($paths[0])
    [IO.File]::WriteAllText((Join-Path $paths[0] $marker), 'F5 recovered')
    [void](Invoke-WinAppWindow @('send-keys','f5','--via','send-input'))
    Confirm-RecoveredLocation $paths[0] $marker

    # A deliberate navigation to an unrelated nonexistent path is still an error.
    $invalid = Join-Path $fixture 'explicitly-missing'
    if ([IO.Directory]::Exists($invalid)) { throw 'Invalid navigation fixture already exists.' }
    [void](Open-AddressEditor 'Pane.Left')
    [void](Invoke-WinAppWindow @('set-value','Pane.Left.AddressEditor',$invalid))
    [void](Wait-Step 'Explicit invalid path entered' { (Get-AddressValuePattern 'Pane.Left.AddressEditor').Current.Value -eq $invalid } 5)
    Send-DirTrailKeys '{ENTER}'
    [void](Wait-Step 'Explicit navigation reported an unreviewed error' {
        $status = Get-Control 'StatusCenterButton'
        $status -and $status.Current.Name -in '1 failed','失敗 1件' -and !(Get-Control 'Pane.Left.LocationWarning') -and
            (Get-Control 'OperationFailureDetails')
    } 8)
    Confirm-PaneAddress 'Pane.Left' $paths[0]
    $cards = @(Read-OperationEvidence Before @() @() '')
    if ($cards.Count -ne 1 -or $cards[0].State -notmatch '^(Failed|失敗)( |$)' -or
        $cards[0].Title -notin 'Could not open folder','フォルダーを開けませんでした') {
        throw 'Expected exactly one failed folder-open operation.'
    }
    Write-TestEvidence (Join-Path $workspace.Evidence 'location-recovery.json') @{
        Paths=$paths; RestoredTabs=$tabs; RestartPid=$appProcessId; ExplicitError=$cards[0]
    }
}
