# Certificate installation is elevated separately; app installation stays with the caller.
$ErrorActionPreference = 'Stop'
# Keep this in sync with PackageCertificateThumbprint in DirTrail.csproj.
$publisherThumbprint = '40A7B8F73905B722506AEB1273E888A6BBCCA5A9'
function Install-MissingX64Runtime {
    param([string]$Name, [string[]]$Arguments, [scriptblock]$IsInstalled)
    if (& $IsInstalled) { return }
    $path = Join-Path $PSScriptRoot $Name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing runtime installer: $Name" }
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') {
        throw "Microsoft signature verification failed: $Name"
    }
    Write-Host "Installing $Name..."
    $process = Start-Process -FilePath $path -ArgumentList $Arguments -Wait -PassThru
    if ($process.ExitCode -in 1641, 3010) { throw 'Restart Windows and then run Install-DirTrail.cmd again.' }
    if ($process.ExitCode -ne 0 -or -not (& $IsInstalled)) {
        throw "Runtime not available after setup: $Name (exit $($process.ExitCode))."
    }
}
function Get-DirTrailDependencies {
    param([string]$Root, [string]$Architecture)
    $folders = switch ($Architecture.ToUpperInvariant()) {
        'AMD64' { @('', 'x86', 'x64') }
        'X64'   { @('', 'x86', 'x64') }
        'ARM64' { @('', 'x86', 'arm', 'arm64') }
        'X86'   { @('', 'x86') }
        default { throw "Unsupported Windows architecture: $Architecture" }
    }
    $dependencyRoot = Join-Path $Root 'Dependencies'
    foreach ($folder in $folders) {
        $path = if ($folder) { Join-Path $dependencyRoot $folder } else { $dependencyRoot }
        if (Test-Path -LiteralPath $path -PathType Container) {
            Get-ChildItem -LiteralPath $path -File -ErrorAction Stop |
                Where-Object { $_.Extension -in '.appx', '.msix' } |
                Select-Object -ExpandProperty FullName
        }
    }
}
try {
    $bundles = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.msixbundle' -File)
    if ($bundles.Count -ne 1) { throw 'Exactly one MSIXBundle is required.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $bundles[0].FullName
    if (-not $signature.SignerCertificate -or $signature.Status -in @('HashMismatch','NotSigned','NotSupportedFileFormat')) {
        throw ('Package signature rejected: ' + $signature.Status)
    }
    if ($signature.Status -ne 'Valid') {
        if ($signature.SignerCertificate.Thumbprint -ne $publisherThumbprint) {
            throw 'The package signer does not match the DirTrail distribution certificate.'
        }
        Write-Host 'Approve the Windows administrator prompt to trust the DirTrail publisher.'
        # Pass the public certificate bytes so the elevated process never reopens a distribution file.
        $certificateData = [Convert]::ToBase64String($signature.SignerCertificate.RawData)
        $payload = @'
$ErrorActionPreference = 'Stop'
try {
    $bytes = [Convert]::FromBase64String('CERTIFICATE_DATA')
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes)
    try {
        if ($certificate.Thumbprint -ne 'PUBLISHER_THUMBPRINT') {
            throw 'The certificate does not match the DirTrail publisher.'
        }
        $store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'LocalMachine')
        try {
            $store.Open('ReadWrite, OpenExistingOnly')
            $store.Add($certificate)
        } finally { $store.Dispose() }
    } finally { $certificate.Dispose() }
    exit 0
} catch {
    exit 1
}
'@
        $payload = $payload.Replace('CERTIFICATE_DATA', $certificateData).Replace('PUBLISHER_THUMBPRINT', $publisherThumbprint)
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($payload))
        $child = Start-Process -FilePath "$PSHOME\powershell.exe" -Verb RunAs -WindowStyle Hidden -ArgumentList @(
            '-NoProfile','-NonInteractive','-EncodedCommand',$encoded) -Wait -PassThru
        if ($child.ExitCode -ne 0) { throw ('Certificate registration failed: ' + $child.ExitCode) }
        $signature = Get-AuthenticodeSignature -LiteralPath $bundles[0].FullName
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $publisherThumbprint) {
            throw ('The package could not be verified with the DirTrail distribution certificate: ' + $signature.Status)
        }
    }
    # Let Windows validate deployment policy; the SDK's developer-license precheck is obsolete.
    $architecture = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    $windowsRuntime = 'WindowsAppRuntimeInstall-x64.exe'
    $dotnetRuntime = 'dotnet-runtime-11.0.0-win-x64.exe'
    if ($architecture -in 'AMD64', 'X64' -and
        ((Test-Path -LiteralPath (Join-Path $PSScriptRoot $windowsRuntime)) -or
         (Test-Path -LiteralPath (Join-Path $PSScriptRoot $dotnetRuntime)))) {
        Install-MissingX64Runtime $windowsRuntime @('--quiet') {
            @(
                Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime.2' -PackageTypeFilter Framework |
                    Where-Object { $_.Architecture -eq 'X64' -and [version]$_.Version -ge [version]'2.5.1.0' }
            ).Count -gt 0
        }
        Install-MissingX64Runtime $dotnetRuntime @('/install', '/quiet', '/norestart') {
            $dotnet = Join-Path $env:ProgramW6432 'dotnet\dotnet.exe'
            if (Test-Path -LiteralPath $dotnet -PathType Leaf) {
                $runtimes = & $dotnet --list-runtimes
                $LASTEXITCODE -eq 0 -and [bool]($runtimes -match '^Microsoft\.NETCore\.App 11\.0\.\d+ \[')
            } else { $false }
        }
    }
    $dependencies = @(Get-DirTrailDependencies -Root $PSScriptRoot -Architecture $architecture)
    $install = @{
        Path = $bundles[0].FullName
        ForceApplicationShutdown = $true
        ErrorAction = 'Stop'
    }
    if ($dependencies.Count -gt 0) { $install.DependencyPath = $dependencies }
    Write-Host 'Installing DirTrail...'
    Add-AppxPackage @install
    try {
        $package = Get-AppxPackage -Name 'DirTrail' | Select-Object -First 1
        if (-not $package) { throw 'Installed package was not found for this user.' }
        Start-Process -FilePath "$env:WINDIR\explorer.exe" -ArgumentList ("shell:AppsFolder\" + $package.PackageFamilyName + "!App")
        Write-Host 'DirTrail launch requested.'
    } catch {
        Write-Warning ('Installation succeeded, but DirTrail could not be launched. Open it from Start. ' + $_.Exception.Message)
        exit 2
    }
    exit 0
} catch {
    Write-Host ('Setup failed or was cancelled: ' + $_.Exception.Message)
    Write-Host ('Error ID: ' + $_.FullyQualifiedErrorId)
    if ($_.ErrorDetails.Message) { Write-Host $_.ErrorDetails.Message }
    exit 1
}
