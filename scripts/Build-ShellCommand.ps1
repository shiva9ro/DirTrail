param([ValidateSet('x64','ARM64','x86')][string]$Platform, [ValidateSet('Debug','Release')][string]$Configuration='Release')
$ErrorActionPreference='Stop'
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild=& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if(!$msbuild){ throw 'Visual Studio C++ build tools (v143, x64 and ARM64) are required for the Explorer command.' }
$nativePlatform=if($Platform -eq 'x86'){'Win32'}else{$Platform}
& $msbuild (Join-Path $PSScriptRoot '../Native/ShellCommand/ShellCommand.vcxproj') /nologo /v:minimal /t:Build "/p:Configuration=$Configuration" "/p:Platform=$nativePlatform"
if($LASTEXITCODE -ne 0){throw "Shell command build failed ($LASTEXITCODE)."}

& $msbuild (Join-Path $PSScriptRoot '../Native/FolderLauncher/FolderLauncher.vcxproj') /nologo /v:minimal /t:Build "/p:Configuration=$Configuration" "/p:Platform=$nativePlatform"
if($LASTEXITCODE -ne 0){throw "Folder launcher build failed ($LASTEXITCODE)."}
