param([Parameter(Mandatory)]$Tools, [Parameter(Mandatory)][string]$OutputDirectory, [switch]$IncludePoseSdk, [switch]$IncludeActions)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh native host build directory.' }
$output = New-Item -ItemType Directory -Path $OutputDirectory
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
Push-Location $output.FullName
try {
    # WRL's ComPtr is in the Windows SDK's sibling winrt directory.
    $um = $tools.Include.Split(';') | Where-Object { (Split-Path $_ -Leaf) -eq 'um' }
    $env:INCLUDE = $tools.Include + ';' + (Join-Path (Split-Path $um -Parent) 'winrt')
    $env:LIB = $tools.Lib
    $sources = 'OpenXRD3D11Transfer', 'OpenXRFrame', 'OpenXRD3D11SpaceWarp', 'OpenXrDepthSpaceWarpHandoff', 'OpenXRD3D11Frame', 'OpenXRD3D11Session',
        'OpenXRD3D11Instance', 'OpenXRD3D11Handoff', 'OpenXRD3D11Host', 'D3D11HiddenAreaDepth', 'D3D11SpatialUpscaler' |
        ForEach-Object { Join-Path $repo "src\$_.cpp" }
    $pose = @()
    if ($IncludeActions) {
        $sources = @('/DUGEVR_OPENXR_ACTIONS') + $sources
        $sources += & "$PSScriptRoot\Get-OpenXRInputSources.ps1" -NativeInput
    } else {
        $sources += "$repo\src\OpenXREyeGaze.cpp"
    }
    if ($IncludePoseSdk) {
        # Preserve the publisher's exception guard across callbacks with C linkage.
        & $tools.Compiler /nologo /EHs /std:c++17 /W4 /WX /O2 /MD /c "/I$repo\sdk\include" "/I$repo\sdk\host" `
            "$repo\sdk\host\PosePublisher.cpp" "$repo\src\OpenVrPoseHost.cpp"
        if ($LASTEXITCODE) { throw 'OpenXR pose SDK compilation failed.' }
        $pose = 'PosePublisher.obj','OpenVrPoseHost.obj'
    }
    & $tools.Compiler /nologo /EHsc /std:c++17 /W4 /WX /O2 /MD /LD /FeUGEVR.OpenXR.dll d3d11.lib @sources @pose /link /Brepro
    if ($LASTEXITCODE -ne 0) { throw 'Production host compilation failed.' }
    # Verify the production ABI without loading code or contacting a runtime.
    $dumpbin = Join-Path (Split-Path $tools.Compiler -Parent) 'dumpbin.exe'
    $exports = & $dumpbin /nologo /exports UGEVR.OpenXR.dll
    if ($LASTEXITCODE) { throw 'Cannot inspect native host exports.' }
    foreach ($name in 'UgevrReadHiddenAreaMesh','UgevrGetHiddenAreaRenderEventFunc','UgevrPrepareHiddenAreaD3D11',
        'UgevrSpatialUpscalerAvailable','UgevrGetSpatialUpscalerEventFunc','UgevrStageSpatialUpscaleD3D11','UgevrGetSpatialUpscalerStatus') {
        if (!($exports -match ("\s" + $name + "\s*$"))) { throw "Missing host export $name" }
    }
    foreach ($name in 'EnableActions','EnableBoundActions','ReadActions','EnableMotion','Haptic') {
        if ([bool]($exports -match ("\sUgevrXr11" + $name + "\s*$")) -ne [bool]$IncludeActions) {
            throw "Unexpected action export status UgevrXr11$name"
        }
    }
    foreach ($name in 'Event','Create','Tick','Take','Queue','QueueLinearRGBA8','QueueSubRect','QueueWithDepth','QueueWithSrpDepth','Stop','Read','Release',
        'CreateWithSpaceWarp','SpaceWarpEvent','SpaceWarpState','QueueWithSpaceWarp','QueueWithSrpSpaceWarp') {
        if (!($exports -match ("\sUgevrXr11" + $name + "\s*$"))) { throw "Missing host export UgevrXr11$name" }
    }
    foreach ($name in 'UgevrXr11EnableEyeGaze','UgevrOpenXrGazeAvailable','UgevrReadOpenXrGaze') {
        if (!($exports -match ("\s" + $name + "\s*$"))) { throw "Missing gaze export $name" }
    }
    foreach ($name in 'CreatePosePublisher','PublishTrackingHead','DestroyPosePublisher') {
        if ([bool]($exports -match "\s$name\s*$") -ne [bool]$IncludePoseSdk) { throw "Unexpected export set for $name" }
    }
    $imports = & $dumpbin /nologo /imports UGEVR.OpenXR.dll
    if ($LASTEXITCODE -or $imports -match 'openvr_api|UnityVRRenderBridge') { throw 'OpenXR host import check failed.' }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    Pop-Location
}
