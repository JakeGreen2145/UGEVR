param([Parameter(Mandatory)][string]$Log)
$ErrorActionPreference = 'Stop'
$reader = "$PSScriptRoot\..\..\diagnostics\UnityOpenXR\ReadPose.ps1"
$lines = @('SDK_POSE attach=Ok',
    'SDK_POSE 1 2 0 0 0 0 0 0 1',
    'OPENXR_PROBE_LOCAL_PAIR generation=1 frame=2 time=11111111')
foreach ($frame in 4..10) {
    $lines += "SDK_POSE 2 $frame 0.125 0 0 0 0 0 1"
    $lines += "OPENXR_PROBE_LOCAL_PAIR generation=2 frame=$frame time=$(($frame-1)*11111111)"
}
$lines += 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable'
$lines += 'SDK_POSE final=Expired stop=Ok restart=Stopped'
[IO.File]::WriteAllLines($Log, $lines)
if ((& $reader -Log $Log).callbacks -ne 8) { throw 'Callback count' }
function Assert-PoseRejected([string[]]$events) {
    [IO.File]::WriteAllLines($Log, $events)
    try { & $reader -Log $Log | Out-Null } catch { return }
    throw 'Accepted invalid pose evidence'
}
Assert-PoseRejected ($lines -replace '0\.125','0')
Assert-PoseRejected ($lines -replace 'SDK_POSE 2 4','SDK_POSE 1 4')
Assert-PoseRejected ($lines -replace 'Expired','Ok')
Assert-PoseRejected ($lines + 'POSE_CLIENT_STOPPED')
Assert-PoseRejected ($lines[0..($lines.Length-2)])
$lines[1],$lines[2] = $lines[2],$lines[1]
Assert-PoseRejected $lines
'SDK receipt controls passed'
