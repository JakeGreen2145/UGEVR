param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRSrpDepth `
    -Sources OpenXRFrame,OpenXRD3D11Frame,OpenXRD3D11SpaceWarp,OpenXrDepthSpaceWarpHandoff,OpenXRD3D11Transfer -Libraries d3d11.lib
