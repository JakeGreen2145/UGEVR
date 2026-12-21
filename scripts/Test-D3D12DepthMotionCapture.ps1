param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\d3d12-depth-mv-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    & $tools.Compiler @options /FeD3D12DepthMotionCaptureContract.exe `
        d3d12.lib dxgi.lib `
        "$repo\src\D3D12DepthMotionCapture.cpp" `
        "$repo\tests\native\D3D12DepthMotionCaptureContract.cpp"
    if ($LASTEXITCODE) { throw 'D3D12DepthMotionCaptureContract compilation failed.' }
    & .\D3D12DepthMotionCaptureContract.exe
    if ($LASTEXITCODE) { throw 'D3D12DepthMotionCaptureContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
