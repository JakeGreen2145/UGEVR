param([string]$GameManaged = $env:UGEVR_GAME_MANAGED,[string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion,[switch]$DistributionBuild)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
& "$PSScriptRoot/Restore-VrSdk.ps1"
if (-not $GameManaged -or -not (Test-Path -LiteralPath (Join-Path $GameManaged 'UnityEngine.CoreModule.dll'))) {
    throw 'Pass -GameManaged pointing to the compatible Unity game''s Managed directory.'
}
$buildTools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $repo
try {
    $buildArgs = @('build','src\UnityVRInjector.csproj','-c','Release')
    if ($GameManaged) { $buildArgs += "-p:GameManaged=$GameManaged" }
    if ($DistributionBuild) {
        # Do not embed the developer's PDB/source path in a shipped DLL.
        $buildArgs += '-p:DebugType=None','-p:DebugSymbols=false',"-p:PathMap=$repo=/_/ugevr"
    }
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { throw 'Managed build failed' }
    $um = $buildTools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $buildTools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $buildTools.Lib
    New-Item -ItemType Directory -Force 'build' | Out-Null
    $linkFlags = @('/MACHINE:X64')
    if ($DistributionBuild) { $linkFlags += '/Brepro' }
    & $buildTools.Compiler /nologo /LD /EHs /std:c++17 /MD /O2 /Isdk\include /Isdk\host 'src\RenderBridge.cpp' 'src\OpenVrPoseHost.cpp' 'src\NativeXInputFallback.cpp' 'src\NativeRawInputFallback.cpp' 'src\NativeUnityInputFallback.cpp' 'src\UniversalNativeInputCoordinator.cpp' 'src\UniversalNativeInputAbi.cpp' 'sdk\host\PosePublisher.cpp' 'vendor\openvr_api.lib' /Febuild\UnityVRRenderBridge.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'Native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\D3D11DepthMotionCapture.cpp' 'src\D3D11DepthMotionSubmitBridge.cpp' 'src\D3D12DepthMotionCapture.cpp' 'src\D3D12DepthMotionSubmitBridge.cpp' 'src\OpenXrDepthSpaceWarpHandoff.cpp' 'src\OpenXrDepthMotionCoordinator.cpp' 'src\OpenXrDepthMotionSessionProvider.cpp' 'src\OpenXrDepthMotionAbi.cpp' d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib /Febuild\UgevrOpenXrDepthMotion.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR depth/motion native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\FoveatedShadingRateImage.cpp' 'src\D3D11NvapiVrs.cpp' 'src\D3D11NvapiVrsAbi.cpp' d3d11.lib dxgi.lib /Febuild\UgevrD3D11NvapiVrs.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 NVAPI VRS native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\FoveatedShadingRateImage.cpp' 'src\D3D12ShadingRateImageUploader.cpp' 'src\D3D12FoveatedVrsBridge.cpp' 'src\D3D12FoveatedVrsAbi.cpp' d3d12.lib dxgi.lib /Febuild\UgevrD3D12FoveatedVrs.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'D3D12 foveated VRS native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_STEREO_ABI_EXPORTS /DUGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppRenderTextureBridge.cpp' 'src\Il2CppEyeTexturePool.cpp' 'src\Il2CppCameraDiscovery.cpp' 'src\Il2CppTransformHierarchy.cpp' 'src\Il2CppIcallBridge.cpp' 'src\Il2CppSrpDiscovery.cpp' 'src\Il2CppStereoCoordinator.cpp' 'src\Il2CppStereoRuntimeHost.cpp' 'src\Il2CppStereoRuntimeAbi.cpp' /Febuild\UgevrIl2CppStereoRuntime.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP stereo runtime native build failed' }
    $dumpbin = Join-Path (Split-Path $buildTools.Compiler -Parent) 'dumpbin.exe'
    if (Test-Path -LiteralPath $dumpbin) {
        $il2cppExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppStereoRuntime.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppStereoRuntime.dll' }
        foreach ($sym in @('UgevrIl2Cpp_GetAbiVersion','UgevrIl2Cpp_Initialize','UgevrIl2Cpp_PollSrp','UgevrIl2Cpp_RenderStereoFrame','UgevrIl2Cpp_RetireFrameLease','UgevrIl2Cpp_Shutdown','UgevrIl2Cpp_ReadDiagnostics')) {
            if ($il2cppExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppStereoRuntime.dll"
            }
        }
        if ($il2cppExports -notmatch '7 number of functions') {
            throw "Expected exactly 7 exports in build\UgevrIl2CppStereoRuntime.dll"
        }
    }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppCanvasDiscovery.cpp' 'src\Il2CppInputBridge.cpp' 'src\Il2CppCanvasInputAbi.cpp' /Febuild\UgevrIl2CppCanvasInput.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP canvas/input native build failed' }
    if (Test-Path -LiteralPath $dumpbin) {
        $ciExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppCanvasInput.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppCanvasInput.dll' }
        foreach ($sym in @('UgevrIl2CppCI_GetAbiVersion','UgevrIl2CppCI_Initialize','UgevrIl2CppCI_Shutdown','UgevrIl2CppCI_ReadDiagnostics','UgevrIl2CppCI_InspectCanvas','UgevrIl2CppCI_ConvertOverlayToCamera','UgevrIl2CppCI_RestoreCanvas','UgevrIl2CppCI_RestoreAllCanvases','UgevrIl2CppCI_GetAxisRaw','UgevrIl2CppCI_GetKeyInt','UgevrIl2CppCI_GetMouseButton','UgevrIl2CppCI_GetMousePosition','UgevrIl2CppCI_ResetInputAxes','UgevrIl2CppCI_ProbeJoystickCount')) {
            if ($ciExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppCanvasInput.dll"
            }
        }
        if ($ciExports -notmatch '14 number of functions') {
            throw "Expected exactly 14 exports in build\UgevrIl2CppCanvasInput.dll"
        }
    }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppCameraRigBridge.cpp' 'src\Il2CppCameraRigAbi.cpp' /Febuild\UgevrIl2CppCameraRig.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP camera rig native build failed' }
    if (Test-Path -LiteralPath $dumpbin) {
        $rigExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppCameraRig.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppCameraRig.dll' }
        foreach ($sym in @('UgevrIl2CppRig_GetAbiVersion','UgevrIl2CppRig_Initialize','UgevrIl2CppRig_Shutdown','UgevrIl2CppRig_ReadDiagnostics','UgevrIl2CppRig_ReadWorldPose','UgevrIl2CppRig_ReadLocalPose','UgevrIl2CppRig_WriteWorldPose','UgevrIl2CppRig_WriteLocalPose','UgevrIl2CppRig_RestoreMount','UgevrIl2CppRig_RestoreAll')) {
            if ($rigExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppCameraRig.dll"
            }
        }
        if ($rigExports -notmatch '10 number of functions') {
            throw "Expected exactly 10 exports in build\UgevrIl2CppCameraRig.dll"
        }
    }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppSceneObjectDiscovery.cpp' 'src\Il2CppSceneDiscoveryAbi.cpp' /Febuild\UgevrIl2CppSceneDiscovery.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP scene discovery native build failed' }
    if (Test-Path -LiteralPath $dumpbin) {
        $sceneExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppSceneDiscovery.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppSceneDiscovery.dll' }
        foreach ($sym in @('UgevrIl2CppScene_GetAbiVersion','UgevrIl2CppScene_Initialize','UgevrIl2CppScene_PollScene','UgevrIl2CppScene_ReadDiagnostics','UgevrIl2CppScene_Shutdown')) {
            if ($sceneExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppSceneDiscovery.dll"
            }
        }
        if ($sceneExports -notmatch '5 number of functions') {
            throw "Expected exactly 5 exports in build\UgevrIl2CppSceneDiscovery.dll"
        }
    }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppDepthTextureDiscovery.cpp' 'src\Il2CppDepthTextureAbi.cpp' /Febuild\UgevrIl2CppDepthTexture.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP depth texture native build failed' }
    if (Test-Path -LiteralPath $dumpbin) {
        $depthExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppDepthTexture.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppDepthTexture.dll' }
        foreach ($sym in @('UgevrIl2CppDepth_GetAbiVersion','UgevrIl2CppDepth_Initialize','UgevrIl2CppDepth_Shutdown','UgevrIl2CppDepth_ReadDiagnostics','UgevrIl2CppDepth_ReadDepthTextureMode','UgevrIl2CppDepth_ConfigureDepthTextureMode','UgevrIl2CppDepth_RestoreCamera','UgevrIl2CppDepth_RestoreAll','UgevrIl2CppDepth_QueryGlobalTextures')) {
            if ($depthExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppDepthTexture.dll"
            }
        }
        if ($depthExports -notmatch '9 number of functions') {
            throw "Expected exactly 9 exports in build\UgevrIl2CppDepthTexture.dll"
        }
    }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppAudioListenerBridge.cpp' 'src\Il2CppAudioListenerAbi.cpp' /Febuild\UgevrIl2CppAudioListener.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP audio listener native build failed' }
    if (Test-Path -LiteralPath $dumpbin) {
        $audioExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppAudioListener.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppAudioListener.dll' }
        foreach ($sym in @('UgevrIl2CppAudio_GetAbiVersion','UgevrIl2CppAudio_Initialize','UgevrIl2CppAudio_Shutdown','UgevrIl2CppAudio_ReadDiagnostics','UgevrIl2CppAudio_DiscoverActiveListener','UgevrIl2CppAudio_ReadListenerPose','UgevrIl2CppAudio_SyncActiveListenerPose','UgevrIl2CppAudio_SyncListenerPose','UgevrIl2CppAudio_RestoreListener','UgevrIl2CppAudio_RestoreAll')) {
            if ($audioExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppAudioListener.dll"
            }
        }
        if ($audioExports -notmatch '10 number of functions') {
            throw "Expected exactly 10 exports in build\UgevrIl2CppAudioListener.dll"
        }
    }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 /DUGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS 'src\Il2CppRuntimeApi.cpp' 'src\Il2CppTimeAndPhysicsBridge.cpp' 'src\Il2CppTimeAndPhysicsAbi.cpp' /Febuild\UgevrIl2CppTimePhysics.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'IL2CPP time/physics native build failed' }
    if (Test-Path -LiteralPath $dumpbin) {
        $timeExports = (& $dumpbin /NOLOGO /EXPORTS 'build\UgevrIl2CppTimePhysics.dll' | Out-String)
        if ($LASTEXITCODE -ne 0) { throw 'dumpbin /EXPORTS failed for UgevrIl2CppTimePhysics.dll' }
        foreach ($sym in @('UgevrIl2CppTime_GetAbiVersion','UgevrIl2CppTime_Initialize','UgevrIl2CppTime_Shutdown','UgevrIl2CppTime_ReadDiagnostics','UgevrIl2CppTime_ReadTelemetry','UgevrIl2CppTime_ApplyFixedDeltaTime','UgevrIl2CppTime_ApplyRefreshRateHz','UgevrIl2CppTime_RestoreFixedDeltaTime')) {
            if ($timeExports -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
                throw "Missing expected export '$sym' in build\UgevrIl2CppTimePhysics.dll"
            }
        }
        if ($timeExports -notmatch '8 number of functions') {
            throw "Expected exactly 8 exports in build\UgevrIl2CppTimePhysics.dll"
        }
    }
} finally { $env:INCLUDE=$oldInclude; $env:LIB=$oldLib; Pop-Location }
