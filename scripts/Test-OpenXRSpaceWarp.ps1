# CPU WARP and scripted dispatch only. No loader, headset or Unity player.
param([string]$CompilerRoot, [string]$SdkRoot, [string]$SdkVersion)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRD3D11Direct `
    -Sources OpenXRD3D11Transfer -Libraries d3d11.lib
& "$PSScriptRoot\Invoke-NativeContract.ps1" -Toolchain $PSBoundParameters -Name OpenXRSpaceWarp `
    -Sources OpenXRFrame,OpenXRD3D11Transfer,OpenXRD3D11Frame,OpenXRD3D11SpaceWarp,OpenXrDepthSpaceWarpHandoff,OpenXRD3D11Session,OpenXRD3D11Instance,OpenXRD3D11Handoff `
    -Libraries d3d11.lib

$exe = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRAdaptiveSpaceWarp-" + [guid]::NewGuid() + ".exe")
$asyncDir = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRAsyncSpaceWarp-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $asyncDir | Out-Null
$asyncExe = Join-Path $asyncDir 'AsyncSpaceWarp.exe'
$asyncLoader = Join-Path $asyncDir 'openxr_loader.dll'
$asyncHostDll = Join-Path $asyncDir 'UGEVR.OpenXR.dll'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /optimize+ `
        /define:NET35,UGEVR_OPENXR_DEPTH,UGEVR_SRP_WARP_CONTRACT,UGEVR_ADAPTIVE_WARP_CONTRACT /out:$exe `
        src\DynamicEyeTargets.cs src\EyeTargetSize.cs src\RenderTargetScope.cs `
        src\OpenXRStartup.cs src\UnityValue.cs src\StereoFrameExecutor.cs src\OpenXRPredictedCamera.cs `
        src\OpenXRBuiltInEyes.cs src\OpenXRD3D11Scheduler.cs src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs `
        src\CameraOffset.cs src\TrackingMath.cs src\EyeProjection.cs src\EngineCallbacks.cs `
        src\CameraLifetime.cs src\RenderActivity.cs src\OpenXRD3D11Depth.cs src\OpenXRSpaceWarp.cs `
        tests\OpenXRBuiltInSurface.cs
    if ($LASTEXITCODE) { throw 'Adaptive SpaceWarp managed contract compilation failed.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Adaptive SpaceWarp managed contract failed.' }

    New-Item -ItemType File -Path $asyncLoader,$asyncHostDll | Out-Null
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /platform:x64 /optimize+ `
        /define:NET35,UGEVR_OPENXR_DEPTH,UGEVR_SRP_WARP_CONTRACT /out:$asyncExe `
        src\DynamicEyeTargets.cs src\EyeTargetSize.cs src\RenderTargetScope.cs src\Injector.Performance.cs `
        src\ResolvedSession.Admission.cs src\RuntimePacing.cs src\DesktopRenderSuppression.cs src\UnityPipelineAccess.cs `
        src\Injector.FrameServices.cs src\Injector.OpenXR.cs src\Injector.Pose.cs src\OpenVrPoseHost.cs `
        src\OpenXRStartup.cs src\UnityValue.cs src\StereoFrameExecutor.cs src\OpenXRPredictedCamera.cs `
        src\OpenXRBuiltInEyes.cs src\OpenXRD3D11Scheduler.cs src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs `
        src\CameraOffset.cs src\TrackingMath.cs src\EyeProjection.cs src\EngineCallbacks.cs `
        src\CameraLifetime.cs src\RenderActivity.cs src\OpenXRD3D11Depth.cs src\OpenXRSpaceWarp.cs `
        src\OpenXRRuntimeDiscovery.cs tests\OpenXRBuiltInSurface.cs tests\OpenXRInjectorRecoveryContract.cs
    if ($LASTEXITCODE) { throw 'Injector async SpaceWarp contract compilation failed.' }
    & $asyncExe async-spacewarp -ugevrOpenXR $asyncLoader
    if ($LASTEXITCODE) { throw 'Injector async SpaceWarp contract failed.' }
} finally {
    Pop-Location
    foreach ($path in $exe,$asyncExe,$asyncLoader,$asyncHostDll,$asyncDir) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
}
