$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$exe = Join-Path $env:TEMP ("V5Camera-" + [guid]::NewGuid() + '.exe')
Push-Location $repo
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror /nowarn:0649 /out:$exe `
        src\UnityValue.cs src\V5StereoCamera.cs src\OpenXRD3D11Handoff.cs src\OpenXRStereo.cs src\TrackingMath.cs `
        src\CameraOffset.cs src\EyeProjection.cs tests\OpenXRBuiltInSurface.cs "$PSScriptRoot\OwnerChecks.cs"
    if ($LASTEXITCODE) { throw 'Owner compilation failed' }
    & $exe
    if ($LASTEXITCODE) { throw 'Owner checks failed' }
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
