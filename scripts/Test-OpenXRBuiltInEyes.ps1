$ErrorActionPreference = 'Stop'
$exe = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRBuiltInEyes-" + [guid]::NewGuid() + ".exe")
$v5Exe = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRBuiltInEyesV5-" + [guid]::NewGuid() + ".exe")
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $baseSources = @(
        'src\DynamicEyeTargets.cs', 'src\EyeTargetSize.cs', 'src\RenderTargetScope.cs',
        'src\OpenXRStartup.cs', 'src\UnityValue.cs', 'src\StereoFrameExecutor.cs', 'src\OpenXRPredictedCamera.cs', 'src\OpenXRBuiltInEyes.cs', 'src\OpenXRD3D11Scheduler.cs', 'src\OpenXRD3D11Handoff.cs', 'src\OpenXRStereo.cs',
        'src\CameraOffset.cs', 'src\TrackingMath.cs', 'src\EyeProjection.cs', 'src\EngineCallbacks.cs', 'src\CameraLifetime.cs', 'src\RenderActivity.cs',
        'tests\OpenXRBuiltInSurface.cs', 'tests\OpenXRBuiltInEyesContract.cs'
    )
    $v5Sources = @('src\ExistingXr.cs', 'src\V5MonoOptions.cs', 'src\V5StereoCamera.cs', 'src\CameraCurrentScope.cs') + $baseSources
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /out:$exe @baseSources
    if ($LASTEXITCODE) { throw 'Eye producer compilation failed.' }
    & $exe destroy-failure
    if ($LASTEXITCODE) { throw 'Failed destruction released exclusive ownership.' }
    & $exe
    if ($LASTEXITCODE) { throw 'Eye producer checks failed.' }

    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /define:UGEVR_V5_MONO /out:$v5Exe @v5Sources
    if ($LASTEXITCODE) { throw 'V5 eye producer compilation failed.' }
    & $v5Exe
    if ($LASTEXITCODE) { throw 'V5 eye producer checks failed.' }

    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /optimize+ `
        /unsafe /define:NET35,UGEVR_OPENXR_DEPTH,UGEVR_SRP_WARP_CONTRACT,UGEVR_MONO_D3D12 /out:$exe @baseSources `
        src\UnityD3D12Eyes.cs src\UnityD3D12Mono.cs src\UnityD3D12Scheduler.cs src\UnityD3D12OpenXR.cs `
        src\UnityD3D12OpenVROwner.cs tests\UnityD3D12EyesContract.cs `
        src\OpenXRD3D11Depth.cs src\OpenXRSpaceWarp.cs
    if ($LASTEXITCODE) { throw 'SRP SpaceWarp compilation failed.' }
    & $exe srp-warp
    if ($LASTEXITCODE) { throw 'SRP SpaceWarp eye checks failed.' }
} finally {
    Pop-Location
    foreach ($f in $exe, $v5Exe) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f } }
}
