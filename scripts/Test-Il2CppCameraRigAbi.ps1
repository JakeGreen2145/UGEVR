param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-camera-rig-abi-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppCameraRig.dll with zero DllMain/static constructors/hooks.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS `
        /FeUgevrIl2CppCameraRig.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCameraRigBridge.cpp" `
        "$repo\src\Il2CppCameraRigAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppCameraRig.dll compilation failed.' }

    # 2. Verify exact 10 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppCameraRig.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2CppRig_GetAbiVersion',
        'UgevrIl2CppRig_Initialize',
        'UgevrIl2CppRig_Shutdown',
        'UgevrIl2CppRig_ReadDiagnostics',
        'UgevrIl2CppRig_ReadWorldPose',
        'UgevrIl2CppRig_ReadLocalPose',
        'UgevrIl2CppRig_WriteWorldPose',
        'UgevrIl2CppRig_WriteLocalPose',
        'UgevrIl2CppRig_RestoreMount',
        'UgevrIl2CppRig_RestoreAll'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '10 number of functions') {
        throw "Expected exactly 10 exported functions in UgevrIl2CppCameraRig.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppRig2021.dll `
        "$repo\tests\native\MockIl2CppRigDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRig2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppRig6000.dll `
        "$repo\tests\native\MockIl2CppRigDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRig6000.dll compilation failed.' }

    # 4. Build and run dynamic LoadLibraryW + GetProcAddress contract executable.
    & $tools.Compiler @options /FeIl2CppCameraRigAbiContract.exe `
        "$repo\tests\native\Il2CppCameraRigAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppCameraRigAbiContract compilation failed.' }

    & .\Il2CppCameraRigAbiContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppCameraRigAbiContract execution failed.' }

    # 5. Build and run direct-linked 1,000-frame 0-alloc operator new probe through the C-ABI surface.
    & $tools.Compiler @options /DUGEVR_STATIC_ZERO_ALLOC_PROBE /FeIl2CppCameraRigAbiZeroAlloc.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCameraRigBridge.cpp" `
        "$repo\src\Il2CppCameraRigAbi.cpp" `
        "$repo\tests\native\Il2CppCameraRigAbiContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppCameraRigAbiZeroAlloc compilation failed.' }

    & .\Il2CppCameraRigAbiZeroAlloc.exe
    if ($LASTEXITCODE) { throw 'Il2CppCameraRigAbiZeroAlloc execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
