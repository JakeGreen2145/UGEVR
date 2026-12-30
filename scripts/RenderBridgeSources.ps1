# Shared source/library inputs for UnityVRRenderBridge.dll builds so every
# shipping and contract build script compiles the exact same core bridge set.
function Get-RenderBridgeCoreInputs {
    param([switch]$NativeInput, [ValidateSet('x64','x86')][string]$Architecture = 'x64')
    $sources = @(
        'src\RenderBridge.cpp',
        'src\D3D11HiddenAreaDepth.cpp',
        'src\D3D11SpatialUpscaler.cpp',
        'src\OpenVrPoseHost.cpp',
        'sdk\host\PosePublisher.cpp'
    )
    if ($NativeInput) {
        $sources += @(
            'src\NativeXInputFallback.cpp',
            'src\NativeRawInputFallback.cpp',
            'src\NativeUnityInputFallback.cpp',
            'src\UniversalNativeInputCoordinator.cpp',
            'src\UniversalNativeInputAbi.cpp'
        )
    }
    $library = if ($Architecture -eq 'x86') { 'vendor\win32\openvr_api.lib' } else { 'vendor\openvr_api.lib' }
    return $sources + $library
}
