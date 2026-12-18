param(
    [Parameter(Mandatory=$true)][string]$SessionDirectory,
    [ValidateRange(-1,1)][double]$LeftX=0, [ValidateRange(-1,1)][double]$LeftY=0,
    [ValidateRange(-1,1)][double]$RightX=0, [ValidateRange(-1,1)][double]$RightY=0,
    [ValidateRange(0,1)][double]$Trigger=0, [switch]$A, [switch]$B,
    [ValidateRange(1,2000)][int]$Milliseconds=500,
    [ValidateRange(0,1)][double]$LeftTrigger=0, [switch]$LeftA
)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$probe=Join-Path $repo 'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$config=(Get-Item -LiteralPath $env:VR_CONFIG_PATH).FullName
if ((Split-Path $config -Leaf) -ne 'config' -or (Split-Path (Split-Path $config -Parent) -Parent) -ne (Join-Path $repo 'evidence') -or
    !(Get-Content -LiteralPath (Join-Path $config 'steamvr.vrsettings') -Raw | ConvertFrom-Json).driver_unityvrtest.simulateHands) {
    throw 'Use the shell configured by Use-IsolatedTestHeadset.ps1 -SimulateHands.'
}
$session=Get-Content -LiteralPath (Join-Path $SessionDirectory 'session.yaml') -Raw
function Read-LaunchNumber([string]$Key) {
    if ($session -notmatch "(?m)^$Key\x3a `"([0-9]+)`"\s*$") { throw "Missing $Key" }
    return [long]$Matches[1]
}
if ($session -notmatch '(?m)^state: "active"\s*$') { throw 'Expected an active injector session.' }
$game=Get-Process -Id (Read-LaunchNumber 'process_id')
if ($game.StartTime.ToUniversalTime().Ticks -ne (Read-LaunchNumber 'process_start_utc_ticks')) { throw 'Game process changed.' }
if (!('UgevrDiagnosticClock' -as [type])) {
    Add-Type 'public static class UgevrDiagnosticClock { [System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern ulong GetTickCount64(); }'
}
$runtime=& $probe | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$runtime.valid -or $runtime.serial -ne 'unityvr-diagnostic-simulated-hmd-001' -or
    $runtime.focusProcess -ne $game.Id -or $runtime.lastRenderer -ne $game.Id) { throw 'Expected simulated HMD and focused session renderer.' }
$hands=& $probe --controllers --expected-scene-pid $game.Id | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or !$hands.inputAvailable -or $hands.controllers.Count -ne 2 -or $game.HasExited) { throw 'Controller pair unavailable.' }
foreach ($side in 'left','right') {
    $match=@($hands.controllers | Where-Object { $_.role -eq "${side}Hand" -and $_.serial.value -eq "unityvr-diagnostic-$side" -and $_.poseValid -and $_.stateAvailable })
    if ($match.Count -ne 1) { throw "Missing diagnostic $side controller." }
}
$values=@($LeftX,$LeftY,$RightX,$RightY,$Trigger) | ForEach-Object { $_.ToString('R',[Globalization.CultureInfo]::InvariantCulture) }
$path=Join-Path $config 'hands.txt'
$line="$([UgevrDiagnosticClock]::GetTickCount64()) $Milliseconds $($values -join ' ') $([int]$A.IsPresent) $([int]$B.IsPresent) $($LeftTrigger.ToString('R',[Globalization.CultureInfo]::InvariantCulture))"
if ($LeftA) { $line += " 1" }
[IO.File]::WriteAllText($path,$line,[Text.Encoding]::ASCII)
