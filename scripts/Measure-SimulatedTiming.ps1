param(
    [Parameter(Mandatory)][string]$SessionDirectory,
    [Parameter(Mandatory)][ValidateSet('camp','platform','continue','walk')][string]$Checkpoint,
    [string]$EyeTimingLog
)
# Sample separately from pose changes and stereo dump requests. VRProbe is
# still an observer, so these numbers do not represent uninstrumented play.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$probe = Join-Path $repo 'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$config = Get-Item -LiteralPath $env:VR_CONFIG_PATH
if ($config.Name -ne 'config' -or $config.Parent.Parent.FullName -ne (Join-Path $repo 'evidence') -or
    !(Get-Content -LiteralPath (Join-Path $config.FullName 'steamvr.vrsettings') -Raw | ConvertFrom-Json).driver_unityvrtest.enable) {
    throw 'Expected an isolated diagnostic headset.'
}
$session = Get-Content -LiteralPath (Join-Path $SessionDirectory 'session.yaml') -Raw
if ($session -notmatch '(?m)^state: "active"\s*$' -or $session -notmatch '(?m)^process_id: "(\d+)"\s*$') {
    throw 'Expected an active session.'
}
$game = Get-Process -Id $Matches[1]
if ($session -notmatch '(?m)^process_start_utc_ticks: "(\d+)"\s*$' -or
    $game.StartTime.ToUniversalTime().Ticks -ne [long]$Matches[1]) { throw 'Game process changed.' }
$expectedGame = if ($Checkpoint -in 'continue','walk') { 'Firewatch' } else { 'OuterWilds' }
if ($game.ProcessName -ne $expectedGame) { throw "Expected $expectedGame for $Checkpoint" }
$output = Join-Path $SessionDirectory "timing-$Checkpoint.json"
if (Test-Path -LiteralPath $output) { throw 'Existing timing samples.' }
if ($EyeTimingLog) {
    $eyeOutput = Join-Path $SessionDirectory "eye-timing-$Checkpoint.txt"
    if (Test-Path -LiteralPath $eyeOutput) { throw 'Existing GPU samples.' }
    $eyeCount = @(Select-String -LiteralPath $EyeTimingLog -SimpleMatch 'EYE_GPU generation=').Count
}
$captures = Join-Path $SessionDirectory 'UnityVR-evidence'
function Get-CaptureCount {
    if (!(Test-Path -LiteralPath $captures)) { return 0 }
    return @(Get-ChildItem -LiteralPath $captures -Filter 'capture-*.json').Count
}
$prior = Get-CaptureCount
$samples = @(& $probe --timing-window)
if ($LASTEXITCODE -ne 0 -or $samples.Count -ne 15) { throw 'Incomplete timing window.' }
if ($EyeTimingLog) {
    # The first result may have been queued before the window opened.
    $eyeSamples = @(Select-String -LiteralPath $EyeTimingLog -SimpleMatch 'EYE_GPU generation=' |
        Select-Object -Skip ($eyeCount + 1) -ExpandProperty Line)
    if (!$eyeSamples.Count) { throw 'No eye GPU samples. Check Diagnostics.MeasureEyeGpuTime and the log path.' }
}
$i = 0
foreach ($raw in $samples) {
    $i++
    $sample = $raw | ConvertFrom-Json
    if (!$sample.timingHistory -or $game.HasExited -or !$sample.valid -or !$sample.timingValid -or
        $sample.serial -ne 'unityvr-diagnostic-simulated-hmd-001' -or
        $sample.focusProcess -ne $game.Id -or $sample.lastRenderer -ne $game.Id) {
        throw "Unexpected receiver or unavailable timing at sample $i"
    }
}
if ((Get-CaptureCount) -ne $prior) {
    throw 'Capture activity during measurement.'
}
Set-Content -LiteralPath $output -Encoding utf8 -Value ('[' + ($samples -join ',') + ']')
if ($EyeTimingLog) { Set-Content -LiteralPath $eyeOutput -Encoding ascii -Value $eyeSamples }
Write-Output "Recorded 15 compositor samples at $Checkpoint"
