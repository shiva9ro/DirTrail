# Compatibility entry point; assertions live in DirTrail.Tests.
$ErrorActionPreference = 'Stop'
& dotnet test (Join-Path $PSScriptRoot 'DirTrail.Tests/DirTrail.Tests.csproj') -c Release --filter 'FullyQualifiedName~DirTrail.Tests.RefreshChecks' --nologo
if ($LASTEXITCODE -ne 0) { throw 'xUnit test failed: IncrementalRefresh' }
