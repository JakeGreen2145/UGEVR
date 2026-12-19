# Offline only. No OS process discovery, SteamVR or installed runtime required.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/RefusedHeadset.ps1"
$stamp = 'Fri Dec 18 2026 22:09:47.001'
$prefix = "$stamp [Info] - "
$ticks = [datetime]::ParseExact($stamp,'ddd MMM dd yyyy HH:mm:ss.fff',[cultureinfo]::InvariantCulture).ToUniversalTime().Ticks
$runtime = 'C:\fixture\SteamVR'
$config = 'C:\fixture\config'
$boot = @{
    Policy=@{Overrides=@{Config=$config;Runtime=$runtime}}
    Sid='S-1-5-21-1';Session=1;MonitorId=10;MonitorTicks=$ticks-20000;Earliest=$ticks-30000
    Images=@{};Before=@();Log='fixture'
}
$items = @()
$lines = @($prefix+"vrserver 2.19.7 startup with PID=11, config=$config, runtime=$runtime, arch=win64")
$roles = @('VRMonitor','','Background','Background','WebHelper','Background','WebHelper','WebHelper','WebHelper')
foreach ($name in 'vrmonitor','vrserver','vrcompositor','steam','vrwebhelper','steamwebhelper','vrwebhelper','vrwebhelper','vrwebhelper') {
    $path = "$runtime\$name.exe"
    $boot.Images[$name]=$path
    $id = 10 + $items.Count
    $p = @{Id=$id;Path=$path;Name=$name;Sid=$boot.Sid;Session=1;Ticks=$ticks-20000}
    if ($name -in 'steam','steamwebhelper') { $p.Ticks=$ticks-500000; $boot.Before += $p.Clone() }
    $role = $roles[$items.Count]
    if ($role) { $lines += $prefix+"New Connect message from $path (VRApplication_$role) (Args: ) $id " }
    $items += [pscustomobject]$p
}
$boot.Core = @($items[1,2] | Select-Object Id,@{n='ProcessName';e={$_.Name}},Ticks)
$partial = ($lines -join [Environment]::NewLine) + [Environment]::NewLine
$mixed = $partial + $prefix + 'Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from simulator' + [Environment]::NewLine +
    $prefix + 'Loaded server driver SlimeVR (IServerTrackedDeviceProvider_004) from extra' + [Environment]::NewLine
function Assert-Refused([scriptblock]$Action) {
    try { & $Action | Out-Null } catch { return }
    throw "Unsafe acceptance: $Action"
}
function Test-Clients($Text=$mixed,$Rows=$items) {
    if ((Assert-BootClients $boot $Rows $Text) -ne 11) { throw 'Wrong server.' }
}
Test-Clients
Test-Clients $partial
Test-Clients ($mixed+$prefix+"Creating Builtin AppInfo for $runtime\steam.exe (VRApplication_Background). steam.client, , 13")
$fixture = [IO.Path]::GetTempFileName()
try {
    $source = @{Log=$fixture;Earliest=0}
    [IO.File]::WriteAllText($fixture,$mixed)
    $read = Read-BootLog $source
    if ($read.Text -cne $mixed -or $read.Hash -ne (Get-FileHash $fixture).Hash) { throw 'Wrong log snapshot.' }
    [IO.File]::WriteAllText($fixture,$mixed.TrimEnd())
    Assert-Refused { Read-BootLog $source }
    [IO.File]::WriteAllBytes($fixture,[byte[]](255,10))
    Assert-Refused { Read-BootLog $source }
} finally { Remove-Item -LiteralPath $fixture }
foreach ($bad in @(
    $mixed.Replace('PID=11','PID=12'),$mixed.Replace($config,'elsewhere'),$mixed.Replace('runtime=C:','runtime=D:'),
    $mixed.Replace('VRApplication_VRMonitor','VRApplication_Scene'),$mixed.Replace(') 10 ',') 20 '),
    $mixed.Replace('vrmonitor.exe','wrong.exe'),$mixed.Replace('message from','message ???'),
    $mixed.Replace('22:09','22:08'),($mixed+$lines[0]),($mixed+$lines[1]),
    ($mixed+'New Connect message from game'),($mixed+'scene process'),($mixed+'has initiated a quit all'),
    ($mixed+'Creating Builtin AppInfo for unknown.exe (VRApplication_Background). , , 13'),
    ($mixed+$prefix+'New Connect message from C:\game.exe (VRApplication_Background) (Args: ) 999')
)) { Assert-Refused { Test-Clients $bad } }
Assert-Refused { Test-Clients $mixed $items[0,1] }
Assert-Refused { Test-Clients $mixed ($items + $items[0]) }
foreach ($change in @(
    @{i=0;k='Ticks';v=$ticks},@{i=1;k='Session';v=3},@{i=1;k='Sid';v='foreign'},
    @{i=1;k='Ticks';v=$ticks},@{i=2;k='Ticks';v=$ticks},
    @{i=2;k='Path';v='different'},@{i=3;k='Ticks';v=$ticks},@{i=4;k='Name';v='Firewatch'}
)) {
    $p = $items[$change.i]
    $key = $change.k
    $old = $p.$key
    $p.$key = $change.v
    Assert-Refused { Test-Clients }
    $p.$key = $old
}
Assert-Refused { & "$PSScriptRoot/Stop-RefusedTestHeadset.ps1" -Boot @{Key='UGEVR.Refusal.'+('a'*32)} }
# Replace the only external boundaries with fixtures, exercise real decision and exit parsing.
$quit = $prefix+'Process 10: vrmonitor has initiated a quit all'+[Environment]::NewLine
$exit = $prefix+'[vrserver] Graceful exit'+[Environment]::NewLine
function Get-BootSnapshot($Boot) {
    $script:reads++
    $id = Assert-BootClients $Boot $items $inputLog
    @{Processes=$items;ServerId=$id;Log=@{Text=$inputLog;Hash=if ($drift) {$script:reads} else {'before'}}}
}
function Request-BootQuit($Boot,$Snapshot) { $script:requests++ }
function Read-BootLog($Boot) { @{Text=$inputLog+$tail;Hash='after'} }
$script:requests=0
$drift=$false
$tail=$quit+$exit
foreach ($inputLog in $partial,$mixed) {
    $result=Invoke-BootShutdown $boot
    if (!$result.GracefulExit -or $result.FinalSha256 -ne 'after') { throw 'Missing graceful proof.' }
}
$inputLog=$mixed+'New Connect message from game'
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$mixed
$drift=$true
Assert-Refused { Invoke-BootShutdown $boot }
if ($script:requests -ne 2) { throw 'Unexpected quit count.' }
$drift=$false
foreach ($tail in $quit,$exit,($quit.Replace('10:','20:')+$exit),($quit+'Failed Watchdog timeout'),($quit+$exit+'New Connect message')) {
    Assert-Refused { Invoke-BootShutdown $boot }
}
'PASS owned partial and mixed boots, process/client refusals, log drift and graceful-only shutdown'
