param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-time-abi-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppTimePhysics.dll with zero DllMain/static constructors/hooks.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS `
        /FeUgevrIl2CppTimePhysics.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsBridge.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppTimePhysics.dll compilation failed.' }

    # 2. Verify exact 8 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppTimePhysics.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2CppTime_GetAbiVersion',
        'UgevrIl2CppTime_Initialize',
        'UgevrIl2CppTime_Shutdown',
        'UgevrIl2CppTime_ReadDiagnostics',
        'UgevrIl2CppTime_ReadTelemetry',
        'UgevrIl2CppTime_ApplyFixedDeltaTime',
        'UgevrIl2CppTime_ApplyRefreshRateHz',
        'UgevrIl2CppTime_RestoreFixedDeltaTime'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '8 number of functions') {
        throw "Expected exactly 8 exported functions in UgevrIl2CppTimePhysics.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppTime2021.dll "$repo\tests\native\MockIl2CppTimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppTime2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppTime6000.dll "$repo\tests\native\MockIl2CppTimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppTime6000.dll compilation failed.' }

    # 4. Build and run dynamic LoadLibraryW/GetProcAddress contract test suite.
    & $tools.Compiler @options /FeIl2CppTimeAndPhysicsAbiContract.exe `
        "$repo\tests\native\Il2CppTimeAndPhysicsAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppTimeAndPhysicsAbiContract.exe compilation failed.' }

    & .\Il2CppTimeAndPhysicsAbiContract.exe `
        (Join-Path $output.FullName 'UgevrIl2CppTimePhysics.dll') `
        (Join-Path $output.FullName 'MockIl2CppTime2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppTime6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppTimeAndPhysicsAbi dynamic contract tests failed.' }

    # 5. Build and run static 1,000-frame live operator new 0-alloc probe.
    & $tools.Compiler @options /DUGEVR_STATIC_ZERO_ALLOC_PROBE /DUGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS `
        /FeIl2CppTimeAndPhysicsAbiZeroAlloc.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsBridge.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsAbi.cpp" `
        "$repo\tests\native\Il2CppTimeAndPhysicsAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppTimeAndPhysicsAbiZeroAlloc.exe compilation failed.' }

    & .\Il2CppTimeAndPhysicsAbiZeroAlloc.exe `
        (Join-Path $output.FullName 'MockIl2CppTime2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppTime6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppTimeAndPhysicsAbi 1000-frame 0-alloc probe failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
