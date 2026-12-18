param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Test-OpenXRD3D11Host.ps1') @PSBoundParameters -IncludeScheduler
