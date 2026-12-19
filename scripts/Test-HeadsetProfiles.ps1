# Invoke in a dedicated shell so isolated SteamVR paths never escape.
param(
    [ValidateSet('quest3','quest2','quest3s','index','frame')][string[]]$Profile=@('quest3','quest2','quest3s','index','frame'),
    [ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedInputSha256,
    [switch]$OneShot
)
$ErrorActionPreference='Stop'
if (!$ExpectedInputSha256) { throw 'An independently staged profile input digest is required' }
if ($OneShot -and (!$PSBoundParameters.ContainsKey('Profile') -or $Profile.Count -ne 1)) {
    throw 'One-shot readback requires one explicitly named profile'
}
$repo=Split-Path $PSScriptRoot -Parent
$probe="$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
$pinReader="$PSScriptRoot/Get-HeadsetProfileInputPins.ps1"
$pins=& $pinReader
$build=$pins.build
if ($ExpectedInputSha256 -ne $pins.inputSha256) { throw 'Profile staging pin mismatch' }
function Assert-ProfileInputs($Folder) {
    if ((& $pinReader).inputSha256 -cne $pins.inputSha256) { throw 'Pinned profile inputs changed' }
    if ($Folder -and (Get-FileHash -LiteralPath "$Folder/config/chaperone_info.vrchap" -Algorithm SHA256).Hash -ne $pins.chaperoneSha256) {
        throw 'Private profile chaperone changed'
    }
}
$inventory="$PSScriptRoot/SmokeDriverInventory.ps1"
$mutex=New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$held=$false
$savedHousekeeping=$env:UGEVR_SKIP_BITMAP_HOUSEKEEPING
try {
    try { $held=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held=$true }
    if(!$held -or (Get-Process Firewatch,OuterWilds -ErrorAction SilentlyContinue)){throw 'Scenario active'}
    $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING='1'
    foreach($id in $Profile) {
        Assert-ProfileInputs
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $boot=@{}
        $folder=$admission=$client=$stop=$null
        $readback=$null
        $attempted=$checking=$false
        $target=$id.ToLowerInvariant()
        try {
            $startup=& "$PSScriptRoot/Use-IsolatedTestHeadset.ps1" -SimulateHands -HmdProfile $id -StartMonitorWithSlowShutdown -RefusalBoot $boot
            if (!$boot.Key) { throw 'Missing private boot capability' }
            $folder=Split-Path $env:VR_PATHREG_OVERRIDE -Parent
            $snapshot="$folder/probe.json"
            $startup | Set-Content -LiteralPath "$folder/start.log" -Encoding utf8
            $admission=& $inventory -Phase Admit -RunDirectory $folder -Headset $target -RefusalBoot $boot
            if ($admission -isnot [string] -or $admission -cnotmatch '^[a-f0-9]{64}$') { throw 'Missing admission hash' }
            if ($OneShot) {
                # Only a timeout marked by the owned capability can reopen the
                # pre-client route after beginning one-shot preparation.
                $attempted=$true
                $checking=$true
                Assert-ProfileInputs $folder
                & $inventory -Phase Check -RunDirectory $folder -Headset $target -ExpectedHash $admission
                $checking=$false
                $readback=& "$PSScriptRoot/Invoke-OneShotProfileReadback.ps1" -Probe $probe -Snapshot $snapshot -Boot $boot `
                    -ExpectedInputSha256 $pins.inputSha256
                $client=[ordered]@{pid=$readback.Id;startedUtc=$readback.StartedUtc;exitedUtc=$readback.ExitedUtc
                    build=$build;inputSha256=$pins.inputSha256;chaperoneSha256=$pins.chaperoneSha256
                    snapshotSha256=(Get-FileHash -LiteralPath $snapshot -Algorithm SHA256).Hash.ToLowerInvariant()}
            } else { do {
                Start-Sleep -Seconds 2
                $checking=$true
                Assert-ProfileInputs $folder
                & $inventory -Phase Check -RunDirectory $folder -Headset $target -ExpectedHash $admission
                $checking=$false
                $attempted=$true
                $child=Start-Process -FilePath $probe -WindowStyle Hidden -RedirectStandardOutput $snapshot -PassThru
                try {
                    $pidAtStart=$child.Id
                    $started=$child.StartTime.ToUniversalTime().ToString('o')
                    if(!$child.WaitForExit(12000)){ $child.Kill(); throw 'Readback timeout' }
                    $child.WaitForExit()
                    if(!$child.ExitCode){
                        $data=Get-Content -LiteralPath $snapshot -Raw | ConvertFrom-Json
                        if($data.valid -and $data.hands[0] -and $data.hands[1]){
                            $client=[ordered]@{pid=$pidAtStart;startedUtc=$started
                                exitedUtc=$child.ExitTime.ToUniversalTime().ToString('o');build=$build
                                inputSha256=$pins.inputSha256;chaperoneSha256=$pins.chaperoneSha256
                                snapshotSha256=(Get-FileHash -LiteralPath $snapshot -Algorithm SHA256).Hash.ToLowerInvariant()}
                            break
                        }
                    }
                } finally { $child.Dispose() }
            } while($clock.Elapsed.TotalSeconds -lt 45) }
            $checking=$true
            Assert-ProfileInputs $folder
            & $inventory -Phase Check -RunDirectory $folder -Headset $target -ExpectedHash $admission
            $checking=$false
            if (!$client) { throw "No successful readback client for $id" }
            $receipt=& python "$repo/diagnostics/hmd_profiles.py" $id.ToLowerInvariant() $snapshot
            if($LASTEXITCODE){throw "Readback failed for $id"}
            $client | ConvertTo-Json -Compress | Set-Content -LiteralPath "$folder/probe-client.json" -Encoding utf8
        } finally {
            $readinessTimedOut=$false
            if ($OneShot -and $boot.Key -and $attempted -and !$checking -and !$readback) {
                $owned=[AppDomain]::CurrentDomain.GetData($boot.Key)
                $readinessTimedOut=$owned -and $owned.ReadinessTimedOut -and !$owned.ReadbackAttempted
            }
            if ($readinessTimedOut) {
                # A cleanup refusal must not mask the original readiness timeout.
                try {
                    Assert-ProfileInputs $folder
                    & $inventory -Phase Check -RunDirectory $folder -Headset $target -ExpectedHash $admission
                    $stop=& "$PSScriptRoot/Stop-SmokeHeadset.ps1" -Boot $boot -ClientAttempted $false
                    $stop | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$folder/shutdown.json" -Encoding utf8
                } catch {
                    Write-Warning "Readiness timeout cleanup refused. Preserve the private session evidence. $($_.Exception.Message)" -WarningAction Continue
                }
            } elseif ($boot.Key -and !($attempted -and $checking) -and (!$OneShot -or !$attempted -or $readback)) {
                if ($attempted) { Assert-ProfileInputs $folder }
                $stopOptions=@{Boot=$boot;ClientAttempted=$attempted;RunDirectory=$folder;Headset=$target;Admission=$admission}
                if ($readback) { $stopOptions.ProfileReadback=$readback }
                $stop=& "$PSScriptRoot/Stop-SmokeHeadset.ps1" @stopOptions
                if (!$folder) { $folder=Split-Path $stop.ServerLog -Parent | Split-Path -Parent }
                $stop | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$folder/shutdown.json" -Encoding utf8
            }
        }
        if(!$stop.GracefulExit){throw 'Shutdown mismatch'}
        Assert-ProfileInputs $folder
        $proof=& $inventory -Phase Complete -RunDirectory $folder -Headset $target -ExpectedHash $admission
        $result=[ordered]@{observed=($receipt | ConvertFrom-Json); build=$build; stopped=$true; elapsedMs=$clock.ElapsedMilliseconds
            driverIsolation=$proof.driverIsolation;inventorySha256=$proof.inventorySha256}
        $json=$result | ConvertTo-Json -Depth 6 -Compress
        $json | Set-Content -LiteralPath "$folder/receipt.json" -Encoding utf8
        Write-Output $json
    }
} finally {
    $env:UGEVR_SKIP_BITMAP_HOUSEKEEPING=$savedHousekeeping
    if($held){$mutex.ReleaseMutex()}
    $mutex.Dispose()
}
