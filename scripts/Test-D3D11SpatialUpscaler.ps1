param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude, $oldLib = $env:INCLUDE, $env:LIB
$output = New-Item -ItemType Directory -Force (Join-Path $repo 'build\d3d11-spatial-upscaler-contract')
Push-Location -LiteralPath $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /MD /O2 /FeD3D11SpatialUpscalerContract.exe `
        "$repo\src\D3D11SpatialUpscaler.cpp" "$repo\tests\native\D3D11SpatialUpscalerContract.cpp" d3d11.lib d3dcompiler.lib
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 spatial upscaler WARP contract failed to compile.' }
    & .\D3D11SpatialUpscalerContract.exe
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 spatial upscaler WARP contract failed.' }
} finally {
    $env:INCLUDE, $env:LIB = $oldInclude, $oldLib
    Pop-Location
}
