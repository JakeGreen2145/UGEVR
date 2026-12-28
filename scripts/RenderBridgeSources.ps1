# Shared source/library inputs for UnityVRRenderBridge.dll builds so every
# shipping and contract build script compiles the exact same core bridge set.
function Get-RenderBridgeCoreInputs {
    return @(
        'src\RenderBridge.cpp',
        'src\D3D11HiddenAreaDepth.cpp',
        'src\D3D11SpatialUpscaler.cpp',
        'src\OpenVrPoseHost.cpp',
        'sdk\host\PosePublisher.cpp',
        'vendor\openvr_api.lib'
    )
}
