. "$PSScriptRoot/../../scripts/IsolatedSteamVRDriverSettings.ps1"
. "$PSScriptRoot/StableSettings.ps1"

function Get-PanelSimulatorConfig($Repo, $Overrides, [switch]$ProviderFreeRuntime) {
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
    $bootstrapFile = Join-Path $base 'bootstrap-settings.json'
    $driver = Join-Path $Repo 'diagnostics\test-hmd-driver\driver'
    $driverDll = Join-Path $driver 'bin\win64\driver_unityvrtest.dll'
    foreach ($path in @($evidence,$base,$paths,$Overrides.Config,$Overrides.Logs,$configFile,$bootstrapFile,$driver,$driverDll)) {
        $item = Get-Item -LiteralPath $path -ErrorAction Stop
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Simulator path is a reparse point $path" }
    }
    $registry = Get-Content -LiteralPath $paths -Raw | ConvertFrom-Json
    $settings = Get-Content -LiteralPath $configFile -Raw | ConvertFrom-Json
    if ($ProviderFreeRuntime -and (@(Compare-Object -ReferenceObject @('jsonid','version','runtime','external_drivers','config','log') -DifferenceObject @($registry.PSObject.Properties.Name) -CaseSensitive).Count -or
            @('runtime','external_drivers','config','log' | Where-Object {
                $registry.PSObject.Properties[$_].Value -isnot [array]
            }).Count)) {
        throw 'Unexpected private boot registry fields or path types.'
    }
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
    $disabled = @(Get-IsolatedSteamVRDisabledDrivers $Overrides.Runtime -ProviderFreeRuntime:$ProviderFreeRuntime)
    Assert-IsolatedSteamVRDriverSettings $settings $disabled
    $stableSettings = Get-PanelStableSettings $settings
    $bootstrapSettings = Get-Content -LiteralPath $bootstrapFile -Raw | ConvertFrom-Json
    if ($stableSettings -cne (Get-PanelStableSettings $bootstrapSettings)) {
        throw 'Isolated runtime settings differ from the private bootstrap policy.'
    }
    @{
        Overrides=$Overrides; ConfigFile=$configFile; Paths=$paths; Driver=$driverDll
        BootstrapFile=$bootstrapFile; StableSettings=$stableSettings
        BootstrapHash=(Get-FileHash -LiteralPath $bootstrapFile).Hash
        DriverHash=(Get-FileHash -LiteralPath $driverDll).Hash
        ConfigHash=(Get-FileHash -LiteralPath $configFile).Hash
        PathsHash=(Get-FileHash -LiteralPath $paths).Hash
    }
}

function Assert-PanelConfigContinuity($Before,$After) {
    if ($Before.StableSettings -cne $After.StableSettings -or
        $Before.BootstrapHash -ne $After.BootstrapHash -or
        $Before.DriverHash -ne $After.DriverHash -or $Before.PathsHash -ne $After.PathsHash) {
        throw 'Isolated runtime policy or driver identity changed.'
    }
}

function Invoke-PanelDriverAudit($Repo,$Config,[int]$ServerPid) {
    $audit = Join-Path $Repo 'scripts/Assert-SteamVRDriverInventory.ps1'
    $overrides = $Config.Overrides
    $options = @{Log=(Join-Path $overrides.Logs 'vrserver.txt');ServerPid=$ServerPid
        Config=$overrides.Config;Runtime=$overrides.Runtime;Driver=$Config.Driver}
    & $audit @options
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
    Assert-PanelConfigContinuity $Config $current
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
        $server.StartTime.ToUniversalTime() -lt (Get-Item -LiteralPath $current.BootstrapFile).CreationTimeUtc -or
        !(Select-String -LiteralPath $log -Pattern "vrmonitor\.exe \(VRApplication_VRMonitor\).* $($monitor.Id)\s*$" -Quiet)) {
        throw 'Expected a fresh SteamVR process with the isolated config and monitor.'
    }
    $null = Invoke-PanelDriverAudit $Repo $current $server.Id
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
    if ($server.HasExited -or $monitor.HasExited -or $compositor.HasExited) {
        throw 'Simulator isolation changed during the probe.'
    }
    Assert-PanelConfigContinuity $current $after
    $driverAudit = Invoke-PanelDriverAudit $Repo $after $server.Id
    @{
        serverPid=$server.Id; monitorPid=$monitor.Id; compositorPid=$compositor.Id
        serverStartUtc=$server.StartTime.ToUniversalTime().ToString('o')
        pathRegistry=$current.Paths; pathRegistrySha256=$current.PathsHash
        config=$after.ConfigFile; configSha256=$after.ConfigHash
        configBeforeProbeSha256=$current.ConfigHash; bootstrapSha256=$after.BootstrapHash
        driverSha256=$after.DriverHash; driverAudit=$driverAudit
        startup=$startups[0].Line
    } | ConvertTo-Json -Depth 10 | Set-Content -Encoding UTF8 (Join-Path $Attempt 'simulator-isolation.json')
}
