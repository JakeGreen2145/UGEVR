param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name D3D11DepthMotionCapture `
    -Libraries 'd3d11.lib', 'd3dcompiler.lib'
