# Offline only. No OS process discovery, SteamVR or installed runtime required.
param([string]$RetainedEvidenceRoot)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/RefusedHeadset.ps1"
$stamp = 'Fri Dec 18 2026 22:09:47.001'
$prefix = "$stamp [Info] - "
$ticks = [datetime]::ParseExact($stamp,'ddd MMM dd yyyy HH:mm:ss.fff',[cultureinfo]::InvariantCulture).ToUniversalTime().Ticks
$observed = $ticks + 10*[TimeSpan]::TicksPerSecond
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
$applications = @{vrmonitor='5 openvr.component.vrmonitor';vrcompositor='3 openvr.component.vrcompositor'
    steam='3 steam.client';vrwebhelper='8 openvr.component.vrwebhelper';steamwebhelper='3 system.generated.steamwebhelper.exe'}
$disconnects = ''
foreach ($name in 'vrmonitor','vrserver','vrcompositor','steam','vrwebhelper','steamwebhelper','vrwebhelper','vrwebhelper','vrwebhelper') {
    $path = "$runtime\$name.exe"
    $boot.Images[$name]=$path
    $id = 10 + $items.Count
    if ($name -eq 'steam') { $id=17340 }
    if ($name -eq 'steamwebhelper') { $id=48164 }
    $p = @{Id=$id;Path=$path;Name=$name;Sid=$boot.Sid;Session=1;Ticks=$ticks-20000;ParentId=0}
    if ($name -eq 'steam') { $p.Ticks=$ticks-900000 }
    if ($name -eq 'steamwebhelper') { $p.Ticks=$ticks-500000; $p.ParentId=17340 }
    if ($name -in 'steam','steamwebhelper') { $boot.Before += $p.Clone() }
    $role = $roles[$items.Count]
    if ($role) {
        $lines += $prefix+"New Connect message from $path (VRApplication_$role) (Args: ) $id "
        $lines += $prefix+"AppInfoManager.ProcessConnected BEGIN $id $path $($applications[$name])"
        $lines += $prefix+'AppInfoManager.ProcessConnected END'
        $disconnects += $prefix+"AppInfoManager.ProcessDisconnected processid=$id eLaunchingApp=LaunchingApp_None"+[Environment]::NewLine
        if ($id -eq 14) {
            $lines += $prefix+'SetApplicationPid appkey=system.systemui pid=14, external transition'
            $disconnects += $prefix+'AppInfoManager.ProcessDisconnected: Clearing application system.systemui PID was 14'+[Environment]::NewLine
            $disconnects += $prefix+'AppInfoManager.ProcessDisconnected: Clearing application system.systemui PID because 14 has exited'+[Environment]::NewLine
        }
    }
    $items += [pscustomobject]$p
}
$boot.Core = @($items[1,2] | Select-Object Id,@{n='ProcessName';e={$_.Name}},Ticks)
$partial = ($lines -join [Environment]::NewLine) + [Environment]::NewLine
$normal = $partial + $prefix + "Driver 'unityvrtest' started activation of tracked device with serial number 'unityvr-diagnostic-simulated-hmd-001'" + [Environment]::NewLine +
    $prefix + 'Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from simulator' + [Environment]::NewLine +
    $prefix + 'Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001' + [Environment]::NewLine
$mixed = $normal + $prefix + 'Loaded server driver SlimeVR (IServerTrackedDeviceProvider_004) from extra' + [Environment]::NewLine
function Assert-Refused([scriptblock]$Action) {
    try { & $Action | Out-Null } catch { return }
    throw "Unsafe acceptance: $Action"
}
function Test-Clients($Text=$mixed,$Rows=$items) {
    if ((Assert-BootClients $boot $Rows $Text -ObservedTicks $observed) -ne 11) { throw 'Wrong server.' }
}
Test-Clients
Test-Clients $partial
# Retained 084d8b4 Steam PID chain and client roles, synthetic times and paths.
$extra=[pscustomobject]@{Name='steamwebhelper';Id=31848;Path=$boot.Images.steamwebhelper
    ParentId=48164;Ticks=$ticks+500000;Sid=$boot.Sid;Session=1}
Test-Clients $partial ($items + $extra)
Test-Clients $mixed ($items + $extra)
$extra.ParentId=17340
Test-Clients $partial ($items + $extra)
$extra.ParentId=48164
foreach ($change in @(
    @{k='Name';v='steam'},@{k='Sid';v='foreign'},@{k='Session';v=2},
    @{k='Path';v='C:\other\steamwebhelper.exe'},@{k='Ticks';v=$boot.MonitorTicks},
    @{k='ParentId';v=0},@{k='ParentId';v=31848},@{k='ParentId';v=10},@{k='ParentId';v=999}
)) {
    $key=$change.k; $old=$extra.$key; $extra.$key=$change.v
    Assert-Refused { Test-Clients $mixed ($items + $extra) }
    $extra.$key=$old
}
foreach ($change in @(
    @{i=3;k='Ticks';v=$ticks-800000},@{i=5;k='ParentId';v=10},@{i=5;k='Ticks';v=$ticks-499999}
)) {
    $row=$items[$change.i]; $key=$change.k; $old=$row.$key; $row.$key=$change.v
    Assert-Refused { Test-Clients $mixed ($items + $extra) }
    $row.$key=$old
}
$items[5].ParentId=$boot.Before[1].ParentId=48164
Assert-Refused { Test-Clients $mixed ($items + $extra) }
$items[5].ParentId=$boot.Before[1].ParentId=17340
$items[5].Ticks=$boot.Before[1].Ticks=$ticks-950000
Assert-Refused { Test-Clients $mixed ($items + $extra) }
$items[5].Ticks=$boot.Before[1].Ticks=$ticks-500000
$newSteam=[pscustomobject]@{Name='steam';Path=$boot.Images.steam;Id=405;ParentId=0;Ticks=$ticks;Session=1;Sid=$boot.Sid}
Assert-Refused { Test-Clients $mixed ($items + $extra + $newSteam) }
Assert-Refused { Test-Clients $mixed (($items | Where-Object Id -ne 17340) + $extra) }
$connectedHelper=$mixed.Replace(') 48164 ',') 31848 ').Replace('BEGIN 48164 ','BEGIN 31848 ')
foreach ($unsafe in $connectedHelper,($mixed+$disconnects),($mixed+$prefix+'AppInfoManager.ProcessConnected BEGIN 999 C:\other.exe 1 game')) {
    Assert-Refused { Test-Clients $unsafe ($items + $extra) }
}
Test-Clients ($mixed+$prefix+"Creating Builtin AppInfo for $runtime\steam.exe (VRApplication_Background). steam.client, , 17340")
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
$unknown = $prefix+'AppInfoManager.ProcessConnected BEGIN 999 C:\other\player.exe 1 system.generated.stack.exe'+[Environment]::NewLine
foreach ($bad in @(
    ($mixed+$unknown),($mixed+$lines[2]),($mixed+$lines[3]),($mixed+$disconnects),
    $mixed.Replace($lines[2],''),$mixed.Replace($lines[3],''),
    $mixed.Replace('BEGIN 10 ','BEGIN 12 '),$mixed.Replace('5 openvr.component.vrmonitor','1 openvr.component.vrmonitor'),
    $mixed.Replace('openvr.component.vrmonitor','unknown'),$mixed.Replace($lines[2],$lines[2].Replace('vrmonitor.exe','other.exe')),
    $mixed.Replace('PID=11','PID=12'),$mixed.Replace($config,'elsewhere'),$mixed.Replace('runtime=C:','runtime=D:'),
    $mixed.Replace('VRApplication_VRMonitor','VRApplication_Scene'),$mixed.Replace(') 10 ',') 20 '),
    $mixed.Replace('vrmonitor.exe','wrong.exe'),$mixed.Replace('message from','message ???'),
    $mixed.Replace('22:09','22:08'),($mixed+$lines[0]),($mixed+$lines[1]),
    ($mixed+'New Connect message from game'),($mixed+'scene process'),($mixed+'has initiated a quit all'),
    ($mixed+'Creating Builtin AppInfo for unknown.exe (VRApplication_Background). , , 17340'),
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
$append = ''
function Get-BootSnapshot($Boot) {
    $script:reads++
    $connected = @{}
    $aliases = @{}
    $logText = $inputLog
    if ($append -and ($script:reads % 2 -eq 0)) { $logText += $append }
    $id = Assert-BootClients $Boot $items $logText $connected $observed $aliases
    @{Processes=$items;ServerId=$id;Connected=$connected;Aliases=$aliases;Log=@{Text=$logText;Hash=if ($drift -or $append) {$script:reads} else {'before'}}}
}
function Request-BootQuit($Boot,$Snapshot) { $script:requests++ }
function Read-BootLog($Boot) {
    $text = $inputLog+$append+$tail
    @{Text=$text;Hash='after';ByteCount=[Text.Encoding]::UTF8.GetByteCount($text)}
}
$script:requests=0
$drift=$false
$tail=$quit+$disconnects+$exit
# A later vrwebhelper with an identical image and PID cannot borrow the
# earlier process's connection, even when both cleanup snapshots agree.
$inputLog=$normal
$original=$items[4].Ticks
$items[4].Ticks=$ticks
Test-Clients $normal
foreach ($late in 1L,10000L,50000000L) {
    $items[4].Ticks=$ticks+$late
    try { Invoke-BootShutdown $boot; throw 'Accepted stale helper connection.' }
    catch { if ($_.Exception.Message -ne 'Client connection predates verified process creation.') { throw } }
}
$items[4].Ticks=$original
# A connection without its lifecycle must prevent quit even if the browser
# executable and process identity otherwise match.
$webBegin = $lines | Where-Object { $_ -like '*ProcessConnected BEGIN 14 *' }
$inputLog = $normal.Replace($webBegin,'')
Assert-Refused { Invoke-BootShutdown $boot }
if ($script:requests) { throw 'Incomplete browser lifecycle caused a quit request.' }
foreach ($invalid in 'Fri Feb 30 2026 22:09:47.001','Fri Dec 18 2026 22:09:47.000','Fri Dec 18 2026 22:10:47.001') {
    foreach ($record in $lines[1..3]) {
        $inputLog=$normal.Replace($record,$record.Replace($stamp,$invalid))
        Assert-Refused { Invoke-BootShutdown $boot }
    }
}
if ($script:requests) { throw 'Unverified connection caused a quit request.' }
foreach ($inputLog in $partial,$normal,$mixed) {
    $result=Invoke-BootShutdown $boot
    if (!$result.GracefulExit -or $result.FinalSha256 -ne 'after') { throw 'Missing graceful proof.' }
}
$inputLog=$mixed+'New Connect message from game'
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$mixed+$unknown
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$mixed
$drift=$true
Assert-Refused { Invoke-BootShutdown $boot }
if ($script:requests -ne 3) { throw 'Unexpected quit count.' }
$drift=$false
# Established Steam 2.19.7 binding-load chatter only.
$binding = $prefix+'Excessive binding loads from 17340: steam: crc=3404615660 lc=3 Reload=F res=1'+[Environment]::NewLine
$limit = "$stamp [Error] - Too many binding loads. Aborting and failing request."+[Environment]::NewLine
$script:reads=0
$beforeQuit=$script:requests
$append=$binding*5+$limit
$result=Invoke-BootShutdown $boot
if (!$result.GracefulExit -or $script:requests -ne $beforeQuit+1) { throw 'Expected one quit with binding-load chatter.' }
$beforeQuit=$script:requests
foreach ($append in $limit,($binding+$limit+$limit),($binding.TrimEnd()),($binding+[Environment]::NewLine),
    ($binding.Replace('17340:','17341:')),($binding.Replace('steam:','vrcompositor:')),
    ($binding.Replace('3404615660','3404615661')),($binding+$prefix+'Other record'+[Environment]::NewLine),
    ($binding+$unknown),($binding+$prefix+'Loaded server driver other'+[Environment]::NewLine)) {
    $script:reads=0
    Assert-Refused { Invoke-BootShutdown $boot }
}
if ($script:requests -ne $beforeQuit) { throw 'Unverified append caused a quit request.' }
$snap=@{Processes=$items;Connected=@{17340='steam.client'}}
Assert-BootLogContinuity @{Text=$normal+$binding;Hash='one'} @{Text=$normal+$binding+$limit;Hash='two'} $snap
Assert-Refused { Assert-BootLogContinuity @{Text=$normal+$binding;Hash='one'} @{Text=$normal+$binding+$limit.Replace('.001','.002');Hash='two'} $snap }
Assert-Refused { Assert-BootLogContinuity @{Text=$normal;Hash='one'} @{Text=$normal+$binding.Replace('.001','.000');Hash='two'} $snap }
Assert-Refused { Assert-BootLogContinuity @{Text=$normal;Hash='one'} @{Text=$mixed+$binding;Hash='two'} $snap }
Assert-Refused { Assert-BootLogContinuity @{Text=$normal;Hash='one'} @{Text=$normal.Replace('PID=11','PID=12')+$binding;Hash='two'} $snap }
Assert-Refused { Assert-BootLogContinuity @{Text=$normal;Hash='one'} @{Text=$normal+$binding;Hash='two'} @{Processes=$items;Connected=@{}} }
$inputLog=$normal
$snap.Log=@{Text=$normal;Hash='snapshot'}
$tail=''
$append=$binding+$limit
Confirm-BootQuitLog $boot $snap
if ($snap.Log.Text -cne ($normal+$append) -or $boot.PreQuitLog.logSha256 -cne 'after' -or
    $boot.PreQuitLog.logByteCount -ne [Text.Encoding]::UTF8.GetByteCount($normal+$append)) {
    throw 'Final quit boundary did not retain or advance the approved log.'
}
$snap.Log=@{Text=$normal;Hash='snapshot'}
$append=$binding+$unknown
Assert-Refused { Confirm-BootQuitLog $boot $snap }
if ($snap.Log.Hash -cne 'snapshot' -or $boot.PreQuitLog.logSha256 -cne 'after' -or
    !$boot.PreQuitLog.capturedUtc -or $boot.PreQuitLog.logByteCount -ne [Text.Encoding]::UTF8.GetByteCount($normal+$append)) {
    throw 'Final quit boundary lost the rejected log observation.'
}
$append=''
foreach ($tail in $quit,$exit,($quit.Replace('10:','20:')+$disconnects+$exit),($quit+'Failed Watchdog timeout'),
    ($quit+$disconnects+$exit+'New Connect message'),($quit+$unknown+$disconnects+$exit),
    ($quit+$disconnects.Replace('processid=10 ','processid=999 ')+$exit),
    ($quit+$disconnects.Replace('system.systemui','other')+$exit),($quit+$disconnects+$disconnects+$exit),($quit+$exit)) {
    Assert-Refused { Invoke-BootShutdown $boot }
}
$items += $extra
$beforeQuit=$script:requests
$tail=$quit+$disconnects+$exit
$inputLog=$connectedHelper
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$mixed+$unknown
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$mixed+$disconnects
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$normal
$extra.ParentId=999
Assert-Refused { Invoke-BootShutdown $boot }
$extra.ParentId=48164
$result=Invoke-BootShutdown $boot
if (!$result.GracefulExit -or $script:requests -ne $beforeQuit+1) { throw 'Expected exactly one owned quit.' }
$tail=$quit+$disconnects.Replace('processid=48164 ','processid=31848 ')+$exit
Assert-Refused { Invoke-BootShutdown $boot }
$image=$boot.Images.vrwebhelper
foreach ($argsCase in @(
    @{Args='--type=gpu-process --lang=en_us';Role='gpu-process'},
    @{Args="--type=gpu-process$([char]9)--lang=en_us";Role='gpu-process'},
    @{Args='--type=utility --utility-sub-type=audio.mojom.AudioService --user-data-dir="C:\test folder"';Role='audio.mojom.AudioService'},
    @{Args='--example="quoted --type=gpu-process value"';Role=$null},
    @{Args='--type=gpu-process --type=renderer';Role=$null},
    @{Args='--type=utility --utility-sub-type=other';Role=$null},
    @{Args='--type=gpu-process "unterminated';Role=$null},
    @{Args="--lang=en_us$([char]0xa0)--type=gpu-process";Role=$null},
    @{Args="--lang=en_us$([char]0x0b)--type=gpu-process";Role=$null},
    @{Args="--type=utility --lang=en_us$([char]0xa0)--utility-sub-type=audio.mojom.AudioService";Role=$null},
    @{Args="--type=gpu-process$([char]0xa0)";Role=$null}
)) {
    if ((Get-BootBrowserRole ('"{0}" {1}' -f $image,$argsCase.Args) $image) -cne $argsCase.Role) {
        throw "Wrong browser role for $($argsCase.Args)"
    }
}
$browser=$items[4]
$browser.ParentId=10
$browser.Ticks=$ticks-10000L
$child=[pscustomobject]@{Name='vrwebhelper';Id=33;Path=$image;Sid=$boot.Sid;Session=1;ParentId=14
    Ticks=$ticks+10000L;BrowserRole='gpu-process'}
$items += $child
$inputLog=$normal
$tail=$quit+$disconnects+$exit
$beforeQuit=$script:requests
foreach ($change in @(
    @{Key='ParentId';Value=10},@{Key='ParentId';Value=999},@{Key='Ticks';Value=$browser.Ticks},
    @{Key='BrowserRole';Value='renderer'},@{Key='BrowserRole';Value=$null},@{Key='Path';Value='different'},
    @{Key='Session';Value=2},@{Key='Sid';Value='other'}
)) {
    $saved=$child.($change.Key)
    $child.($change.Key)=$change.Value
    Assert-Refused { Invoke-BootShutdown $boot }
    $child.($change.Key)=$saved
}
$childPrefix=$prefix.Replace('47.001','47.002')
$inputLog=$normal + $childPrefix+"New Connect message from $image (VRApplication_WebHelper) (Args: ) 33"
Assert-Refused { Invoke-BootShutdown $boot }
$inputLog=$normal + $prefix+'SetApplicationPid appkey=system.vrwebhelper.controllerbinding pid=33, external transition'
Assert-Refused { Invoke-BootShutdown $boot }
if ($script:requests -ne $beforeQuit) { throw 'Unverified browser child caused a quit request.' }
$inputLog=$normal.Replace('system.systemui','system.vrwebhelper.controllerbinding')
$tail=$quit+$disconnects.Replace('system.systemui','system.vrwebhelper.controllerbinding')+$exit
if (!(Invoke-BootShutdown $boot).GracefulExit) { throw 'Expected assigned browser alias and owned child.' }
$tail=$tail.Replace('system.vrwebhelper.controllerbinding','SYSTEM.VRWEBHELPER.CONTROLLERBINDING')
Assert-Refused { Invoke-BootShutdown $boot }
$tail=$tail.Replace('SYSTEM.VRWEBHELPER.CONTROLLERBINDING','system.vrwebhelper.controllerbinding')
$inputLog=$normal
Assert-Refused { Invoke-BootShutdown $boot }
$tail=$quit+$disconnects.Replace('processid=14 ','processid=33 ')+$exit
Assert-Refused { Invoke-BootShutdown $boot }
$tail=$quit+$disconnects.Replace('system.systemui','system.SystemUI')+$exit
Assert-Refused { Invoke-BootShutdown $boot }
# Retained 7798e8c shutdown. Both renderers disconnected, but the pairing
# renderer cannot clear the controller binding renderer's application.
$web = 'openvr.component.vrwebhelper'
$controller = 'system.vrwebhelper.controllerbinding'
$connected = @{68620=$web;53420=$web}
$aliases = @{$controller=68620}
$shutdown = $quit
foreach ($renderer in 68620,53420) {
    $shutdown += $prefix+"AppInfoManager.ProcessDisconnected processid=$renderer eLaunchingApp=LaunchingApp_None"+[Environment]::NewLine
}
foreach ($form in 'was 53420','because 53420 has exited') {
    $cleanup = $prefix+"AppInfoManager.ProcessDisconnected: Clearing application $controller PID $form"+[Environment]::NewLine
    $failure = $null
    try { Assert-BootExit $boot $connected ($shutdown+$cleanup+$exit) $aliases }
    catch { $failure = $_.Exception.Message }
    if ($failure -cne "Unmatched application cleanup. $controller assigned to PID 68620, cleared for PID 53420.") {
        throw "Expected the retained renderer mismatch, got '$failure'."
    }
    Assert-BootExit $boot $connected ($shutdown+$cleanup.Replace('53420','68620')+$exit) $aliases
}
$probeImage='C:\fixture\diagnostics\VRProbe.exe'
$oneShot=@(
    $prefix+"New Connect message from $probeImage (VRApplication_Background) (Args: ) 904 "
    $prefix+"AppInfoManager.ProcessConnected BEGIN 904 $probeImage 3 system.generated.vrprobe.exe"
    $prefix+'SetApplicationPid appkey=system.generated.vrprobe.exe pid=904, external transition'
    $prefix+'SetApplicationPid: Setting app system.generated.vrprobe.exe PID to 904'
    $prefix+'AppInfoManager.ProcessConnected END'
    $prefix+'AppInfoManager.ProcessDisconnected processid=904 eLaunchingApp=LaunchingApp_None'
    $prefix+'AppInfoManager.ProcessDisconnected: Clearing application system.generated.vrprobe.exe PID was 904'
    $prefix+'AppInfoManager.ProcessDisconnected: Clearing application system.generated.vrprobe.exe PID because 904 has exited'
) -join "`n"
$oneShot+="`n"
Assert-Refused { Assert-BootClients $boot $items ($normal+$oneShot) -ObservedTicks $observed }
$boot.ProfileReadback=@{Id=904;Path=$probeImage;Ticks=$ticks-10000;SampleTicks=$ticks;ExitTicks=$ticks+30000
    BeforeLog=@{Text=$normal}}
$connectedProbe=@{}
$aliasesProbe=@{}
if ((Assert-BootClients $boot $items ($normal+$oneShot) -Connected $connectedProbe -ObservedTicks $observed -Aliases $aliasesProbe) -ne 11 -or
    $connectedProbe.ContainsKey(904)) { throw 'Expected one exited probe outside the live disconnect set.' }
Assert-BootExit $boot $connectedProbe ($quit+$disconnects+$exit) $aliasesProbe
foreach ($changed in @(
    $oneShot.Replace('(Args: )','(Args: --other)'),
    $oneShot.Replace('Background','Overlay'),
    $oneShot.Replace('system.generated.vrprobe.exe','system.generated.other.exe'),
    $oneShot.Replace('processid=904','processid=905'),
    $oneShot.Replace('PID was 904','PID was 905'),
    $oneShot.Replace($probeImage,'C:\other\VRProbe.exe'),
    ($oneShot+$oneShot)
)) { Assert-Refused { Assert-BootClients $boot $items ($normal+$changed) -ObservedTicks $observed } }
$unexpected=$prefix+'AppInfoManager.ProcessDisconnected processid=14 eLaunchingApp=LaunchingApp_None'+"`n"
Assert-Refused { Assert-BootClients $boot $items ($normal+$oneShot+$unexpected) -ObservedTicks $observed }
$boot.ProfileReadback.BeforeLog.Text=$normal+$oneShot
Assert-Refused { Assert-BootClients $boot $items ($normal+$oneShot) -ObservedTicks $observed }
$boot.ProfileReadback.BeforeLog.Text=$normal
$boot.ProfileReadback.Ticks=$ticks+1
Assert-Refused { Assert-BootClients $boot $items ($normal+$oneShot) -ObservedTicks $observed }
$null=$boot.Remove('ProfileReadback')
$left=$prefix+"Driver 'unityvrtest' finished adding tracked device with serial number 'unityvr-diagnostic-left'"
$right=$left.Replace('-left','-right')
$hands="$left`n$right"
if ((Test-ProfileDeviceReadiness $left $boot.MonitorTicks $observed) -or
    (Test-ProfileDeviceReadiness $hands $boot.MonitorTicks ($ticks+49999999)) -or
    !(Test-ProfileDeviceReadiness $hands $boot.MonitorTicks ($ticks+50000000))) { throw 'Wrong passive readiness decision.' }
Assert-Refused { Test-ProfileDeviceReadiness "$hands`n$left" $boot.MonitorTicks $observed }

if ($RetainedEvidenceRoot) {
    $audit=Get-Content "$PSScriptRoot/../docs/driver-isolation-audit.md"
    $eastern=[TimeZoneInfo]::FindSystemTimeZoneById('Eastern Standard Time')
    $format='ddd MMM dd yyyy HH:mm:ss.fff'
    $culture=[cultureinfo]::InvariantCulture
    $fixtureTime=[datetime]::ParseExact($stamp,$format,$culture)
    $count=0
    foreach ($row in $audit) {
        if ($row -notmatch '^\| Diagnostic \| `(\w+)` \| `(openvr-[a-f0-9]+)` \| `([a-f0-9]{64})`') { continue }
        $profile=$Matches[1]
        $folder=Join-Path $RetainedEvidenceRoot $Matches[2]
        $expected=$Matches[3]
        $bytes=[IO.File]::ReadAllBytes((Join-Path $folder 'logs/vrserver.txt'))
        $sha=[Security.Cryptography.SHA256]::Create()
        try { $actual=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') } finally { $sha.Dispose() }
        if ($actual -ne $expected) { throw "Changed retained server log for $profile." }
        $records=([Text.UTF8Encoding]::new($false,$true).GetString($bytes)) -split '\r?\n'
        $starts=@(for ($i=0;$i -lt $records.Count;$i++) {
            if ($records[$i] -cmatch '^.{28} \[Info\] - New Connect message from (.+\\VRProbe\.exe) \(VRApplication_Background\) \(Args: \) (\d+)\s*$') {
                @{Index=$i;Path=$Matches[1];Id=[int]$Matches[2]}
            }
        })
        if ($starts.Count -ne 3) { throw "Unexpected retained probe count for $profile." }
        $selected=$starts[1]
        $at=$selected.Index
        $last=$at
        while ($last -lt $starts[2].Index -and $records[$last] -cnotmatch "Clearing application system\.generated\.vrprobe\.exe PID because $($selected.Id) has exited$") { $last++ }
        if ($last -eq $starts[2].Index) { throw "Missing retained app cleanup for $profile." }
        $firstTime=[datetime]::ParseExact($records[$at].Substring(0,28),$format,$culture)
        $sample=[DateTimeOffset]::Parse((Get-Content (Join-Path $folder 'probe.json') -Raw | ConvertFrom-Json).timestamp,$culture).UtcDateTime
        $sampleAge=$sample - [TimeZoneInfo]::ConvertTimeToUtc($firstTime,$eastern)
        $lastTime=[datetime]::ParseExact($records[$last].Substring(0,28),$format,$culture)
        $disconnectAge=$lastTime-$firstTime
        if ($sampleAge.Ticks -le 0 -or $sampleAge -ge $disconnectAge) { throw "Retained sample outside second lifecycle for $profile." }
        # Replay the real line bodies and intervals inside synthetic ownership.
        # Historical logs provide no original live handles or start/exit ticks.
        $projected=foreach ($line in $records[$at..$last]) {
            $age=[datetime]::ParseExact($line.Substring(0,28),$format,$culture)-$firstTime
            $fixtureTime.Add($age).ToString($format,$culture)+$line.Substring(28)
        }
        $boot.ProfileReadback=@{Id=$selected.Id;Path=$selected.Path;Ticks=$ticks-10000;SampleTicks=$ticks+$sampleAge.Ticks
            ExitTicks=$ticks+$disconnectAge.Ticks;BeforeLog=@{Text=$normal}}
        $content=$normal+($projected -join "`n")+"`n"
        if ((Assert-BootClients $boot $items $content -ObservedTicks $observed) -ne 11) { throw "Retained lifecycle refused for $profile." }
        Assert-Refused { Assert-BootClients $boot $items ($content+$projected[0]+"`n") -ObservedTicks $observed }
        Assert-Refused { Assert-BootClients $boot $items ($content.Replace("PID was $($selected.Id)","PID was $($starts[2].Id)")) -ObservedTicks $observed }
        $count++
        "PASS audit-pinned $profile second probe PID $($selected.Id), with repeat and wrong-PID refusal"
    }
    if ($count -ne 5) { throw 'Expected five audit-pinned diagnostic logs.' }
}
'PASS owned boots, Steam and private browser ancestry, verified aliases, client refusals and graceful-only shutdown'
