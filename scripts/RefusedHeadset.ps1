# Private boot ownership. The one-shot route can also prove one exited probe.
. "$PSScriptRoot/../diagnostics/RecenterPanelValidation/SimulatorPreflight.ps1"

function Get-BootPolicy {
    Get-PanelSimulatorConfig (Split-Path $PSScriptRoot -Parent) @{
        Paths=$env:VR_PATHREG_OVERRIDE; Config=$env:VR_CONFIG_PATH
        Logs=$env:VR_LOG_PATH; Runtime=$env:VR_OVERRIDE
    }
}

function Get-BootBrowserRole([string]$CommandLine,[string]$Image) {
    # Store a narrow role only. Quoted values may contain spaces, so match
    # switches at argument boundaries and reject ambiguous quoting.
    if (!$CommandLine -or $CommandLine -match '\\+"') { return }
    # Windows separates arguments with ASCII space and tab only.
    $tokens = [regex]::Matches($CommandLine,'(?:[^ \t"]|"[^"]*")+')
    if (!$tokens.Count -or $tokens[0].Value.Trim('"') -ne $Image -or
        ($tokens.Value -join ' ') -cne ($CommandLine.Trim([char[]](32,9)) -replace '[ \t]+(?=(?:[^"]*"[^"]*")*[^"]*$)',' ')) { return }
    $argsOnly = @($tokens | Select-Object -Skip 1 | ForEach-Object { $_.Value.Trim('"') })
    if ($argsOnly -ccontains '--') { return }
    $types = @($argsOnly -cmatch '^--type(?:=|$)')
    $subtypes = @($argsOnly -cmatch '^--utility-sub-type(?:=|$)')
    if ($types.Count -ne 1) { return }
    if ($types[0] -ceq '--type=gpu-process' -and !$subtypes.Count) { return 'gpu-process' }
    if ($types[0] -ceq '--type=utility' -and $subtypes.Count -eq 1 -and
        $subtypes[0] -cmatch '^--utility-sub-type=(audio\.mojom\.AudioService|storage\.mojom\.StorageService|network\.mojom\.NetworkService)$') {
        return $Matches[1]
    }
}

function Get-BootProcesses {
    # Include every matching process across Windows sessions. Missing metadata is fatal.
    $names = 'vrmonitor','vrserver','vrcompositor','vrwebhelper','steam','steamwebhelper',
        'Firewatch','OuterWilds','PanelValidation','VRProbe','Unity','vrdashboard','vrstartup','vrscene'
    $filter = ($names | ForEach-Object { "Name='$_.exe'" }) -join ' OR '
    foreach ($row in Get-CimInstance Win32_Process -Filter $filter -ErrorAction Stop) {
        $owner = Invoke-CimMethod -InputObject $row -MethodName GetOwnerSid -ErrorAction Stop
        $p = [Diagnostics.Process]::GetProcessById($row.ProcessId)
        try {
            if ($owner.ReturnValue -ne 0 -or !$owner.Sid -or !$row.ExecutablePath -or
                $p.Path -ne $row.ExecutablePath -or $p.SessionId -ne $row.SessionId -or
                [math]::Abs(($p.StartTime - $row.CreationDate).TotalMilliseconds) -gt 1 -or $p.HasExited) {
                throw 'Uncertain process identity.'
            }
            $browserRole = if ($p.ProcessName -eq 'vrwebhelper') { Get-BootBrowserRole $row.CommandLine $p.Path }
            [pscustomobject]@{
                Name=$p.ProcessName; Id=$p.Id; Path=$p.Path; Ticks=$p.StartTime.ToUniversalTime().Ticks
                Sid=$owner.Sid; Session=$p.SessionId; ParentId=[int]$row.ParentProcessId; BrowserRole=$browserRole
            }
        } finally { $p.Dispose() }
    }
}

function New-RefusedHeadsetBoot {
    $policy = Get-BootPolicy
    $steam = (Resolve-Path -LiteralPath (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath).ProviderPath
    if ($env:VR_OVERRIDE -ne "$steam\steamapps\common\SteamVR" -or
        (Get-ChildItem -LiteralPath $env:VR_LOG_PATH -Force)) { throw 'Expected fresh private boot at installed runtime.' }
    $images = @{
        vrmonitor="$env:VR_OVERRIDE\bin\win64\vrmonitor.exe"
        vrserver="$env:VR_OVERRIDE\bin\win64\vrserver.exe"
        vrcompositor="$env:VR_OVERRIDE\bin\win64\vrcompositor.exe"
        vrwebhelper="$env:VR_OVERRIDE\bin\vrwebhelper\win64\vrwebhelper.exe"
        steam="$steam\steam.exe"; steamwebhelper="$steam\bin\cef\cef.win64\steamwebhelper.exe"
    }
    $hashes = @{}
    foreach ($file in $images.Values) {
        $item = Get-Item -LiteralPath $file
        while ($item) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked image path $file" }
            if ($item.PSIsContainer) { $item=$item.Parent } else { $item=$item.Directory }
        }
        $hashes[$file] = (Get-FileHash -LiteralPath $file).Hash
    }
    $before = @(Get-BootProcesses)
    if ($before | Where-Object Name -NotIn 'steam','steamwebhelper') { throw 'Game or runtime already present.' }
    $boot = @{
        Policy=$policy; Images=$images; Hashes=$hashes; Before=$before
        Sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        Session=[Diagnostics.Process]::GetCurrentProcess().SessionId
        Earliest=[DateTime]::UtcNow.Ticks; Log="$env:VR_LOG_PATH\vrserver.txt"
    }
    $initial = @{}
    foreach ($p in $before) { $initial.Add($p.Id,$p) }
    $null = Get-NewBootWebHelpers $boot $initial
    return $boot
}

function Read-BootLog($Boot) {
    $file = Get-Item -LiteralPath $Boot.Log
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or
        $file.CreationTimeUtc.Ticks -lt $Boot.Earliest -or $file.Length -gt 64MB) { throw 'Unexpected server log.' }
    $stream = [IO.File]::Open($Boot.Log,'Open','Read','ReadWrite')
    try {
        $bytes = [byte[]]::new($file.Length)
        $offset = 0
        while ($offset -lt $bytes.Length) {
            $n = $stream.Read($bytes,$offset,$bytes.Length-$offset)
            if (!$n) { throw 'Truncated server log.' }
            $offset += $n
        }
        if ($stream.Length -ne $bytes.Length) { throw 'Unstable server log.' }
    } finally { $stream.Dispose() }
    $content = [Text.UTF8Encoding]::new($false,$true).GetString($bytes)
    if (!$content.EndsWith([char]10) -or $content -match '\x00|\r(?!\n)') { throw 'Incomplete server log.' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { @{Text=$content; ByteCount=$bytes.Length; Hash=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')} }
    finally { $sha.Dispose() }
}

function Get-NewBootWebHelpers($Boot,$ById) {
    $before = @{}
    foreach ($old in $Boot.Before) {
        if ($before.ContainsKey($old.Id) -or $old.Name -notin 'steam','steamwebhelper' -or
            $old.Sid -ne $Boot.Sid -or $old.Session -ne $Boot.Session -or
            $old.Path -ne $Boot.Images[$old.Name] -or $old.Ticks -le 0 -or $old.Ticks -ge $Boot.Earliest) {
            throw 'Ambiguous preboot Steam ownership.'
        }
        $before[$old.Id] = $old
    }
    $newHelpers = @{}
    foreach ($p in $ById.Values) {
        if ($p.Name -notin 'steam','steamwebhelper') { continue }
        $pin = $before[$p.Id]
        if ($pin) {
            if ($pin.Name -ne $p.Name -or $pin.Ticks -ne $p.Ticks -or $pin.ParentId -ne $p.ParentId) {
                throw 'Replaced Steam process.'
            }
        } elseif ($p.Name -eq 'steamwebhelper' -and $p.Ticks -gt $Boot.MonitorTicks) {
            $newHelpers[$p.Id] = $p
        } else { throw 'New Steam client.' }
    }
    if (@($before.Values | Where-Object Name -eq 'steam').Count -ne 1 -or
        @($ById.Values | Where-Object Name -eq 'steam').Count -ne 1) { throw 'Missing or ambiguous Steam parent.' }
    foreach ($helper in $newHelpers.Values) {
        # All ancestors must still be the exact processes pinned before launch.
        # Strictly decreasing creation ticks exclude cycles and recycled parents.
        $child = $helper
        do {
            $parent = $ById[$child.ParentId]
            if (!$parent -or !$before[$parent.Id] -or $parent.Ticks -ge $child.Ticks) {
                throw 'Unverified Steam web helper ancestry.'
            }
            $child = $parent
        } while ($child.Name -ne 'steam')
    }
    return $newHelpers
}

function Get-BootRecordTicks([string]$Stamp,[long]$Previous,[long]$Observed) {
    # vrserver writes local wall time without a UTC offset. Never guess a
    # timezone offset across a DST gap or an ambiguous repeated hour.
    $time = [DateTime]::ParseExact(($Stamp -replace '  ',' '),'ddd MMM d yyyy HH:mm:ss.fff',[cultureinfo]::InvariantCulture)
    $zone = [TimeZoneInfo]::Local
    if ($zone.IsInvalidTime($time) -or $zone.IsAmbiguousTime($time)) { throw 'Unverifiable server log time.' }
    $at = [TimeZoneInfo]::ConvertTimeToUtc($time,$zone).Ticks
    if ($at -lt $Previous -or $at -gt $Observed) { throw 'Out-of-order or future connection record.' }
    return $at
}

function Test-ProfileDeviceReadiness([string]$Content,[long]$MonitorTicks,[long]$ObservedTicks) {
    $added=@{}
    foreach ($line in $Content -split '\r?\n') {
        if ($line -cmatch "^(?<stamp>.{28}) \[Info\] - Driver 'unityvrtest' finished adding tracked device with serial number 'unityvr-diagnostic-(?<hand>left|right)'$") {
            $hand=$Matches.hand
            if ($added.ContainsKey($hand)) { throw 'Repeated simulator hand activation.' }
            $added[$hand]=Get-BootRecordTicks $Matches.stamp $MonitorTicks $ObservedTicks
        }
    }
    return $added.Count -eq 2 -and $ObservedTicks - [Math]::Max($added.left,$added.right) -ge 5*[TimeSpan]::TicksPerSecond
}

function Assert-BootClients($Boot,$Processes,[string]$Content,[hashtable]$Connected=@{},
    [long]$ObservedTicks=[DateTime]::UtcNow.Ticks,[hashtable]$Aliases=@{}) {
    $byId = @{}
    foreach ($p in $Processes) {
        if ($p.Id -le 0 -or $byId.ContainsKey($p.Id) -or !$Boot.Images[$p.Name] -or
            $p.Path -ne $Boot.Images[$p.Name] -or $p.Sid -ne $Boot.Sid -or $p.Session -ne $Boot.Session) {
            throw 'Game, unrelated client or ambiguous owner.'
        }
        if ($p.Name -notin 'steam','steamwebhelper' -and $p.Ticks -lt $Boot.MonitorTicks) { throw 'Stale runtime process.' }
        $byId[$p.Id] = $p
    }
    $newHelpers = Get-NewBootWebHelpers $Boot $byId
    $monitor = $byId[$Boot.MonitorId]
    if ($Boot.MonitorTicks -lt $Boot.Earliest -or $monitor.Name -ne 'vrmonitor' -or
        $monitor.Ticks -ne $Boot.MonitorTicks) { throw 'Monitor boot mismatch.' }
    foreach ($name in 'vrserver','vrmonitor','vrcompositor') {
        if (@($Processes | Where-Object Name -eq $name).Count -ne 1) { throw "Ambiguous or missing $name" }
    }
    foreach ($name in 'vrserver','vrcompositor') {
        $pin = @($Boot.Core | Where-Object ProcessName -eq $name)
        if ($pin.Count -ne 1 -or $byId[$pin[0].Id].Name -ne $name -or
            $byId[$pin[0].Id].Ticks -ne $pin[0].Ticks) { throw "Replaced or unpinned $name" }
    }
    $server = $Processes | Where-Object Name -eq 'vrserver'
    $config = $Boot.Policy.Overrides.Config
    $runtime = $Boot.Policy.Overrides.Runtime
    $startup = "vrserver 2.19.7 startup with PID=$($server.Id), config=$config, runtime=$runtime, arch=win64"
    $types = @{vrmonitor='VRMonitor';vrcompositor='Background';vrwebhelper='WebHelper';steam='Background';steamwebhelper='Background'}
    # EVRApplicationType and application keys observed on the private 2.19.7 boot.
    $roles = @{VRMonitor=5;Background=3;WebHelper=8}
    $apps = @{vrmonitor='openvr.component.vrmonitor';vrcompositor='openvr.component.vrcompositor'
        vrwebhelper='openvr.component.vrwebhelper';steam='steam.client';steamwebhelper='system.generated.steamwebhelper.exe'}
    $readback=$Boot.ProfileReadback
    $probeDisconnected=$false
    $probeAssigned=$false
    $probePidSet=$false
    $probeClears=@{}
    $lineNumber=0
    if ($readback) {
        if ($byId.ContainsKey($readback.Id) -or $readback.Id -le 0 -or
            $readback.Ticks -lt $Boot.MonitorTicks -or $readback.SampleTicks -lt $readback.Ticks -or
            $readback.ExitTicks -lt $readback.SampleTicks -or $readback.ExitTicks -gt $ObservedTicks -or
            !$readback.BeforeLog.Text.EndsWith([char]10) -or
            !$Content.StartsWith($readback.BeforeLog.Text,[StringComparison]::Ordinal)) {
            throw 'Unmatched one-shot history.'
        }
        $probeBoundary=($readback.BeforeLog.Text -split '\r?\n').Count-1
        $byId[$readback.Id]=@{Name='VRProbe';Path=$readback.Path;Ticks=$readback.Ticks}
        $types.VRProbe='Background'
        $apps.VRProbe='system.generated.vrprobe.exe'
    }
    $prefix = '^(?<stamp>[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d\d:\d\d:\d\d\.\d{3}) \[Info\] - '
    $started = $false
    $recordTicks = 0L
    $seen = @{}
    $pending = $null
    foreach ($line in $Content -split '\r?\n') {
        ++$lineNumber
        if ($line -match 'quit all|watchdog timeout|graceful exit|VRApplication_(Scene|Overlay|Transition|Bootstrapper)|scene application|scene process') {
            throw 'Scene or shutdown activity.'
        }
        if ($line -match 'startup\s+with\s+PID') {
            if ($started -or $line -notmatch ($prefix + [regex]::Escape($startup) + '$')) { throw 'Wrong server startup.' }
            $recordTicks = Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
            $delay = $recordTicks - $server.Ticks
            if ($delay -le -[TimeSpan]::TicksPerMillisecond -or $delay -gt 5*[TimeSpan]::TicksPerSecond) {
                throw 'Server PID reuse or stale log.'
            }
            $started = $true
        }
        if ($line -match 'SetApplicationPid.*\bsystem\.(?:systemui|vrwebhelper\.controllerbinding)\b') {
            if ($line -cnotmatch ($prefix + 'SetApplicationPid appkey=(system\.systemui|system\.vrwebhelper\.controllerbinding) pid=([1-9]\d*), external transition$')) {
                throw 'Malformed browser application assignment.'
            }
            $alias = $Matches[1]
            $id = [int]$Matches[2]
            if ($Connected[$id] -cne 'openvr.component.vrwebhelper' -or $Aliases.ContainsKey($alias)) {
                throw 'Unmatched or repeated browser application assignment.'
            }
            $recordTicks = Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
            $Aliases[$alias] = $id
        } elseif ($line -match 'SetApplicationPid.*\bsystem\.generated\.vrprobe\.exe\b') {
            if (!$readback -or $pending -ne $readback.Id) {
                throw 'Unmatched one-shot application assignment.'
            }
            if (!$probeAssigned -and $line -cmatch ($prefix + "SetApplicationPid appkey=system\.generated\.vrprobe\.exe pid=$($readback.Id), external transition$")) {
                $probeAssigned=$true
            } elseif ($probeAssigned -and !$probePidSet -and $line -cmatch ($prefix + "SetApplicationPid: Setting app system\.generated\.vrprobe\.exe PID to $($readback.Id)$")) {
                $probePidSet=$true
            } else { throw 'Unmatched one-shot application assignment.' }
            $recordTicks=Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
        } elseif ($line -match 'Process\s*(?:Dis)?Connect') {
            if ($line -cmatch ($prefix + 'AppInfoManager\.ProcessConnected BEGIN ([1-9]\d*) (.+\.exe) (\d+) (\S+)$')) {
                $id = [int]$Matches[1]
                $client = $byId[$id]
                if ($pending -or !$seen[$id] -or $Connected.ContainsKey($id) -or
                    $client.Path -ne $Matches[2] -or $Matches[3] -cne [string]$roles[$types[$client.Name]] -or
                    $Matches[4] -cne $apps[$client.Name]) { throw 'Unmatched client lifecycle.' }
                if ($readback -and $id -eq $readback.Id -and $lineNumber -le $probeBoundary) {
                    throw 'Probe lifecycle predates one-shot boundary.'
                }
                $recordTicks = Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
                $pending = $id
            } elseif ($pending -and $line -cmatch ($prefix + 'AppInfoManager\.ProcessConnected END$')) {
                $recordTicks = Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
                if ($readback -and $pending -eq $readback.Id -and (!$probePidSet -or $recordTicks -gt $readback.SampleTicks)) {
                    throw 'Unproven probe connection at its sample.'
                }
                $Connected[$pending] = $apps[$byId[$pending].Name]
                $pending = $null
            } elseif ($readback -and $line -cmatch ($prefix + "AppInfoManager\.ProcessDisconnected processid=$($readback.Id) eLaunchingApp=LaunchingApp_None$")) {
                if ($pending -or $probeDisconnected -or $Connected[$readback.Id] -cne $apps.VRProbe) {
                    throw 'Unmatched one-shot disconnect.'
                }
                $recordTicks=Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
                if ($recordTicks -lt $readback.SampleTicks) { throw 'Probe disconnected before its sample.' }
                $probeDisconnected=$true
            } elseif ($readback -and $probeDisconnected -and
                $line -cmatch ($prefix + "AppInfoManager\.ProcessDisconnected: Clearing application system\.generated\.vrprobe\.exe PID (?<clear>was|because) $($readback.Id)(?: has exited)?$")) {
                $clear=$Matches.clear
                if ($probeClears[$clear] -or ($clear -eq 'because' -and !$probeClears.was) -or
                    ($clear -eq 'because') -ne $line.EndsWith(' has exited',[StringComparison]::Ordinal)) {
                    throw 'Unmatched one-shot application clear.'
                }
                $recordTicks=Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
                $probeClears[$clear]=$true
            } else { throw 'Malformed or interrupted client lifecycle.' }
        } elseif ($line -match 'new\s+connect|connect\s+message') {
            if (!$started -or $line -notmatch ($prefix + 'New Connect message from (.+?\.exe) \(VRApplication_(\w+)\) \(Args: .*\) ([1-9]\d*)\s*$')) {
                throw 'Malformed client evidence.'
            }
            $id = [int]$Matches[3]
            $client = $byId[$id]
            if (!$client -or $newHelpers[$id] -or $seen[$id] -or $client.Path -ne $Matches[1] -or $types[$client.Name] -cne $Matches[2]) {
                throw 'Unrelated or repeated connection.'
            }
            $recordTicks = Get-BootRecordTicks $Matches.stamp $recordTicks $ObservedTicks
            if ($readback -and $id -eq $readback.Id -and
                ($lineNumber -le $probeBoundary -or $recordTicks -gt $readback.SampleTicks -or
                 $line -cnotmatch '\(Args: \) [1-9]\d*\s*$')) {
                throw 'Unmatched one-shot probe connection.'
            }
            # The log has only millisecond precision. Require this process to
            # exist at the beginning of that millisecond, even for an unpinned
            # runtime helper whose PID and image match an earlier process.
            if ($client.Ticks -le 0 -or $client.Ticks -gt $recordTicks) {
                throw 'Client connection predates verified process creation.'
            }
            $seen[$id] = $true
        } elseif ($line -match 'VRApplication_' -and
                  $line -notmatch 'Creating Builtin AppInfo for .+\.exe \(VRApplication_(Background|WebHelper|VRMonitor)\)\. .*, (\d+)\s*$') {
            throw 'Unknown application evidence.'
        } elseif ($line -match 'Creating Builtin AppInfo for (.+\.exe) \(VRApplication_(\w+)\)\. .*, (\d+)\s*$') {
            $id = [int]$Matches[3]
            if (!$seen[$id] -or $byId[$id].Path -ne $Matches[1] -or $types[$byId[$id].Name] -cne $Matches[2]) {
                throw 'Unmatched application evidence.'
            }
        }
    }
    if ($pending -or $Connected.Count -ne $seen.Count) { throw 'Incomplete client lifecycle.' }
    if ($readback) {
        if (!$probeDisconnected -or $probeClears.Count -ne 2) { throw 'Missing proven one-shot disconnect or application cleanup.' }
        $null=$Connected.Remove($readback.Id)
    }
    foreach ($p in $Processes) {
        if ($p.Name -notin 'vrmonitor','vrcompositor','vrwebhelper' -or $seen[$p.Id]) { continue }
        # The observed CEF subprocesses are direct children of the connected
        # private browser, itself a direct child of the original monitor.
        $parent = $byId[[int]$p.ParentId]
        if (!$parent -or $p.Name -ne 'vrwebhelper' -or $p.BrowserRole -cnotin @('gpu-process','audio.mojom.AudioService',
            'storage.mojom.StorageService','network.mojom.NetworkService') -or
            $Connected[$parent.Id] -cne 'openvr.component.vrwebhelper' -or $parent.ParentId -ne $monitor.Id -or
            $parent.Ticks -le $monitor.Ticks -or $p.Ticks -le $parent.Ticks -or $p.Ticks -gt $ObservedTicks) {
            throw 'Missing runtime client proof.'
        }
    }
    return $server.Id
}

function Write-BootOwnership($Boot,[string]$Reason) {
    # Retain only identity evidence, never a reusable token or process arguments.
    $folder = Split-Path $Boot.Policy.Paths -Parent
    $root = Join-Path (Split-Path $PSScriptRoot -Parent) 'evidence'
    if ((Split-Path $folder -Parent) -ne $root -or
        (Split-Path $folder -Leaf) -cnotmatch '^openvr-[a-f0-9]{32}$' -or
        $Boot.Log -ne (Join-Path $folder 'logs\vrserver.txt')) { throw 'Invalid ownership receipt location.' }
    foreach ($dir in $root,$folder) {
        $item = Get-Item -LiteralPath $dir -ErrorAction Stop
        if (!$item.PSIsContainer -or $item.FullName -ne $dir -or
            ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked ownership directory.' }
    }
    $name = if ($Reason) { 'boot-cleanup-refusal.json' } else { 'boot-ownership.json' }
    $receipt = [ordered]@{
        session=$folder; recordedUtc=[DateTime]::UtcNow.ToString('o'); ownerSid=$Boot.Sid
        windowsSession=$Boot.Session; earliestTicks=$Boot.Earliest
        monitorId=$Boot.MonitorId; monitorTicks=$Boot.MonitorTicks; core=$Boot.Core
        registrySha256=$Boot.Policy.PathsHash; bootstrapSha256=$Boot.Policy.BootstrapHash
        driverSha256=$Boot.Policy.DriverHash; images=$Boot.Hashes; before=$Boot.Before
        observed=$Boot.Observed; logSha256=$Boot.ObservedLogHash
        cleanupSnapshots=$Boot.CleanupSnapshots; preQuitLog=$Boot.PreQuitLog
        quitRequested=[bool]$Boot.QuitRequested; refusal=$Reason
    }
    if ($Boot.ProfileReadback) {
        $receipt.profileReadback=$Boot.ProfileReadback | Select-Object Id,Path,Ticks,SampleTicks,ExitTicks,ImageSha256
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($receipt | ConvertTo-Json -Depth 6))
    $file = [IO.File]::Open((Join-Path $folder $name),'CreateNew','Write','None')
    try {
        $file.Write($bytes,0,$bytes.Length)
        $file.Flush($true)
    } finally { $file.Dispose() }
}

function Get-BootSnapshot($Boot) {
    $record = [ordered]@{capturedUtc=[DateTime]::UtcNow.ToString('o'); processes=$null; logSha256=$null; logByteCount=$null}
    $Boot.CleanupSnapshots += $record
    if ([DateTime]::UtcNow.Ticks -gt ($Boot.Earliest + 1200000000L) -or
        [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne $Boot.Sid -or
        [Diagnostics.Process]::GetCurrentProcess().SessionId -ne $Boot.Session) { throw 'Expired or foreign boot.' }
    Assert-PanelConfigContinuity $Boot.Policy (Get-BootPolicy)
    foreach ($file in $Boot.Hashes.Keys) {
        if ((Get-FileHash -LiteralPath $file).Hash -ne $Boot.Hashes[$file]) { throw 'Changed installed image.' }
    }
    $processes = @(Get-BootProcesses | Sort-Object Id)
    $Boot.Observed = $processes
    $record.processes = $processes
    $Boot.ObservedLogHash = $null
    $log = Read-BootLog $Boot
    $Boot.ObservedLogHash = $log.Hash
    $record.logSha256 = $log.Hash
    $record.logByteCount = $log.ByteCount
    $connected = @{}
    $aliases = @{}
    $serverId = Assert-BootClients $Boot $processes $log.Text $connected -Aliases $aliases
    @{Processes=$processes; ServerId=$serverId; Log=$log; Connected=$connected; Aliases=$aliases}
}

function Assert-BootLogContinuity($Before,$After,$Snapshot) {
    if ($Before.Hash -ceq $After.Hash) { return }
    if ($After.Text.Length -le $Before.Text.Length -or !$Before.Text.EndsWith("`n") -or
        !$After.Text.EndsWith("`n") -or !$After.Text.StartsWith($Before.Text,[StringComparison]::Ordinal)) {
        throw 'Changed boot client log prefix.'
    }
    # Read-BootLog only accepts strict UTF-8, so ordinal prefix equality
    # also preserves the original bytes (including line endings).
    # Each observed Steam info record may be immediately followed by one
    # same-timestamp limit error. Any other appended record blocks quit.
    $steam = @($Snapshot.Processes | Where-Object Name -eq 'steam')
    if ($steam.Count -ne 1 -or $Snapshot.Connected[$steam[0].Id] -cne 'steam.client') {
        throw 'Unattributed binding load.'
    }
    $stamp = '^(?<stamp>[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d\d:\d\d:\d\d\.\d{3}) '
    $binding = $stamp + "\[Info\] - Excessive binding loads from $($steam[0].Id): steam: crc=3404615660 lc=3 Reload=F res=1$"
    $limit = $stamp + '\[Error\] - Too many binding loads\. Aborting and failing request\.$'
    $lastLineStart = if ($Before.Text.Length -gt 1) { $Before.Text.LastIndexOf([char]10,$Before.Text.Length-2) + 1 } else { 0 }
    $lines = $After.Text.Substring($lastLineStart) -split '\r?\n'
    $bindingStamp = $null
    if ($lines[0] -cmatch $binding) { $bindingStamp = $Matches.stamp }
    $observed = [DateTime]::UtcNow.Ticks
    $previous = 0L
    if ($lines[0] -cmatch $stamp) { $previous = Get-BootRecordTicks $Matches.stamp 0L $observed }
    for ($i = 1; $i -lt $lines.Count-1; $i++) {
        if ($lines[$i] -cmatch $binding) {
            $bindingStamp = $Matches.stamp
            $previous = Get-BootRecordTicks $bindingStamp $previous $observed
        } elseif ($lines[$i] -cmatch $limit -and $Matches.stamp -ceq $bindingStamp) {
            $bindingStamp = $null
        } else { throw 'Unexpected append to boot client log.' }
    }
}

function Confirm-BootQuitLog($Boot,$Snapshot) {
    $record = [ordered]@{capturedUtc=[DateTime]::UtcNow.ToString('o'); logSha256=$null; logByteCount=$null}
    $Boot.PreQuitLog = $record
    $latest = Read-BootLog $Boot
    $record.logSha256 = $latest.Hash
    $record.logByteCount = $latest.ByteCount
    Assert-BootLogContinuity $Snapshot.Log $latest $Snapshot
    $Snapshot.Log = $latest
}

function Request-BootQuit($Boot,$Snapshot) {
    $handles = @()
    try {
        foreach ($p in $Snapshot.Processes) {
            $live = [Diagnostics.Process]::GetProcessById($p.Id)
            $handles += $live
            $null = $live.Handle
            if ($live.StartTime.ToUniversalTime().Ticks -ne $p.Ticks -or $live.Path -ne $p.Path) {
                throw 'Replaced process before quit.'
            }
            if ($p.Name -eq 'vrmonitor') { $monitor = $live }
            if ($p.Name -eq 'vrserver') { $server = $live }
        }
        $remaining = @(Get-Process | Where-Object ProcessName -In 'vrmonitor','vrserver','vrcompositor','vrwebhelper','Unity','Firewatch','OuterWilds','VRProbe','PanelValidation','steam','steamwebhelper','vrdashboard','vrstartup','vrscene')
        if ((@($remaining.Id | Sort-Object) -join ',') -ne
            ($Snapshot.Processes.Id -join ',') -or
            ($handles | Where-Object HasExited)) {
            throw 'Boot changed immediately before quit.'
        }
        Confirm-BootQuitLog $Boot $Snapshot
        if ($handles | Where-Object HasExited) { throw 'Boot changed immediately before quit.' }
        $Boot.QuitRequested = $true
        Start-Process -FilePath $Boot.Images.vrmonitor -ArgumentList 'vrmonitor://quit' -WindowStyle Hidden
        if (!$server.WaitForExit(110000) -or !$monitor.WaitForExit(5000)) { throw 'Unconfirmed runtime exit.' }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (Get-Process | Where-Object ProcessName -In 'vrserver','vrmonitor','vrcompositor','vrwebhelper') {
            if ($timer.Elapsed.TotalSeconds -ge 5) { throw 'Runtime processes remain.' }
            Start-Sleep -Milliseconds 100
        }
        if ($Boot.ProfileReadback -and (Get-Process | Where-Object {
            $_.ProcessName -in 'VRProbe','Unity','Firewatch','OuterWilds','PanelValidation','vrdashboard','vrstartup','vrscene'
        })) {
            throw 'Unexpected client remains after one-shot shutdown.'
        }
    } finally { foreach ($handle in $handles) { $handle.Dispose() } }
}

function Assert-BootExit($Boot,$Connected,$Tail,$Aliases=@{}) {
    $prefix = '^[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d\d:\d\d:\d\d\.\d{3} \[Info\] - '
    $quit = $exited = $false
    $disconnected = @{}
    foreach ($line in $Tail -split '\r?\n') {
        if (!$line) { continue }
        if ($exited -or $line -match 'startup\s+with\s+PID|watchdog timeout|new\s+connect|connect\s+message|VRApplication_|Process\s*Connect|SetApplicationPid|scene application|scene process') {
            throw 'Unexpected activity during shutdown.'
        }
        if ($line -match 'quit all') {
            if ($quit -or $line -cnotmatch ($prefix + "Process $($Boot.MonitorId): vrmonitor has initiated a quit all$")) {
                throw 'Unattributed quit.'
            }
            $quit = $true
        } elseif ($line -match 'Process\s*Disconnect') {
            if (!$quit) { throw 'Premature client disconnect.' }
            if ($line -cmatch ($prefix + 'AppInfoManager\.ProcessDisconnected processid=([1-9]\d*) eLaunchingApp=LaunchingApp_None$')) {
                $id = [int]$Matches[1]
                if (!$Connected[$id] -or $disconnected[$id]) { throw 'Unmatched disconnect.' }
                $disconnected[$id] = $true
            } elseif ($line -cmatch ($prefix + 'AppInfoManager\.ProcessDisconnected: Clearing application (\S+) PID (?:was ([1-9]\d*)|because ([1-9]\d*) has exited)$')) {
                $id = [int]($Matches[2] + $Matches[3])
                $app = $Connected[$id]
                $cleared = $Matches[1]
                $assignedAlias = $false
                if ($app -ceq 'openvr.component.vrwebhelper') {
                    foreach ($alias in $Aliases.Keys) {
                        if ([string]::Equals($cleared,$alias,[StringComparison]::Ordinal)) {
                            if ($Aliases[$alias] -ne $id) {
                                throw "Unmatched application cleanup. $alias assigned to PID $($Aliases[$alias]), cleared for PID $id."
                            }
                            $assignedAlias = $true
                            break
                        }
                    }
                }
                if (!$disconnected[$id] -or ($cleared -cne $app -and !$assignedAlias)) {
                    throw 'Unmatched application cleanup.'
                }
            } else { throw 'Malformed disconnect.' }
        } elseif ($line -match 'graceful exit') {
            if (!$quit -or $line -cnotmatch ($prefix + '\[vrserver\] Graceful exit$')) { throw 'Unexpected exit.' }
            $exited = $true
        }
    }
    if (!$exited -or !$Connected.Count -or $disconnected.Count -ne $Connected.Count) { throw 'Unconfirmed graceful exit.' }
}

function Invoke-BootShutdown($Boot) {
    $Boot.CleanupSnapshots = @()
    $Boot.PreQuitLog = $null
    $first = Get-BootSnapshot $Boot
    $second = Get-BootSnapshot $Boot
    if (($first.Processes | ConvertTo-Json -Compress) -cne ($second.Processes | ConvertTo-Json -Compress)) {
        throw 'Changed boot identities.'
    }
    Assert-BootLogContinuity $first.Log $second.Log $second
    Request-BootQuit $Boot $second
    $final = Read-BootLog $Boot
    if (!$final.Text.StartsWith($second.Log.Text,[StringComparison]::Ordinal)) { throw 'Replaced server log.' }
    $tail = $final.Text.Substring($second.Log.Text.Length)
    Assert-BootExit $Boot $second.Connected $tail $second.Aliases
    [pscustomobject]@{
        GracefulExit=$true; ServerLog=$Boot.Log; BeforeSha256=$second.Log.Hash; FinalSha256=$final.Hash
        ServerPid=$second.ServerId; MonitorPid=$Boot.MonitorId; Processes=$second.Processes
    }
}
