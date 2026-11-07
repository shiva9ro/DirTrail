$ErrorActionPreference='Stop'
$scriptPath=Join-Path $PSScriptRoot '../scripts/Install-DirTrail.ps1'
$tokens=$null; $errors=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile($scriptPath,[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors | Out-String)}
$function=$ast.Find({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-DirTrailDependencies'},$true)
. ([scriptblock]::Create($function.Extent.Text))
$root=Join-Path ([IO.Path]::GetTempPath()) ('DirTrail-InstallerTest-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
foreach($arch in @('x86','x64','arm','arm64')){
 $dir=Join-Path $root "Dependencies/$arch"
 New-Item -ItemType Directory -Path $dir -Force | Out-Null
 New-Item -ItemType File -Path (Join-Path $dir "$arch.msix") | Out-Null
}
New-Item -ItemType File -Path (Join-Path $root 'Dependencies/neutral.appx') | Out-Null
New-Item -ItemType File -Path (Join-Path $root 'Dependencies/ignored.txt') | Out-Null
foreach($case in @(@('AMD64','neutral.appx,x64.msix,x86.msix'),@('ARM64','arm.msix,arm64.msix,neutral.appx,x86.msix'),@('x86','neutral.appx,x86.msix'))){
 $names=@(Get-DirTrailDependencies $root $case[0] | ForEach-Object {Split-Path $_ -Leaf} | Sort-Object)
 if(($names -join ',') -ne $case[1]){throw "Wrong dependencies for $($case[0]): $names"}
}
if(@(Get-DirTrailDependencies (Join-Path $root 'absent') 'AMD64').Count){throw 'Missing folder should yield no dependencies'}
$rejected=$false;try{Get-DirTrailDependencies $root 'unknown'}catch{$rejected=$true}
if(!$rejected){throw 'Unknown architecture accepted'}
'PASS: installer syntax; x64/ARM64/x86 dependencies; missing dependencies; unsupported architecture.'
"Fixtures: $root"
