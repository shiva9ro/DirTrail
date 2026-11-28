[CmdletBinding()]
param(
    [string]$ProjectRoot = $PSScriptRoot,
    [string]$OutputDirectory = (Join-Path $env:USERPROFILE 'Downloads'),
    [switch]$IncludeTests,
    [switch]$IncludeAssets,
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# DirTrail-specific rules (prototype v0.1.0)
$excludedDirs = @('.git','.vs','.vscode','bin','obj','build','Output','redist','artifacts','fixtures','results','node_modules','__pycache__','AppPackages','target','BundleArtifacts','TestResults','.rdp-log-check','.venv','.cache','packages','bench-data')
$extensions = @('.cs','.cpp','.c','.h','.hpp','.xaml','.csproj','.vcxproj','.sln','.slnx','.props','.targets','.ps1','.iss','.xml','.manifest','.appxmanifest','.md','.html','.css','.js','.py','.ico','.gitignore','.gitattributes','.def','.resx','.pubxml','.json','.yml','.yaml','.cmd','.bat','.txt','.rs','.toml','.rc','.filters','.config','.lock','.infrastructure')
# Build-required assets are included by default; optional images elsewhere.
if ($IncludeAssets) { $extensions += @('.png','.jpg','.jpeg','.svg','.webp') }
$root = (Get-Item -LiteralPath $ProjectRoot).FullName.TrimEnd('\')
if (-not (Test-Path -LiteralPath (Join-Path $root 'DirTrail.csproj') -PathType Leaf)) { throw 'DirTrail.csproj not found in project root.' }
$project = 'DirTrail'

function Get-SourceFiles([string]$Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if ($item.PSIsContainer) {
            if ($excludedDirs -contains $item.Name) { continue }
            if (-not $IncludeTests -and $item.Name -eq 'tests') { continue }
            Get-SourceFiles $item.FullName
        } else {
            if (-not $IncludeTests -and $item.BaseName -in @('SelfTest','SmokeTest')) { continue }
            if ($item.Name -eq 'source-selection.txt') { continue }
            if ($item.Extension -in @('.pfx','.p12','.key','.pem','.snk','.cer')) { continue }
            if ($item.Name -match '(?i)(secret|passwords|credentials|token|private[-_]?key|\.env)([._-]|$)') { continue }
            if ($extensions -contains $item.Extension -or $item.Name -match '^(LICENSE|NOTICE)([-.]|$)' -or
                ($item.DirectoryName -eq (Join-Path $root 'Assets') -and $item.Extension -in @('.png','.pptx','.jpg','.jpeg','.svg','.webp'))) { $item }
        }
    }
}
$files = @(Get-SourceFiles $root | Sort-Object FullName)
$entries = @(foreach ($file in $files) {
    [pscustomobject]@{
        path = $file.FullName.Substring($root.Length + 1).Replace('\','/')
        size = $file.Length
        sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
$entries | Select-Object path,size | Format-Table -AutoSize | Out-Host
Write-Host ('Selected: {0} files, {1:N0} bytes' -f $entries.Count, (($entries | Measure-Object size -Sum).Sum))
if ($Preview) { return }

$gitInfo = $null
if (Get-Command git -ErrorAction SilentlyContinue) {
    $commit = @( & git -C $root rev-parse HEAD 2>$null )
    if ($LASTEXITCODE -eq 0) {
        $branch = @( & git -C $root rev-parse --abbrev-ref HEAD )
        $status = @( & git -C $root -c core.quotepath=false status --porcelain --untracked-files=normal )
        $gitInfo = [ordered]@{ commit = ($commit -join ''); branch = ($branch -join ''); status = $status }
    }
}
$manifest = [ordered]@{
    schemaVersion = 1
    exporterVersion = '0.1.0'
    project = $project
    createdAt = [DateTimeOffset]::Now.ToString('o')
    git = $gitInfo
    rules = [ordered]@{ excludedDirectories = $excludedDirs; extensions = $extensions; includeTests = [bool]$IncludeTests; includeAssets = [bool]$IncludeAssets }
    files = $entries
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
$destination = Join-Path $OutputDirectory "${project}_${stamp}.zip"
$temp = "$destination.partial"
try {
    $zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $entries) {
            $source = Join-Path $root ($entry.path.Replace('/','\'))
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $source, "$project/$($entry.path)", [IO.Compression.CompressionLevel]::Optimal)
        }
        $meta = $zip.CreateEntry('transfer_manifest.json')
        $writer = [IO.StreamWriter]::new($meta.Open(), [Text.UTF8Encoding]::new($false))
        try { $writer.Write(($manifest | ConvertTo-Json -Depth 8)) } finally { $writer.Dispose() }
    } finally { $zip.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead($temp)
    try {
        if ($zip.Entries.Count -ne ($entries.Count + 1)) { throw 'ZIP entry count mismatch.' }
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            foreach ($entry in $entries) {
                $z = $zip.GetEntry("$project/$($entry.path)")
                if ($null -eq $z -or $z.Length -ne $entry.size) { throw "ZIP entry mismatch: $($entry.path)" }
                $stream = $z.Open()
                try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() } finally { $stream.Dispose() }
                if ($hash -ne $entry.sha256) { throw "Hash mismatch: $($entry.path)" }
            }
        } finally { $sha.Dispose() }
    } finally { $zip.Dispose() }
    [IO.File]::Move($temp, $destination)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
}
Write-Host "Verified ZIP: $destination"
Write-Host ('ZIP size: {0:N0} bytes' -f (Get-Item -LiteralPath $destination).Length)
