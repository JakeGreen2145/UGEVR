param([string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tools = & "$root/../../scripts/Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$output = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force -Path $output | Out-Null
try {
    $env:INCLUDE = $tools.Include
    $env:LIB = $tools.Lib
    & $tools.Compiler /nologo /std:c++17 /EHsc /MD /O2 /W4 /DWIN32 /D_WINDOWS "/I$root/source" "$PSScriptRoot/vsync_clock.cpp" "/Fo$output/vsync_clock.obj" "/Fe$output/vsync_clock.exe"
    if ($LASTEXITCODE) { throw "Vsync clock test compilation failed ($LASTEXITCODE)" }
    & "$output/vsync_clock.exe"
    if ($LASTEXITCODE) { throw "Vsync clock test failed ($LASTEXITCODE)" }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
}
