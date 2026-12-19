# Shutdown uses an idle VRProbe. Never call it for an unaudited runtime.
param(
    [Parameter(Mandatory)][string]$RunDirectory,
    [AllowEmptyString()][string]$AdmissionHash
)
$ErrorActionPreference = 'Stop'
if ($AdmissionHash -cnotmatch '^[a-f0-9]{64}$') {
    throw 'SteamVR inventory was not admitted. Runtime preserved for authorized recovery.'
}
try {
    & "$PSScriptRoot/SmokeDriverInventory.ps1" -RunDirectory $RunDirectory -Headset canted -Phase Check -ExpectedHash $AdmissionHash | Out-Null
} catch {
    throw 'SteamVR inventory recheck refused. Runtime preserved for authorized recovery.'
}
& "$PSScriptRoot/Stop-IsolatedTestHeadset.ps1" -ServerTimeoutSeconds 110
