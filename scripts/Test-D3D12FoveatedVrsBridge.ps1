param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name D3D12FoveatedVrsBridge `
    -Sources 'FoveatedShadingRateImage', 'D3D12ShadingRateImageUploader', 'D3D12FoveatedVrsBridge' `
    -Libraries 'd3d12.lib', 'dxgi.lib'
