# Requires PowerShell 7. Fixture tests require explicit opt-in.
[CmdletBinding()]
param(
    [switch]$List,
    [switch]$IncludeFixtures,
    [string[]]$Name,
    [ValidateRange(1,600)][int]$TimeoutSeconds = 60
)
$ErrorActionPreference = 'Stop'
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
$output = Join-Path $env:USERPROFILE ("Downloads/DirTrail-TestRun-" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($output)
$results = [Collections.Generic.List[object]]::new()
foreach ($test in $manifest) {
    $status = 'Skipped'; $reason = $test.Note; $duration = 0; $code = $null
    if ($Name -and $test.Name -notin $Name) { $reason = 'Not selected' }
    elseif ($test.Group -eq 'Safe' -or ($IncludeFixtures -and $test.Group -eq 'Fixture')) {
        $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.WorkingDirectory = Split-Path $PSScriptRoot
        foreach ($arg in @('-NoProfile','-NonInteractive','-File',(Join-Path $PSScriptRoot "Test-$($test.Name).ps1"))) {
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
            } else {
                $code = $process.ExitCode
                $status = if ($code -eq 0) { 'Passed' } else { 'Failed' }
                $reason = "Exit code $code"
            }
            ($stdout.GetAwaiter().GetResult() + [Environment]::NewLine + $stderr.GetAwaiter().GetResult()) |
                Set-Content (Join-Path $output "$($test.Name).log") -Encoding utf8
        } catch {
            $status = 'Failed'; $reason = $_.Exception.Message
        } finally { $duration = $watch.ElapsedMilliseconds; $process.Dispose() }
        Write-Host "$($test.Name): $status ($duration ms)"
    }
    $results.Add([pscustomobject]@{Name=$test.Name; Group=$test.Group; Status=$status; DurationMs=$duration; ExitCode=$code; Reason=$reason})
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
