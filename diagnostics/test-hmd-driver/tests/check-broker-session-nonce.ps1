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
    & $tools.Compiler /nologo /std:c++17 /EHsc /MD /O2 /W4 /WX /DWIN32 /D_WINDOWS "/I$root/source" "$PSScriptRoot/broker_session_nonce.cpp" "/Fo$output/broker_session_nonce.obj" "/Fe$output/broker_session_nonce.exe"
    if ($LASTEXITCODE) { throw "Broker session nonce test compilation failed ($LASTEXITCODE)" }
    & "$output/broker_session_nonce.exe"
    if ($LASTEXITCODE) { throw "Broker session nonce test failed ($LASTEXITCODE)" }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
}
