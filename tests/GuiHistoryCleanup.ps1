function Initialize-HistoryCleanupFixture {
    $missing = Join-Path $fixture 'history-cleanup-missing'
    $now = [DateTimeOffset]::UtcNow.ToString('o')
    Write-TestEvidence (Join-Path $profileDirectory 'visit-history.json') @{
        Visits = @(@{ Path = $source; LastVisited = $now; Count = 1 },
                   @{ Path = $missing; LastVisited = $now; Count = 1 })
        HiddenPaths = @(); Expansion = @{}
    }
}

function Get-CleanupHistoryItemId([string]$Path) {
    'Sidebar.History.Item.' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Path)))
}

function Get-HistoryCleanupNames([string[]]$Keys) {
    foreach ($name in 'Strings.resx','Strings.ja.resx') {
        $resources = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot "../Localization/$name") -Raw)
        foreach ($key in $Keys) { ($resources.root.data | Where-Object name -ceq $key).value }
    }
}

function Get-HistoryCleanupDialogStatus {
    Get-Control 'Sidebar.History.CleanupDialog.Status'
}

function Get-HistoryCleanupButton([string]$Role) {
    # The captured WinApp tree identifies the dialog and its two buttons.
    # CloseButton is a native ContentDialog template ID, so scope it to this dialog.
    $scope = Get-Control 'Sidebar.History.CleanupDialog'
    if (!$scope) { return }
    $ids = if ($Role -eq 'Confirm') { @('Sidebar.History.CleanupDialog.Confirm','PrimaryButton') }
        else { @('Sidebar.History.CleanupDialog.Cancel','CloseButton') }
    $buttons = @($scope.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button)) | Where-Object {
        !$_.Current.IsOffscreen -and $_.Current.AutomationId -in $ids
    })
    if ($buttons.Count -eq 1) { return $buttons[0] }
}

function Click-HistoryCleanupButton([string]$Role) {
    $button = Wait-Step "History cleanup $Role enabled" {
        $item = Get-HistoryCleanupButton $Role
        if ($item -and $item.Current.IsEnabled) { $item }
    } 8
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) { throw 'History cleanup lost foreground.' }
    $id = $button.Current.AutomationId
    Write-Step "Click history cleanup ${Role}: ID=$id Name=$($button.Current.Name)"
    [void](Invoke-WinAppWindow @('click',$id,'--root','Sidebar.History.CleanupDialog'))
}

function Open-HistoryCleanupDialog([switch]$RightClick) {
    if ($RightClick) {
        [void](Wait-Step 'History heading is visible' { Get-Control 'Sidebar.History.Heading' } 8)
        [void](Invoke-WinAppWindow @('click', 'Sidebar.History.Heading', '--right'))
    } else {
        [void](Wait-Step 'History menu button is visible' { Get-Control 'Sidebar.History.Menu' } 8)
        [void](Invoke-WinAppWindow @('click', 'Sidebar.History.Menu'))
    }
    [void](Wait-Step 'History cleanup menu visible' { Get-Control 'Sidebar.History.Cleanup' } 8)
    [void](Invoke-WinAppWindow @('click', 'Sidebar.History.Cleanup'))
    [void](Wait-Step 'History cleanup dialog content visible' { Get-HistoryCleanupDialogStatus } 8)
}

function Confirm-HistoryCleanup {
    $historyFile = Join-Path $profileDirectory 'visit-history.json'
    $missing = Join-Path $fixture 'history-cleanup-missing'
    $missingId = Get-CleanupHistoryItemId $missing
    $existingId = Get-CleanupHistoryItemId $source
    if (![IO.Directory]::Exists($source) -or [IO.Directory]::Exists($missing)) { throw 'Invalid history cleanup fixture.' }
    [void](Invoke-WinAppWindow @('set-value', 'Sidebar.History.Search', 'history-cleanup-missing'))
    [void](Wait-Step 'Missing visit appears in the history tree' { Get-Control $missingId } 8)
    Open-HistoryCleanupDialog -RightClick
    [void](Wait-Step 'Scan found a removable history entry' {
        $button = Get-HistoryCleanupButton 'Confirm'
        $button -and $button.Current.IsEnabled
    } 8)
    Click-HistoryCleanupButton 'Cancel'
    [void](Wait-Step 'Confirmation cancelled without deleting history' {
        !(Get-HistoryCleanupDialogStatus) -and (Get-Control $missingId)
    } 8)
    $before = Get-Content -LiteralPath $historyFile -Raw | ConvertFrom-Json
    if ($missing -notin $before.Visits.Path -or $missing -in $before.HiddenPaths -or $source -notin $before.Visits.Path) {
        throw 'Cancellation changed the history entries.'
    }
    Open-HistoryCleanupDialog
    [void](Wait-Step 'Second scan allows cleanup' {
        $button = Get-HistoryCleanupButton 'Confirm'
        $button -and $button.Current.IsEnabled
    } 8)
    Click-HistoryCleanupButton 'Confirm'
    [void](Wait-Step 'Only the missing visit removed and hidden locally' {
        $doc = Get-Content -LiteralPath $historyFile -Raw | ConvertFrom-Json
        !(Get-HistoryCleanupDialogStatus) -and !(Get-Control $missingId) -and
            $missing -notin $doc.Visits.Path -and $missing -in $doc.HiddenPaths -and
            $source -in $doc.Visits.Path -and $source -notin $doc.HiddenPaths
    } 8)
    if (![IO.Directory]::Exists($source)) { throw 'Cleanup deleted the real folder.' }
    [void](Invoke-WinAppWindow @('set-value', 'Sidebar.History.Search', [IO.Path]::GetFileName($source)))
    [void](Wait-Step 'Existing visit remains visible' { Get-Control $existingId } 8)
    Open-HistoryCleanupDialog
    $noCandidates = @(Get-HistoryCleanupNames @('HistoryCleanupNoCandidates'))
    [void](Wait-Step 'No candidates remain, cleanup button disabled' {
        $button = Get-HistoryCleanupButton 'Confirm'
        $message = Get-Control 'Sidebar.History.CleanupDialog.Message'
        $button -and !$button.Current.IsEnabled -and $message -and $message.Current.Name -in $noCandidates
    } 8)
    Click-HistoryCleanupButton 'Cancel'
    Write-TestEvidence (Join-Path $workspace.Evidence 'history-cleanup.json') (Get-Content -LiteralPath $historyFile -Raw | ConvertFrom-Json)
}
