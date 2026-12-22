param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-stereo-runtime-client-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppStereoRuntime.dll with zero DllMain/static constructors/hooks.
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

    # 2. Verify exact 7 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppStereoRuntime.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2Cpp_GetAbiVersion',
        'UgevrIl2Cpp_Initialize',
        'UgevrIl2Cpp_PollSrp',
        'UgevrIl2Cpp_RenderStereoFrame',
        'UgevrIl2Cpp_RetireFrameLease',
        'UgevrIl2Cpp_Shutdown',
        'UgevrIl2Cpp_ReadDiagnostics'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '7 number of functions') {
        throw "Expected exactly 7 exported functions in UgevrIl2CppStereoRuntime.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppStereoAbi2021.dll `
        "$repo\tests\native\MockIl2CppStereoAbiDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppStereoAbi2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppStereoAbi6000.dll `
        "$repo\tests\native\MockIl2CppStereoAbiDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppStereoAbi6000.dll compilation failed.' }

    # 4. Build and run managed C#->C++ live P/Invoke contract suite (warnings as errors).
    $managedOut = Join-Path $output.FullName 'managed'
    & dotnet build "$repo\tests\Il2CppStereoRuntime\Il2CppStereoRuntime.csproj" -c Release -o $managedOut --nologo
    if ($LASTEXITCODE) { throw 'Il2CppStereoRuntime managed test build failed.' }

    $exePath = Join-Path $managedOut 'Il2CppStereoRuntime.exe'
    $runtimeDll = Join-Path $output.FullName 'UgevrIl2CppStereoRuntime.dll'
    $mock2021 = Join-Path $output.FullName 'MockIl2CppStereoAbi2021.dll'
    $mock6000 = Join-Path $output.FullName 'MockIl2CppStereoAbi6000.dll'

    & $exePath $runtimeDll $mock2021 $mock6000
    if ($LASTEXITCODE) { throw 'Il2CppStereoRuntime live P/Invoke test execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
