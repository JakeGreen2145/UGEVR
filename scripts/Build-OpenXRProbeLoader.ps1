param([Parameter(Mandatory)][string]$OutputDirectory, [string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion,
    [switch]$MatchedDepth, [switch]$ActionClient, [switch]$ScaledDepth, [switch]$OfflineForwardDepth)
if ($OfflineForwardDepth -and !$ScaledDepth) { throw 'Forward calibration requires the offline scaled depth contract.' }
if ($ScaledDepth -and !$MatchedDepth) { throw 'Scaled depth requires the matched depth loader.' }
if ($MatchedDepth -and $ActionClient) { throw 'Choose one scripted probe mode.' }
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh probe loader directory.' }
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') -CompilerRoot $CompilerRoot -SdkRoot $SdkRoot -SdkVersion $SdkVersion
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'tests\native\OpenXRProbeLoader.cpp'
$output = New-Item -ItemType Directory -Path $OutputDirectory
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $output.FullName
try {
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $defines = @()
    if ($MatchedDepth) { $defines += '/DUGEVR_DEPTH_PROBE' }
    if ($ScaledDepth) { $defines += '/DUGEVR_SCALED_DEPTH_PROBE' }
    if ($OfflineForwardDepth) { $defines += '/DUGEVR_OFFLINE_FORWARD_DEPTH' }
    if ($ActionClient) { $defines += '/DUGEVR_ACTION_PROBE' }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MT /LD /Feopenxr_loader.dll @defines $source /link /Brepro /NOIMPLIB
    if ($LASTEXITCODE) { throw 'Probe loader compilation failed.' }
    Remove-Item -LiteralPath .\OpenXRProbeLoader.obj, .\openxr_loader.exp
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    $exports = & $dumpbin /nologo /exports openxr_loader.dll
    if ($LASTEXITCODE) { throw 'Cannot inspect probe loader exports.' }
    foreach ($name in 'ProbeBind','ProbeRead','xrGetInstanceProcAddr','xrDestroyInstance') {
        if (!($exports -match ("\s" + $name + "\s*$"))) { throw "Missing loader export $name" }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
}
