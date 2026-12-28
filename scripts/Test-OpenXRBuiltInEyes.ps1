$ErrorActionPreference = 'Stop'
$exe = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRBuiltInEyes-" + [guid]::NewGuid() + ".exe")
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /define:UGEVR_V5_MONO /out:$exe `
        src\DynamicEyeTargets.cs src\EyeTargetSize.cs src\V5StereoCamera.cs src\CameraCurrentScope.cs `
        src\OpenXRStartup.cs src\UnityValue.cs src\StereoFrameExecutor.cs src\OpenXRPredictedCamera.cs src\OpenXRBuiltInEyes.cs src\OpenXRD3D11Scheduler.cs src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs `
        src\CameraOffset.cs src\TrackingMath.cs src\EyeProjection.cs src\EngineCallbacks.cs src\CameraLifetime.cs src\RenderActivity.cs `
        tests\OpenXRBuiltInSurface.cs tests\OpenXRBuiltInEyesContract.cs
    if ($LASTEXITCODE) { throw 'Eye producer compilation failed.' }
    & $exe destroy-failure
    if ($LASTEXITCODE) { throw 'Failed destruction released exclusive ownership.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Eye producer checks failed.' }
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
