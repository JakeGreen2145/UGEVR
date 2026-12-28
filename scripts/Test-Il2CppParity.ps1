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
    $sources += "$repo/tests/native/Il2CppParityContract.cpp", "$repo/src/Il2CppRuntimeApi.cpp"
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /MD /O2 /FeParity.exe @sources "$repo/vendor/openvr_api.lib" advapi32.lib
    if ($LASTEXITCODE) { throw 'IL2CPP parity contract compilation failed.' }
    Copy-Item "$repo/vendor/openvr_api.dll" .
    # A loadable DLL without Unity graphics registration must never start VR.
    $plugins = New-Item -ItemType Directory -Force 'Parity_Data/Plugins/x86_64'
    Copy-Item "$repo/vendor/openvr_api.dll" "$plugins/UgevrUnityD3D12.dll"
    & .\Parity.exe
    if ($LASTEXITCODE) { throw "IL2CPP parity contract failed ($LASTEXITCODE)." }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
    Remove-Item -LiteralPath $output.FullName -Recurse -Force
}
