param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-camera-rig-client-' + [guid]::NewGuid()))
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

    # 4. Build and run managed C#->C++ live P/Invoke contract suite (warnings as errors).
    $managedOut = Join-Path $output.FullName 'managed'
    & dotnet build "$repo\tests\Il2CppCameraRig\Il2CppCameraRig.csproj" -c Release -o $managedOut --nologo
    if ($LASTEXITCODE) { throw 'Il2CppCameraRig managed test build failed.' }

    $exePath = Join-Path $managedOut 'Il2CppCameraRig.exe'
    $runtimeDll = Join-Path $output.FullName 'UgevrIl2CppCameraRig.dll'
    $mock2021 = Join-Path $output.FullName 'MockIl2CppRig2021.dll'
    $mock6000 = Join-Path $output.FullName 'MockIl2CppRig6000.dll'

    & $exePath $runtimeDll $mock2021 $mock6000
    if ($LASTEXITCODE) { throw 'Il2CppCameraRig live P/Invoke test execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
