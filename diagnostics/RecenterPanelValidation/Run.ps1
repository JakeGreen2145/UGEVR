param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ArchiveSha256,
    [Parameter(Mandatory)][ValidateSet('off','recenter','close','loss','epoch')][string]$Scenario
)
$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path -LiteralPath $Project).ProviderPath
$Archive = (Resolve-Path -LiteralPath $Archive).ProviderPath
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
. "$PSScriptRoot\SimulatorPreflight.ps1"
foreach ($name in @('UGEVR_SESSION_ID','UGEVR_SESSION_DIRECTORY')) {
    if ([Environment]::GetEnvironmentVariable($name)) { throw "Run from a shell without $name" }
}
$overrides = @{ Paths=$env:VR_PATHREG_OVERRIDE; Config=$env:VR_CONFIG_PATH
                Logs=$env:VR_LOG_PATH; Runtime=$env:VR_OVERRIDE }
$isolated = Get-PanelSimulatorConfig $repo $overrides
$attempt = Join-Path $Project ("attempt-$Scenario-"+[Guid]::NewGuid().ToString('N'))
Write-Output $attempt
& python -B "$PSScriptRoot\stage.py" $Project $Archive $ArchiveSha256 $attempt $Scenario
if ($LASTEXITCODE -ne 0) { throw 'Fixture or trusted distribution staging failed.' }
Confirm-PanelSimulator $repo $isolated $attempt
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
