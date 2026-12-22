param([string]$GameManaged = $env:UGEVR_GAME_MANAGED,[string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion,[switch]$DistributionBuild)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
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
} finally { $env:INCLUDE=$oldInclude; $env:LIB=$oldLib; Pop-Location }
