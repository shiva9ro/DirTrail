#requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [ValidateSet('arm64', 'x64')]
    [string]$Architecture,
    [Parameter(Mandatory)]
    [string]$Version,
    [Parameter(Mandatory)]
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'

$releases = @{
    '15.2.0' = @{
        arm64 = @('aarch64', 'E4ABCA10C3A64EBEA742667DD7009449D49403DB5460DD6873E389FA2945360F')
        x64 = @('x86_64', '71B2FEF860ABE467217A538FF31DE02F5258807C0129F771846F87BD029AAFC5')
    }
}
if (!$releases.ContainsKey($Version)) { throw "No pinned ripgrep checksums for $Version." }
$target, $sha256 = $releases[$Version][$Architecture]
$release = "ripgrep-$Version-$target-pc-windows-msvc"
$archive = Join-Path $OutputDirectory "$release.zip"
$files = 'rg.exe', 'COPYING', 'LICENSE-MIT', 'UNLICENSE'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

if (!(Test-Path -LiteralPath $archive)) {
    $download = "$archive.$([guid]::NewGuid()).download"
    try {
        Invoke-WebRequest "https://github.com/BurntSushi/ripgrep/releases/download/$Version/$release.zip" -OutFile $download -TimeoutSec 45
        if ((Get-FileHash -LiteralPath $download).Hash -ne $sha256) { throw "Invalid SHA-256 for $release." }
        Move-Item -LiteralPath $download -Destination $archive -Force
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $sha256) { throw "Invalid SHA-256 for $archive." }

$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($file in $files) {
        $entry = $zip.GetEntry("$release/$file")
        if (!$entry) { throw "Missing $file in $archive." }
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
