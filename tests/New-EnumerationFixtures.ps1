[CmdletBinding()]
param([ValidateRange(1,1000000)][int]$Files = 10000, [ValidateRange(1,10000)][int]$Folders = 100)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:USERPROFILE ('Downloads/DirTrail-EnumerationData-' + [guid]::NewGuid().ToString('N'))
$flat = Join-Path $root 'flat'; $tree = Join-Path $root 'tree'
[void][IO.Directory]::CreateDirectory($flat)
for ($i=0; $i -lt $Files; $i++) {
    [IO.File]::WriteAllText((Join-Path $flat ("個人情報-$i.txt")), 'benchmark')
    $directory = Join-Path $tree ("個人情報-{0}/child" -f ($i % $Folders))
    [void][IO.Directory]::CreateDirectory($directory)
    [IO.File]::WriteAllText((Join-Path $directory ("file-$i.txt")), 'benchmark')
}
[void][IO.Directory]::CreateDirectory((Join-Path $tree 'empty-folder'))
Write-Output "Flat: $flat"
Write-Output "Tree: $tree"
