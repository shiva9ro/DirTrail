param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('Auto','x64','ARM64','x86')][string]$Platform = 'Auto',
    [switch]$Run,
    [switch]$NoRestore,
    [switch]$NoBuild,
    [switch]$Smoke
)
$ErrorActionPreference = 'Stop'
if ($Smoke -and ($Run -or $NoBuild)) { throw '-Smoke builds and launches DirTrail itself. Do not combine it with -Run or -NoBuild.' }
if ($Smoke) {
    if (!$IsWindows -or ![Environment]::UserInteractive -or
        [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
        throw 'Run -Smoke from an unlocked Windows test desktop using pwsh -STA.'
    }
    if (Get-Process -Name DirTrail -ErrorAction SilentlyContinue) {
        throw 'Exit all running DirTrail instances, including the notification-area instance, before running -Smoke.'
    }
}
if ($NoBuild -and !$Run) { throw '-NoBuild requires -Run.' }
if (($Run -or $Smoke) -and !$PSBoundParameters.ContainsKey('Configuration')) {
    $Configuration = 'Debug'
}
if ($Platform -eq 'Auto') {
    $Platform = switch ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()) {
        'Arm64' { 'ARM64' }
        'X64' { 'x64' }
        'X86' { 'x86' }
        default { throw 'Unsupported Windows architecture' }
    }
}
Write-Host "DirTrail: $Configuration / $Platform"
$project = Join-Path $PSScriptRoot 'DirTrail.csproj'
$buildProperties = @("-p:Configuration=$Configuration", "-p:Platform=$Platform", '-p:WindowsPackageType=None')
if (!$NoBuild) {
    $buildArguments = @('build', $project) + $buildProperties
    if ($NoRestore) { $buildArguments += '--no-restore' }
    & dotnet @buildArguments
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($Smoke) {
    $targetPath = & dotnet msbuild $project @buildProperties -nologo -getProperty:TargetPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if (@($targetPath).Count -ne 1 -or ![IO.File]::Exists($targetPath) -or
        [IO.Path]::GetFileName($targetPath) -ne 'DirTrail.dll') {
        throw "Could not resolve the built DirTrail assembly: $targetPath"
    }
    $exePath = [IO.Path]::ChangeExtension($targetPath, '.exe')
    & (Join-Path $PSScriptRoot 'tests/Test-InstalledAppSmoke.ps1') -ExecutablePath $exePath -RunInteractive
    exit 0
}
if ($Run) {
    & dotnet run --project $project -c $Configuration --no-build --launch-profile 'DirTrail (Unpackaged)' "-p:Platform=$Platform" '-p:WindowsPackageType=None'
}
exit $LASTEXITCODE
