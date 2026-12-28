param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRD3D11Instance `
    -Sources 'OpenXRD3D11Transfer', 'OpenXRFrame', 'OpenXRD3D11Frame', 'OpenXRD3D11Session', 'OpenXRD3D11Instance' `
    -Libraries 'd3d11.lib'
