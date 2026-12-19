# Route to the shared controls. An uncertain branch must never try the other stop.
param(
    [Parameter(Mandatory)][hashtable]$Boot,
    [Parameter(Mandatory)][bool]$ClientAttempted,
    [string]$RunDirectory,
    [string]$Headset,
    [string]$Admission,
    $ProfileReadback
)
$ErrorActionPreference='Stop'
if (!$Boot.Key) { throw 'No private boot capability. Preserve any partial startup.' }
if (!$ClientAttempted) {
    return & "$PSScriptRoot/Stop-RefusedTestHeadset.ps1" -Boot $Boot
}
if (!$RunDirectory -or !$Headset -or $Admission -cnotmatch '^[a-f0-9]{64}$') {
    throw 'Missing client admission. Preserve the session.'
}
& "$PSScriptRoot/SmokeDriverInventory.ps1" -Phase BeforeStop -RunDirectory $RunDirectory -Headset $Headset -ExpectedHash $Admission
if (Get-Process -ErrorAction Stop | Where-Object ProcessName -In 'Firewatch','OuterWilds','VRProbe','Unity','PanelValidation') {
    throw 'Active game or probe. Preserve the session.'
}
if ($ProfileReadback) {
    return & "$PSScriptRoot/Stop-OneShotProfileHeadset.ps1" -Boot $Boot -Readback $ProfileReadback
}
& "$PSScriptRoot/Stop-IsolatedTestHeadset.ps1" -ServerTimeoutSeconds 110
