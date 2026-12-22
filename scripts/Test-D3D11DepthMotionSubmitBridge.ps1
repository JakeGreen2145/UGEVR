param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeD3D11DepthMotionSubmitBridgeContract.exe d3d11.lib dxgi.lib d3dcompiler.lib `
        (Join-Path $repo 'src\OpenXRFrame.cpp') `
        (Join-Path $repo 'src\OpenXRD3D11Transfer.cpp') `
        (Join-Path $repo 'src\OpenXRD3D11Frame.cpp') `
        (Join-Path $repo 'src\D3D11DepthMotionCapture.cpp') `
        (Join-Path $repo 'src\OpenXrDepthSpaceWarpHandoff.cpp') `
        (Join-Path $repo 'src\D3D11DepthMotionSubmitBridge.cpp') `
        (Join-Path $repo 'tests\native\D3D11DepthMotionSubmitBridgeContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'D3D11DepthMotionSubmitBridgeContract compilation failed.' }
    & .\D3D11DepthMotionSubmitBridgeContract.exe
    if ($LASTEXITCODE -ne 0) { throw 'D3D11DepthMotionSubmitBridgeContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
