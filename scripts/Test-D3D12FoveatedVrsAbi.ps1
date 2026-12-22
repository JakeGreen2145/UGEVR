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
        (Join-Path $repo 'src\FoveatedShadingRateImage.cpp'),
        (Join-Path $repo 'src\D3D12ShadingRateImageUploader.cpp'),
        (Join-Path $repo 'src\D3D12FoveatedVrsBridge.cpp'),
        (Join-Path $repo 'src\D3D12FoveatedVrsAbi.cpp')
    )

    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeUgevrD3D12VrsAbiTest.dll `
        d3d12.lib dxgi.lib `
        @dllSources
    if ($LASTEXITCODE -ne 0) { throw 'UgevrD3D12VrsAbiTest.dll compilation failed.' }

    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    if (-not (Test-Path -LiteralPath $dumpbin)) { throw "dumpbin.exe not found at $dumpbin" }
    $exports = & $dumpbin /EXPORTS UgevrD3D12VrsAbiTest.dll | Out-String
    $expected = @(
        'UgevrVrs_GetAbiVersion',
        'UgevrVrs_Initialize',
        'UgevrVrs_PrepareEye',
        'UgevrVrs_BindEye',
        'UgevrVrs_NotifyCompletedFence',
        'UgevrVrs_DiscardPendingEyeUpload',
        'UgevrVrs_InvalidateEye',
        'UgevrVrs_Shutdown',
        'UgevrVrs_ReadDiagnostics'
    )
    foreach ($sym in $expected) {
        if ($exports -notmatch [regex]::Escape($sym)) {
            throw "Missing expected export $sym in UgevrD3D12VrsAbiTest.dll"
        }
    }
    Write-Host "dumpbin /EXPORTS verified all $($expected.Count) UgevrVrs_* exports."

    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeD3D12FoveatedVrsAbiContract.exe `
        d3d12.lib dxgi.lib `
        (Join-Path $repo 'tests\native\D3D12FoveatedVrsAbiContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'D3D12FoveatedVrsAbiContract compilation failed.' }

    & .\D3D12FoveatedVrsAbiContract.exe
    if ($LASTEXITCODE -ne 0) { throw 'D3D12FoveatedVrsAbiContract execution failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    if (Test-Path -LiteralPath $output.FullName) {
        Remove-Item -LiteralPath $output.FullName -Recurse -Force
    }
}
