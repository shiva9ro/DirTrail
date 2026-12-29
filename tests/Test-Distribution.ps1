#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName = 'Distribution')][string]$ReleaseDirectory,
    [Parameter(Mandatory, ParameterSetName = 'Store')][string]$StoreBundle,
    [Parameter(ParameterSetName = 'Store')][switch]$ListBundledVersions
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression

function Get-PackageEntry($Archive, [string]$Path) {
    $entry = $Archive.GetEntry($Path)
    if (!$entry -or $entry.Length -eq 0) { throw "Missing or empty package entry: $Path" }
    $entry
}

function Read-PackageText($Archive, [string]$Path) {
    $reader = [IO.StreamReader]::new((Get-PackageEntry $Archive $Path).Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Assert-PackageMachine($Archive, [string]$Path, [int]$Machine) {
    $entry = Get-PackageEntry $Archive $Path
    $reader = [IO.BinaryReader]::new($entry.Open())
    try {
        $header = $reader.ReadBytes(64)
        if ($header.Length -ne 64 -or [BitConverter]::ToUInt16($header, 0) -ne 0x5a4d) {
            throw "Missing DOS header: $Path"
        }
        $offset = [BitConverter]::ToInt32($header, 60)
        if ($offset -lt 64 -or $offset -gt ($entry.Length - 6)) { throw "Invalid PE offset: $Path" }
        [void]$reader.ReadBytes($offset - 64)
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $Machine) {
            throw "Wrong PE architecture or signature: $Path"
        }
    } finally { $reader.Dispose() }
}

function Test-StoreBundle([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    $archive = [IO.Compression.ZipFile]::OpenRead($file.FullName)
    try {
        [xml]$manifest = Read-PackageText $archive 'AppxMetadata/AppxBundleManifest.xml'
        $identity = $manifest.Bundle.Identity
        $applicationPackages = @($manifest.Bundle.Packages.Package | Where-Object Type -eq 'application')
        if ($applicationPackages.Count -ne 2 -or ([version]$identity.Version).Revision -ne 0) {
            throw 'Store bundle must contain two application packages and use a version ending in .0.'
        }
        foreach ($architecture in 'arm64', 'x64') {
            $matches = @($applicationPackages | Where-Object Architecture -eq $architecture)
            if ($matches.Count -ne 1) { throw "Expected one application package for $architecture." }
            $descriptor = $matches[0]
            $data = [IO.MemoryStream]::new()
            $stream = (Get-PackageEntry $archive $descriptor.FileName).Open()
            try {
                $stream.CopyTo($data)
                $data.Position = 0
                $package = [IO.Compression.ZipArchive]::new($data)
                try {
                    [xml]$appManifest = Read-PackageText $package 'AppxManifest.xml'
                    $appIdentity = $appManifest.Package.Identity
                    if ($appIdentity.Name -cne $identity.Name -or $appIdentity.Publisher -cne $identity.Publisher -or
                        $appIdentity.Version -ne $identity.Version -or $descriptor.Version -ne $identity.Version -or
                        $appIdentity.ProcessorArchitecture -ne $architecture) {
                        throw "Bundle and $architecture package identities disagree."
                    }
                    $app = $appManifest.Package.Applications.Application
                    if ($app.Id -ne 'App' -or $app.Executable -ne 'DirTrail.exe') {
                        throw "Unexpected application entry point for $architecture."
                    }
                    $windowsRuntime = @($appManifest.Package.Dependencies.PackageDependency | Where-Object Name -eq 'Microsoft.WindowsAppRuntime.2')
                    if ($windowsRuntime.Count -ne 1 -or [version]$windowsRuntime[0].MinVersion -lt [version]'2.7.2.0' -or
                        $package.GetEntry('Microsoft.UI.Xaml.dll')) {
                        throw "Unexpected Windows App Runtime configuration for $architecture."
                    }
                    foreach ($name in 'DirTrail', 'DirTrail.PdfWorker') {
                        $config = Read-PackageText $package "$name.runtimeconfig.json" | ConvertFrom-Json
                        $runtime = @($config.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App')
                        if ($config.runtimeOptions.tfm -ne 'net11.0' -or $runtime.Count -ne 1 -or
                            [version]($runtime[0].version) -lt [version]'11.0' -or [version]($runtime[0].version) -ge [version]'12.0') {
                            throw "$name must include the .NET 11 runtime ($architecture)."
                        }
                    }
                    $machine = if ($architecture -eq 'arm64') { 0xaa64 } else { 0x8664 }
                    foreach ($nativeFile in 'DirTrail.exe', 'DirTrail.PdfWorker.exe', 'DirTrail.ShellCommand.dll',
                        'DirTrail.FolderLauncher.exe', 'coreclr.dll', 'pdf_oxide.dll', 'office_oxide.dll',
                        "Tools/$architecture/ripgrep/rg.exe") {
                        Assert-PackageMachine $package $nativeFile $machine
                    }
                    foreach ($required in 'DirTrail.dll', 'DirTrail.PdfWorker.dll', 'DirTrail.pri',
                        'PdfOxide.dll', 'OfficeOxide.dll', 'Cleanup-FolderLauncher.ps1', 'Assets/DirTrail-Manual.html',
                        'LICENSE', 'THIRD-PARTY-NOTICES.md', 'THIRD-PARTY-NOTICES.ja.md',
                        'licenses/dotnet-runtime/LICENSE.TXT', 'licenses/dotnet-runtime/THIRD-PARTY-NOTICES.TXT',
                        'licenses/windows-app-sdk-2.7.2/license.txt', 'licenses/windows-app-sdk-2.7.2/NOTICE.txt',
                        'licenses/webview2-1.0.3719.77/LICENSE.txt', 'licenses/webview2-1.0.3719.77/NOTICE.txt',
                        'licenses/system-numerics-tensors-9.0.0/LICENSE.TXT', 'licenses/system-numerics-tensors-9.0.0/THIRD-PARTY-NOTICES.TXT',
                        'licenses/files-mit/LICENSE', 'licenses/waydir/LICENSE', 'licenses/edenexplorer/LICENSE',
                        'licenses/office-oxide/LICENSE-MIT', 'licenses/office-oxide/LICENSE-APACHE', 'licenses/office-oxide/NOTICE',
                        'licenses/pdf-oxide/LICENSE-MIT', 'licenses/pdf-oxide/LICENSE-APACHE', 'licenses/pdf-oxide/NOTICE', 'licenses/pdf-oxide/LICENSE-DejaVu',
                        'licenses/robosharp/LICENSE-MIT', 'licenses/robosharp/LICENSE-Microsoft.Management.Infrastructure',
                        "Tools/$architecture/ripgrep/COPYING", "Tools/$architecture/ripgrep/LICENSE-MIT", "Tools/$architecture/ripgrep/UNLICENSE") {
                        [void](Get-PackageEntry $package $required)
                    }
                    if ($package.GetEntry("Tools/$architecture/zoxide/zoxide.exe")) {
                        Assert-PackageMachine $package "Tools/$architecture/zoxide/zoxide.exe" $machine
                        [void](Get-PackageEntry $package "Tools/$architecture/zoxide/LICENSE")
                        [void](Get-PackageEntry $package "Tools/$architecture/zoxide/SOURCE.txt")
                    }
                    if ($ListBundledVersions) {
                        Write-Host "`n[$architecture] bundled dependencies"
                        foreach ($name in 'DirTrail','DirTrail.PdfWorker') {
                            $deps = Read-PackageText $package "$name.deps.json" | ConvertFrom-Json -AsHashtable
                            $deps.libraries.Keys | Where-Object { $_ -match '^(PdfOxide|OfficeOxide|RoboSharp|Microsoft.WindowsAppSDK[^/]*)/' } |
                                Sort-Object | ForEach-Object { Write-Host "$name $_" }
                        }
                        Write-Host "Microsoft.NETCore.App $($runtime[0].version)"
                        foreach ($relative in "Tools/$architecture/ripgrep/rg.exe", "Tools/$architecture/zoxide/zoxide.exe") {
                            $tool = $package.GetEntry($relative)
                            if (!$tool) { Write-Host "$relative absent"; continue }
                            $streamTool = $tool.Open()
                            try { $sha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($streamTool)) }
                            finally { $streamTool.Dispose() }
                            Write-Host "$relative SHA256=$sha"
                            if ($relative -like '*/ripgrep/*') {
                                $cache = Join-Path $PSScriptRoot '../artifacts/ripgrep'
                                foreach ($versionDir in Get-ChildItem -LiteralPath $cache -Directory -ErrorAction SilentlyContinue) {
                                    $candidate = Join-Path $versionDir.FullName "$architecture/rg.exe"
                                    if ((Test-Path -LiteralPath $candidate -PathType Leaf) -and
                                        (Get-FileHash -LiteralPath $candidate).Hash -eq $sha) {
                                        Write-Host "ripgrep $($versionDir.Name) (matched local cache by SHA-256)"
                                    }
                                }
                            }
                        }
                        $zoxideSource = "Tools/$architecture/zoxide/SOURCE.txt"
                        if ($package.GetEntry($zoxideSource)) { Write-Host (Read-PackageText $package $zoxideSource) }
                    }
                } finally { $package.Dispose() }
            } finally { $stream.Dispose(); $data.Dispose() }
            Write-Host "PASS: $architecture package identity, .NET 11, native architecture and required files"
        }
    } finally { $archive.Dispose() }
    Write-Host "Bundle: $($file.FullName)"
    Write-Host "Identity: $($identity.Name) $($identity.Version); publisher: $($identity.Publisher)"
    Write-Host "SHA256: $((Get-FileHash -LiteralPath $file.FullName).Hash)"
}

if ($PSCmdlet.ParameterSetName -eq 'Store') {
    Test-StoreBundle $StoreBundle
    return
}

foreach($arch in @('arm64','x64')){
 $zip=Get-ChildItem -LiteralPath $ReleaseDirectory -Filter "*-$arch.zip" | Select-Object -First 1
 if(!$zip){throw "Missing $arch ZIP"}
 $archive=[IO.Compression.ZipFile]::OpenRead($zip.FullName)
 try{
  foreach($path in @('DirTrail/DirTrail.exe','DirTrail/DirTrail.pri','DirTrail/coreclr.dll','DirTrail/Microsoft.UI.Xaml.dll','DirTrail/Assets/DirTrail.ico')){
   if(!($archive.Entries | Where-Object FullName -IEQ $path)){throw "ZIP missing $path"}
  }
  if($archive.GetEntry('DirTrail/AppxManifest.xml')){throw 'Packaged manifest leaked into ZIP'}
  $stream=$archive.GetEntry('DirTrail/DirTrail.exe').Open()
  $memory=[IO.MemoryStream]::new()
  try{$stream.CopyTo($memory);$bytes=$memory.ToArray()}finally{$stream.Dispose();$memory.Dispose()}
  $pe=[BitConverter]::ToInt32($bytes,0x3c)
  $machine=[BitConverter]::ToUInt16($bytes,$pe+4)
  $expected=if($arch -eq 'arm64'){0xaa64}else{0x8664}
  if($machine -ne $expected){throw "Wrong executable architecture: $arch"}
 }finally{$archive.Dispose()}
 Write-Host "PASS: $arch ZIP structure, runtime payload, executable architecture"
}
$bundle=Get-ChildItem -LiteralPath $ReleaseDirectory -Filter '*.msixbundle' | Select-Object -First 1
if(!$bundle){throw 'Bundle missing'}
$archive=[IO.Compression.ZipFile]::OpenRead($bundle.FullName)
try{
 $stream=$archive.GetEntry('AppxMetadata/AppxBundleManifest.xml').Open()
 $reader=[IO.StreamReader]::new($stream)
 try{[xml]$manifest=$reader.ReadToEnd()}finally{$reader.Dispose()}
 $architectures=@($manifest.Bundle.Packages.Package | ForEach-Object Architecture)
 if('arm64' -notin $architectures -or 'x64' -notin $architectures){throw 'Bundle architecture selection incomplete'}
}finally{$archive.Dispose()}
foreach($line in Get-Content (Join-Path $ReleaseDirectory 'SHA256SUMS.txt')){
 $hash,$name=$line -split '  ',2
 if((Get-FileHash -LiteralPath (Join-Path $ReleaseDirectory $name) -Algorithm SHA256).Hash -ne $hash){throw "Hash mismatch: $name"}
}
Write-Host 'PASS: bundle contains both architectures; SHA256 manifest verified'
