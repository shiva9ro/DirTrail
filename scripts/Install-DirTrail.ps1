# Certificate installation is elevated separately; app installation stays with the caller.
$ErrorActionPreference = 'Stop'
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
    $standard = Join-Path $PSScriptRoot 'Add-AppDevPackage.ps1'
    $bundles = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.msixbundle' -File)
    if ($bundles.Count -ne 1) { throw 'Exactly one MSIXBundle is required.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $bundles[0].FullName
    if (-not $signature.SignerCertificate -or $signature.Status -in @('HashMismatch','NotSigned','NotSupportedFileFormat')) {
        throw ('Package signature rejected: ' + $signature.Status)
    }
    if ($signature.Status -ne 'Valid') {
        if (-not (Test-Path -LiteralPath $standard)) { throw 'Certificate setup requires Add-AppDevPackage.ps1. Extract the complete distribution ZIP first.' }
        $certs = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cer' -File)
        if ($certs.Count -ne 1) { throw 'Exactly one matching CER is required.' }
        $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certs[0].FullName)
        try {
            if ($certificate.Thumbprint -ne $signature.SignerCertificate.Thumbprint) {
                throw 'The CER does not match the package signer.'
            }
        } finally { $certificate.Dispose() }
        Write-Host 'Approve the Windows administrator prompt to trust the DirTrail publisher.'
        # Encode paths to preserve spaces, apostrophes and Japanese characters across elevation.
        $scriptLiteral = "'" + $standard.Replace("'", "''") + "'"
        $certLiteral = "'" + $certs[0].FullName.Replace("'", "''") + "'"
        $payload = '$ErrorActionPreference = ''Stop''; try { & ' + $scriptLiteral +
            ' -CertificatePath ' + $certLiteral + ' -Force -SkipLoggingTelemetry; exit 0 } catch { exit 1 }'
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($payload))
        $child = Start-Process -FilePath "$PSHOME\powershell.exe" -Verb RunAs -WindowStyle Hidden -ArgumentList @(
            '-NoProfile','-ExecutionPolicy','Bypass','-EncodedCommand',$encoded) -Wait -PassThru
        if ($child.ExitCode -ne 0) { throw ('Certificate registration failed: ' + $child.ExitCode) }
        $signature = Get-AuthenticodeSignature -LiteralPath $bundles[0].FullName
        if ($signature.Status -ne 'Valid') { throw ('Package is still not trusted: ' + $signature.Status) }
    }
    # Let Windows validate deployment policy; the SDK's developer-license precheck is obsolete.
    $architecture = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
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
