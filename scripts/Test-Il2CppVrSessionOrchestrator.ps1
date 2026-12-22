param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-vr-session-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build all 7 real Pillar #1 -> Pillar #3 native C-ABI DLLs.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_STEREO_ABI_EXPORTS /DUGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS `
        /FeUgevrIl2CppStereoRuntime.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppRenderTextureBridge.cpp" `
        "$repo\src\Il2CppEyeTexturePool.cpp" `
        "$repo\src\Il2CppCameraDiscovery.cpp" `
        "$repo\src\Il2CppTransformHierarchy.cpp" `
        "$repo\src\Il2CppIcallBridge.cpp" `
        "$repo\src\Il2CppSrpDiscovery.cpp" `
        "$repo\src\Il2CppStereoCoordinator.cpp" `
        "$repo\src\Il2CppStereoRuntimeHost.cpp" `
        "$repo\src\Il2CppStereoRuntimeAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppStereoRuntime.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS `
        /FeUgevrIl2CppCanvasInput.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCanvasDiscovery.cpp" `
        "$repo\src\Il2CppInputBridge.cpp" `
        "$repo\src\Il2CppCanvasInputAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppCanvasInput.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS `
        /FeUgevrIl2CppCameraRig.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCameraRigBridge.cpp" `
        "$repo\src\Il2CppCameraRigAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppCameraRig.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS `
        /FeUgevrIl2CppSceneDiscovery.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppSceneObjectDiscovery.cpp" `
        "$repo\src\Il2CppSceneDiscoveryAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppSceneDiscovery.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS `
        /FeUgevrIl2CppDepthTexture.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppDepthTextureDiscovery.cpp" `
        "$repo\src\Il2CppDepthTextureAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppDepthTexture.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS `
        /FeUgevrIl2CppAudioListener.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppAudioListenerBridge.cpp" `
        "$repo\src\Il2CppAudioListenerAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppAudioListener.dll compilation failed.' }

    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_TIME_ABI_EXPORTS `
        /FeUgevrIl2CppTimePhysics.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsBridge.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppTimePhysics.dll compilation failed.' }

    # 2. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs for all 7 subsystems.
    & $tools.Compiler @options /LD /FeMockIl2CppStereoAbi2021.dll "$repo\tests\native\MockIl2CppStereoAbiDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppStereoAbi2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppStereoAbi6000.dll "$repo\tests\native\MockIl2CppStereoAbiDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppStereoAbi6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /FeMockIl2CppCanvasInput2021.dll "$repo\tests\native\MockIl2CppCanvasInputDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCanvasInput2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppCanvasInput6000.dll "$repo\tests\native\MockIl2CppCanvasInputDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCanvasInput6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /FeMockIl2CppRig2021.dll "$repo\tests\native\MockIl2CppRigDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRig2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppRig6000.dll "$repo\tests\native\MockIl2CppRigDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRig6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /FeMockIl2CppScene2021.dll "$repo\tests\native\MockIl2CppSceneDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppScene2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppScene6000.dll "$repo\tests\native\MockIl2CppSceneDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppScene6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /FeMockIl2CppDepth2021.dll "$repo\tests\native\MockIl2CppDepthDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppDepth2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppDepth6000.dll "$repo\tests\native\MockIl2CppDepthDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppDepth6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /FeMockIl2CppAudio2021.dll "$repo\tests\native\MockIl2CppAudioListenerDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppAudio2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppAudio6000.dll "$repo\tests\native\MockIl2CppAudioListenerDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppAudio6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /FeMockIl2CppTime2021.dll "$repo\tests\native\MockIl2CppTimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppTime2021.dll compilation failed.' }
    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppTime6000.dll "$repo\tests\native\MockIl2CppTimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppTime6000.dll compilation failed.' }

    # 3. Build and run managed C#->C++ live P/Invoke 7-subsystem orchestrator + bootstrap suite (warnings as errors).
    $managedOut = Join-Path $output.FullName 'managed'
    & dotnet build "$repo\tests\Il2CppVrSession\Il2CppVrSession.csproj" -c Release -o $managedOut --nologo
    if ($LASTEXITCODE) { throw 'Il2CppVrSession managed test build failed.' }

    $exePath = Join-Path $managedOut 'Il2CppVrSession.exe'
    & $exePath `
        (Join-Path $output.FullName 'UgevrIl2CppStereoRuntime.dll') `
        (Join-Path $output.FullName 'UgevrIl2CppCanvasInput.dll') `
        (Join-Path $output.FullName 'UgevrIl2CppCameraRig.dll') `
        (Join-Path $output.FullName 'UgevrIl2CppSceneDiscovery.dll') `
        (Join-Path $output.FullName 'UgevrIl2CppDepthTexture.dll') `
        (Join-Path $output.FullName 'UgevrIl2CppAudioListener.dll') `
        (Join-Path $output.FullName 'UgevrIl2CppTimePhysics.dll') `
        (Join-Path $output.FullName 'MockIl2CppStereoAbi2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppCanvasInput2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppRig2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppScene2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppDepth2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppAudio2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppTime2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppStereoAbi6000.dll') `
        (Join-Path $output.FullName 'MockIl2CppCanvasInput6000.dll') `
        (Join-Path $output.FullName 'MockIl2CppRig6000.dll') `
        (Join-Path $output.FullName 'MockIl2CppScene6000.dll') `
        (Join-Path $output.FullName 'MockIl2CppDepth6000.dll') `
        (Join-Path $output.FullName 'MockIl2CppAudio6000.dll') `
        (Join-Path $output.FullName 'MockIl2CppTime6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppVrSessionOrchestrator live P/Invoke test execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
