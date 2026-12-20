param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$tools = & (Join-Path $PSScriptRoot 'Resolve-BuildTools.ps1') @PSBoundParameters
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$hostDir = Join-Path $root.FullName 'host'
$loaderDir = Join-Path $root.FullName 'probe'
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
try {
    & (Join-Path $PSScriptRoot 'Build-OpenXRD3D11Host.ps1') -Tools $tools -OutputDirectory $hostDir
    & (Join-Path $PSScriptRoot 'Build-OpenXRProbeLoader.ps1') -OutputDirectory $loaderDir @PSBoundParameters
    $depthDir = Join-Path $root.FullName 'depth'
    & (Join-Path $PSScriptRoot 'Build-OpenXRProbeLoader.ps1') -OutputDirectory $depthDir -MatchedDepth @PSBoundParameters
    $scaledDir = Join-Path $root.FullName 'scaled'
    & (Join-Path $PSScriptRoot 'Build-OpenXRProbeLoader.ps1') -OutputDirectory $scaledDir -MatchedDepth -ScaledDepth @PSBoundParameters
    $forwardDir = Join-Path $root.FullName 'forward'
    & (Join-Path $PSScriptRoot 'Build-OpenXRProbeLoader.ps1') -OutputDirectory $forwardDir -MatchedDepth -ScaledDepth -OfflineForwardDepth @PSBoundParameters
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    Push-Location $hostDir
    try {
        & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /FeProbe.exe d3d11.lib UGEVR.OpenXR.lib `
            (Join-Path $repo 'tests\native\OpenXRProbeContract.cpp')
        if ($LASTEXITCODE) { throw 'Probe contract compilation failed.' }
        $forward = Join-Path $forwardDir 'openxr_loader.dll'
        $recovery = & .\Probe.exe $forward depth-scale-recover (Join-Path $scaledDir 'openxr_loader.dll')
        $recoveryExit = $LASTEXITCODE
        $recovery
        if ($recoveryExit -or $recovery -cnotcontains 'depth-scale-original: valid=8 error=0' -or
            $recovery -cnotcontains 'depth-scale-recover: valid=8 error=0') {
            throw 'Scaled depth owner recovery failed.'
        }
        foreach ($case in 'depth-scale-old-range','depth-scale-old-pixels','depth-scale-bad-clear') {
            & .\Probe.exe $forward $case
            if ($LASTEXITCODE) { throw "Forward depth negative control failed for $case." }
        }
        foreach ($case in 'depth-scale-valid','depth-scale-identity','depth-scale-baked','depth-scale-no-skip') {
            & .\Probe.exe (Join-Path $scaledDir 'openxr_loader.dll') $case
            if ($LASTEXITCODE) { throw "Scaled WARP probe failed for $case." }
        }
        foreach ($case in 'depth-valid','depth-float','depth-refused','depth-swapped','depth-forward','depth-expired') {
            & .\Probe.exe (Join-Path $depthDir 'openxr_loader.dll') $case
            if ($LASTEXITCODE) { throw "WARP probe failed for $case." }
        }
        foreach ($case in 'valid','swapped','blank','duplicate','stale','focus','focus-stop','focus-stale','restart','restart-stop','resize','session-loss',
            'sleep','sleep-stop','sleep-stale','sleep-old-pose',
            'color-28','color-29','color-91','color-87','color-28-gamma','color-29-gamma','color-91-gamma','color-87-gamma',
            'color-29-alpha','color-91-eye','color-29-gamma-eye','color-91-gamma-alpha','local-change','local-overlap') {
            & .\Probe.exe (Join-Path $loaderDir 'openxr_loader.dll') $case
            if ($LASTEXITCODE) { throw "WARP probe failed for $case." }
        }
    } finally { Pop-Location }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    foreach ($dir in $root.GetDirectories()) {
        foreach ($file in $dir.GetFiles()) { Remove-Item -LiteralPath $file.FullName -Force }
        Remove-Item -LiteralPath $dir.FullName
    }
    Remove-Item -LiteralPath $root.FullName
}
