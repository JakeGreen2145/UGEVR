param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-audio-abi-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppAudioListener.dll with zero DllMain/static constructors/hooks.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS `
        /FeUgevrIl2CppAudioListener.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppAudioListenerBridge.cpp" `
        "$repo\src\Il2CppAudioListenerAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppAudioListener.dll compilation failed.' }

    # 2. Verify exact 10 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppAudioListener.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2CppAudio_GetAbiVersion',
        'UgevrIl2CppAudio_Initialize',
        'UgevrIl2CppAudio_Shutdown',
        'UgevrIl2CppAudio_ReadDiagnostics',
        'UgevrIl2CppAudio_DiscoverActiveListener',
        'UgevrIl2CppAudio_ReadListenerPose',
        'UgevrIl2CppAudio_SyncActiveListenerPose',
        'UgevrIl2CppAudio_SyncListenerPose',
        'UgevrIl2CppAudio_RestoreListener',
        'UgevrIl2CppAudio_RestoreAll'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '10 number of functions') {
        throw "Expected exactly 10 exported functions in UgevrIl2CppAudioListener.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppAudio2021.dll "$repo\tests\native\MockIl2CppAudioListenerDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppAudio2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppAudio6000.dll "$repo\tests\native\MockIl2CppAudioListenerDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppAudio6000.dll compilation failed.' }

    # 4. Build and run dynamic LoadLibraryW/GetProcAddress contract test suite.
    & $tools.Compiler @options /FeIl2CppAudioListenerAbiContract.exe `
        "$repo\tests\native\Il2CppAudioListenerAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppAudioListenerAbiContract.exe compilation failed.' }

    & .\Il2CppAudioListenerAbiContract.exe `
        (Join-Path $output.FullName 'UgevrIl2CppAudioListener.dll') `
        (Join-Path $output.FullName 'MockIl2CppAudio2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppAudio6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppAudioListenerAbi dynamic contract tests failed.' }

    # 5. Build and run static 1,000-frame live operator new 0-alloc probe.
    & $tools.Compiler @options /DUGEVR_STATIC_ZERO_ALLOC_PROBE /DUGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS `
        /FeIl2CppAudioListenerAbiZeroAlloc.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppAudioListenerBridge.cpp" `
        "$repo\src\Il2CppAudioListenerAbi.cpp" `
        "$repo\tests\native\Il2CppAudioListenerAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppAudioListenerAbiZeroAlloc.exe compilation failed.' }

    & .\Il2CppAudioListenerAbiZeroAlloc.exe `
        (Join-Path $output.FullName 'MockIl2CppAudio2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppAudio6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppAudioListenerAbi 1000-frame 0-alloc probe failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
