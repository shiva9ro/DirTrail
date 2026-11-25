#requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidateSet('arm64', 'x64')][string]$Architecture,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$version = '0.10.0-pr1277'
$name = "zoxide-$version-$Architecture.zip"
$checksums = @{
    arm64 = '5CF1BF02255F24C19E2A935BA7627397715C0C0B931B55BFB0E59671124B130C'
    x64 = 'FE3763099BC245111516ACADC77C0F1701E1ADCB1BAB55FD7E0BDDB4ABD6EC3D'
}
$expected = $checksums[$Architecture]
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$archive = Join-Path $OutputDirectory $name

if (!(Test-Path -LiteralPath $archive)) {
    $download = "$archive.$([guid]::NewGuid()).download"
    try {
        Invoke-WebRequest "https://github.com/shiva9ro/zoxide/releases/download/v$version/$name" -OutFile $download -TimeoutSec 45
        if ((Get-FileHash -LiteralPath $download).Hash -ne $expected) { throw "Invalid SHA-256 for $name." }
        Move-Item -LiteralPath $download -Destination $archive -Force
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $expected) { throw "Invalid SHA-256 for $archive." }

$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($file in 'zoxide.exe', 'LICENSE', 'SOURCE.txt') {
        $entry = $zip.GetEntry($file)
        if (!$entry) { throw "Missing $file in $name." }
        $destination = Join-Path $OutputDirectory $file
        if (Test-Path -LiteralPath $destination) {
            $stream = $entry.Open()
            try {
                if ((Get-FileHash -LiteralPath $destination).Hash -eq (Get-FileHash -InputStream $stream).Hash) { continue }
            } finally {
                $stream.Dispose()
            }
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $true)
    }
} finally {
    $zip.Dispose()
}
