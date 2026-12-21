# Exclusive validator only, in a new PowerShell process. No application or probe.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$priorBitmapSkip = [Environment]::GetEnvironmentVariable('UGEVR_SKIP_BITMAP_HOUSEKEEPING','Process')
$token = @{}
. "$PSScriptRoot/PrivateBootConfinement.ps1"
$mutex = New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$held = $false
try {
    $held = $mutex.WaitOne(0)
    if (!$held) { throw 'Another scenario is active.' }
    # The boot-only lease never covers pruning captures outside this session.
    $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING = '1'
    if (!$env:UGEVR_BOOT_CONFINEMENT_PATH -or !$env:UGEVR_BOOT_CONFINEMENT_SHA256) {
        throw 'Reviewed private boot confinement inputs are required.'
    }
    if (Get-ChildItem Env: | Where-Object Name -Match '^(VR_|XR_|STEAMVR_)') {
        throw 'Inherited runtime overrides are outside the private boot scope.'
    }
    $confinement = Read-PrivateBootBinding $env:UGEVR_BOOT_CONFINEMENT_PATH $env:UGEVR_BOOT_CONFINEMENT_SHA256
    $runtime = Assert-PrivateBootInventory $confinement (Get-BootPlatformSources) $repo
    $start = . "$PSScriptRoot/Use-IsolatedTestHeadset.ps1" -Runtime $runtime -SimulateHands -StartMonitorWithSlowShutdown -RefusalBoot $token -PrivateBootConfinement $confinement
    $base = Split-Path $env:VR_PATHREG_OVERRIDE -Parent
    Write-Output $base
    try {
        $start | Set-Content -LiteralPath "$base/start.log" -Encoding UTF8
        . "$PSScriptRoot/RefusedHeadset.ps1"
        $boot = [AppDomain]::CurrentDomain.GetData($token.Key)
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath $boot.Log) -or
               !(Select-String -LiteralPath $boot.Log -SimpleMatch 'Active HMD set to ' -Quiet) -or
               !(Select-String -LiteralPath $boot.Log -SimpleMatch 'vrcompositor.exe (VRApplication_Background)' -Quiet)) {
            if ($clock.Elapsed.TotalSeconds -ge 35) { throw 'Incomplete private boot.' }
            Start-Sleep -Milliseconds 250
        }
        # Allow the background web clients to finish connecting before taking the two snapshots.
        Start-Sleep -Seconds 8
        $policy = Get-BootPolicy -ProviderFreeRuntime
        Assert-PanelConfigContinuity $boot.Policy $policy
        $server = @(Get-Process -Name vrserver)
        if ($server.Count -ne 1) { throw 'Ambiguous server.' }
        $audit = Invoke-PanelDriverAudit $repo $policy $server[0].Id
        $audit | ConvertTo-Json | Set-Content -LiteralPath "$base/boot-inventory.json" -Encoding UTF8
    } catch {
        $_.Exception.Message | Set-Content -LiteralPath "$base/boot-refusal.txt" -Encoding UTF8
        throw
    } finally {
        $shutdown = & "$PSScriptRoot/Stop-RefusedTestHeadset.ps1" -Boot $token
        $shutdown | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$base/boot-shutdown.json" -Encoding UTF8
    }
    if ($shutdown.ServerPid -ne $audit.serverPid) { throw 'Server changed after inventory.' }
    $completed = & "$PSScriptRoot/Assert-SteamVRDriverInventory.ps1" -Log $shutdown.ServerLog -ServerPid $shutdown.ServerPid -Config $env:VR_CONFIG_PATH -Runtime $env:VR_OVERRIDE -Driver $policy.Driver -RequireExit -ExpectedSha256 $shutdown.FinalSha256
    $completed | ConvertTo-Json | Set-Content -LiteralPath "$base/boot-complete.json" -Encoding UTF8
    $completed
} finally {
    [Environment]::SetEnvironmentVariable('UGEVR_SKIP_BITMAP_HOUSEKEEPING',$priorBitmapSkip,'Process')
    if ($held) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
