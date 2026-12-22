param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-depth-abi-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppDepthTexture.dll with zero DllMain/static constructors/hooks.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS `
        /FeUgevrIl2CppDepthTexture.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppDepthTextureDiscovery.cpp" `
        "$repo\src\Il2CppDepthTextureAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppDepthTexture.dll compilation failed.' }

    # 2. Verify exact 9 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppDepthTexture.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2CppDepth_GetAbiVersion',
        'UgevrIl2CppDepth_Initialize',
        'UgevrIl2CppDepth_Shutdown',
        'UgevrIl2CppDepth_ReadDiagnostics',
        'UgevrIl2CppDepth_ReadDepthTextureMode',
        'UgevrIl2CppDepth_ConfigureDepthTextureMode',
        'UgevrIl2CppDepth_RestoreCamera',
        'UgevrIl2CppDepth_RestoreAll',
        'UgevrIl2CppDepth_QueryGlobalTextures'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '9 number of functions') {
        throw "Expected exactly 9 exported functions in UgevrIl2CppDepthTexture.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppDepth2021.dll "$repo\tests\native\MockIl2CppDepthDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppDepth2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppDepth6000.dll "$repo\tests\native\MockIl2CppDepthDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppDepth6000.dll compilation failed.' }

    # 4. Build and run dynamic LoadLibraryW/GetProcAddress contract test suite.
    & $tools.Compiler @options /FeIl2CppDepthTextureAbiContract.exe `
        "$repo\tests\native\Il2CppDepthTextureAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppDepthTextureAbiContract.exe compilation failed.' }

    & .\Il2CppDepthTextureAbiContract.exe `
        (Join-Path $output.FullName 'UgevrIl2CppDepthTexture.dll') `
        (Join-Path $output.FullName 'MockIl2CppDepth2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppDepth6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppDepthTextureAbi dynamic contract tests failed.' }

    # 5. Build and run static 1,000-frame live operator new 0-alloc probe.
    & $tools.Compiler @options /DUGEVR_STATIC_ZERO_ALLOC_PROBE /DUGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS `
        /FeIl2CppDepthTextureAbiZeroAlloc.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppDepthTextureDiscovery.cpp" `
        "$repo\src\Il2CppDepthTextureAbi.cpp" `
        "$repo\tests\native\Il2CppDepthTextureAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppDepthTextureAbiZeroAlloc.exe compilation failed.' }

    & .\Il2CppDepthTextureAbiZeroAlloc.exe `
        (Join-Path $output.FullName 'MockIl2CppDepth2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppDepth6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppDepthTextureAbi 1000-frame 0-alloc probe failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
