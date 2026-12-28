param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name D3D11DepthMotionSubmitBridge `
    -Sources 'OpenXRFrame', 'OpenXRD3D11Transfer', 'OpenXRD3D11Frame', 'D3D11DepthMotionCapture', 'OpenXrDepthSpaceWarpHandoff', 'D3D11DepthMotionSubmitBridge' `
    -Libraries 'd3d11.lib', 'dxgi.lib', 'd3dcompiler.lib'
