param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRD3D12DepthBridge `
    -Sources 'D3D12Transfer', 'OpenXRFrame', 'OpenXRD3D12Frame', 'OpenXRD3D12Session', 'OpenXRD3D12Instance' `
    -Libraries 'd3d12.lib', 'dxgi.lib'
