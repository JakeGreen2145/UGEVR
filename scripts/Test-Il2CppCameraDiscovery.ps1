param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-camera-discovery-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    & $tools.Compiler @options /LD /FeMockIl2CppCameraStack2021.dll `
        "$repo\tests\native\MockIl2CppCameraStackDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCameraStack2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppCameraStack6000.dll `
        "$repo\tests\native\MockIl2CppCameraStackDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCameraStack6000.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_STRIPPED_ENUM /FeMockIl2CppCameraStackStripped.dll `
        "$repo\tests\native\MockIl2CppCameraStackDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppCameraStackStripped.dll compilation failed.' }

    & $tools.Compiler @options /FeIl2CppCameraDiscoveryContract.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCameraDiscovery.cpp" `
        "$repo\tests\native\Il2CppCameraDiscoveryContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppCameraDiscoveryContract compilation failed.' }

    & .\Il2CppCameraDiscoveryContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppCameraDiscoveryContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
