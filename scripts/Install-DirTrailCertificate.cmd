@echo off
setlocal
set "DIRTRAIL_CERT_INSTALLER=%~f0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$text = [IO.File]::ReadAllText($env:DIRTRAIL_CERT_INSTALLER); $body = ($text -split '(?m)^:POWERSHELL\r?$', 2)[1]; & ([scriptblock]::Create($body))"
set "install_result=%errorlevel%"
echo.
pause
exit /b %install_result%
:POWERSHELL
$ErrorActionPreference = 'Stop'
try {
    $folder = Split-Path -LiteralPath $env:DIRTRAIL_CERT_INSTALLER
    $certificates = @(Get-ChildItem -LiteralPath $folder -Filter '*.cer' -File)
    if ($certificates.Count -ne 1) {
        throw 'Place this CMD and exactly one DirTrail .cer file in the same folder.'
    }
    $certificatePath = $certificates[0].FullName
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificatePath)
    Write-Host 'DirTrail certificate setup'
    Write-Host ('Certificate: ' + $certificate.Subject)
    Write-Host ('Thumbprint:  ' + $certificate.Thumbprint)
    Write-Host 'Store: Local Computer / Trusted People'
    $thumbprint = $certificate.Thumbprint
    $certificate.Dispose()
    if (Test-Path -LiteralPath ('Cert:\LocalMachine\TrustedPeople\' + $thumbprint)) {
        Write-Host 'This certificate is already installed.'
        exit 0
    }
    # Encode the script so spaces, apostrophes and non-ASCII paths survive elevation.
    $quotedPath = "'" + $certificatePath.Replace("'", "''") + "'"
    $payload = @'
$ErrorActionPreference = 'Stop'
try {
    $installed = Import-Certificate -FilePath CERTIFICATE_PATH -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople'
    if (-not $installed) { throw 'Certificate import returned no certificate.' }
    exit 0
} catch {
    Write-Host ('Certificate installation failed: ' + $_.Exception.Message)
    exit 1
}
'@
    $payload = $payload.Replace('CERTIFICATE_PATH', $quotedPath)
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($payload))
    Write-Host 'Approve the administrator prompt to install the certificate.'
    $process = Start-Process -FilePath "$PSHOME\powershell.exe" -Verb RunAs -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encoded) -PassThru -Wait
    if ($process.ExitCode -ne 0) { throw ('Certificate installation failed. Exit code: ' + $process.ExitCode) }
    if (-not (Test-Path -LiteralPath ('Cert:\LocalMachine\TrustedPeople\' + $thumbprint))) {
        throw 'The certificate was not found in Trusted People after installation.'
    }
    Write-Host 'Certificate installed successfully.'
    Write-Host 'Next: double-click the DirTrail .msixbundle to install the app.'
    exit 0
} catch {
    Write-Host ('Setup failed or was cancelled: ' + $_.Exception.Message)
    exit 1
}
