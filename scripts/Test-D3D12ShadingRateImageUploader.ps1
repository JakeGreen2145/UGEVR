param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name D3D12ShadingRateImageUploader `
    -Sources 'FoveatedShadingRateImage', 'D3D12ShadingRateImageUploader' `
    -Libraries 'd3d12.lib', 'dxgi.lib'
