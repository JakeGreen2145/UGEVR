param([string]$Runtime = (Join-Path (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath 'steamapps\common\SteamVR'),
      [switch]$SimulateHands,
      [switch]$ObservedLayout,
      [switch]$CantedEyes,
      [ValidateSet('quest3','quest2','quest3s','index','frame')][string]$HmdProfile,
      [switch]$TestTrackingLoss,
      [switch]$TestTrackingPause,
      [switch]$StartMonitorWithSlowShutdown,
      [switch]$RecordHandHaptics,
      [hashtable]$RefusalBoot,
      $PrivateBootConfinement)

# Run in a dedicated PowerShell process. Its children inherit the overrides.
& {
    $ErrorActionPreference = 'Stop'
    if ($null -ne $RefusalBoot -and (!$StartMonitorWithSlowShutdown -or $RefusalBoot.Count)) {
        throw 'Refusal recovery requires a fresh empty boot token and monitor launch.'
    }
    if ($ObservedLayout -and !$SimulateHands) { throw 'ObservedLayout requires SimulateHands.' }
    if ($RecordHandHaptics -and (!$SimulateHands -or $HmdProfile)) {
        throw 'RecordHandHaptics requires SimulateHands without a named profile.'
    }
    $repo = Split-Path $PSScriptRoot -Parent
    . "$PSScriptRoot/IsolatedSteamVRDriverSettings.ps1"
    if ($StartMonitorWithSlowShutdown -and
        !(Test-Path -LiteralPath "$PSScriptRoot/Assert-SteamVRDriverInventory.ps1" -PathType Leaf)) {
        throw 'The independent SteamVR server driver audit is required before startup.'
    }
    if ($null -ne $PrivateBootConfinement -and $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -cne '1') {
        throw 'Private boot confinement requires no-sweep scope.'
    }
    if (Test-Path -LiteralPath "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1") { & "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1" }
    $driver = Join-Path $repo 'diagnostics\test-hmd-driver\driver'
    $runtimePath = (Resolve-Path -LiteralPath $Runtime).ProviderPath
    if ($null -ne $PrivateBootConfinement) {
        if ($null -eq $RefusalBoot -or !$StartMonitorWithSlowShutdown -or !$SimulateHands) {
            throw 'Private boot confinement is only for the fixed boot-only ownership path.'
        }
        . "$PSScriptRoot/PrivateBootConfinement.ps1"
        if ((Assert-PrivateBootInventory $PrivateBootConfinement (Get-BootPlatformSources) $repo) -ne $runtimePath) {
            throw 'Private runtime changed before setup.'
        }
    }
    $disabledDrivers = @(Get-IsolatedSteamVRDisabledDrivers $runtimePath -ProviderFreeRuntime:($null -ne $PrivateBootConfinement))
    if ($SimulateHands) {
        $bindings = @('unityvrtest_profile.json','legacy.json')
        if ($RecordHandHaptics) { $bindings += 'haptic_profile.json','haptic_legacy.json' }
        foreach ($resource in $bindings) {
            if (!(Test-Path -LiteralPath (Join-Path $driver "resources/input/$resource") -PathType Leaf)) {
                throw "Missing simulator binding $resource"
            }
        }
    }
    foreach ($file in @((Join-Path $driver 'bin\win64\driver_unityvrtest.dll'),
                        (Join-Path $runtimePath 'bin\win64\vrmonitor.exe'))) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
    }
    if (Get-Process vrmonitor,vrserver,vrcompositor -ErrorAction SilentlyContinue) {
        throw 'Close SteamVR before setting up an isolated test headset.'
    }
    $base = Join-Path $repo ('evidence\openvr-' + [guid]::NewGuid().ToString('N'))
    $config = Join-Path $base 'config'
    $logs = Join-Path $base 'logs'
    $paths = Join-Path $base 'openvrpaths.vrpath'
    New-Item -ItemType Directory -Path $config,$logs | Out-Null
    $registry = @{
        jsonid='vrpathreg'; version=1; runtime=@($runtimePath)
        external_drivers=@($driver); config=@($config); log=@($logs)
    }
    $settings = @{
        # The controller owns game shutdown. Keep SteamVR from forcibly
        # terminating processes when the simulator is asked to quit.
        steamvr=@{forcedDriver='unityvrtest'; activateMultipleDrivers=$false; requireHmd=$true; enableHomeApp=$false; showMirrorView=$false; neverKillProcesses=$true}
        driver_unityvrtest=@{enable=$true; simulateHands=$SimulateHands.IsPresent; observedLayout=$ObservedLayout.IsPresent; cantedEyes=$CantedEyes.IsPresent; testTrackingLoss=($TestTrackingLoss -or $TestTrackingPause); testTrackingPause=$TestTrackingPause.IsPresent}; driver_null=@{enable=$false}
    }
    foreach ($name in $disabledDrivers) { $settings["driver_$name"] = @{enable=$false} }
    if ($RecordHandHaptics) { $settings.driver_unityvrtest.recordHandHaptics = $true }
    if ($HmdProfile) {
        if ($CantedEyes -or !$SimulateHands) { throw 'Named profiles require diagnostic hands and own their optics.' }
        $table = Get-Content -LiteralPath "$repo/diagnostics/test-hmd-driver/profiles.json" -Raw | ConvertFrom-Json
        $slot = [array]::IndexOf($table.profiles.id, $HmdProfile.ToLowerInvariant()) + 1
        if (!$slot) { throw 'Unknown diagnostic profile' }
        $settings.driver_unityvrtest.profileSlot=$slot
    }
    if ($SimulateHands) {
        # Keep startup overlays from taking controller focus during an unattended run.
        $settings.dashboard=@{enableDashboard=$false}
        $settings.steamvr.startDashboardFromAppLaunch=$false
        # Stationary test hands otherwise lose their roles after five idle minutes.
        $settings.power=@{turnOffControllersTimeout=3600.0}
    }
    [IO.File]::WriteAllText($paths, ($registry | ConvertTo-Json))
    $initialSettings = $settings | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $base 'bootstrap-settings.json'), $initialSettings)
    [IO.File]::WriteAllText((Join-Path $config 'steamvr.vrsettings'), $initialSettings)
    # Only the disposable universe used by SimulatedHmd. Never write real room calibration.
    Copy-Item -LiteralPath (Join-Path $repo 'diagnostics/test-hmd-driver/chaperone_info.vrchap') -Destination $config
    $env:VR_PATHREG_OVERRIDE = $paths
    $env:VR_CONFIG_PATH = $config
    $env:VR_LOG_PATH = $logs
    $env:VR_OVERRIDE = $runtimePath
    Write-Output "Isolated OpenVR settings for this shell and its children in $base"
    if ($StartMonitorWithSlowShutdown) {
        # Some SteamVR builds spend ~40 seconds in quitall before notifying
        # clients. Restrict the diagnostic override to the monitor's children
        # and the monitor itself. Keep the server exit check in the stop script.
        $info = New-Object System.Diagnostics.ProcessStartInfo
        $info.FileName = Join-Path $runtimePath 'bin\win64\vrmonitor.exe'
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.WindowStyle = 'Hidden'
        $info.EnvironmentVariables['STEAMVR_DISABLE_THREAD_WATCHDOGS'] = '1'
        if ($null -ne $RefusalBoot) {
            . "$PSScriptRoot/RefusedHeadset.ps1"
            $ownership = New-RefusedHeadsetBoot -ProviderFreeRuntime:($null -ne $PrivateBootConfinement)
        }
        if ($null -ne $PrivateBootConfinement -and
            (Assert-PrivateBootInventory $PrivateBootConfinement (Get-BootPlatformSources) $repo) -ne $runtimePath) {
            throw 'Private runtime changed before monitor dispatch.'
        }
        if ($null -ne $PrivateBootConfinement) {
            Assert-PanelConfigContinuity $ownership.Policy (Get-BootPolicy -ProviderFreeRuntime)
        }
        $monitor = [Diagnostics.Process]::Start($info)
        try {
            if ($null -ne $RefusalBoot) {
                $ownership.MonitorId = $monitor.Id
                $ownership.MonitorTicks = $monitor.StartTime.ToUniversalTime().Ticks
                # Bind the initial server and compositor before admission. A partial
                # boot with no such pair cannot be recovered by this capability.
                $timer = [Diagnostics.Stopwatch]::StartNew()
                do {
                    $core = @(Get-Process | Where-Object ProcessName -In 'vrserver','vrcompositor')
                    if ($core.Count -ge 2) { break }
                    Start-Sleep -Milliseconds 200
                } while ($timer.Elapsed.TotalSeconds -lt 15)
                $ownership.Core = @($core | Select-Object Id,ProcessName,@{n='Ticks';e={$_.StartTime.ToUniversalTime().Ticks}})
                $RefusalBoot.Key = 'UGEVR.Refusal.' + [guid]::NewGuid().ToString('N')
                [AppDomain]::CurrentDomain.SetData($RefusalBoot.Key,$ownership)
            }
            Write-Output "Started isolated monitor PID $($monitor.Id) with SteamVR thread watchdogs suppressed for this test."
        } finally {
            $monitor.Dispose()
        }
    }
}
