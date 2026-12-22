param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-camera-rig-bridge-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    & $tools.Compiler @options /LD /FeMockIl2CppRig2021.dll "$repo\tests\native\MockIl2CppRigDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRig2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppRig6000.dll "$repo\tests\native\MockIl2CppRigDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppRig6000.dll compilation failed.' }

    & $tools.Compiler @options /FeIl2CppCameraRigBridgeContract.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppCameraRigBridge.cpp" `
        "$repo\tests\native\Il2CppCameraRigBridgeContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppCameraRigBridgeContract compilation failed.' }

    & .\Il2CppCameraRigBridgeContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppCameraRigBridgeContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
