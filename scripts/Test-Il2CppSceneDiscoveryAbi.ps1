param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-scene-discovery-abi-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppSceneDiscovery.dll with zero DllMain/static constructors/hooks.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS `
        /FeUgevrIl2CppSceneDiscovery.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppSceneObjectDiscovery.cpp" `
        "$repo\src\Il2CppSceneDiscoveryAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppSceneDiscovery.dll compilation failed.' }

    # 2. Verify exact 5 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppSceneDiscovery.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2CppScene_GetAbiVersion',
        'UgevrIl2CppScene_Initialize',
        'UgevrIl2CppScene_PollScene',
        'UgevrIl2CppScene_ReadDiagnostics',
        'UgevrIl2CppScene_Shutdown'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '5 number of functions') {
        throw "Expected exactly 5 exported functions in UgevrIl2CppSceneDiscovery.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppScene2021.dll `
        "$repo\tests\native\MockIl2CppSceneDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppScene2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppScene6000.dll `
        "$repo\tests\native\MockIl2CppSceneDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppScene6000.dll compilation failed.' }

    # 4. Build and run dynamic LoadLibraryW + GetProcAddress contract executable.
    & $tools.Compiler @options /FeIl2CppSceneDiscoveryAbiContract.exe `
        "$repo\tests\native\Il2CppSceneDiscoveryAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppSceneDiscoveryAbiContract compilation failed.' }

    & .\Il2CppSceneDiscoveryAbiContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppSceneDiscoveryAbiContract execution failed.' }

    # 5. Build and run direct-linked 1,000-frame 0-alloc operator new probe through the C-ABI surface.
    & $tools.Compiler @options /DUGEVR_STATIC_ZERO_ALLOC_PROBE /FeIl2CppSceneDiscoveryAbiZeroAlloc.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppSceneObjectDiscovery.cpp" `
        "$repo\src\Il2CppSceneDiscoveryAbi.cpp" `
        "$repo\tests\native\Il2CppSceneDiscoveryAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppSceneDiscoveryAbiZeroAlloc compilation failed.' }

    & .\Il2CppSceneDiscoveryAbiZeroAlloc.exe
    if ($LASTEXITCODE) { throw 'Il2CppSceneDiscoveryAbiZeroAlloc execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
