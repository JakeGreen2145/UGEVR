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
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeOpenXRD3D12DepthBridgeContract.exe d3d12.lib dxgi.lib `
        (Join-Path $repo 'src\D3D12Transfer.cpp') `
        (Join-Path $repo 'src\OpenXRFrame.cpp') `
        (Join-Path $repo 'src\OpenXRD3D12Frame.cpp') `
        (Join-Path $repo 'src\OpenXRD3D12Session.cpp') `
        (Join-Path $repo 'src\OpenXRD3D12Instance.cpp') `
        (Join-Path $repo 'tests\native\OpenXRD3D12DepthBridgeContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'OpenXRD3D12DepthBridgeContract compilation failed.' }
    & .\OpenXRD3D12DepthBridgeContract.exe
    if ($LASTEXITCODE -ne 0) { throw 'OpenXRD3D12DepthBridgeContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
