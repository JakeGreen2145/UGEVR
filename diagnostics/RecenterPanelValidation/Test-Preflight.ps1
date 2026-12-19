$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\SimulatorPreflight.ps1"
. "$PSScriptRoot\PanelMotion.ps1"
function Assert-PanelRefusal($Message, [scriptblock]$Test) {
    try { & $Test }
    catch {
        if ($_.Exception.Message -like "*$Message*") { return }
        throw
    }
    throw "Expected refusal $Message"
}
Assert-PanelRefusal 'Missing isolated simulator' {
    Get-PanelSimulatorConfig $PSScriptRoot @{}
}
$saved = @{}
$guardNames = @('VR_PATHREG_OVERRIDE','VR_CONFIG_PATH','VR_LOG_PATH','VR_OVERRIDE',
                'UGEVR_SESSION_ID','UGEVR_SESSION_DIRECTORY')
try {
    foreach ($name in $guardNames) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name,$null)
    }
    Assert-PanelRefusal 'Missing isolated simulator' {
        & "$PSScriptRoot\Run.ps1" -Project $PSScriptRoot -Archive $PSCommandPath -ArchiveSha256 ('0'*64) -Scenario off
    }
} finally {
    foreach ($name in $guardNames) { [Environment]::SetEnvironmentVariable($name,$saved[$name]) }
}
$probe = [pscustomobject]@{
    serial='physical'; connected=$true; valid=$true; trackingResult='Running_OK'; focusProcess=0
}
Assert-PanelRefusal 'exact connected' { Assert-PanelProbe $probe }
$probe.serial='unityvr-diagnostic-simulated-hmd-001'
Assert-PanelProbe $probe
$probe.focusProcess=42
Assert-PanelRefusal 'tracked and idle' { Assert-PanelProbe $probe }
Write-Output 'PASS simulator admission controls'
$original = [Text.Encoding]::ASCII.GetBytes('0 1.7 0 0 0 0')
if ((Get-PanelMovedPose $original) -ne '0.08 1.7 0 0 0 0') { throw 'Wrong lateral simulator command' }
Assert-PanelRefusal 'static six-axis' {
    Get-PanelMovedPose ([Text.Encoding]::ASCII.GetBytes('motion 0 1.7 0 0 0 0'))
}
Assert-PanelRefusal 'Invalid simulator pose' {
    Get-PanelMovedPose ([Text.Encoding]::ASCII.GetBytes('NaN 1.7 0 0 0 0'))
}
Write-Output 'PASS bounded static simulator pose command'

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('panel-recovery-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture | Out-Null
$target = Join-Path $fixture 'pose.txt'
$journal = Join-Path $fixture 'simulator-motion.json'
try {
    $initial = [Text.Encoding]::ASCII.GetBytes("0.19 1.83 -0.14 3 4 5`r`n")
    $command = [Text.Encoding]::ASCII.GetBytes((Get-PanelMovedPose $initial))
    [IO.File]::WriteAllBytes($target,$initial)
    Save-PanelMotionJournal $target $journal $initial $command 1
    Update-PanelPoseFromJournal $target $journal -Restore
    Update-PanelPoseFromJournal $target $journal
    Update-PanelPoseFromJournal $target $journal -Restore
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($target)) -cne [Convert]::ToBase64String($initial)) {
        throw 'Recovery did not preserve the exact nondefault original.'
    }
    [IO.File]::WriteAllText($target,'unexpected')
    Assert-PanelRefusal 'Unexpected simulator pose bytes' { Update-PanelPoseFromJournal $target $journal -Restore }
    if ([IO.File]::ReadAllText($target) -cne 'unexpected') { throw 'Recovery overwrote unexpected bytes.' }
    [IO.File]::WriteAllBytes($target,$command)
    [IO.File]::SetCreationTimeUtc($target,[DateTime]::UtcNow.AddDays(-1))
    Assert-PanelRefusal 'identity changed' { Update-PanelPoseFromJournal $target $journal -Restore }
    Write-Output 'PASS durable pose recovery and changed bytes/identity refusal'
} finally {
    Remove-Item -LiteralPath $target,$journal -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $fixture
}

$policyFixture = Join-Path ([IO.Path]::GetTempPath()) ('panel-policy-'+[Guid]::NewGuid().ToString('N'))
$fakeRuntime = Join-Path $policyFixture 'runtime'
$fakeDriverFolder = Join-Path $fakeRuntime 'drivers/slimevr'
$fakeManifest = Join-Path $fakeDriverFolder 'driver.vrdrivermanifest'
New-Item -ItemType Directory -Path $fakeDriverFolder | Out-Null
try {
    '{"name":"SlimeVR"}' | Set-Content -LiteralPath $fakeManifest -Encoding ASCII
    $disabled = @(Get-IsolatedSteamVRDisabledDrivers $fakeRuntime)
    if (($disabled -join ',') -cne 'null,SlimeVR') { throw 'Expected runtime driver inventory' }
    $bootstrapJson = @"
{"steamvr":{"forcedDriver":"unityvrtest","activateMultipleDrivers":false,"requireHmd":true},"driver_unityvrtest":{"enable":true,"cantedEyes":true},"driver_null":{"enable":false},"driver_SlimeVR":{"enable":false}}
"@
    $persistedJson = @"
{
  "DesktopUI": { "example": 1 },
  "GpuSpeed": { "example": 2 },
  "LastKnown": { "HMDSerialNumber": "unityvr-diagnostic-simulated-hmd-001" },
  "driver_SlimeVR": { "enable": false },
  "driver_null": { "enable": false },
  "driver_unityvrtest": { "cantedEyes": true, "enable": true },
  "steamvr": {
    "requireHmd": true, "activateMultipleDrivers": false, "forcedDriver": "unityvrtest",
    "guidedTourPopup_steam-library": true, "guidedTourPopup_steam-playspace": true,
    "guidedTourPopup_steamframe-quick-access-menu": true,
    "installID": "example", "lastVersionNotice": "example", "lastVersionNoticeDate": "example"
  }
}
"@
    $bootstrap = $bootstrapJson | ConvertFrom-Json
    $persisted = $persistedJson | ConvertFrom-Json
    Assert-IsolatedSteamVRDriverSettings $persisted $disabled
    foreach ($wrongCase in 'driver_slimevr','DRIVER_SLIMEVR') {
        $swapped = $persistedJson.Replace('driver_SlimeVR',$wrongCase) | ConvertFrom-Json
        Assert-PanelRefusal 'Unexpected isolated driver settings inventory' { Assert-IsolatedSteamVRDriverSettings $swapped $disabled }
    }
    '{"name":"different"}' | Set-Content -LiteralPath $fakeManifest -Encoding ASCII
    Assert-PanelRefusal 'Ambiguous runtime driver identity' { Get-IsolatedSteamVRDisabledDrivers $fakeRuntime }
    $before = @{StableSettings=(Get-PanelStableSettings $bootstrap);BootstrapHash='bootstrap';PathsHash='registry';DriverHash='driver';ConfigHash='before'}
    $after = $before.Clone()
    $after.ConfigHash = 'after'
    $after.StableSettings = Get-PanelStableSettings $persisted
    Assert-PanelConfigContinuity $before $after
    $changedPolicies = @(
        $persistedJson.Replace('"activateMultipleDrivers": false','"activateMultipleDrivers": true'),
        $persistedJson.Replace('"forcedDriver": "unityvrtest"','"forcedDriver": "null"'),
        $persistedJson.Replace('"cantedEyes": true','"cantedEyes": false'),
        $persistedJson.Replace('"requireHmd": true','"requireHmd": true, "unknownSetting": false')
    )
    foreach ($json in $changedPolicies) {
        $after.StableSettings = Get-PanelStableSettings ($json | ConvertFrom-Json)
        Assert-PanelRefusal 'policy or driver identity changed' { Assert-PanelConfigContinuity $before $after }
    }
    $persisted.driver_SlimeVR.enable = $true
    Assert-PanelRefusal 'must disable driver_SlimeVR' { Assert-IsolatedSteamVRDriverSettings $persisted $disabled }
    $persisted.driver_SlimeVR.enable = $false
    $persisted | Add-Member -NotePropertyName driver_unknown -NotePropertyValue ([pscustomobject]@{enable=$true})
    Assert-PanelRefusal 'Unexpected isolated driver settings inventory' { Assert-IsolatedSteamVRDriverSettings $persisted $disabled }
    $after.StableSettings = $before.StableSettings
    $after.PathsHash = 'changed registry'
    Assert-PanelRefusal 'policy or driver identity changed' { Assert-PanelConfigContinuity $before $after }
    Remove-Item -LiteralPath $fakeManifest
    Assert-PanelRefusal 'Missing runtime driver manifest' { Get-IsolatedSteamVRDisabledDrivers $fakeRuntime }
    Write-Output 'PASS cosmetic persistence, private driver disables and policy change refusals'
} finally {
    if (Test-Path -LiteralPath $fakeManifest) { Remove-Item -LiteralPath $fakeManifest }
    Remove-Item -LiteralPath $fakeDriverFolder,(Join-Path $fakeRuntime 'drivers'),$fakeRuntime,$policyFixture
}
