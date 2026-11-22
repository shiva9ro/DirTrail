[CmdletBinding()]
param(
    [string]$ParentFolder = [System.IO.Path]::GetTempPath()
)

$ErrorActionPreference = 'Stop'
$parent = Get-Item -LiteralPath $ParentFolder
if (-not $parent.PSIsContainer) { throw 'ParentFolder must be a directory.' }

$root = Join-Path $parent.FullName ("DirTrail-OperationTest-" + [guid]::NewGuid().ToString('N'))
$source = Join-Path $root 'Source'
$destination = Join-Path $root 'Destination'
[System.IO.Directory]::CreateDirectory($source) | Out-Null
[System.IO.Directory]::CreateDirectory($destination) | Out-Null

foreach ($name in 'replace.txt', 'skip.txt', 'cancel.txt', 'batch-a.txt', 'batch-b.txt') {
    Set-Content -LiteralPath (Join-Path $source $name) -Value "NEW content for $name" -Encoding utf8
    Set-Content -LiteralPath (Join-Path $destination $name) -Value 'OLD' -Encoding utf8
}
foreach ($name in 'delete-one.txt', 'delete-a.txt', 'delete-b.txt') {
    Set-Content -LiteralPath (Join-Path $destination $name) -Value 'Disposable deletion fixture' -Encoding utf8
}

[pscustomobject]@{ Root = $root; Source = $source; Destination = $destination }
