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
    $sources = 'OpenXRD3D11Transfer', 'OpenXRFrame', 'OpenXRD3D11Frame', 'OpenXRD3D11Session',
        'OpenXRD3D11Instance', 'OpenXRD3D11Handoff', 'OpenXRD3D11Host' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    & (Join-Path $PSScriptRoot 'Build-OpenXRD3D11Host.ps1') -Tools $tools -OutputDirectory (Join-Path $output.FullName 'production')
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /DUGEVR_XR_SCRIPTED_HOST /FeUGEVR.OpenXR.dll d3d11.lib @sources `
        (Join-Path $repo 'tests\native\OpenXRD3D11HostContract.cpp')
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR D3D11 host compilation failed.' }
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /warnaserror /out:Stereo.exe `
        (Join-Path $repo 'src\OpenXRD3D11Handoff.cs') (Join-Path $repo 'src\OpenXRD3D11Host.cs') (Join-Path $repo 'tests\OpenXRD3D11HostContract.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Managed host compilation failed.' }
    & .\Stereo.exe
    if ($LASTEXITCODE -ne 0) { throw 'D3D11 WARP host checks failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    $production = Join-Path $output.FullName 'production'
    if (Test-Path -LiteralPath $production) {
        foreach ($file in (Get-Item -LiteralPath $production).GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
        Remove-Item -LiteralPath $production
    }
    foreach ($file in $output.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $output.FullName
}
