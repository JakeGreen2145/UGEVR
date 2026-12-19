# Invoke in a dedicated shell so isolated SteamVR paths never escape.
param([ValidateSet('quest3','quest2','quest3s','index','frame')][string[]]$Profile=@('quest3','quest2','quest3s','index','frame'))
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$driver="$repo/diagnostics/test-hmd-driver/driver/bin/win64/driver_unityvrtest.dll"
$probe="$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
$files=@($driver,$probe,[IO.Path]::ChangeExtension($probe,'dll'))
function Get-ProfileBuildHashes { (Get-FileHash -LiteralPath $files -Algorithm SHA256).Hash -join '/' }
$build=Get-ProfileBuildHashes
$inventory="$PSScriptRoot/SmokeDriverInventory.ps1"
$mutex=New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$held=$false
try {
    try { $held=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held=$true }
    if(!$held -or (Get-Process Firewatch,OuterWilds -ErrorAction SilentlyContinue)){throw 'Scenario active'}
    foreach($id in $Profile) {
        if((Get-ProfileBuildHashes) -ne $build){throw 'Build changed'}
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $startup=& "$PSScriptRoot/Use-IsolatedTestHeadset.ps1" -SimulateHands -HmdProfile $id -StartMonitorWithSlowShutdown
        try {
            $folder=Split-Path $env:VR_PATHREG_OVERRIDE -Parent
            $snapshot="$folder/probe.json"
            $startup | Set-Content -LiteralPath "$folder/start.log" -Encoding utf8
            $target=$id.ToLowerInvariant()
            $admission=& $inventory -Phase Admit -RunDirectory $folder -Headset $target
            do {
                Start-Sleep -Seconds 2
                & $inventory -Phase Check -RunDirectory $folder -Headset $target -ExpectedHash $admission
                $child=Start-Process -FilePath $probe -WindowStyle Hidden -RedirectStandardOutput $snapshot -PassThru
                try {
                    if(!$child.WaitForExit(12000)){ $child.Kill(); throw 'Readback timeout' }
                    $child.WaitForExit()
                    if(!$child.ExitCode){
                        $data=Get-Content -LiteralPath $snapshot -Raw | ConvertFrom-Json
                        if($data.valid -and $data.hands[0] -and $data.hands[1]){break}
                    }
                } finally { $child.Dispose() }
            } while($clock.Elapsed.TotalSeconds -lt 45)
            & $inventory -Phase Check -RunDirectory $folder -Headset $target -ExpectedHash $admission
            $receipt=& python "$repo/diagnostics/hmd_profiles.py" $id.ToLowerInvariant() $snapshot
            if($LASTEXITCODE){throw "Readback failed for $id"}
        } finally {
            $stop=& "$PSScriptRoot/Stop-IsolatedTestHeadset.ps1" -ServerTimeoutSeconds 110
            $stop | ConvertTo-Json | Set-Content -LiteralPath "$folder/shutdown.json" -Encoding utf8
        }
        if(!$stop.GracefulExit -or (Get-ProfileBuildHashes) -ne $build){throw 'Shutdown or build mismatch'}
        $proof=& $inventory -Phase Complete -RunDirectory $folder -Headset $target -ExpectedHash $admission
        $result=[ordered]@{observed=($receipt | ConvertFrom-Json); build=$build; stopped=$true; elapsedMs=$clock.ElapsedMilliseconds
            driverIsolation=$proof.driverIsolation;inventorySha256=$proof.inventorySha256}
        $json=$result | ConvertTo-Json -Depth 6 -Compress
        $json | Set-Content -LiteralPath "$folder/receipt.json" -Encoding utf8
        Write-Output $json
    }
} finally {
    if($held){$mutex.ReleaseMutex()}
    $mutex.Dispose()
}
