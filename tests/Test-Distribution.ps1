#requires -Version 7.0
param([Parameter(Mandatory)][string]$ReleaseDirectory)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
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
