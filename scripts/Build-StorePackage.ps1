#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version
)

$ErrorActionPreference = 'Stop'

$packageOptions = @{
    Format                    = 'Store'
    Version                   = $Version
    StorePackageName          = 'shiva9ro.DirTrail'
    StorePublisher            = 'CN=32799EBA-19DE-4986-BBF5-4B791EF5E5C2'
    StorePublisherDisplayName = 'shiva9ro'
}

& (Join-Path $PSScriptRoot 'package.ps1') @packageOptions
