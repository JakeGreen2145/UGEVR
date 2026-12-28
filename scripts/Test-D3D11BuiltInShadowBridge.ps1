param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
$output = New-Item -ItemType Directory -Force (Join-Path $repo 'build\d3d11-builtin-shadow-contract')
Push-Location -LiteralPath $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $flags = '/nologo','/EHsc','/std:c++17','/W4','/WX','/MD','/O2'
    & $tools.Compiler @flags /LD /FeUgevrD3D11ShadowReuse.dll "$repo\src\D3D11BuiltInShadowBridge.cpp" d3d11.lib
    if ($LASTEXITCODE) { throw 'Failed to build D3D11 shadow bridge.' }
    & $tools.Compiler @flags /FeD3D11BuiltInShadowBridgeContract.exe `
        "$repo\tests\native\D3D11BuiltInShadowBridgeContract.cpp" UgevrD3D11ShadowReuse.lib d3d11.lib
    if ($LASTEXITCODE) { throw 'Failed to build D3D11 shadow bridge WARP contract.' }
    & .\D3D11BuiltInShadowBridgeContract.exe
    if ($LASTEXITCODE) { throw 'D3D11 shadow bridge WARP contract failed.' }
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}
