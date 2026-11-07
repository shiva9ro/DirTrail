@echo off
setlocal
if not exist "%~dp0Install-DirTrail.ps1" (
    echo Missing Install-DirTrail.ps1. Extract the complete distribution ZIP first.
    pause
    exit /b 1
)
echo DirTrail setup / update
echo Close DirTrail and finish any file operations before continuing.
echo Windows may ask for permission to install the publisher certificate.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-DirTrail.ps1"
set "install_result=%errorlevel%"
if not "%install_result%"=="0" pause
exit /b %install_result%
