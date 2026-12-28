$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$exe = Join-Path ([IO.Path]::GetTempPath()) ("OpenXRStereo-" + [guid]::NewGuid() + ".exe")
Push-Location $repo
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /out:$exe `
        /reference:System.Web.Extensions.dll src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs src\OpenXRSpaceWarp.cs `
        src\CameraOffset.cs src\TrackingMath.cs src\EyeProjection.cs tests\OpenXRStereoContract.cs
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR stereo compilation failed.' }
    & $exe tests\fixtures\headset-profiles-v1.json
    if ($LASTEXITCODE -ne 0) { throw 'OpenXR stereo checks failed.' }
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
