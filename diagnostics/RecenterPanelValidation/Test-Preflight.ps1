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
