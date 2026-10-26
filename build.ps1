param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('Auto','x64','ARM64','x86')][string]$Platform = 'Auto'
)
$ErrorActionPreference = 'Stop'
if ($Platform -eq 'Auto') {
    $Platform = switch ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()) {
        'Arm64' { 'ARM64' }
        'X64' { 'x64' }
        'X86' { 'x86' }
        default { throw 'Unsupported Windows architecture' }
    }
}
Write-Host "DirTrail: $Configuration / $Platform"
& dotnet build (Join-Path $PSScriptRoot 'DirTrail.csproj') -c $Configuration "-p:Platform=$Platform"
exit $LASTEXITCODE