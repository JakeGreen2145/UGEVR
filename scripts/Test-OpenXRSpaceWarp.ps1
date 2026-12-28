# CPU WARP and scripted dispatch only. No loader, headset or Unity player.
param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRD3D11Direct `
    -Sources OpenXRD3D11Transfer -Libraries d3d11.lib
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRSpaceWarp `
    -Sources OpenXRFrame,OpenXRD3D11Transfer,OpenXRD3D11Frame,OpenXRD3D11SpaceWarp,OpenXrDepthSpaceWarpHandoff,OpenXRD3D11Session,OpenXRD3D11Instance,OpenXRD3D11Handoff `
    -Libraries d3d11.lib
