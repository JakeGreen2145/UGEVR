function Get-PanelSimulatorConfig($Repo, $Overrides) {
    $evidence = Join-Path $Repo 'evidence'
    if (!$Overrides.Paths -or !$Overrides.Config -or !$Overrides.Logs -or !$Overrides.Runtime) {
        throw 'Missing isolated simulator environment.'
    }
    $paths = (Resolve-Path -LiteralPath $Overrides.Paths -ErrorAction Stop).ProviderPath
    $base = Split-Path $paths -Parent
    if ((Split-Path $base -Parent) -ne $evidence -or
        (Split-Path $base -Leaf) -notmatch '^openvr-[0-9a-f]{32}$' -or
        $paths -ne (Join-Path $base 'openvrpaths.vrpath') -or
        $Overrides.Config -ne (Join-Path $base 'config') -or
        $Overrides.Logs -ne (Join-Path $base 'logs')) {
        throw 'Expected the process-local test headset paths.'
    }
    $configFile = Join-Path $Overrides.Config 'steamvr.vrsettings'
    $driver = Join-Path $Repo 'diagnostics\test-hmd-driver\driver'
    $driverDll = Join-Path $driver 'bin\win64\driver_unityvrtest.dll'
    foreach ($path in @($evidence,$base,$paths,$Overrides.Config,$Overrides.Logs,$configFile,$driver,$driverDll)) {
        $item = Get-Item -LiteralPath $path -ErrorAction Stop
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Simulator path is a reparse point $path" }
    }
    $registry = Get-Content -LiteralPath $paths -Raw | ConvertFrom-Json
    $settings = Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json
    foreach ($entry in @(
        @{values=@($registry.runtime);expected=$Overrides.Runtime},
        @{values=@($registry.external_drivers);expected=$driver},
        @{values=@($registry.config);expected=$Overrides.Config},
        @{values=@($registry.log);expected=$Overrides.Logs}
    )) {
        if ($entry.values.Count -ne 1 -or $entry.values[0] -ne $entry.expected) {
            throw 'Unexpected OpenVR path registry.'
        }
    }
    if ($registry.jsonid -ne 'vrpathreg' -or $registry.version -ne 1 -or
        $settings.steamvr.forcedDriver -ne 'unityvrtest' -or
        !(Test-PanelBoolean $settings.steamvr.requireHmd $true) -or
        !(Test-PanelBoolean $settings.steamvr.neverKillProcesses $true) -or
        !(Test-PanelBoolean $settings.driver_unityvrtest.enable $true) -or
        !(Test-PanelBoolean $settings.driver_null.enable $false)) {
        throw 'Expected the isolated unityvrtest driver settings.'
    }
    @{
        Overrides=$Overrides; ConfigFile=$configFile; Paths=$paths; Driver=$driverDll
        ConfigHash=(Get-FileHash -LiteralPath $configFile).Hash
        PathsHash=(Get-FileHash -LiteralPath $paths).Hash
    }
}

function Test-PanelBoolean($Value, [bool]$Expected) {
    return $Value -is [bool] -and $Value -eq $Expected
}

function Assert-PanelProbe($Probe) {
    if ($Probe.serial -cne 'unityvr-diagnostic-simulated-hmd-001' -or
        !(Test-PanelBoolean $Probe.connected $true) -or !(Test-PanelBoolean $Probe.valid $true) -or
        $Probe.trackingResult -ne 'Running_OK' -or $null -eq $Probe.focusProcess -or $Probe.focusProcess -ne 0) {
        throw 'Expected the exact connected, tracked and idle simulator.'
    }
}

function Confirm-PanelSimulator($Repo,$Config,$Attempt) {
    $overrides = $Config.Overrides
    $current = Get-PanelSimulatorConfig $Repo $overrides
    if ($Config.ConfigHash -ne $current.ConfigHash -or $Config.PathsHash -ne $current.PathsHash) {
        throw 'Isolated runtime settings changed during staging.'
    }
    $server = @(Get-Process -Name vrserver -ErrorAction SilentlyContinue)
    $monitor = @(Get-Process -Name vrmonitor -ErrorAction SilentlyContinue)
    $compositor = @(Get-Process -Name vrcompositor -ErrorAction SilentlyContinue)
    $bin = Join-Path $overrides.Runtime 'bin\win64'
    if ($server.Count -ne 1 -or $monitor.Count -ne 1 -or $compositor.Count -ne 1 -or
        $server[0].Path -ne (Join-Path $bin 'vrserver.exe') -or
        $monitor[0].Path -ne (Join-Path $bin 'vrmonitor.exe') -or
        $compositor[0].Path -ne (Join-Path $bin 'vrcompositor.exe')) {
        throw 'Running processes do not match the isolated SteamVR installation.'
    }
    $server,$monitor,$compositor = $server[0],$monitor[0],$compositor[0]
    $log = Join-Path $overrides.Logs 'vrserver.txt'
    $startup = "startup with PID=$($server.Id), config=$($overrides.Config),"
    $startups = @(Select-String -LiteralPath $log -SimpleMatch 'startup with PID=')
    if ($startups.Count -ne 1 -or !$startups[0].Line.Contains($startup) -or
        $server.StartTime.ToUniversalTime() -lt (Get-Item -LiteralPath $current.Paths).CreationTimeUtc -or
        $server.StartTime.ToUniversalTime() -lt (Get-Item -LiteralPath $current.ConfigFile).CreationTimeUtc -or
        !(Select-String -LiteralPath $log -Pattern "vrmonitor\.exe \(VRApplication_VRMonitor\).* $($monitor.Id)\s*$" -Quiet)) {
        throw 'Expected a fresh SteamVR process with the isolated config and monitor.'
    }
    $probeExe = Join-Path $Repo 'diagnostics\VRProbe\bin\Release\net10.0\VRProbe.exe'
    $receipt = Join-Path $Attempt 'simulator-probe.json'
    $probeProcess = Start-Process -FilePath $probeExe -WindowStyle Hidden -PassThru -RedirectStandardOutput $receipt
    if (!$probeProcess.WaitForExit(10000)) {
        $probeProcess.Kill()
        throw 'Simulator probe timed out.'
    }
    if ($probeProcess.ExitCode -ne 0) { throw "Simulator probe failed. See $receipt" }
    Assert-PanelProbe (Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json)
    $after = Get-PanelSimulatorConfig $Repo $overrides
    if ($server.HasExited -or $monitor.HasExited -or $compositor.HasExited -or
        $current.ConfigHash -ne $after.ConfigHash -or $current.PathsHash -ne $after.PathsHash) {
        throw 'Simulator isolation changed during the probe.'
    }
    @{
        serverPid=$server.Id; monitorPid=$monitor.Id; compositorPid=$compositor.Id
        serverStartUtc=$server.StartTime.ToUniversalTime().ToString('o')
        pathRegistry=$current.Paths; pathRegistrySha256=$current.PathsHash
        config=$current.ConfigFile; configSha256=$current.ConfigHash
        driverSha256=(Get-FileHash -LiteralPath $current.Driver).Hash
        startup=$startups[0].Line
    } | ConvertTo-Json | Set-Content -Encoding ASCII (Join-Path $Attempt 'simulator-isolation.json')
}
