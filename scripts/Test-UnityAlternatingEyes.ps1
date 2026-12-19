param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe',
    [switch]$RunPlayer,
    [string]$ReviewedHead
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$source = Join-Path $repo 'diagnostics\UnityAlternatingEyes'
$Editor = (Resolve-Path -LiteralPath $Editor).ProviderPath
$managed = Join-Path (Split-Path $Editor -Parent) 'Data\Managed'
$run = 'unity-alternating-' + [guid]::NewGuid().ToString('N')
$files = @('AlternatingEyeSpectator','StereoCaptureHistory','StereoOptics','TrackingMath',
    'CameraOffset','CameraLifetime','RenderActivity','EyeCameraProjection','EyeProjection',
    'CameraFieldOfViewScope','OverlayPanelGeometry') | ForEach-Object { "$repo\src\$_.cs" }
$files = @($files) + @("$repo\vendor\openvr_api.cs","$source\AlternatingEyesProbe.cs")
$builder = "$source\BuildAlternatingEyes.cs"
$refs = @("$managed\UnityEditor.dll","$managed\UnityEngine\UnityEngine.CoreModule.dll",
    "$managed\UnityEngine\UnityEngine.PhysicsModule.dll","$managed\UnityEngine\UnityEngine.dll") |
    ForEach-Object { "/reference:$_" }
$out = Join-Path ([IO.Path]::GetTempPath()) "$run.dll"
try {
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /unsafe /warnaserror "/out:$out" @refs @files $builder
    if ($LASTEXITCODE) { throw 'Reference compilation failed' }
} finally {
    if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out }
}
& dotnet run --project "$repo\tests\AlternatingEyes" -c Release
if ($LASTEXITCODE) { throw 'Offline capture checks failed' }
& python -B "$source\verify.py" --self-test
if ($LASTEXITCODE) { throw 'Evidence verifier checks failed' }
if (!$RunPlayer) { return }

$head = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -or $ReviewedHead -cne $head -or (git -C $repo status --porcelain --untracked-files=all)) {
    throw 'An exact reviewed head and clean checkout are required for validation'
}
if (Get-Process Unity,AlternatingEyesProbe,Firewatch,OuterWilds,vrserver,vrmonitor -ErrorAction SilentlyContinue) {
    throw 'Runtime busy'
}
$project = Join-Path $repo "build\$run"
$logs = Join-Path $repo "evidence\$run"
New-Item -ItemType Directory -Path $logs,$project | Out-Null
Write-Output $logs

function Invoke-OwnedProcess($file, $options, $log, $seconds) {
    $p = Start-Process -FilePath $file -WorkingDirectory $project -WindowStyle Hidden -PassThru -ArgumentList (
        $options + @('-logFile', ('"' + $log + '"')))
    if (!$p.WaitForExit($seconds * 1000)) {
        $p.Kill()
        if (!$p.WaitForExit(5000)) { throw "Timed out and could not retire process. See $log" }
        throw "Timed out. See $log"
    }
    if ($p.ExitCode -ne 0) { throw "Process exited $($p.ExitCode). See $log" }
}
$assets = Join-Path $project 'Assets'
New-Item -ItemType Directory -Path "$assets\Editor","$project\Packages","$project\ProjectSettings" | Out-Null
'{"dependencies":{"com.unity.modules.physics":"1.0.0"}}' | Set-Content -Encoding ASCII "$project\Packages\manifest.json"
'm_EditorVersion: 2019.4.31f1' | Set-Content -Encoding ASCII "$project\ProjectSettings\ProjectVersion.txt"
Copy-Item -LiteralPath $files -Destination $assets
Copy-Item -LiteralPath $builder -Destination "$assets\Editor"
Invoke-OwnedProcess $Editor @('-batchmode','-force-d3d11','-quit','-projectPath',('"' + $project + '"'),
    '-executeMethod','BuildAlternatingEyes.Build') "$logs\editor.log" 240
$exe = "$project\Player\AlternatingEyesProbe.exe"
$assembly = "$project\Player\AlternatingEyesProbe_Data\Managed\Assembly-CSharp.dll"
Get-FileHash -LiteralPath (@((Get-ChildItem $assets -Recurse -Filter '*.cs').FullName) + @("$assets\Probe.unity","$assets\AlternatingMarker.mat",$exe,$assembly)) |
    Select-Object Path,Hash | ConvertTo-Json | Set-Content -Encoding UTF8 "$logs\hashes.json"
$head | Set-Content -Encoding ASCII "$logs\head.txt"
$display = @('-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480')
foreach ($mode in @('baseline','opt-in')) {
    $output = Join-Path $logs $mode
    New-Item -ItemType Directory $output | Out-Null
    $options = $display
    if ($mode -eq 'opt-in') { $options += '-ugevr-alternating-eyes' }
    Invoke-OwnedProcess $exe $options "$output\player.log" 60
}
& python -B "$source\verify.py" $logs
if ($LASTEXITCODE) { throw "Capture verification failed. See $logs" }
if ((Resolve-Path -LiteralPath $project).ProviderPath -eq $project -and
    (Split-Path $project -Parent) -eq (Join-Path $repo 'build')) {
    Remove-Item -LiteralPath $project -Recurse -Force
}
