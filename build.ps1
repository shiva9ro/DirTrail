param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('Auto','x64','ARM64','x86')][string]$Platform = 'Auto',
    [switch]$Run,
    [switch]$NoRestore,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
if ($NoBuild -and !$Run) { throw '-NoBuild requires -Run.' }
if ($Run -and !$PSBoundParameters.ContainsKey('Configuration')) {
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
if (!$NoBuild) {
    $buildArguments = @('build', $project, '-c', $Configuration, "-p:Platform=$Platform", '-p:WindowsPackageType=None')
    if ($NoRestore) { $buildArguments += '--no-restore' }
    & dotnet @buildArguments
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($Run) {
    & dotnet run --project $project -c $Configuration --no-build --launch-profile 'DirTrail (Unpackaged)' "-p:Platform=$Platform" '-p:WindowsPackageType=None'
}
exit $LASTEXITCODE
