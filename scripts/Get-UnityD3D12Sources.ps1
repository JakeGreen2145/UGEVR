param([switch]$AdapterOnly)
$src = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$units = 'UnityD3D12Adapter','D3D12Transfer'
if (!$AdapterOnly) {
    $units += 'UnityD3D12Plugin','OpenVRD3D12Submission','UnityD3D12Producer',
        'FoveatedShadingRateImage','D3D12ShadingRateImageUploader','D3D12FoveatedVrsBridge',
        'D3D12DepthMotionCapture','D3D12DepthMotionSubmitBridge',
        'OpenXRFrame','OpenXRD3D12Frame','OpenXRD3D12Instance','OpenXRD3D12Session','UnityD3D12OpenXR'
    & "$PSScriptRoot\Get-OpenXRInputSources.ps1"
}
foreach ($unit in $units) { Join-Path $src "$unit.cpp" }
