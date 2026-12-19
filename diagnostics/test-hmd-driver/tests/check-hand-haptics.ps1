param([string]$CompilerRoot,[string]$SdkRoot,[string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tools = & "$root/../../scripts/Resolve-BuildTools.ps1" -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$oldInclude=$env:INCLUDE
$oldLib=$env:LIB
$output = Join-Path $PSScriptRoot 'bin'
$resources = Join-Path $root 'driver/resources/input'
function Read-HandResource([string]$name) {
    Get-Content -Raw -LiteralPath "$resources/$name.json" | ConvertFrom-Json
}
$profile = Read-HandResource 'unityvrtest_profile'
$profile.legacy_binding = '{unityvrtest}/input/haptic_legacy.json'
$profile.input_source | Add-Member NoteProperty '/output/haptic' ([ordered]@{type='vibration';order=5})
$legacy = Read-HandResource 'legacy'
$legacy.bindings.'/actions/legacy' | Add-Member NoteProperty 'haptics' @(
    foreach ($hand in 'left','right') {
        [ordered]@{output="/actions/legacy/out/${hand}_haptic";path="/user/hand/$hand/output/haptic"}
    }
)
foreach ($pair in @(@('haptic_profile',$profile),@('haptic_legacy',$legacy))) {
    $actual = Read-HandResource $pair[0]
    if (($actual | ConvertTo-Json -Depth 20 -Compress) -cne ($pair[1] | ConvertTo-Json -Depth 20 -Compress)) {
        throw "Unexpected hand mapping or input drift in $($pair[0])"
    }
}
New-Item -ItemType Directory -Force -Path $output | Out-Null
try {
    $env:INCLUDE=$tools.Include
    $env:LIB=$tools.Lib
    & $tools.Compiler /nologo /std:c++17 /EHsc /W4 /DWIN32 "/I$root/vendor" "/I$root/source" "$PSScriptRoot/hand_haptics.cpp" "/Fo$output/hand_haptics.obj" "/Fe$output/hand_haptics.exe"
    if ($LASTEXITCODE) { throw 'Offline fixture compilation failed' }
    $trace = & "$output/hand_haptics.exe"
    if ($LASTEXITCODE) { throw 'Offline fixture failed' }
    $trace | python "$PSScriptRoot/check_hand_trace.py"
    if ($LASTEXITCODE) { throw 'Haptic trace verification failed' }
} finally {
    $env:INCLUDE=$oldInclude
    $env:LIB=$oldLib
}
