param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
Push-Location $output.FullName
try {
    # WRL's ComPtr is in the Windows SDK's sibling winrt directory.
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeUGEVR.OpenXR.dll d3d11.lib `
        (Join-Path $repo 'src\OpenXRD3D11Transfer.cpp') (Join-Path $repo 'src\OpenXRFrame.cpp') `
        (Join-Path $repo 'src\OpenXRD3D11Frame.cpp') (Join-Path $repo 'src\OpenXRD3D11Session.cpp') (Join-Path $repo 'src\OpenXRD3D11Instance.cpp') (Join-Path $repo 'src\OpenXRD3D11Handoff.cpp') (Join-Path $repo 'tests\native\OpenXRD3D11HandoffContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR D3D11 handoff compilation failed.' }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror /out:Stereo.exe `
        (Join-Path $repo 'src\OpenXRD3D11Handoff.cs') (Join-Path $repo 'tests\OpenXRD3D11HandoffContract.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Managed handoff compilation failed.' }
    & .\Stereo.exe
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 WARP handoff checks failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
