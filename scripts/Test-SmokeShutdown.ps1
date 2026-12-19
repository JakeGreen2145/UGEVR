# Offline call-order checks. Run isolated copies with synthetic commands only.
$ErrorActionPreference='Stop'
$sandbox=Join-Path ([IO.Path]::GetTempPath()) ('smoke-stop-'+[guid]::NewGuid().ToString('N'))
$scripts=Join-Path $sandbox 'scripts'
$session=Join-Path $sandbox 'evidence\openvr-fixture'
$savedPath=$env:PATH
$savedLocal=$env:LOCALAPPDATA
$savedRegistry=$env:VR_PATHREG_OVERRIDE
$checkOptedInStore=$false
function Write-Fixture($Name,$Content) {
    $path=Join-Path $sandbox $Name
    $null=[IO.Directory]::CreateDirectory((Split-Path $path -Parent))
    [IO.File]::WriteAllText($path,$Content)
}
function Get-Process($Name,$ErrorAction) {
    if (!$Name -and $case -eq 'active') { [pscustomobject]@{ProcessName='Firewatch'} }
}
function Get-PSDrive($Name) { [pscustomobject]@{Free=100GB} }
function Test-Path($LiteralPath,$PathType) {
    if ($LiteralPath -in 'X:\UGEVR\RawStereo','X:\UGEVR\mock') { return !$PathType -or $PathType -eq 'Container' }
    Microsoft.PowerShell.Management\Test-Path @PSBoundParameters
}
function Get-Command($Name,$CommandType,$ErrorAction) {
    if ($Name -ne 'python' -or $CommandType -ne 'Application') { throw 'Unexpected fixture lookup' }
    [pscustomobject]@{Source='fake-housekeeping.exe'}
}
function Set-Content($LiteralPath,$Encoding) {
    if ($case -eq 'write' -and $LiteralPath -like '*start.log') { throw 'No startup receipt' }
    $input | Microsoft.PowerShell.Management\Set-Content -LiteralPath $LiteralPath -Encoding $Encoding
}
function Start-Sleep($Seconds,$Milliseconds) {
    if ($case -eq 'pose') { [IO.File]::WriteAllText("$sandbox/diagnostics/test-hmd-driver/pose.txt",'changed') }
    if ($Milliseconds -and $case -like 'oneshot-readiness*') {
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds $Milliseconds
    }
}
function Start-Process($FilePath,$ArgumentList,$WindowStyle,$RedirectStandardOutput,[switch]$PassThru) {
    if ($FilePath -eq 'fake-housekeeping.exe') {
        $events.Add('sweep')
        Write-Fixture 'UGEVR/raw-bmp-prune.json' 'synthetic sweep stamp'
        Write-Fixture 'fake-bitmap-store/retained.bmp' 'synthetic sweep changed the capture'
    } elseif ($FilePath -eq 'robocopy.exe') {
        $null=[IO.Directory]::CreateDirectory($root)
        [IO.File]::WriteAllText("$root/Firewatch.exe",'fake')
    } elseif ($FilePath -like '*VRProbe.exe') {
        if ($Case -like 'oneshot-*' -and $ArgumentList) { throw 'One-shot probe had arguments' }
        $events.Add('probe')
        if ($case -eq 'oneshot-spawn') { throw 'Ambiguous process start' }
        $renderer=[int]($case -eq 'oneshot-renderer')
        [IO.File]::WriteAllText($RedirectStandardOutput,(@{valid=$true;hands=@($true,$true)
            serial='unityvr-diagnostic-simulated-hmd-001';focusProcess=0;lastRenderer=$renderer
            timestamp='2026-12-19T03:09:48.500Z'} | ConvertTo-Json -Compress))
        if ($case -eq 'afterpose') { [IO.File]::WriteAllText("$sandbox/diagnostics/test-hmd-driver/pose.txt",'changed after probe') }
    } else { throw 'Unexpected fixture command' }
    $fake=[pscustomobject]@{ExitCode=0;Id=101;StartTime=[datetime]'2026-12-19T03:09:48Z';ExitTime=[datetime]'2026-12-19T03:09:49Z'}
    $fake | Add-Member ScriptMethod WaitForExit { if ($args.Count) { return $case -ne 'oneshot-timeout' } }
    $fake | Add-Member ScriptMethod Kill { throw 'Unexpected termination request' }
    $fake | Add-Member ScriptMethod Refresh {}
    $fake | Add-Member ScriptMethod Dispose {}
    $fake
}
function python {
    $global:LASTEXITCODE=0
    if ($args[0] -like '*hmd_profiles.py') { return '{}' }
    if ($args[0] -notlike '*smoke_watchdog.py') { throw 'Unexpected fixture worker' }
    $events.Add('worker')
    [IO.File]::WriteAllText("$base/result.json",(@{passed=$true;restored=$true
        saveIsolation=@{run=$saveRun;isolated=$true;fixture='fake'}} | ConvertTo-Json))
}
function Assert-Route($Runner,$Case,$Expected) {
    $events=[Collections.Generic.List[string]]::new()
    $failed=$false
    $savedSkip=$env:UGEVR_SKIP_BITMAP_HOUSEKEEPING
    try {
        if ($Runner -eq 'profiles') {
            $expectedPins=if ($Case -eq 'badpin') { '0'*64 } else { (& "$scripts/Get-HeadsetProfileInputPins.ps1").inputSha256 }
            if ($Case -eq 'nopin') { $null=& "$scripts/Test-HeadsetProfiles.ps1" -Profile quest3 }
            elseif ($Case -eq 'oneshot-matrix') {
                $null=& "$scripts/Test-HeadsetProfiles.ps1" -Profile quest3,index -ExpectedInputSha256 $expectedPins -OneShot
            }
            elseif ($Case -like 'oneshot-*') {
                $null=& "$scripts/Test-HeadsetProfiles.ps1" -Profile quest3 -ExpectedInputSha256 $expectedPins -OneShot
            }
            else { $null=& "$scripts/Test-HeadsetProfiles.ps1" -Profile quest3 -ExpectedInputSha256 $expectedPins }
        } else {
            $out=& "$scripts/Invoke-SimulatedSmoke.ps1" -Game Firewatch -Fixtures $sandbox -Package $sandbox -Store $sandbox
            $report=$out | ConvertFrom-Json
            $failed=!$report.passed
        }
    } catch { $failed=$true; $reason=$_.Exception.Message }
    if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -ne $savedSkip) { throw 'Housekeeping suppression leaked out of the profile runner' }
    if (($events -join ',') -cne $Expected -or $failed -ne ($Case -notin 'success','oneshot-success')) {
        throw "$Runner $Case got $events expected $Expected failed=$failed $reason $out"
    }
    if ($Case -like 'oneshot-readiness*' -and $reason -cne 'Simulator hands did not settle before the one-shot readback deadline.') {
        throw "Original readiness failure lost: $reason"
    }
    if ($Case -eq 'oneshot-spawn') {
        $owned=[AppDomain]::CurrentDomain.GetData('UGEVR.Refusal.'+('a'*32))
        if ($reason -cne 'Ambiguous process start' -or !$owned.ReadbackAttempted) {
            throw 'Ambiguous process start did not leave attempted state.'
        }
    }
    if ($Runner -eq 'profiles' -and $Case -in 'nopin','badpin') {
        $expectedReason=if ($Case -eq 'nopin') {
            'An independently staged profile input digest is required'
        } else { 'Profile staging pin mismatch' }
        if ($reason -cne $expectedReason) { throw "Wrong preboot refusal: $reason" }
        "PASS profiles ${Case}: $reason, startup calls=0"
    }
    if ($Runner -eq 'game') {
        if ($Case -in 'early','unowned','late','active' -and
            ($report.runtimeStopped -or !$report.shutdownFailure -or $report.copyRemoved)) { throw 'Unverified run lost' }
        if ($Case -in 'mixed','partial','write','save' -and
            (!$report.runtimeStopped -or !(Test-Path -LiteralPath "$($report.evidence)/shutdown.json"))) {
            throw 'Missing refusal receipt'
        }
    }
}
function Assert-NoHousekeepingWrites([string]$Phase) {
    if (!$checkOptedInStore) { return }
    if ($events.Contains('sweep') -or
        (Test-Path -LiteralPath "$sandbox/UGEVR/raw-bmp-prune.json") -or
        [IO.File]::ReadAllText("$sandbox/fake-bitmap-store/retained.bmp") -cne 'retained capture' -or
        [IO.File]::ReadAllText("$sandbox/UGEVR/raw-bmp-root.txt") -cne 'X:\UGEVR\RawStereo') {
        throw "Unexpected opted-in housekeeping side effect during $Phase"
    }
    $noWritePhases.Add($Phase)
}
try {
    $null=[IO.Directory]::CreateDirectory($session)
    $env:LOCALAPPDATA=$sandbox
    Write-Fixture 'UGEVR/raw-bmp-root.txt' 'X:\UGEVR\mock'
    foreach ($file in 'Firewatch/Firewatch.exe','controller/UGEVR.Controller.exe',
        'diagnostics/test-hmd-driver/driver/bin/win64/driver_unityvrtest.dll',
        'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe','diagnostics/VRProbe/bin/Release/net10.0/VRProbe.dll',
        'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.deps.json','diagnostics/VRProbe/bin/Release/net10.0/VRProbe.runtimeconfig.json',
        'diagnostics/VRProbe/bin/Release/net10.0/openvr_api.dll','diagnostics/test-hmd-driver/pose.txt',
        'diagnostics/test-hmd-driver/profiles.json','diagnostics/test-hmd-driver/chaperone_info.vrchap',
        'diagnostics/test-hmd-driver/driver/driver.vrdrivermanifest',
        'diagnostics/test-hmd-driver/driver/resources/settings/default.vrsettings',
        'diagnostics/test-hmd-driver/driver/resources/input/legacy.json',
        'diagnostics/test-hmd-driver/driver/resources/input/unityvrtest_profile.json',
        'evidence/openvr-fixture/config/chaperone_info.vrchap') {
        Write-Fixture $file 'fixture'
    }
    foreach ($name in 'Invoke-SimulatedSmoke.ps1','Test-HeadsetProfiles.ps1','Stop-SmokeHeadset.ps1',
        'Get-HeadsetProfileInputPins.ps1','Invoke-BitmapHousekeeping.ps1','Invoke-OneShotProfileReadback.ps1','Stop-OneShotProfileHeadset.ps1') {
        $source=Get-Content -LiteralPath "$PSScriptRoot/$name" -Raw
        Write-Fixture "scripts/$name" ($source.Replace('Local\UGEVR-Smoke',('Local\'+(Split-Path $sandbox -Leaf))))
    }
    $manifestPath="$sandbox/staging.json"
    $stage=& "$scripts/Get-HeadsetProfileInputPins.ps1" -ManifestPath $manifestPath
    if ((Get-FileHash -LiteralPath $manifestPath).Hash -ne $stage.inputSha256) { throw 'Manifest was not hashed as retained' }
    $duplicateRefused=$false
    try { $null=& "$scripts/Get-HeadsetProfileInputPins.ps1" -ManifestPath $manifestPath }
    catch [IO.IOException] { $duplicateRefused=$true }
    if (!$duplicateRefused -or (Get-FileHash -LiteralPath $manifestPath).Hash -ne $stage.inputSha256) {
        throw 'Staging manifest overwrite was not refused'
    }
    Write-Fixture 'scripts/Use-IsolatedTestHeadset.ps1' @'
param([hashtable]$RefusalBoot)
$events.Add('start')
if ($Runner -eq 'profiles') {
    if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -ne '1') { throw 'Profile startup housekeeping not suppressed' }
    & "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1"
    Assert-NoHousekeepingWrites 'startup'
}
if ($RefusalBoot.Count -or $case -eq 'early') { throw 'No startup token' }
$env:VR_PATHREG_OVERRIDE="$session/openvrpaths.vrpath"
$RefusalBoot.Key='UGEVR.Refusal.'+('a'*32)
[AppDomain]::CurrentDomain.SetData($RefusalBoot.Key,@{MonitorTicks=1;Hashes=@{}})
if ($case -eq 'partial') { throw 'Failed after token' }
'startup'
'@
    Write-Fixture 'scripts/RefusedHeadset.ps1' @'
function Read-BootLog($Boot) { @{Text="test`n"} }
function Test-ProfileDeviceReadiness($Content,$MonitorTicks,$ObservedTicks) {
    return $case -notlike 'oneshot-readiness*'
}
function Get-BootSnapshot($Boot) {
    if ($Boot.ProfileReadback) {
        $events.Add('lifecycle')
        if ($case -eq 'oneshot-life') { throw 'Missing proven one-shot disconnect' }
    } else { $events.Add('snapshot') }
    @{Log=@{Text="test`n"}}
}
function Write-BootOwnership($Boot,$Reason) {
    if ($Reason) { $events.Add('cleanup-refused') }
}
function Invoke-BootShutdown($Boot) {
    if (!$Boot.ProfileReadback -or [AppDomain]::CurrentDomain.GetData('UGEVR.Refusal.'+('a'*32))) {
        throw 'Missing proof or unspent capability'
    }
    $events.Add('one-shot-stop')
    if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -ne '1') { throw 'One-shot shutdown housekeeping not suppressed' }
    & "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1"
    Assert-NoHousekeepingWrites 'teardown'
    if ($case -eq 'oneshot-cleanup') { throw 'Unmatched application cleanup' }
    [pscustomobject]@{GracefulExit=$true}
}
'@
    Write-Fixture 'scripts/SmokeSaveIsolation.ps1' @'
function Invoke-SmokeSaveIsolation($Action,$Game,$Run) {
    if ($Action -ne 'preflight') { $events.Add($Action) }
    if ($Action -eq 'prepare' -and $case -eq 'save') { throw 'Fixture refusal' }
    @{fixture='fake';saveHashes=1}
}
'@
    Write-Fixture 'scripts/SmokeDriverInventory.ps1' @'
param($Phase,$RunDirectory,$Headset,$ExpectedHash,$RefusalBoot)
$events.Add($Phase)
if ($Phase -eq 'Admit') {
    if ($RefusalBoot.Key -ne ('UGEVR.Refusal.'+('a'*32)) -or $case -in 'mixed','unowned') { throw 'Admission refusal' }
    return ('a'*64)
}
if ($ExpectedHash -ne ('a'*64)) { throw 'Unbound check' }
if (($Phase -eq 'BeforeStop' -and $case -eq 'late') -or
    ($Phase -eq 'Check' -and ($case -eq 'first' -or ($case -eq 'after' -and $events.Contains('probe'))))) {
    throw 'New driver'
}
if ($Phase -eq 'Complete') { @{driverIsolation=@{}; inventorySha256='fixture'} }
'@
    Write-Fixture 'scripts/Stop-RefusedTestHeadset.ps1' @'
param($Boot)
if ($Boot.Key -ne ('UGEVR.Refusal.'+('a'*32))) { throw 'Wrong boot' }
$owned=[AppDomain]::CurrentDomain.GetData($Boot.Key)
[AppDomain]::CurrentDomain.SetData($Boot.Key,$null)
if (!$owned -or $owned.ReadbackAttempted) { throw 'Expected the unattempted original boot' }
if ($case -like 'oneshot-readiness*' -and !$owned.ReadinessTimedOut) { throw 'Missing readiness timeout proof' }
$events.Add('refuse')
if ($case -in 'unowned','oneshot-readiness-cleanup') { throw 'Unknown owner' }
@{GracefulExit=$true;ServerLog="$session/logs/vrserver.txt"}
'@
    Write-Fixture 'scripts/Stop-IsolatedTestHeadset.ps1' @'
$events.Add('ordinary')
if ($Runner -eq 'profiles') {
    if ($env:UGEVR_SKIP_BITMAP_HOUSEKEEPING -ne '1') { throw 'Profile shutdown housekeeping not suppressed' }
    & "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1"
    Assert-NoHousekeepingWrites 'teardown'
}
@{GracefulExit=$true}
'@
    foreach ($runner in 'profiles','game') {
        Assert-Route $runner early 'start'
        Assert-Route $runner partial 'start,refuse'
        Assert-Route $runner write 'start,refuse'
        Assert-Route $runner mixed 'start,Admit,refuse'
        Assert-Route $runner unowned 'start,Admit,refuse'
        $sequence=if ($runner -eq 'profiles') { 'start,Admit,Check,probe,Check' } else { 'start,Admit,prepare,worker,restore' }
        Assert-Route $runner late "$sequence,BeforeStop"
        Assert-Route $runner active "$sequence,BeforeStop"
        Assert-Route $runner success "$sequence,BeforeStop,ordinary,Complete"
    }
    Assert-Route profiles first 'start,Admit,Check,refuse'
    Assert-Route profiles after 'start,Admit,Check,probe,Check'
    Assert-Route profiles badpin ''
    Assert-Route profiles nopin ''
    Assert-Route profiles pose 'start,Admit,refuse'
    Assert-Route profiles afterpose 'start,Admit,Check,probe'
    Assert-Route profiles oneshot-matrix ''
    Assert-Route profiles oneshot-readiness 'start,Admit,Check,Check,refuse'
    Assert-Route profiles oneshot-readiness-cleanup 'start,Admit,Check,Check,refuse'
    Assert-Route profiles oneshot-spawn 'start,Admit,Check,snapshot,probe'
    Assert-Route profiles oneshot-timeout 'start,Admit,Check,snapshot,probe'
    Assert-Route profiles oneshot-renderer 'start,Admit,Check,snapshot,probe'
    Assert-Route profiles oneshot-life 'start,Admit,Check,snapshot,probe,lifecycle'
    Assert-Route profiles oneshot-cleanup 'start,Admit,Check,snapshot,probe,lifecycle,Check,BeforeStop,one-shot-stop,cleanup-refused'
    Assert-Route game save 'start,Admit,prepare,restore,refuse'
    $configured=Join-Path $sandbox 'UGEVR/raw-bmp-root.txt'
    $stamp=Join-Path $sandbox 'UGEVR/raw-bmp-prune.json'
    Write-Fixture 'UGEVR/raw-bmp-root.txt' 'X:\UGEVR\RawStereo'
    Write-Fixture 'fake-bitmap-store/retained.bmp' 'retained capture'
    $noWritePhases=[Collections.Generic.List[string]]::new()
    $checkOptedInStore=$true
    # Keep the game fixture separate from this opted-in profile workstation.
    Assert-Route profiles success 'start,Admit,Check,probe,Check,BeforeStop,ordinary,Complete'
    if (($noWritePhases -join ',') -cne 'startup,teardown' -or
        [IO.File]::ReadAllText($configured) -cne 'X:\UGEVR\RawStereo') { throw 'Missing opted-in no-write controls' }
    $noWritePhases.Clear()
    Assert-Route profiles oneshot-success 'start,Admit,Check,snapshot,probe,lifecycle,Check,BeforeStop,one-shot-stop,Complete'
    if (($noWritePhases -join ',') -cne 'startup,teardown') { throw 'Missing one-shot no-write controls' }
    'PASS opted-in startup and teardown: zero sweeps, no stamp, unchanged capture and settings'
    $events=[Collections.Generic.List[string]]::new()
    $savedSkip=$env:UGEVR_SKIP_BITMAP_HOUSEKEEPING
    try {
        $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING=$null
        & "$scripts/Invoke-BitmapHousekeeping.ps1"
        if (($events -join ',') -cne 'sweep' -or !(Test-Path -LiteralPath $stamp) -or
            [IO.File]::ReadAllText("$sandbox/fake-bitmap-store/retained.bmp") -cne 'synthetic sweep changed the capture') {
            throw 'Unrelated housekeeping was not preserved'
        }
        'PASS unrelated opted-in control: simulated sweep wrote stamp and capture sentinel'
    } finally { $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING=$savedSkip }
    'PASS offline smoke shutdown routes'
} finally {
    $env:PATH=$savedPath
    $env:LOCALAPPDATA=$savedLocal
    $env:VR_PATHREG_OVERRIDE=$savedRegistry
    $resolved=(Resolve-Path -LiteralPath $sandbox).ProviderPath
    if ($resolved -eq $sandbox -and (Split-Path $resolved -Leaf) -cmatch '^smoke-stop-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
