param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot\Resolve-BuildTools.ps1" @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FePerfParity.exe d3d12.lib dxgi.lib `
        "$repo\src\D3D12HiddenAreaDepth.cpp" "$repo\src\D3D12SpatialUpscaler.cpp" `
        "$repo\tests\native\D3D12PerfParityContract.cpp"
    if ($LASTEXITCODE) { throw 'D3D12 performance parity compilation failed.' }
    & .\PerfParity.exe
    if ($LASTEXITCODE) { throw 'D3D12 WARP performance parity contract failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
