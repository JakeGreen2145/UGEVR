param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-time-physics-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    # 1. Build Direct 2018-2023 and Unity 6000 _Injected mock GameAssembly DLLs.
    & $tools.Compiler @options /LD /FeMockIl2CppTime2021.dll "$repo\tests\native\MockIl2CppTimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppTime2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppTime6000.dll "$repo\tests\native\MockIl2CppTimeDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppTime6000.dll compilation failed.' }

    # 2. Build and run native contract suite with live operator new 1,000-frame 0-alloc probe.
    & $tools.Compiler @options /FeIl2CppTimeAndPhysicsBridgeContract.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppTimeAndPhysicsBridge.cpp" `
        "$repo\tests\native\Il2CppTimeAndPhysicsBridgeContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppTimeAndPhysicsBridgeContract.exe compilation failed.' }

    & .\Il2CppTimeAndPhysicsBridgeContract.exe `
        (Join-Path $output.FullName 'MockIl2CppTime2021.dll') `
        (Join-Path $output.FullName 'MockIl2CppTime6000.dll')
    if ($LASTEXITCODE) { throw 'Il2CppTimeAndPhysicsBridge contract test execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
