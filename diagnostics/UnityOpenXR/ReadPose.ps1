param([Parameter(Mandatory)][string]$Log)
$ErrorActionPreference = 'Stop'
# Compare delivery against the independent camera/prediction observer and
# scripted LOCAL-space translation. There is no callback on the empty period.
$expected = @('SDK_POSE attach=Ok')
foreach ($period in 1,3,4,5,6,7,8,9) {
    $generation = if ($period -eq 1) { 1 } else { 2 }
    $x = if ($period -eq 1) { '0' } else { '0.125' }
    $frame = $period + 1
    $expected += "SDK_POSE $generation $frame $x 0 0 0 0 0 1"
    $expected += "OPENXR_PROBE_LOCAL_PAIR generation=$generation frame=$frame time=$($period*11111111)"
}
$expected += 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable'
$expected += 'SDK_POSE final=Expired stop=Ok restart=Stopped'
$events = @(Get-Content -LiteralPath $Log | Where-Object { $_ -cmatch '^(SDK_POSE|OPENXR_PROBE_LOCAL_PAIR|OPENXR_PROBE_INJECTOR)|POSE_CLIENT_STOPPED' })
if ($events.Count -ne $expected.Count) { throw "Unexpected pose event count $($events.Count)" }
for ($i=0; $i -lt $expected.Count; ++$i) {
    if ($events[$i].TrimEnd() -cne $expected[$i]) { throw "Wrong pose event $i. $($events[$i])" }
}
[ordered]@{callbacks=8; generations=@(1,2); expired=$true; closed=$true}
