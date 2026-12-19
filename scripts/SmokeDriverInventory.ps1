# Admit once before save preparation, check again at the player/probe boundary.
# Replay uses retained files only. No phase connects to SteamVR.
param(
    [Parameter(Mandatory)][ValidateSet('Admit','Check','BeforeStop','Complete','Replay')]$Phase,
    [Parameter(Mandatory)][string]$RunDirectory,
    [Parameter(Mandatory)][ValidateSet('quest3','quest2','quest3s','index','frame','canted')]$Headset,
    [string]$ExpectedHash,
    [hashtable]$RefusalBoot,
    [string]$ProfileConnectionLocal
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../diagnostics/RecenterPanelValidation/SimulatorPreflight.ps1"
$repo=Split-Path $PSScriptRoot -Parent
$root=Join-Path $repo 'evidence'
$folder=[IO.Path]::GetFullPath($RunDirectory)
if ($Phase -eq 'Replay') {
    $root=Split-Path $folder -Parent
    if ((Split-Path $root -Leaf) -ne 'evidence') { throw 'Unexpected evidence root' }
    $repo=Split-Path $root -Parent
}
$run=Split-Path $folder -Leaf
$gameplay=$run -cmatch '^smoke-[a-f0-9]{32}$'
$stack=$run -cmatch '^unity-stack-[a-f0-9]{32}$'
if ((Split-Path $folder -Parent) -ne $root -or
    ($stack -and $Headset -cne 'canted') -or
    (!$gameplay -and !$stack -and $run -cnotmatch '^openvr-[a-f0-9]{32}$')) { throw 'Unexpected smoke directory' }
$profileProbe=!$gameplay -and !$stack
if ($PSBoundParameters.ContainsKey('ProfileConnectionLocal') -and
    ($Phase -ne 'Replay' -or !$profileProbe -or !$ProfileConnectionLocal)) { throw 'Unexpected profile connection timestamp' }
function Get-SmokeHash($Path) {
    $item=Get-Item -LiteralPath $Path
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked evidence $Path" }
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
$start=Join-Path $folder 'start.log'
$lines=@(Get-Content -LiteralPath $start -Encoding UTF8)
$paths=@($lines -clike 'Isolated OpenVR settings for this shell and its children in *')
$monitors=@($lines -clike 'Started isolated monitor PID *')
if ($paths.Count -ne 1 -or $monitors.Count -ne 1 -or
    $monitors[0] -cnotmatch '^Started isolated monitor PID ([1-9]\d*) with SteamVR thread watchdogs suppressed for this test\.$') {
    throw 'Missing private monitor startup'
}
$monitorId=[int]$Matches[1]
$sessionPath=$paths[0].Substring('Isolated OpenVR settings for this shell and its children in '.Length)
$session=Split-Path $sessionPath -Leaf
if ($session -cnotmatch '^openvr-[a-f0-9]{32}$' -or $sessionPath -ne (Join-Path $root $session) -or
    (!$gameplay -and !$stack -and $run -cne $session)) { throw 'Wrong private startup session' }
foreach ($path in $root,$folder,$sessionPath) {
    if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked session' }
}
$config=Join-Path $sessionPath 'config'
$logs=Join-Path $sessionPath 'logs'
$log=Join-Path $logs 'vrserver.txt'
$registry=Join-Path $sessionPath 'openvrpaths.vrpath'
$bootstrap=Join-Path $sessionPath 'bootstrap-settings.json'
$runtime=(Get-Content -LiteralPath $registry -Raw | ConvertFrom-Json).runtime
if (@($runtime).Count -ne 1 -or $runtime[0] -cnotmatch '^[A-Za-z]:\\' -or
    [IO.Path]::GetFullPath($runtime[0]) -ne $runtime[0]) { throw 'Unexpected runtime path' }
$runtime=$runtime[0]
$driver=Join-Path $repo 'diagnostics\test-hmd-driver\driver\bin\win64\driver_unityvrtest.dll'
$settings=(Get-Content -LiteralPath $bootstrap -Raw | ConvertFrom-Json).driver_unityvrtest
$table=Get-Content -LiteralPath "$PSScriptRoot/../diagnostics/test-hmd-driver/profiles.json" -Raw | ConvertFrom-Json
$slot=[array]::IndexOf($table.profiles.id,$Headset)+1
if ((!$slot -and $Headset -cne 'canted') -or [int]$settings.profileSlot -ne $slot -or
    !(Test-PanelBoolean $settings.simulateHands (!$stack)) -or !(Test-PanelBoolean $settings.observedLayout $gameplay) -or
    !(Test-PanelBoolean $settings.cantedEyes (!$slot))) { throw 'Wrong simulator profile' }
$identity=[ordered]@{run_id=$run;profile=$Headset;session=$session;monitor_pid=$monitorId
    start=(Get-SmokeHash $start);registry=(Get-SmokeHash $registry);bootstrap=(Get-SmokeHash $bootstrap)}
$first=Join-Path $folder 'driver-admission.json'
$last=Join-Path $folder 'driver-check.json'
$proof=if ($stack) { Join-Path $folder 'driver-inventory.json' } else { Join-Path $folder 'steamvr-inventory.json' }
$checker=Join-Path $PSScriptRoot 'Assert-SteamVRDriverInventory.ps1'
$options=@{Config=$config;Log=$log;Runtime=$runtime;Driver=$driver}
$pattern="vrmonitor\.exe \(VRApplication_VRMonitor\).* $monitorId\s*$"
function Assert-SmokePrefixes($Bytes,$Before,$After) {
    if ($Before.bytes -le 0 -or $Before.bytes -gt $After.bytes -or $After.bytes -gt $Bytes.Length) {
        throw 'Invalid log snapshot sizes'
    }
    $sha=[Security.Cryptography.SHA256]::Create()
    try {
        foreach ($record in $Before,$After) {
            $digest=[BitConverter]::ToString($sha.ComputeHash($Bytes,0,$record.bytes)).Replace('-','')
            if ($digest -ne $record.sha) { throw 'Server log replaced after admission' }
        }
    } finally { $sha.Dispose() }
}
if ($Phase -in 'Admit','Check','BeforeStop') {
    if ($env:VR_PATHREG_OVERRIDE -ne $registry -or $env:VR_LOG_PATH -ne $logs -or
        $env:VR_CONFIG_PATH -ne $config -or $env:VR_OVERRIDE -ne $runtime) { throw 'Wrong simulator environment' }
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $log) -or !(Select-String -LiteralPath $log -Pattern $pattern -Quiet) -or
           !(Select-String -LiteralPath $log -SimpleMatch 'Active HMD set to ' -Quiet) -or
           !(Get-Process vrcompositor -ErrorAction SilentlyContinue)) {
        if ($Phase -ne 'Admit' -or $timer.Elapsed.TotalSeconds -ge 35) { throw 'Incomplete simulator startup' }
        Start-Sleep -Milliseconds 250
    }
    $policy=Get-PanelSimulatorConfig $repo @{Paths=$registry;Config=$config;Logs=$logs;Runtime=$runtime}
    if ($policy.PathsHash -ne $identity.registry -or $policy.BootstrapHash -ne $identity.bootstrap) {
        throw 'Simulator inputs changed'
    }
    $identity.driverHash=$policy.DriverHash
    if ($profileProbe) { $identity.logTimeZone=[TimeZoneInfo]::Local.Id }
    foreach ($name in 'vrmonitor','vrserver','vrcompositor') {
        $processes=@(Get-Process -Name $name)
        $process=$processes[0]
        if ($processes.Count -ne 1 -or $process.Path -ne (Join-Path $runtime "bin\win64\$name.exe") -or
            $process.StartTime.ToUniversalTime() -lt (Get-Item -LiteralPath $bootstrap).CreationTimeUtc -or
            ($name -eq 'vrmonitor' -and $process.Id -ne $monitorId)) { throw "Unexpected $name ownership" }
        $identity[$name]=@{pid=$process.Id;started=$process.StartTime.ToUniversalTime().Ticks.ToString()}
    }
    if ($Phase -eq 'Admit' -and $null -ne $RefusalBoot) {
        $owned=[AppDomain]::CurrentDomain.GetData($RefusalBoot.Key)
        if (!$owned -or $owned.MonitorId -ne $monitorId -or
            $owned.MonitorTicks -ne [long]$identity.vrmonitor.started) { throw 'Unpinned boot monitor' }
        Assert-PanelConfigContinuity $owned.Policy $policy
        foreach ($name in 'vrserver','vrcompositor') {
            $pin=@($owned.Core | Where-Object ProcessName -eq $name)
            if ($pin.Count -ne 1 -or $pin[0].Id -ne $identity[$name].pid -or
                $pin[0].Ticks -ne [long]$identity[$name].started) { throw "Unpinned boot $name" }
        }
    }
    $audit=& $checker @options -ServerPid $identity.vrserver.pid
    $snapshot=@{identity=$identity;bytes=$audit.logBytes;sha=$audit.logSha256}
    if ($Phase -eq 'Admit') {
        $snapshot | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $first -Encoding utf8
        return Get-SmokeHash $first
    }
    if ((Get-SmokeHash $first) -cne $ExpectedHash) { throw 'Admission changed' }
    $before=Get-Content -LiteralPath $first -Raw | ConvertFrom-Json
    foreach ($key in $identity.Keys) {
        if ($key -in 'vrmonitor','vrserver','vrcompositor') {
            if ($before.identity.$key.pid -ne $identity[$key].pid -or $before.identity.$key.started -ne $identity[$key].started) {
                throw "Replaced $key"
            }
        } elseif ($before.identity.$key -cne $identity[$key]) { throw "Changed simulator input $key" }
    }
    if ($Phase -eq 'BeforeStop') {
        # Keep the client's checkpoint intact. Ordinary shutdown starts VRProbe.
        $after=Get-Content -LiteralPath $last -Raw | ConvertFrom-Json
        if (($before.identity | ConvertTo-Json -Compress) -cne ($after.identity | ConvertTo-Json -Compress)) {
            throw 'Client checkpoint identity mismatch'
        }
        $stream=[IO.File]::Open($log,'Open','Read','ReadWrite')
        try {
            $reader=[IO.BinaryReader]::new($stream)
            $bytes=$reader.ReadBytes($audit.logBytes)
            if ($stream.Length -ne $audit.logBytes -or $bytes.Length -ne $audit.logBytes) {
                throw 'Changing shutdown inventory'
            }
        } finally { $stream.Dispose() }
        $sha=[Security.Cryptography.SHA256]::Create()
        try {
            if ([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -ne $audit.logSha256) {
                throw 'Inconsistent shutdown inventory'
            }
        } finally { $sha.Dispose() }
        Assert-SmokePrefixes $bytes $before $after
        return
    }
    $snapshot | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $last -Encoding utf8
    return
}
$shutdown=Join-Path $folder 'shutdown.json'
$stop=Get-Content -LiteralPath $shutdown -Raw | ConvertFrom-Json
if (!(Test-PanelBoolean $stop.GracefulExit $true) -or !(Test-PanelBoolean $stop.RecoveredMonitor $false) -or
    $stop.ServerLog -ne $log) { throw 'Wrong simulator shutdown' }
$before=Get-Content -LiteralPath $first -Raw | ConvertFrom-Json
$after=Get-Content -LiteralPath $last -Raw | ConvertFrom-Json
foreach ($key in $identity.Keys) {
    if ($before.identity.$key -cne $identity[$key]) { throw "Wrong admission $key" }
}
if (($before.identity | ConvertTo-Json -Compress) -cne ($after.identity | ConvertTo-Json -Compress) -or
    $before.identity.vrmonitor.pid -ne $monitorId -or
    $before.identity.driverHash -notmatch '^[0-9a-f]{64}$') { throw 'Simulator process mismatch' }
if ($Phase -eq 'Complete') {
    $final=Get-PanelSimulatorConfig $repo @{Paths=$registry;Config=$config;Logs=$logs;Runtime=$runtime}
    if ($final.DriverHash -ne $before.identity.driverHash) { throw 'Simulator binary changed' }
}
$hash=Get-SmokeHash $log
$serverId=[int]$before.identity.vrserver.pid
$audit=& $checker @options -ServerPid $serverId -RequireExit -ExpectedSha256 $hash
$bytes=[IO.File]::ReadAllBytes($log)
Assert-SmokePrefixes $bytes $before $after
$prefix=[Text.Encoding]::UTF8.GetString($bytes,0,$before.bytes)
if ($after.bytes -ge $bytes.Length -or $prefix -notmatch ("(?m)"+$pattern) -or
    !$prefix.Contains(' [Info] - Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001')) {
    throw 'Missing admitted monitor or headset'
}
$isolation=[ordered]@{run_id=$run;profile=$Headset;session=$session;server_pid=$serverId;config=$config
    runtime=$runtime;driver=$driver;server_log=$log;server_log_sha256=$hash}
$receipt=if ($gameplay -or $stack) { 'session\receipt.yaml' } else { 'probe.json' }
$record=[ordered]@{driverIsolation=$isolation;admission=(Get-SmokeHash $first);check=(Get-SmokeHash $last)
    shutdown=(Get-SmokeHash $shutdown);receipt=(Get-SmokeHash (Join-Path $folder $receipt))}
if ($profileProbe -and (Test-Path -LiteralPath (Join-Path $folder 'probe-client.json'))) {
    $clientPath=Join-Path $folder 'probe-client.json'
    $record.probeClient=Get-SmokeHash $clientPath
    $client=Get-Content -LiteralPath $clientPath -Raw | ConvertFrom-Json
    if ($client.PSObject.Properties['inputSha256']) {
        $configFile=Join-Path $config 'steamvr.vrsettings'
        $record.persistedSettings=Get-SmokeHash $configFile
        $record.chaperone=Get-SmokeHash (Join-Path $config 'chaperone_info.vrchap')
        $persisted=Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json
        $initial=Get-Content -LiteralPath $bootstrap -Raw | ConvertFrom-Json
        if ($client.inputSha256 -cnotmatch '^[a-f0-9]{64}$' -or
            $record.chaperone -cne $client.chaperoneSha256 -or
            (Get-PanelStableSettings $persisted) -cne (Get-PanelStableSettings $initial)) {
            throw 'Profile private configuration differs from its pinned inputs'
        }
    }
}
if ($gameplay) {
    $record.stop=Get-SmokeHash "$folder/session/stop.txt"
    $record.status=Get-SmokeHash "$folder/session/injector-status.yaml"
    & python "$PSScriptRoot/../diagnostics/smoke_inventory.py" $folder $log $hash $after.bytes
    if ($LASTEXITCODE) { throw 'Player connection or controller receipts mismatch' }
}
$json=$record | ConvertTo-Json -Depth 5 -Compress
if ($Phase -eq 'Complete') {
    if ($record.admission -cne $ExpectedHash) { throw 'Admission hash mismatch' }
    $json | Set-Content -LiteralPath $proof -Encoding utf8
    return [pscustomobject]@{driverIsolation=$isolation;inventorySha256=(Get-SmokeHash $proof)}
}
if ((Get-SmokeHash $proof) -cne $ExpectedHash -or
    (Get-Content -LiteralPath $proof -Raw).Trim() -cne $json) { throw 'Inventory proof mismatch' }
if ($ProfileConnectionLocal) {
    if (!$record.probeClient -or !$before.identity.logTimeZone) { throw 'Missing admitted profile log time zone' }
    $culture=[Globalization.CultureInfo]::InvariantCulture
    $format='ddd MMM dd yyyy HH:mm:ss.fff'
    $local=[datetime]::MinValue
    if (![datetime]::TryParseExact($ProfileConnectionLocal,$format,$culture,[Globalization.DateTimeStyles]::None,[ref]$local) -or
        $local.ToString($format,$culture) -cne $ProfileConnectionLocal) { throw 'Invalid profile connection timestamp' }
    $zone=[TimeZoneInfo]::FindSystemTimeZoneById($before.identity.logTimeZone)
    if ($zone.IsAmbiguousTime($local) -or $zone.IsInvalidTime($local)) { throw 'Ambiguous or invalid profile connection local time' }
    $connectionUtc=[TimeZoneInfo]::ConvertTimeToUtc($local,$zone).ToString('o',$culture)
    [ordered]@{driverIsolation=$isolation;connectionUtc=$connectionUtc} | ConvertTo-Json -Depth 4 -Compress
    return
}
$isolation | ConvertTo-Json -Compress
