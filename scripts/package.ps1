#requires -Version 7.0
[CmdletBinding()]
param(
 [string]$Version='1.0.0.0',
 [ValidateSet('All','Zip','Msix','Store')][string]$Format='All',
 [string]$CertificateThumbprint,
 [string]$TimestampUrl,
 [string]$OutputRoot,
 [switch]$NoRestore,
 [switch]$BundleZoxide = $true,
 [string]$StorePackageName,
 [string]$StorePublisher,
 [string]$StorePublisherDisplayName
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$root=Split-Path $PSScriptRoot -Parent
[xml]$original=Get-Content (Join-Path $root 'Package.appxmanifest') -Raw
$storeBuild=$Format -eq 'Store'
$bundleWindowsAppRuntime=(!$storeBuild).ToString().ToLowerInvariant()
$packageName=[string]$original.Package.Identity.Name
$publisher=[string]$original.Package.Identity.Publisher
if($storeBuild){
 if($StorePackageName -notmatch '^[A-Za-z0-9.-]{3,50}$' -or [string]::IsNullOrWhiteSpace($StorePublisher) -or
  [string]::IsNullOrWhiteSpace($StorePublisherDisplayName)){
  throw 'Store builds require -StorePackageName, -StorePublisher and -StorePublisherDisplayName from Partner Center Product identity.'
 }
 if($StorePackageName -eq $packageName -and $StorePublisher -eq $publisher){
  throw 'Use the Partner Center identity for Store builds.'
 }
 if($CertificateThumbprint -or $TimestampUrl){throw 'Store builds do not accept signing options.'}
 $packageName=$StorePackageName
 $publisher=$StorePublisher
 if(!$PSBoundParameters.ContainsKey('Version')){
  $current=[version]$original.Package.Identity.Version
  $Version=[version]::new($current.Major,$current.Minor,$current.Build,0).ToString()
 }
} elseif($PSBoundParameters.ContainsKey('StorePackageName') -or $PSBoundParameters.ContainsKey('StorePublisher') -or
 $PSBoundParameters.ContainsKey('StorePublisherDisplayName')){
 throw 'Store identity arguments require -Format Store.'
}
if($Version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or
 @($Version.Split('.') | Where-Object { [long]$_ -gt 65535 }).Count -gt 0 -or
 [long]$Version.Split('.')[0] -eq 0){throw 'Version requires four numbers (0..65535), major > 0.'}
$Version=([version]$Version).ToString()
if($storeBuild -and ([version]$Version).Revision -ne 0){throw 'Store package version must end in .0.'}
$certificate=$null
if($CertificateThumbprint){
 $thumb=$CertificateThumbprint -replace '\s',''
 if($thumb -notmatch '^[0-9a-fA-F]{40}$'){throw 'Invalid certificate thumbprint'}
 $certificate=Get-Item -LiteralPath "Cert:\CurrentUser\My\$thumb"
 if(!$certificate.HasPrivateKey -or $certificate.NotAfter -le (Get-Date) -or $certificate.NotBefore -gt (Get-Date)){throw 'Certificate must be valid and have a private key'}
 if($certificate.Subject -cne $publisher){throw "Certificate subject must match Publisher ($publisher)"}
}
function Run([string]$Tool,[string[]]$Arguments){
 & $Tool @Arguments
 if($LASTEXITCODE -ne 0){throw "$Tool failed: $LASTEXITCODE"}
}
function SdkTool([string]$Name){
 $sdk=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin'
 $hostArch=if([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'){'arm64'}else{'x64'}
 foreach($v in (Get-ChildItem $sdk -Directory | Where-Object Name -match '^\d+\.\d+\.\d+\.\d+$' | Sort-Object {[version]$_.Name} -Descending)){
  foreach($a in @($hostArch,'x64')){
   $p=Join-Path $v.FullName "$a\$Name"
   if(Test-Path -LiteralPath $p){return $p}
  }
 }
 throw "Install Windows SDK: $Name not found"
}
$makeappx=if($Format -ne 'Zip'){SdkTool 'makeappx.exe'}else{$null}
$signtool=if($certificate){SdkTool 'signtool.exe'}else{$null}
if(!$OutputRoot){$OutputRoot=Join-Path $root 'artifacts'}
$channel=if($storeBuild){'-Store'}else{''}
$run=Join-Path ([IO.Path]::GetFullPath($OutputRoot)) ("DirTrail$channel-$Version-"+(Get-Date -Format yyyyMMdd-HHmmss)+'-'+[Guid]::NewGuid().ToString('N').Substring(0,6))
$stage=Join-Path $run 'staging'
$release=Join-Path $run 'release'
$packages=Join-Path $stage 'packages'
New-Item -ItemType Directory $release,$packages -Force | Out-Null
foreach($arch in @('arm64','x64')){
 $platform=if($arch -eq 'arm64'){'ARM64'}else{'x64'}
 $publish=Join-Path $stage $arch
 $build=Join-Path $stage "build-$arch"
 $argsList=@('publish',(Join-Path $root 'DirTrail.csproj'),'-c','Release','-r',"win-$arch",
  "-p:Platform=$platform",'--self-contained','true',"-p:WindowsAppSDKSelfContained=$bundleWindowsAppRuntime",
  '-p:WindowsAppSDKBootstrapAutoInitializeOptions_OnPackageIdentity_NoOp=true',
  '-p:BundleRipgrep=true',
  '-p:WindowsPackageType=None','-p:PublishSingleFile=false','-p:PublishTrimmed=false',"-p:Version=$Version",
  "-p:AssemblyVersion=$Version","-p:FileVersion=$Version","-p:OutDir=$build\",'-o',$publish,'-v:minimal')
 if($Format -ne 'Zip'){$argsList+='-p:BuildPackagedShellCommand=true'}
 $argsList+="-p:BundleZoxide=$($BundleZoxide.IsPresent.ToString().ToLowerInvariant())"
 if($NoRestore){$argsList+='--no-restore'}
 elseif($storeBuild){$argsList+='-p:RestoreNoHttpCache=true'}
 Run 'dotnet' $argsList
 foreach($file in @('rg.exe','COPYING','LICENSE-MIT','UNLICENSE')){
  if(!(Test-Path -LiteralPath (Join-Path $publish "Tools\$arch\ripgrep\$file"))){throw "Missing ripgrep deployment file ($arch): $file"}
 }
 if($BundleZoxide){
  foreach($file in @('zoxide.exe','LICENSE','SOURCE.txt')){
   if(!(Test-Path -LiteralPath (Join-Path $publish "Tools\$arch\zoxide\$file"))){throw "Missing zoxide deployment file ($arch): $file"}
  }
 }
 if ((Test-Path -LiteralPath (Join-Path $publish 'Microsoft.UI.Xaml.dll')) -eq $storeBuild) {
  throw "Unexpected Windows App Runtime payload ($arch, $Format)"
 }
 foreach($required in @('DirTrail.exe','DirTrail.dll','DirTrail.runtimeconfig.json','DirTrail.pri','coreclr.dll','Assets\DirTrail.ico','Assets\DirTrail-Manual.html',
   'DirTrail.PdfWorker.exe','DirTrail.PdfWorker.dll','DirTrail.PdfWorker.deps.json','DirTrail.PdfWorker.runtimeconfig.json',
   'licenses\dotnet-runtime\LICENSE.TXT','licenses\dotnet-runtime\THIRD-PARTY-NOTICES.TXT',
   'PdfOxide.dll','pdf_oxide.dll','OfficeOxide.dll','office_oxide.dll','licenses\office-oxide\NOTICE','licenses\pdf-oxide\NOTICE','licenses\pdf-oxide\LICENSE-DejaVu')){
  if(!(Test-Path -LiteralPath (Join-Path $publish $required))){throw "Missing deployment file ($arch): $required"}
 }
 if($Format -in @('All','Zip')){
  $zipRoot=Join-Path $stage "zip-$arch\DirTrail"
  New-Item -ItemType Directory $zipRoot -Force | Out-Null
  Get-ChildItem -LiteralPath $publish -Force | Copy-Item -Destination $zipRoot -Recurse
  [IO.Compression.ZipFile]::CreateFromDirectory((Split-Path $zipRoot -Parent),(Join-Path $release "DirTrail-$Version-$arch.zip"),[IO.Compression.CompressionLevel]::Optimal,$false)
 }
 if($Format -ne 'Zip'){
  if(!(Test-Path (Join-Path $publish 'DirTrail.ShellCommand.dll'))){throw 'Missing packaged Explorer command'}
  [xml]$manifest=Get-Content (Join-Path $PSScriptRoot 'AppxManifest.template.xml') -Raw
  $manifest.Package.Identity.SetAttribute('Name',$packageName)
  $manifest.Package.Identity.SetAttribute('Publisher',$publisher)
  if($storeBuild){
   $manifest.Package.Properties.PublisherDisplayName=$StorePublisherDisplayName
  } else {
   $dependency=$manifest.Package.Dependencies.PackageDependency
   [void]$dependency.ParentNode.RemoveChild($dependency)
  }
  $manifest.Package.Identity.SetAttribute('Version',$Version)
  $manifest.Package.Identity.SetAttribute('ProcessorArchitecture',$arch)
  $manifest.Save((Join-Path $publish 'AppxManifest.xml'))
  Run $makeappx @('pack','/o','/h','SHA256','/d',$publish,'/p',(Join-Path $packages "DirTrail-$arch.msix"))
 }
}
if($Format -ne 'Zip'){
 $suffix=if($certificate){''}else{'-unsigned'}
 $bundle=Join-Path $release "DirTrail$channel-$Version$suffix.msixbundle"
 Run $makeappx @('bundle','/o','/bv',$Version,'/d',$packages,'/p',$bundle)
 if($certificate){
  $signArgs=@('sign','/fd','SHA256','/s','My','/sha1',$certificate.Thumbprint)
  if($TimestampUrl){$signArgs+=@('/tr',$TimestampUrl,'/td','SHA256')}
  Run $signtool ($signArgs+@($bundle))
  Run $signtool @('verify','/pa','/v',$bundle)
  [IO.File]::WriteAllBytes((Join-Path $release 'publisher.cer'),$certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
 }
}
if($storeBuild){
 Write-Host "Store submission bundle: $bundle"
 return
}
@"
DirTrail $Version
ZIP: ARM Windows uses arm64; Intel/AMD Windows uses x64.
Extract the complete DirTrail folder and run DirTrail.exe.
.NET 11, Windows App Runtime and ripgrep are included.
Settings remain per-user (not USB-local).
MSIXBundle selects the architecture. Unsigned bundles are not normally installable.
Signed packages require publisher trust under your organization's policy.
No certificates or packages are installed by this script.
Validate settings/history migration, Explorer D&D and Shell menus on target PCs.
"@ | Set-Content (Join-Path $release 'README.txt') -Encoding utf8
$hashes=Get-ChildItem $release -File | Sort-Object Name | ForEach-Object {
 (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash+'  '+$_.Name
}
$hashes | Set-Content (Join-Path $release 'SHA256SUMS.txt') -Encoding utf8
Write-Host "Created: $release"
if(!$certificate -and $Format -ne 'Zip'){Write-Host 'Unsigned bundle: supply -CertificateThumbprint to sign.'}
