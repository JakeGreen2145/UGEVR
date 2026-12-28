param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion, [switch]$Hardware)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$null = $PSBoundParameters.Remove("Hardware")
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path $repo ('build\d3d11-nvapi-vrs-' + [guid]::NewGuid()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $options = '/nologo','/EHsc','/std:c++17','/W4','/WX','/O2','/MD'
    # Build production UgevrD3D11NvapiVrs.dll and verify backward-compatible ABI exports.
    & $tools.Compiler @options /LD /FeUgevrD3D11NvapiVrs.dll `
        "$repo\src\FoveatedShadingRateImage.cpp" `
        "$repo\src\D3D11NvapiVrs.cpp" `
        "$repo\src\D3D11NvapiVrsAbi.cpp" `
        d3d11.lib dxgi.lib /link /MACHINE:X64
    if ($LASTEXITCODE) { throw 'UgevrD3D11NvapiVrs.dll compilation failed.' }
    $exports = & $dumpbin /nologo /exports UgevrD3D11NvapiVrs.dll
    if ($LASTEXITCODE) { throw 'UgevrD3D11NvapiVrs.dll export inspection failed.' }
    foreach ($symbol in 'UgevrNv_GetAbiVersion','UgevrNv_Initialize','UgevrNv_QueueEye','UgevrNv_Shutdown','UgevrNv_IsCleanupPending','UgevrNv_GetBackendStatus') {
        if (!($exports -cmatch "\s$symbol\s*$")) { throw "Missing export $symbol in UgevrD3D11NvapiVrs.dll" }
    }
    & $tools.Compiler @options /DUGEVR_VRS_CONTRACT /FeD3D11NvapiVrsContract.exe `
        d3d11.lib dxgi.lib d3dcompiler.lib `
        "$repo\src\FoveatedShadingRateImage.cpp" `
        "$repo\src\D3D11NvapiVrs.cpp" `
        "$repo\src\D3D11NvapiVrsAbi.cpp" `
        "$repo\tests\native\D3D11NvapiVrsContract.cpp"
    if ($LASTEXITCODE) { throw 'D3D11NvapiVrsContract compilation failed.' }
    $arguments = @()
    if ($Hardware) { $arguments += '--hardware' }
    & .\D3D11NvapiVrsContract.exe @arguments
    if ($LASTEXITCODE) { throw "D3D11NvapiVrsContract execution failed $LASTEXITCODE." }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
