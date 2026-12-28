param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name NativeDepthMotionClassifier `
    -Sources NativeDepthMotionClassifier,OpenXrDepthSpaceWarpHandoff -Libraries d3dcompiler.lib
