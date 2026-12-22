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

    $dllSources = @(
        (Join-Path $repo 'src\D3D11DepthMotionCapture.cpp'),
        (Join-Path $repo 'src\D3D11DepthMotionSubmitBridge.cpp'),
        (Join-Path $repo 'src\D3D12DepthMotionCapture.cpp'),
        (Join-Path $repo 'src\D3D12DepthMotionSubmitBridge.cpp'),
        (Join-Path $repo 'src\OpenXrDepthSpaceWarpHandoff.cpp'),
        (Join-Path $repo 'src\OpenXrDepthMotionCoordinator.cpp'),
        (Join-Path $repo 'src\OpenXrDepthMotionSessionProvider.cpp'),
        (Join-Path $repo 'src\OpenXrDepthMotionAbi.cpp')
    )

    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeUgevrOpenXrDepthMotion.dll `
        d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib `
        @dllSources
    if ($LASTEXITCODE -ne 0) { throw 'UgevrOpenXrDepthMotion.dll compilation failed.' }

    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found at $dumpbin" }
    $exports = & $dumpbin /EXPORTS UgevrOpenXrDepthMotion.dll | Out-String
    $expected = @(
        'UgevrDepth_IsEnvEnabled',
        'UgevrDepth_InitializeD3D11',
        'UgevrDepth_InitializeD3D12',
        'UgevrDepth_ReadDiagnostics',
        'UgevrDepth_Shutdown',
        'UgevrDepth_DiscoverExtensions',
        'UgevrDepth_SessionBindD3D11',
        'UgevrDepth_SessionBindD3D12',
        'UgevrDepth_SessionAssembleD3D11Layers',
        'UgevrDepth_SessionAssembleD3D12Layers',
        'UgevrDepth_SessionReadDiagnostics',
        'UgevrDepth_SessionShutdown'
    )
    foreach ($sym in $expected) {
        if ($exports -notmatch [regex]::Escape($sym)) {
            throw "Missing expected export $sym in UgevrOpenXrDepthMotion.dll"
        }
    }
    Write-Host "dumpbin /EXPORTS verified all $($expected.Count) UgevrDepth_* exports."

    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeOpenXrDepthMotionSessionProviderAbiContract.exe `
        d3d11.lib d3d12.lib dxgi.lib `
        (Join-Path $repo 'tests\native\OpenXrDepthMotionSessionProviderAbiContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'OpenXrDepthMotionSessionProviderAbiContract compilation failed.' }

    & .\OpenXrDepthMotionSessionProviderAbiContract.exe
    if ($LASTEXITCODE -ne 0) { throw 'OpenXrDepthMotionSessionProviderAbiContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
