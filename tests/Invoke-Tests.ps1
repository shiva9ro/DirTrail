# Requires PowerShell 7. Fixture tests require explicit opt-in.
[CmdletBinding()]
param(
    [switch]$List,
    [switch]$Release,
    [string]$StoreBundle,
    [switch]$IncludeFixtures,
    [switch]$WithoutVSTest,
    [string[]]$Name,
    # ShellIntegration uses the normal profile and leaves the app running; enumerate it last.
    [ValidateSet('InstalledAppSmoke','KeyboardNavigation','FocusRegions','SidebarToggle','FullScreen','SettingsAutosave','PaneDragDrop','ExplorerInterop','RenameFocus','RenameFocusNoReorder','BulkRenameExtension','LockedDeleteRetry','DeleteShortcuts','ReadOnlyCopy','TabScroll','FileDialogNavigation','ExplorerTakeover','HistoryCleanup','LocationRecovery','PaneLayout','ShellIntegration')][string]$GuiTest,
    [string]$UncTestRoot,
    [string]$WinApp,
    [switch]$UseTestProfile,
    [string]$ResultsRoot = (Join-Path $env:USERPROFILE 'Downloads/DirTrail-TestResults'),
    [ValidateRange(1,600)][int]$TimeoutSeconds = 60
)
$ErrorActionPreference = 'Stop'
if ($UncTestRoot -and $GuiTest -ne 'ReadOnlyCopy') { throw '-UncTestRoot requires -GuiTest ReadOnlyCopy.' }
if ($GuiTest -eq 'ReadOnlyCopy' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 240 }
if ($GuiTest -eq 'TabScroll' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 300 }
if ($GuiTest -eq 'KeyboardNavigation' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 300 }
if ($GuiTest -eq 'ShellIntegration' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 180 }
if ($GuiTest -eq 'FileDialogNavigation' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 300 }
if ($GuiTest -eq 'ExplorerTakeover' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 180 }
if ($GuiTest -eq 'HistoryCleanup' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 90 }
if ($GuiTest -in 'LocationRecovery','PaneLayout','FocusRegions','SidebarToggle','FullScreen' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 120 }
$manifest = @(Get-Content (Join-Path $PSScriptRoot 'test-manifest.json') -Raw | ConvertFrom-Json)
$actual = @(Get-ChildItem $PSScriptRoot -Filter 'Test-*.ps1' | ForEach-Object { $_.BaseName.Substring(5) })
if (@($manifest.Name | Sort-Object -Unique).Count -ne $manifest.Count -or
    @(Compare-Object @($manifest.Name) $actual).Count) {
    throw 'Test inventory differs from test-manifest.json. Classify new or removed tests first.'
}
if ($Name) {
    foreach ($n in $Name) {
        if ($n -notin $manifest.Name) { throw "Unknown test: $n" }
    }
}
if ($List) { $manifest | Format-Table Name, Group, Note -Wrap; return }
if (-not $IsWindows) { throw 'Run on Windows with PowerShell 7.' }
if ($Release -and ($Name -or $IncludeFixtures)) { throw '-Release already selects the release suite.' }
if ($StoreBundle -and !$Release) { throw '-StoreBundle requires -Release.' }
if ($GuiTest -and ($Release -or $Name -or $IncludeFixtures -or $WithoutVSTest)) {
    throw '-GuiTest selects a single interactive GUI test. Run other suites separately.'
}
if ($Release -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 300 }
if ($GuiTest -eq 'ExplorerInterop' -and !$PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 240 }
$resultsDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ResultsRoot)
$suite = if ($Release) { 'Release' } elseif ($GuiTest -eq 'ShellIntegration') { 'GUI-ShellIntegration-UIAutomation' } elseif ($GuiTest) { "GUI-$GuiTest-WinApp" } else { 'Selected' }
$runName = "DirTrail-TestRun-$suite-" + [guid]::NewGuid().ToString('N')
$output = Join-Path $resultsDirectory $runName
[void][IO.Directory]::CreateDirectory($output)
if ($GuiTest) {
    $guiScript = if ($GuiTest -eq 'ShellIntegration') { 'Test-ShellIntegration.ps1' } else { 'Test-InstalledAppSmoke.ps1' }
    $guiArguments = @('-NoProfile', '-STA', '-File', (Join-Path $PSScriptRoot $guiScript),
        '-RunInteractive', '-WorkRoot', $output)
    if ($GuiTest -eq 'KeyboardNavigation') { $guiArguments += '-KeyboardNavigation' }
    if ($GuiTest -eq 'FocusRegions') { $guiArguments += '-FocusRegions' }
    if ($GuiTest -eq 'SidebarToggle') { $guiArguments += '-SidebarToggle' }
    if ($GuiTest -eq 'FullScreen') { $guiArguments += '-FullScreen' }
    if ($GuiTest -eq 'SettingsAutosave') { $guiArguments += '-SettingsAutosave' }
    if ($GuiTest -eq 'PaneDragDrop') { $guiArguments += '-PaneDragDrop' }
    if ($GuiTest -eq 'ExplorerInterop') { $guiArguments += '-ExplorerInterop' }
    if ($GuiTest -eq 'RenameFocus') { $guiArguments += '-RenameFocus' }
    if ($GuiTest -eq 'RenameFocusNoReorder') { $guiArguments += '-RenameFocusNoReorder' }
    if ($GuiTest -eq 'TabScroll') { $guiArguments += '-TabScroll' }
    if ($GuiTest -eq 'FileDialogNavigation') { $guiArguments += '-FileDialogNavigation' }
    if ($GuiTest -eq 'ExplorerTakeover') { $guiArguments += '-ExplorerTakeover' }
    if ($GuiTest -eq 'HistoryCleanup') { $guiArguments += '-HistoryCleanup' }
    if ($GuiTest -eq 'LocationRecovery') { $guiArguments += '-LocationRecovery' }
    if ($GuiTest -eq 'PaneLayout') { $guiArguments += '-PaneLayout' }
    if ($GuiTest -in 'BulkRenameExtension','LockedDeleteRetry','DeleteShortcuts','ReadOnlyCopy') { $guiArguments += @('-FileOperationRegression', $GuiTest) }
    if ($UncTestRoot) { $guiArguments += @('-UncTestRoot', $UncTestRoot) }
    if ($WinApp -and $GuiTest -ne 'ShellIntegration') { $guiArguments += @('-WinApp', $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WinApp)) }
    $manifest = @([pscustomobject]@{
        Name=$GuiTest; Group='GUI'; Command=(Join-Path $PSHOME 'pwsh.exe'); Arguments=$guiArguments
    })
}
if ($Release) {
    $architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    if ($architecture -notin 'arm64', 'x64') { throw "Unsupported release test architecture: $architecture" }
    $repoRoot = Split-Path $PSScriptRoot
    $searchWorkRoot = $output
    # The search harness generates C# source. Keep it outside the app's compile glob.
    if ($output.StartsWith($repoRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
        $searchWorkRoot = Join-Path $repoRoot "artifacts\$runName"
        [void][IO.Directory]::CreateDirectory($searchWorkRoot)
    }
    $releaseChecks = @(
        if ($StoreBundle) {
            [pscustomobject]@{
                Name='StoreBundle'; Group='Release'; Script='Test-Distribution.ps1'
                Arguments=@('-StoreBundle', $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StoreBundle))
            }
        }
        [pscustomobject]@{Name='FullTextSearch'; Group='Release'; Script='Test-FullTextSearch.ps1'; Arguments=@('-RuntimeIdentifier', "win-$architecture", '-WorkRoot', $searchWorkRoot)}
        [pscustomobject]@{Name='CopyNetworkPlan'; Group='Release'; Script='Test-CopyUndo.ps1'; Arguments=@('-ParentDirectory', $output, '-TestNetworkCopy')}
        [pscustomobject]@{Name='CopyConflictsAndCancellation'; Group='Release'; Script='Test-CopyUndo.ps1'; Arguments=@('-ParentDirectory', $output, '-RobocopyOnly')}
        [pscustomobject]@{Name='CopyMoveUndoHistory'; Group='Release'; Script='Test-CopyUndo.ps1'; Arguments=@('-ParentDirectory', $output, '-NonInteractiveUndo')}
    )
    if ($WithoutVSTest) {
        $manifest = @($manifest | Where-Object Group -in 'Safe','Fixture') + $releaseChecks
        $IncludeFixtures = $true
    } else {
        $trx = Join-Path $output 'tests.trx'
        $xunit = [pscustomobject]@{
            Name='XUnit'; Group='Release'; Command='dotnet.exe'
            Arguments=@('test', 'tests/DirTrail.Tests/DirTrail.Tests.csproj', '-c', 'Release',
                '--logger', 'trx;LogFileName=tests.trx', '--results-directory', $output,
                '--diag', (Join-Path $output 'vstest.log'))
            ResultFile=$trx
        }
        $manifest = @($xunit) + $releaseChecks
    }
}
Write-Host "Results: $output"
$results = [Collections.Generic.List[object]]::new()
foreach ($test in $manifest) {
    $status = 'Skipped'; $reason = $test.Note; $duration = 0; $code = $null; $evidence = $null
    if ($Name -and $test.Name -notin $Name) { $reason = 'Not selected' }
    elseif ($WithoutVSTest -and $test.Runner -eq 'VSTest') { $reason = 'Requires VSTest' }
    elseif ($test.Group -in 'Safe','Release','GUI' -or ($IncludeFixtures -and $test.Group -eq 'Fixture')) {
        $executable = $test.Command ?? (Join-Path $PSHOME 'pwsh.exe')
        $script = $test.Script ?? "Test-$($test.Name).ps1"
        $arguments = if ($test.Command) { $test.Arguments } else {
            @('-NoProfile', '-NonInteractive', '-File', (Join-Path $PSScriptRoot $script))
            if ($test.Arguments) { $test.Arguments }
        }
        $start = [Diagnostics.ProcessStartInfo]::new($executable)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.WorkingDirectory = Split-Path $PSScriptRoot
        $start.Environment['DIRTRAIL_TEST_FIXTURE_ROOT'] = $output
        foreach ($arg in $arguments) {
            $start.ArgumentList.Add($arg)
        }
        $process = [Diagnostics.Process]::new()
        $process.StartInfo = $start
        $watch = [Diagnostics.Stopwatch]::StartNew()
        try {
            [void]$process.Start()
            $stdout = $process.StandardOutput.ReadToEndAsync()
            $stderr = $process.StandardError.ReadToEndAsync()
            if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
                $process.Kill($true)
                $process.WaitForExit()
                $status = 'Timeout'; $reason = "Exceeded $TimeoutSeconds seconds"
                if ($test.Group -eq 'GUI') {
                    try {
                        $markers = @(Get-ChildItem -LiteralPath $output -Directory | ForEach-Object {
                            $path = Join-Path $_.FullName 'evidence/process.json'
                            if (Test-Path -LiteralPath $path -PathType Leaf) { $path }
                        })
                        if ($markers.Count -eq 1) {
                            $identity = Get-Content -LiteralPath $markers[0] -Raw | ConvertFrom-Json
                            $app = Get-Process -Id $identity.Pid -ErrorAction SilentlyContinue
                            if ($app) {
                                try {
                                    if ($app.ProcessName -eq 'DirTrail' -and
                                        $app.StartTime.ToUniversalTime().Ticks.ToString() -eq $identity.StartUtcTicks) {
                                        try { $app.Kill() }
                                        catch { if (!$app.HasExited) { throw } }
                                        if (!$app.WaitForExit(10000)) { throw "DirTrail PID $($app.Id) did not exit." }
                                        $reason += "; DirTrail PID $($app.Id) exited"
                                    }
                                } finally { $app.Dispose() }
                            }
                        }
                    } catch { $reason += "; GUI cleanup failed: $($_.Exception.Message)" }
                }
            } else {
                $code = $process.ExitCode
                $status = if ($code -eq 0) { 'Passed' } else { 'Failed' }
                $reason = "Exit code $code"
            }
            ($stdout.GetAwaiter().GetResult() + [Environment]::NewLine + $stderr.GetAwaiter().GetResult()) |
                Set-Content (Join-Path $output "$($test.Name).log") -Encoding utf8
            if ($test.Group -eq 'GUI') {
                $reports = @(Get-ChildItem -LiteralPath $output -Directory | ForEach-Object {
                    $path = Join-Path $_.FullName 'evidence/run.json'
                    if (Test-Path -LiteralPath $path -PathType Leaf) { $path }
                })
                if ($reports.Count -eq 1) { $evidence = $reports[0] }
                if ($GuiTest -eq 'ShellIntegration' -and $evidence) {
                    $shellReport = Get-Content -LiteralPath $evidence -Raw | ConvertFrom-Json
                    if ($shellReport.Error) { Write-Host "ShellIntegration preflight: $($shellReport.Error)" }
                    $shellReport.Cases | Format-Table Name,Result,DurationMs,Detail -Wrap | Out-Host
                }
                if ($GuiTest -eq 'FileDialogNavigation' -and $evidence) {
                    $dialogReport = Get-Content -LiteralPath $evidence -Raw | ConvertFrom-Json
                    $dialogReport.FileDialogCases | Format-Table Name,Result,Error -Wrap | Out-Host
                }
                if ($status -eq 'Passed') {
                    if (!$evidence) { throw 'The GUI test returned success without a unique run.json.' }
                    $report = Get-Content -LiteralPath $evidence -Raw | ConvertFrom-Json
                    $caseId = if ($GuiTest -eq 'InstalledAppSmoke') { 'PS-024' } else { $GuiTest }
                    $driver = if ($GuiTest -eq 'ShellIntegration') { 'UIAutomation' } else { 'WinApp' }
                    if ($report.CaseId -ne $caseId -or $report.Driver -ne $driver -or
                        $report.Result -ne 'Pass' -or $report.Operation -ne 'Pass' -or $report.Verification -ne 'Pass') {
                        throw 'The GUI run.json did not confirm the selected test and driver passed.'
                    }
                }
            }
            if ($test.ResultFile -and $status -eq 'Passed') {
                [xml]$report = Get-Content -LiteralPath $test.ResultFile -Raw
                if ([int]$report.TestRun.ResultSummary.Counters.executed -lt 1) {
                    throw 'The test runner reported success without executing any tests.'
                }
            }
        } catch {
            $status = 'Failed'; $reason = $_.Exception.Message
        } finally { $duration = $watch.ElapsedMilliseconds; $process.Dispose() }
        Write-Host "$($test.Name): $status ($duration ms)"
    }
    $results.Add([pscustomobject]@{Name=$test.Name; Group=$test.Group; Status=$status; DurationMs=$duration; ExitCode=$code; Reason=$reason; Evidence=$evidence})
    # Save after each test so an interrupted run still has its completed results.
    $results | Export-Csv (Join-Path $output 'results.csv') -NoTypeInformation -Encoding utf8
}
[pscustomobject]@{
    RecordedUtc=[DateTime]::UtcNow.ToString('o')
    PowerShell=$PSVersionTable.PSVersion.ToString()
    Architecture=[Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
    OS=[Environment]::OSVersion.VersionString
    Results=@($results.ToArray())
} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'results.json') -Encoding utf8
$results | Group-Object Status | Select-Object Name,Count | Format-Table
Write-Host "Results: $output"
if (@($results | Where-Object Status -in @('Failed','Timeout')).Count) { exit 1 }
if (-not @($results | Where-Object Status -eq 'Passed').Count) { exit 2 }
