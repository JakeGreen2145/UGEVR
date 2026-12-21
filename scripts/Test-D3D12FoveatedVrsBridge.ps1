param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\d3d12-vrs-bridge-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    & $tools.Compiler @options /FeD3D12FoveatedVrsBridgeContract.exe `
        d3d12.lib dxgi.lib `
        "$repo\src\FoveatedShadingRateImage.cpp" `
        "$repo\src\D3D12ShadingRateImageUploader.cpp" `
        "$repo\src\D3D12FoveatedVrsBridge.cpp" `
        "$repo\tests\native\D3D12FoveatedVrsBridgeContract.cpp"
    if ($LASTEXITCODE) { throw 'D3D12FoveatedVrsBridgeContract compilation failed.' }
    & .\D3D12FoveatedVrsBridgeContract.exe
    if ($LASTEXITCODE) { throw 'D3D12FoveatedVrsBridgeContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
