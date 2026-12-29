#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BundlePath,
    [Parameter(Mandatory)][string]$RuntimeDirectory,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts')
)

$ErrorActionPreference = 'Stop'
$bundle = Get-Item -LiteralPath $BundlePath
if ($bundle.PSIsContainer -or $bundle.Extension -ne '.msixbundle') { throw 'Specify a signed MSIXBundle.' }

$project = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../DirTrail.csproj') -Raw)
$appManifest = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Package.appxmanifest') -Raw)
$thumbprint = $project.Project.PropertyGroup.PackageCertificateThumbprint | Where-Object { $_ }
$signature = Get-AuthenticodeSignature -LiteralPath $bundle.FullName
if ($signature.Status -notin 'Valid', 'NotTrusted' -or $signature.SignerCertificate.Thumbprint -ne $thumbprint) {
    throw "DirTrail bundle signature rejected: $($signature.Status)"
}

$archive = [IO.Compression.ZipFile]::OpenRead($bundle.FullName)
try {
    $reader = [IO.StreamReader]::new($archive.GetEntry('AppxMetadata/AppxBundleManifest.xml').Open())
    try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($manifest.Bundle.Identity.Name -ne $appManifest.Package.Identity.Name -or
        $manifest.Bundle.Identity.Publisher -ne $appManifest.Package.Identity.Publisher) {
        throw 'The bundle identity does not match the DirTrail sideload identity.'
    }
    if (-not ($manifest.Bundle.Packages.Package | Where-Object { $_.Type -eq 'application' -and $_.Architecture -eq 'x64' })) {
        throw 'The bundle has no x64 application package.'
    }
    $version = [version]$manifest.Bundle.Identity.Version
} finally { $archive.Dispose() }

$windowsRuntime = Get-Item -LiteralPath (Join-Path $RuntimeDirectory 'WindowsAppRuntimeInstall-x64.exe')
$dotnetRuntime = Get-Item -LiteralPath (Join-Path $RuntimeDirectory 'dotnet-runtime-11.0.0-win-x64.exe')
foreach ($runtime in $windowsRuntime, $dotnetRuntime) {
    $signature = Get-AuthenticodeSignature -LiteralPath $runtime.FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') {
        throw "Microsoft signature verification failed: $($runtime.Name)"
    }
}
if ($windowsRuntime.VersionInfo.ProductVersion -notmatch '^2\.7\.2(?:\.|$)' -or
    $dotnetRuntime.VersionInfo.ProductVersion -notmatch '^11\.0\.0(?:\.|$)') {
    throw 'Runtime installers must match Windows App Runtime 2.7.2 and .NET Runtime 11.0.0.'
}

$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($output)
$zip = Join-Path $output "DirTrail-$version-workplace-x64.zip"
$pending = "$zip.$([guid]::NewGuid().ToString('N')).tmp"
try {
    $archive = [IO.Compression.ZipFile]::Open($pending, 'Create')
    try {
        $files = @($bundle.FullName, $windowsRuntime.FullName, $dotnetRuntime.FullName,
            (Join-Path $PSScriptRoot 'Install-DirTrail.cmd'), (Join-Path $PSScriptRoot 'Install-DirTrail.ps1'))
        foreach ($file in $files) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file,
                [IO.Path]::GetFileName($file), 'Fastest')
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($pending, $zip)
    Write-Output $zip
} finally {
    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
}
