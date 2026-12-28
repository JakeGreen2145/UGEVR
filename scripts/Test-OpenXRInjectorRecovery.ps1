$ErrorActionPreference = 'Stop'
$dir = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRRecovery-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $dir | Out-Null
$exe = Join-Path $dir 'Recovery.exe'
$loader = Join-Path $dir 'openxr_loader.dll'
$hostDll = Join-Path $dir 'UGEVR.OpenXR.dll'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    New-Item -ItemType File -Path $loader,$hostDll | Out-Null
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /platform:x64 /out:$exe `
        src\DynamicEyeTargets.cs src\EyeTargetSize.cs src\RenderTargetScope.cs src\Injector.Performance.cs `
        src\ResolvedSession.Admission.cs src\RuntimePacing.cs src\DesktopRenderSuppression.cs src\UnityPipelineAccess.cs src\Injector.FrameServices.cs src\Injector.OpenXR.cs src\Injector.Pose.cs src\OpenVrPoseHost.cs src\OpenXRStartup.cs src\UnityValue.cs src\StereoFrameExecutor.cs src\OpenXRPredictedCamera.cs src\OpenXRBuiltInEyes.cs src\OpenXRD3D11Scheduler.cs `
        src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs src\CameraOffset.cs src\TrackingMath.cs src\EyeProjection.cs `
        src\EngineCallbacks.cs src\CameraLifetime.cs src\RenderActivity.cs tests\OpenXRBuiltInSurface.cs `
        tests\OpenXRInjectorRecoveryContract.cs
    if ($LASTEXITCODE) { throw 'Recovery contract compilation failed.' }
    foreach ($case in 'submission','select','nested-stop','retry-stop','desktop','resize','dynamic','opt-out','explicit','owner','scheduler','late-stop','late-protocol','camera',
        'loss','frame','pending','changed','protocol','events','device','instance','exit','none','disable','stop',
        'conflict','escalate','release','timeout','color','space','session','destroy','missing','allocation') {
        & $exe $case -ugevrOpenXR $loader
        if ($LASTEXITCODE) { throw "Recovery check failed for $case" }
    }
    Write-Output 'OpenXR standalone injector recovery checks passed'
} finally {
    Pop-Location
    foreach ($path in $exe,$loader,$hostDll,$dir) {
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
}
