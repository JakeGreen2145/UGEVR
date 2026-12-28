param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name D3D12DepthMotionSubmitBridge `
    -Sources 'D3D12Transfer', 'D3D12DepthMotionCapture', 'D3D12DepthMotionSubmitBridge', 'OpenXRFrame', 'OpenXRD3D12Frame' `
    -Libraries 'd3d12.lib', 'dxgi.lib'
