param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][ValidateSet('off','recenter','close','loss','epoch')][string]$Scenario
)
$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path -LiteralPath $Project).ProviderPath
$Payload = (Resolve-Path -LiteralPath $Payload).ProviderPath
$player = Join-Path $Project 'Player'
$hostDll = Join-Path $Project 'PanelValidationHost.dll'
$attempt = Join-Path $Project ("attempt-$Scenario-"+[Guid]::NewGuid().ToString('N'))
$required = @(
    "$player\PanelValidation.exe", "$player\PanelValidation_Data\Managed\Assembly-CSharp.dll", $hostDll,
    "$Payload\winhttp.dll", "$Payload\openvr_api.dll", "$Payload\UnityVRRenderBridge.dll",
    "$Payload\BepInEx\plugins\UnityVRInjector\UnityVRInjector.dll"
)
foreach ($file in $required) { if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" } }
foreach ($name in @('UGEVR_SESSION_ID','UGEVR_SESSION_DIRECTORY')) {
    if ([Environment]::GetEnvironmentVariable($name)) { throw "Run from a shell without $name" }
}
New-Item -ItemType Directory -Path $attempt | Out-Null
Write-Output $attempt
Get-ChildItem -LiteralPath $player | Copy-Item -Destination $attempt -Recurse
Get-ChildItem -LiteralPath $Payload -Force | Copy-Item -Destination $attempt -Recurse
Copy-Item -LiteralPath $hostDll -Destination "$attempt\BepInEx\plugins"
$allow = if ($Scenario -eq 'off') { 'false' } else { 'true' }
@"
[Extensions]
EnableControlledRecenterPanel = $allow
[Diagnostics]
CaptureImages = true
"@ | Set-Content -Encoding ASCII "$attempt\BepInEx\config\dev.codex.unityvrinjector.cfg"
Get-FileHash -LiteralPath $required | Select-Object Path,Hash |
    ConvertTo-Json | Set-Content -Encoding UTF8 "$attempt\hashes.json"
$previous = $env:UGEVR_PANEL_VALIDATION
$elapsed = [Diagnostics.Stopwatch]::StartNew()
try {
    $env:UGEVR_PANEL_VALIDATION = $Scenario
    $process = Start-Process -FilePath "$attempt\PanelValidation.exe" -WorkingDirectory $attempt -PassThru -ArgumentList @(
        '-force-d3d11','-screen-fullscreen','0','-screen-width','640','-screen-height','480',
        '-logFile',('"' + "$attempt\player.log" + '"'))
    $timedOut = !$process.WaitForExit(65000)
    if ($timedOut) {
        $process.Kill()
        if (!$process.WaitForExit(5000)) { throw "Owned player PID $($process.Id) did not exit" }
    }
    @{scenario=$Scenario;exit=$process.ExitCode;timedOut=$timedOut;elapsedMs=$elapsed.ElapsedMilliseconds;pid=$process.Id} |
        ConvertTo-Json | Set-Content -Encoding ASCII "$attempt\exit.json"
} finally {
    $env:UGEVR_PANEL_VALIDATION = $previous
}
& python -B "$PSScriptRoot\verify.py" $attempt $Scenario
if ($LASTEXITCODE -ne 0) { throw "Validation failed. Preserve $attempt" }
