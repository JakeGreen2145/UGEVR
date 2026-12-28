$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & "$PSScriptRoot/Resolve-BuildTools.ps1"
. "$PSScriptRoot/Il2CppModules.ps1"
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = New-Item -ItemType Directory -Path "$repo/build/parity-$([guid]::NewGuid())"
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $sources = Get-Il2CppParitySources | Where-Object { $_ -notlike '*Il2CppTransport.cpp' }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /MD /O2 /LD /FeMockStereo.dll "$repo/tests/native/MockIl2CppStereoDll.cpp"
    if ($LASTEXITCODE) { throw 'IL2CPP stereo mock compilation failed.' }
    $stereo = (Get-Il2CppModules).StereoRuntime
    $sources += $stereo.Sources
    $sources += "$repo/tests/native/Il2CppParityContract.cpp"
    $defines = $stereo.Defines
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /MD /O2 /MP /FeParity.exe @defines @sources "$repo/vendor/openvr_api.lib" advapi32.lib d3d11.lib d3d12.lib dxgi.lib
    if ($LASTEXITCODE) { throw 'IL2CPP parity contract compilation failed.' }
    Copy-Item "$repo/vendor/openvr_api.dll" .
    # A loadable DLL without Unity graphics registration must never start VR.
    $plugins = New-Item -ItemType Directory -Force 'Parity_Data/Plugins/x86_64'
    Copy-Item "$repo/vendor/openvr_api.dll" "$plugins/UgevrUnityD3D12.dll"
    & .\Parity.exe
    if ($LASTEXITCODE) { throw "IL2CPP parity contract failed ($LASTEXITCODE)." }
    # The optional DLL lookup is cached for the lifetime of each process.
    $vrs = 'FoveatedShadingRateImage','D3D12ShadingRateImageUploader','D3D12FoveatedVrsBridge','D3D12FoveatedVrsAbi' |
        ForEach-Object { "$repo/src/$_.cpp" }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /MD /O2 /MP /LD /FeUgevrD3D12FoveatedVrs.dll @vrs d3d12.lib dxgi.lib
    if ($LASTEXITCODE) { throw 'D3D12 VRS compilation failed.' }
    & .\Parity.exe --vrs
    if ($LASTEXITCODE) { throw "IL2CPP VRS probe failed ($LASTEXITCODE)." }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    Remove-Item -LiteralPath $output.FullName -Recurse -Force
}
