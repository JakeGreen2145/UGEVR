param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\il2cpp-srp-discovery-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'

    & $tools.Compiler @options /LD /FeMockIl2CppSrp2021.dll `
        "$repo\tests\native\MockIl2CppSrpDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppSrp2021.dll compilation failed.' }

    & $tools.Compiler @options /LD /DMOCK_UNITY_6000 /FeMockIl2CppSrp6000.dll `
        "$repo\tests\native\MockIl2CppSrpDll.cpp"
    if ($LASTEXITCODE) { throw 'MockIl2CppSrp6000.dll compilation failed.' }

    & $tools.Compiler @options /FeIl2CppSrpDiscoveryContract.exe `
        "$repo\src\Il2CppRuntimeApi.cpp" `
        "$repo\src\Il2CppSrpDiscovery.cpp" `
        "$repo\tests\native\Il2CppSrpDiscoveryContract.cpp"
    if ($LASTEXITCODE) { throw 'Il2CppSrpDiscoveryContract compilation failed.' }

    & .\Il2CppSrpDiscoveryContract.exe
    if ($LASTEXITCODE) { throw 'Il2CppSrpDiscoveryContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
