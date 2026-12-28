param([string]$GameManaged = $env:UGEVR_GAME_MANAGED,[string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion,[switch]$DistributionBuild,[switch]$IncludeSymbols,[switch]$Il2CppOnly)
$ErrorActionPreference = 'Stop'
if ($IncludeSymbols -and !$DistributionBuild) { throw 'IncludeSymbols requires DistributionBuild.' }
$repo = Split-Path $PSScriptRoot -Parent
& "$PSScriptRoot/Restore-VrSdk.ps1"
if (!$Il2CppOnly -and (!$GameManaged -or !(Test-Path -LiteralPath (Join-Path $GameManaged 'UnityEngine.CoreModule.dll')))) {
    throw 'Pass -GameManaged pointing to the compatible Unity game''s Managed directory.'
}
$buildTools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $repo
try {
    $um = $buildTools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $buildTools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $buildTools.Lib
    New-Item -ItemType Directory -Force 'build' | Out-Null
    $linkFlags = @('/MACHINE:X64')
    if ($DistributionBuild) { $linkFlags += '/Brepro' }
    . "$PSScriptRoot\Il2CppModules.ps1"
    if ($Il2CppOnly) {
        Build-Il2CppModule (Get-Il2CppModules).StereoRuntime $buildTools.Compiler "$repo\build" $linkFlags -RequireDumpbin
        Build-Il2CppPlayer $buildTools.Compiler "$repo\build" $linkFlags
        return
    }
    $buildArgs = @('build','src\UnityVRInjector.csproj','-c','Release')
    if ($GameManaged) { $buildArgs += "-p:GameManaged=$GameManaged" }
    if ($DistributionBuild) {
        # Rebuild so the distribution flags also replace any previous developer PDB.
        $debugType = if ($IncludeSymbols) { 'portable' } else { 'none' }
        $buildArgs += '--no-incremental',"-p:DebugType=$debugType","-p:DebugSymbols=$([bool]$IncludeSymbols)",'-p:EnableSourceLink=false',"-p:PathMap=$repo=/_/ugevr"
    }
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) { throw 'Managed build failed' }
    . "$PSScriptRoot\RenderBridgeSources.ps1"
    $bridgeInputs = Get-RenderBridgeCoreInputs
    $prototypeBridgeInputs = $bridgeInputs[0..($bridgeInputs.Length - 2)] + @(
        'src\NativeXInputFallback.cpp',
        'src\NativeRawInputFallback.cpp',
        'src\NativeUnityInputFallback.cpp',
        'src\UniversalNativeInputCoordinator.cpp',
        'src\UniversalNativeInputAbi.cpp',
        $bridgeInputs[$bridgeInputs.Length - 1]
    )
    & $buildTools.Compiler /nologo /LD /EHs /std:c++17 /MD /O2 /Isdk\include /Isdk\host @prototypeBridgeInputs /Febuild\UnityVRRenderBridge.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'Native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\D3D11DepthMotionCapture.cpp' 'src\D3D11DepthMotionSubmitBridge.cpp' 'src\D3D12DepthMotionCapture.cpp' 'src\D3D12DepthMotionSubmitBridge.cpp' 'src\OpenXrDepthSpaceWarpHandoff.cpp' 'src\OpenXrDepthMotionCoordinator.cpp' 'src\OpenXrDepthMotionSessionProvider.cpp' 'src\OpenXrDepthMotionAbi.cpp' d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib /Febuild\UgevrOpenXrDepthMotion.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR depth/motion native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\FoveatedShadingRateImage.cpp' 'src\D3D11NvapiVrs.cpp' 'src\D3D11NvapiVrsAbi.cpp' d3d11.lib dxgi.lib /Febuild\UgevrD3D11NvapiVrs.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 NVAPI VRS native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\D3D11BuiltInShadowBridge.cpp' d3d11.lib /Febuild\UgevrD3D11ShadowReuse.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 Built-in shadow reuse native build failed' }
    & $buildTools.Compiler /nologo /LD /EHsc /std:c++17 /W4 /WX /MD /O2 'src\FoveatedShadingRateImage.cpp' 'src\D3D12ShadingRateImageUploader.cpp' 'src\D3D12FoveatedVrsBridge.cpp' 'src\D3D12FoveatedVrsAbi.cpp' d3d12.lib dxgi.lib /Febuild\UgevrD3D12FoveatedVrs.dll /Fobuild/ /link @linkFlags
    if ($LASTEXITCODE -ne 0) { throw 'D3D12 foveated VRS native build failed' }
    foreach ($module in (Get-Il2CppModules).Values) {
        Build-Il2CppModule $module $buildTools.Compiler "$repo\build" $linkFlags
    }
    Build-Il2CppPlayer $buildTools.Compiler "$repo\build" $linkFlags
} finally { $env:INCLUDE=$oldInclude; $env:LIB=$oldLib; Pop-Location }
