#requires -Version 7.0
param([string]$Data, [string]$Evidence, [string]$Stage)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '../FileOperationTestSupport.psm1')
Confirm-CopyTestState @{ Data = $Data; Evidence = $Evidence } $Stage
