param([string]$Payload,
    [string]$UnityManaged='C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Data\Managed\UnityEngine')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").ProviderPath
$out = Join-Path $repo ('build\xr-pose-' + [guid]::NewGuid().ToString('N'))
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
Push-Location $repo
try {
    if ($Payload) {
        New-Item -ItemType Directory $out | Out-Null
        Copy-Item -LiteralPath "$Payload\UGEVR.OpenXR.dll" -Destination $out
        & "$repo\diagnostics\UnityOpenXR\BuildPoseObserver.ps1" -Payload $Payload -OutputDirectory "$out\observer" -UnityManaged $UnityManaged
    } else {
        $tools = & "$repo\scripts\Resolve-BuildTools.ps1"
        & "$repo\scripts\Build-OpenXRD3D11Host.ps1" -Tools $tools -OutputDirectory $out -IncludePoseSdk
    }
    # Only the path is needed for the synthetic scheduler. Loading it would fail.
    $loader = "$out\openxr_loader.dll"
    New-Item -ItemType File $loader | Out-Null
    & dotnet build sdk/managed/UGEVR.Pose.csproj -c Release -f net35 -p:Platform=AnyCPU -v:q
    if ($LASTEXITCODE) { throw 'SDK build failed' }
    Copy-Item sdk/managed/bin/Release/net35/UGEVR.Pose.dll $out
    & $csc /nologo /warnaserror /target:library /platform:x64 "/out:$out\Owner.dll" `
        src\RuntimePacing.cs src\DesktopRenderSuppression.cs src\UnityPipelineAccess.cs src\Injector.OpenXR.cs src\Injector.Pose.cs src\OpenVrPoseHost.cs src\OpenXRStartup.cs `
        src\UnityValue.cs src\OpenXRBuiltInEyes.cs src\OpenXRD3D11Scheduler.cs src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs `
        src\CameraOffset.cs src\TrackingMath.cs src\EyeProjection.cs src\EngineCallbacks.cs src\CameraLifetime.cs `
        src\RenderActivity.cs tests\OpenXRBuiltInSurface.cs tests\OpenXRInjectorRecoveryContract.cs "$PSScriptRoot\Owner.cs"
    if ($LASTEXITCODE) { throw 'Owner build failed' }
    & $csc /nologo /warnaserror /platform:x64 "/reference:$out\UGEVR.Pose.dll" "/reference:$out\Owner.dll" `
        "/out:$out\Client.exe" sdk\examples\OpenVrPoseRegistration.cs "$PSScriptRoot\Client.cs"
    if ($LASTEXITCODE) { throw 'Consumer build failed' }
    foreach ($mode in 'off','early','eye','interrupt','timeout','disable','failure','replacement') {
        & "$out\Client.exe" $mode -ugevrOpenXR $loader
        if ($LASTEXITCODE) { throw "Failed $mode" }
        Write-Output "OpenXR pose SDK passed $mode"
    }
    & "$PSScriptRoot\Replay.ps1" "$out\sample.log"
} finally {
    Pop-Location
    if ((Test-Path -LiteralPath $out) -and (Resolve-Path -LiteralPath $out).ProviderPath -eq $out -and
        (Split-Path $out -Parent) -eq "$repo\build") { Remove-Item -LiteralPath $out -Recurse -Force }
}
