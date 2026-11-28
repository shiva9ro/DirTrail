#requires -Version 7.0
using namespace System.Windows.Automation

[CmdletBinding()]
param(
    [string]$PackageName,
    [version]$ExpectedVersion,
    [string]$WorkRoot = (Join-Path $env:USERPROFILE 'Downloads'),
    [switch]$RunInteractive
)

$ErrorActionPreference = 'Stop'
if (!$RunInteractive) {
    throw 'Use -RunInteractive on a test desktop. This test launches DirTrail, replaces the clipboard, and undoes a test file copy.'
}
if (!$IsWindows -or ![Environment]::UserInteractive -or
    [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run from an unlocked Windows test desktop using pwsh -STA.'
}
if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) {
    throw 'Exit all running DirTrail instances, including the notification-area instance, before testing.'
}

$installed = @(Get-AppxPackage -PackageTypeFilter Main)
$packages = @(
    if ($PackageName) {
        $installed | Where-Object { $_.Name -eq $PackageName -or $_.PackageFamilyName -eq $PackageName }
    } else {
        $installed | Where-Object { $_.Name -in 'DirTrail', 'shiva9ro.DirTrail', 'DirTrail.Validation' }
    }
)
$matching = @($packages | Where-Object { !$ExpectedVersion -or [version]$_.Version -eq $ExpectedVersion })
if ($matching.Count -ne 1) {
    $candidates = @($installed | Where-Object { $_.Name -like '*DirTrail*' -or $packages -contains $_ })
    $details = ($candidates | ForEach-Object { "$($_.Name) $($_.Version) [$($_.PackageFamilyName)]" }) -join ', '
    if (!$details) { $details = '(none for the current Windows user)' }
    $requested = if ($PackageName) { $PackageName } else { 'automatic DirTrail detection' }
    if ($ExpectedVersion) { $requested += " version $ExpectedVersion" }
    throw "Found $($matching.Count) matching main packages for '${requested}'. Installed candidates: $details. Select one with -PackageName (name or package family name) and, if needed, -ExpectedVersion."
}
$package = $matching[0]
$appId = "$($package.PackageFamilyName)!App"

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class DirTrailSmokeDesktop
{
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"),
        InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out int processId);
    }

    public static int Launch(string appId, string folder)
    {
        var type = Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"), true);
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
        try
        {
            manager.ActivateApplication(appId, "--open \"" + folder + "\"", 0, out int processId);
            return processId;
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr window);
}
'@

$workDirectory = (Resolve-Path -LiteralPath $WorkRoot).ProviderPath
$fixture = Join-Path $workDirectory ('DirTrail-InstalledSmoke-' + [guid]::NewGuid().ToString('N'))
$target = Join-Path $fixture 'Smoke destination'
$fileName = 'DirTrail smoke source.txt'
$markerName = 'DirTrail destination marker.txt'
$sourceFile = Join-Path $fixture $fileName
$copiedFile = Join-Path $target $fileName
[void][IO.Directory]::CreateDirectory($target)
[IO.File]::WriteAllText($sourceFile, "DirTrail smoke `u{78BA}`u{8A8D} $([guid]::NewGuid())")
[IO.File]::WriteAllText((Join-Path $target $markerName), 'Leave this file unchanged.')
$sourceHash = (Get-FileHash -LiteralPath $sourceFile).Hash
$markerHash = (Get-FileHash -LiteralPath (Join-Path $target $markerName)).Hash
$log = Join-Path $fixture 'smoke.log'

function Write-Step([string]$Message) {
    $line = "$(Get-Date -Format o) $Message"
    Add-Content -LiteralPath $log -Value $line
    Write-Host $line
}

function Wait-Step([string]$Description, [scriptblock]$Check) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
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
    } while ($watch.Elapsed.TotalSeconds -lt 20)
    throw "Timed out waiting for ${Description}. $lastError"
}

function Get-Row([string]$Name, [AutomationElement]$Scope = $window) {
    $nameProperty = [AutomationElement]::NameProperty
    $condition = [PropertyCondition]::new($nameProperty, $Name)
    if ($Name.EndsWith('.txt', [StringComparison]::OrdinalIgnoreCase)) {
        # The installed app may be configured to hide file extensions.
        $condition = [OrCondition]::new($condition,
            [PropertyCondition]::new($nameProperty, [IO.Path]::GetFileNameWithoutExtension($Name)))
    }
    foreach ($element in $Scope.FindAll([TreeScope]::Descendants, $condition)) {
        $row = $element
        while ($null -ne $row -and !$row.Equals($Scope)) {
            if ($row.Current.ControlType -eq [ControlType]::ListItem -and !$row.Current.IsOffscreen) {
                return $row
            }
            $row = [TreeWalker]::RawViewWalker.GetParent($row)
        }
    }
}

function Get-FileList([AutomationElement]$Row) {
    $parent = [TreeWalker]::RawViewWalker.GetParent($Row)
    while ($null -ne $parent -and !$parent.Equals($window)) {
        if ($parent.Current.ControlType -eq [ControlType]::List) { return $parent }
        $parent = [TreeWalker]::RawViewWalker.GetParent($parent)
    }
    throw 'Could not find the list for the destination pane.'
}

function Select-Row([AutomationElement]$Row) {
    $selection = [SelectionItemPattern]$Row.GetCurrentPattern([SelectionItemPattern]::Pattern)
    $selection.Select()
    $Row.SetFocus()
    if (!$selection.Current.IsSelected -or !$Row.Current.HasKeyboardFocus) {
        throw "Could not select and focus '$($Row.Current.Name)'."
    }
}

function Send-DirTrailKeys([string]$Keys) {
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) {
        throw "DirTrail lost foreground focus before '$Keys'."
    }
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
}

function Get-AddressValuePattern {
    $focused = [AutomationElement]::FocusedElement
    if ($null -eq $focused -or $focused.Current.ProcessId -ne $appProcessId -or
        $focused.Current.ControlType -ne [ControlType]::Edit -or
        ($focused.Current.AutomationId -ne 'PathBox' -and $focused.Current.Name -notin 'Address', 'アドレス')) {
        return
    }
    return [ValuePattern]$focused.GetCurrentPattern([ValuePattern]::Pattern)
}

function Open-AddressEditor {
    Send-DirTrailKeys '^l'
    Wait-Step 'Address editor focused' { Get-AddressValuePattern }
}

function Test-FileHash([string]$Path, [string]$ExpectedHash) {
    if (![IO.File]::Exists($Path)) { return $false }
    try { return (Get-FileHash -LiteralPath $Path).Hash -eq $ExpectedHash }
    catch [IO.IOException] { return $false }
}

function Test-ClipboardSource {
    $clipboardFiles = [System.Windows.Forms.Clipboard]::GetFileDropList()
    return $clipboardFiles.Count -eq 1 -and $clipboardFiles[0] -eq $sourceFile
}

try {
    Write-Step "Package=$($package.PackageFullName); OS=$([Environment]::OSVersion.Version); fixture=$fixture"
    $appProcessId = [DirTrailSmokeDesktop]::Launch($appId, $fixture)
    $windowHandle = Wait-Step 'DirTrail main window' {
        $process = Get-Process -Id $appProcessId -ErrorAction SilentlyContinue
        if ($process -and $process.MainWindowHandle -ne [IntPtr]::Zero) { $process.MainWindowHandle }
    }
    $window = [AutomationElement]::FromHandle($windowHandle)
    if ($window.Current.ProcessId -ne $appProcessId) { throw 'The target window does not belong to the activated package.' }
    if ([DirTrailSmokeDesktop]::GetForegroundWindow() -ne $windowHandle) {
        [void][DirTrailSmokeDesktop]::SetForegroundWindow($windowHandle)
    }

    $sourceRow = Wait-Step 'Source file listed' { Get-Row $fileName }
    Select-Row $sourceRow
    Send-DirTrailKeys '^c'
    [void](Wait-Step 'Clipboard contains exactly the test source file' { Test-ClipboardSource })

    $address = Open-AddressEditor
    $currentPath = $address.Current.Value
    if ($currentPath -ne $fixture) { throw "Expected source folder '$fixture'; address shows '$currentPath'." }
    $address.SetValue($target)
    if ($address.Current.Value -ne $target) { throw "Could not enter the destination path '$target'." }
    Write-Step "Submitting destination address: $target"
    Send-DirTrailKeys '{ENTER}'
    [void](Wait-Step 'Address submission completed' { !(Get-AddressValuePattern) })

    # Reopen the editor so its value comes from the active pane's committed path.
    $address = Open-AddressEditor
    $currentPath = $address.Current.Value
    if ($currentPath -ne $target) { throw "Expected destination '$target'; address shows '$currentPath'." }
    Write-Step "Destination address confirmed: $currentPath"
    Send-DirTrailKeys '{ESC}'
    $markerRow = Wait-Step 'Destination marker listed' { Get-Row $markerName }
    $destinationList = Get-FileList $markerRow
    Select-Row $markerRow
    if (!(Test-ClipboardSource)) { throw 'The clipboard changed before paste.' }
    Send-DirTrailKeys '^v'
    [void](Wait-Step 'Source and destination SHA-256 match' { Test-FileHash $copiedFile $sourceHash })

    $copiedRow = Wait-Step 'Copied file listed' { Get-Row $fileName $destinationList }
    Select-Row $copiedRow
    Write-Step 'Starting Undo of the test copy. A Windows Shell prompt may prevent completion.'
    Send-DirTrailKeys '^z'
    [void](Wait-Step 'Undo removed the copy from disk and from the file list' {
        ![IO.File]::Exists($copiedFile) -and !(Get-Row $fileName $destinationList)
    })
    if (!(Test-FileHash $sourceFile $sourceHash) -or
        !(Test-FileHash (Join-Path $target $markerName) $markerHash)) {
        throw 'Undo changed the original file or the destination marker.'
    }
    Write-Step 'PASS: package launch, copy, paste, undo, and file integrity.'
} catch {
    Write-Step "FAIL: $($_.Exception.Message)"
    throw
}
