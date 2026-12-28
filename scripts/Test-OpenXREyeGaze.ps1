param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXREyeGaze -Libraries d3d11.lib
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name D3D12EyeGaze -Libraries d3d12.lib,dxgi.lib,d3dcompiler.lib `
    -Sources FoveatedShadingRateImage,D3D12ShadingRateImageUploader,D3D12FoveatedVrsBridge,D3D12FoveatedVrsAbi
