param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-canvas-input-client-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build real UgevrIl2CppCanvasInput.dll with zero DllMain/static constructors/hooks.
    & $tools.Compiler @options /LD /DUGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS `
        /FeUgevrIl2CppCanvasInput.dll `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCanvasDiscovery.cpp" `
        "$repo\src\Il2CppInputBridge.cpp" `
        "$repo\src\Il2CppCanvasInputAbi.cpp"
    if ($LASTEXITCODE) { throw 'UgevrIl2CppCanvasInput.dll compilation failed.' }

    # 2. Verify exact 14 C-ABI exports via dumpbin /EXPORTS.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found next to compiler at $dumpbin" }
    $exportsOutput = (& $dumpbin /NOLOGO /EXPORTS UgevrIl2CppCanvasInput.dll | Out-String)
    if ($LASTEXITCODE) { throw 'dumpbin /EXPORTS failed.' }

    $expectedExports = @(
        'UgevrIl2CppCI_GetAbiVersion',
        'UgevrIl2CppCI_Initialize',
        'UgevrIl2CppCI_Shutdown',
        'UgevrIl2CppCI_ReadDiagnostics',
        'UgevrIl2CppCI_InspectCanvas',
        'UgevrIl2CppCI_ConvertOverlayToCamera',
        'UgevrIl2CppCI_RestoreCanvas',
        'UgevrIl2CppCI_RestoreAllCanvases',
        'UgevrIl2CppCI_GetAxisRaw',
        'UgevrIl2CppCI_GetKeyInt',
        'UgevrIl2CppCI_GetMouseButton',
        'UgevrIl2CppCI_GetMousePosition',
        'UgevrIl2CppCI_ResetInputAxes',
        'UgevrIl2CppCI_ProbeJoystickCount'
    )
    foreach ($sym in $expectedExports) {
        if ($exportsOutput -notmatch "(?m)\b$([regex]::Escape($sym))\b") {
            throw "Missing expected C-ABI export '$sym' in dumpbin /EXPORTS output."
        }
    }
    if ($exportsOutput -notmatch '14 number of functions') {
        throw "Expected exactly 14 exported functions in UgevrIl2CppCanvasInput.dll; dumpbin output:`n$exportsOutput"
    }

    # 3. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppCanvasInput2021.dll `
        "$repo\tests\native\MockIl2CppCanvasInputDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCanvasInput2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppCanvasInput6000.dll `
        "$repo\tests\native\MockIl2CppCanvasInputDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCanvasInput6000.dll compilation failed.' }

    # 4. Build and run managed C#->C++ live P/Invoke contract suite (warnings as errors).
    $managedOut = Join-Path $output.FullName 'managed'
    & dotnet build "$repo\tests\Il2CppCanvasInput\Il2CppCanvasInput.csproj" -c Release -o $managedOut --nologo
    if ($LASTEXITCODE) { throw 'Il2CppCanvasInput managed test build failed.' }

    $exePath = Join-Path $managedOut 'Il2CppCanvasInput.exe'
    $runtimeDll = Join-Path $output.FullName 'UgevrIl2CppCanvasInput.dll'
    $mock2021 = Join-Path $output.FullName 'MockIl2CppCanvasInput2021.dll'
    $mock6000 = Join-Path $output.FullName 'MockIl2CppCanvasInput6000.dll'

    & $exePath $runtimeDll $mock2021 $mock6000
    if ($LASTEXITCODE) { throw 'Il2CppCanvasInput live P/Invoke test execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
