param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-stereo-runtime-host-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    & $tools.Compiler @options /LD /FeMockIl2CppStereoHost2021.dll `
        "$repo\tests\native\MockIl2CppStereoHostDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppStereoHost2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppStereoHost6000.dll `
        "$repo\tests\native\MockIl2CppStereoHostDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppStereoHost6000.dll compilation failed.' }

    & $tools.Compiler @options /FeIl2CppStereoRuntimeHostContract.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppRenderTextureBridge.cpp" `
        "$repo\src\Il2CppEyeTexturePool.cpp" `
        "$repo\src\Il2CppCameraDiscovery.cpp" `
        "$repo\src\Il2CppTransformHierarchy.cpp" `
        "$repo\src\Il2CppIcallBridge.cpp" `
        "$repo\src\Il2CppStereoCoordinator.cpp" `
        "$repo\src\Il2CppStereoRuntimeHost.cpp" `
        "$repo\tests\native\Il2CppStereoRuntimeHostContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppStereoRuntimeHostContract compilation failed.' }

    & .\Il2CppStereoRuntimeHostContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppStereoRuntimeHostContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
