# Run from a dedicated Windows PowerShell process with the disposable test profiles active.
param(
    [Parameter(Mandatory)][ValidateSet('Firewatch','OuterWilds')][string]$Game,
    [Parameter(Mandatory)][string]$Fixtures,
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Store,
    [ValidateSet('quest3','quest2','quest3s','index','frame')][string]$HmdProfile,
    [ValidateRange(1,86400)][int]$WorkerTimeoutSeconds=600,
    [switch]$PauseComparison,
    [switch]$MeasureTiming,
    [switch]$ObserveOuterAA,
    [switch]$TestTrackingLoss,
    [switch]$TestTrackingPause,
    [switch]$TestTrackingF8,
    [switch]$TestTrackingDisable,
    [switch]$ResizeForTiming,
    [string]$DisposableProfileApproval,
    [string]$DisposableProfileApprovalSha256,
    [string]$ExpectedTitleComponentsSha256
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/SmokeSaveIsolation.ps1"
$saveAttempted=$false
$repo=Split-Path $PSScriptRoot -Parent
$clock=[Diagnostics.Stopwatch]::StartNew()
$lock=New-Object Threading.Mutex($false,'Local\UGEVR-Smoke')
$owned=$false
$savePhaseLock=New-Object Threading.Mutex($false,'Local\UGEVR-Smoke-SaveOperation')
$savePhaseOwned=$false
$boot=$null
$admission=$null
$workerAttempted=$false
$inventory="$PSScriptRoot/SmokeDriverInventory.ps1"
$result=[ordered]@{scenario=$Game;passed=$false;runtimeStopped=$false;copyRemoved=$false;inventoryRequired=$true}
$base=Join-Path "$repo/evidence" ("smoke-"+[guid]::NewGuid().ToString('N'))
$root=Join-Path $base $Game
$saveRun=Split-Path $base -Leaf
try {
    if($ObserveOuterAA -and $Game -ne 'OuterWilds'){throw 'Anti-aliasing observation requires Outer Wilds'}
    if($TestTrackingF8 -or $TestTrackingDisable){
        if($TestTrackingPause -or ($TestTrackingF8 -and $TestTrackingDisable)){throw 'Select only one tracking interruption'}
        $TestTrackingPause=$true
    }
    if($TestTrackingPause -and ($TestTrackingLoss -or $Game -ne 'Firewatch')){throw 'Select tracking pause alone on Firewatch'}
    if($ResizeForTiming -and !($PauseComparison -and $MeasureTiming)){throw 'Resize requires pause comparison and timing'}
    if($PauseComparison -and $Game -ne 'Firewatch'){throw 'Pause comparison requires Firewatch'}
    try { $owned=$lock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned=$true }
    if (!$owned -or (Get-Process Firewatch,OuterWilds,vrmonitor,vrserver,vrcompositor -ErrorAction SilentlyContinue)) {
        throw 'A game, SteamVR or another scenario is active.'
    }
    if ($ExpectedTitleComponentsSha256 -cnotmatch "\A[a-f0-9]{64}\z") { throw "An independently approved title component digest is required" }
    Assert-SmokeDisposableProfile -Game $Game -Approval $DisposableProfileApproval -ApprovalSha256 $DisposableProfileApprovalSha256
    $src=(Resolve-Path -LiteralPath "$Fixtures/$Game").ProviderPath
    $Package=(Resolve-Path -LiteralPath $Package).ProviderPath
    $Store=(Resolve-Path -LiteralPath $Store).ProviderPath
    $env:PATH="$repo\.local-tools\pwsh;$env:PATH"
    foreach($file in "$src/$Game.exe","$Package/controller/UGEVR.Controller.exe","$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"){
        if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Missing $file"}
    }
    $setting=Get-Content -LiteralPath "$env:LOCALAPPDATA/UGEVR/raw-bmp-root.txt" -Raw
    if(!$setting.Trim().StartsWith('X:\UGEVR\') -or !(Test-Path -LiteralPath $setting.Trim()) -or (Get-PSDrive X).Free -lt 4GB){
        throw 'External capture storage unavailable or low.'
    }
    $null=Invoke-SmokeSaveIsolation -Action preflight -Game $Game -Run $saveRun
    if((Get-PSDrive -Name ([IO.Path]::GetPathRoot($repo).Substring(0,1))).Free -lt 24GB){throw 'Insufficient staging space'}
    $null=New-Item -ItemType Directory -Path $base
    $result.evidence=$base
    $copy=Start-Process robocopy.exe -ArgumentList @('"' + $src + '" "' + $root + '" /E /MT:8 /XJ /NDL /NFL /NP /R:1 /W:1 /XF dev.codex.unityvrinjector.cfg /XD UnityVR-evidence') -RedirectStandardOutput "$base/copy.log" -WindowStyle Hidden -PassThru
    if(!$copy.WaitForExit(300000)){ $copy.Kill(); $copy.WaitForExit(); throw 'Staging timeout' }
    $copy.Refresh()
    if($copy.ExitCode -ge 8 -or !(Test-Path -LiteralPath "$root/$Game.exe")){throw 'Staging failed'}
    & python -B "$repo/diagnostics/smoke_evidence.py" --verify-fixture $Game $root $ExpectedTitleComponentsSha256
    if($LASTEXITCODE){throw 'Staged title components differ from approval'}
    $result.titleComponentsSha256=$ExpectedTitleComponentsSha256
    if($ResizeForTiming){
        $managed=Join-Path $root 'Firewatch_Data\Managed'
        $plugin=Join-Path $root 'BepInEx\plugins\DesktopTimingProbe.dll'
        if(Test-Path -LiteralPath $plugin){throw 'Unexpected desktop probe in fixture'}
        $null=New-Item -ItemType Directory -Path "$root/desktop-probe"
        & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:library /nostdlib /noconfig `
            "/r:$managed\mscorlib.dll,$managed\System.dll,$managed\UnityEngine.dll,$managed\UnityEngine.CoreModule.dll,$root\BepInEx\core\BepInEx.dll" `
            "/out:$plugin" "$repo\diagnostics\DesktopTimingProbe.cs" *> "$base/probe-build.log"
        if($LASTEXITCODE){throw 'Desktop timing probe build failed'}
    }
    $headset=if($HmdProfile){@{HmdProfile=$HmdProfile}}else{@{CantedEyes=$true}}
    $target=if($HmdProfile){$HmdProfile.ToLowerInvariant()}else{'canted'}
    $boot=@{}
    $startup=& "$PSScriptRoot/Use-IsolatedTestHeadset.ps1" -SimulateHands -ObservedLayout @headset -TestTrackingLoss:$TestTrackingLoss -TestTrackingPause:$TestTrackingPause -StartMonitorWithSlowShutdown -RefusalBoot $boot
    if (!$boot.Key) { throw 'Missing private boot capability' }
    $startup | Set-Content -LiteralPath "$base/start.log" -Encoding utf8
    $options=@('--expected-title-components',$ExpectedTitleComponentsSha256)
    if($HmdProfile){
        $result.hmdProfile=$HmdProfile.ToLowerInvariant()
        $options+=@('--hmd-profile',$result.hmdProfile)
    }
    if($ObserveOuterAA){$options+='--observe-outer-aa'}
    if($PauseComparison){$options+='--pause-comparison'}
    if($MeasureTiming){$options+='--measure-timing'}
    if($TestTrackingLoss){$options+='--test-tracking-loss'}
    if($TestTrackingPause){$options+='--test-tracking-pause'}
    if($TestTrackingF8){$options+='--test-tracking-f8'}
    if($TestTrackingDisable){$options+='--test-tracking-disable'}
    if($ResizeForTiming){$options+='--resize-for-timing'}
    $admission=& $inventory -Phase Admit -RunDirectory $base -Headset $target -RefusalBoot $boot
    if ($admission -isnot [string] -or $admission -cnotmatch '^[a-f0-9]{64}$') { throw 'Missing admission hash' }
    $options+=@('--driver-admission',$admission)
    try { $savePhaseOwned=$savePhaseLock.WaitOne(0) } catch [Threading.AbandonedMutexException] { $savePhaseOwned=$true }
    if (!$savePhaseOwned) { throw "A smoke save operation is active" }
    $phase=Join-Path $base "save-restore-prelaunch"
    $phaseStream=[IO.File]::Open($phase,[IO.FileMode]::CreateNew)
    try {
        $phaseBytes=[Text.Encoding]::ASCII.GetBytes($Game)
        $phaseStream.Write($phaseBytes,0,$phaseBytes.Length)
        $phaseStream.Flush($true)
    } finally { $phaseStream.Dispose() }
    $saveAttempted=$true
    $result.saveIsolation=Invoke-SmokeSaveIsolation -Action prepare -Game $Game -Run $saveRun
    [IO.File]::Move($phase,(Join-Path $base "save-restore-worker-attempt"))
    $workerAttempted=$true
    & python "$repo/diagnostics/smoke_watchdog.py" $WorkerTimeoutSeconds $Game $base $Package $Store @options *> "$base/python.log"
    $exitCode=$LASTEXITCODE
    $receipt=if($exitCode -eq 124){'timeout.json'}else{'result.json'}
    $result.worker=Get-Content -LiteralPath "$base/$receipt" -Raw | ConvertFrom-Json
    if($result.worker.timedOut){throw $result.worker.failure}
    if($exitCode -or !$result.worker.passed){throw 'Scenario failed'}
    if($result.worker.saveIsolation.run -ne $saveRun -or !$result.worker.saveIsolation.isolated -or
       $result.worker.saveIsolation.fixture -ne $result.saveIsolation.fixture){throw 'Save isolation receipt mismatch'}
    $result.passed=$true
} catch {
    $result.failure=$_.Exception.Message
} finally {
    # Python restore takes the phase lock. Keep the outer launcher mutex through teardown.
    if($savePhaseOwned){$savePhaseLock.ReleaseMutex()}
    $savePhaseLock.Dispose()
    if($saveAttempted){
        try {
            $result.saveRecovery=Invoke-SmokeSaveIsolation -Action restore -Game $Game -Run $saveRun
            $result.saveHashes=$result.saveRecovery.saveHashes
        } catch {
            $result.saveFailure=$_.Exception.Message
            $result.passed=$false
        }
    }
    if($null -ne $boot){
        try {
            $stop=& "$PSScriptRoot/Stop-SmokeHeadset.ps1" -Boot $boot -ClientAttempted $workerAttempted -RunDirectory $base -Headset $target -Admission $admission
            $result.runtimeStopped=$stop.GracefulExit
            $stop | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$base/shutdown.json" -Encoding utf8
            if(!$result.runtimeStopped){throw 'Runtime shutdown incomplete'}
        } catch { $result.shutdownFailure=$_.Exception.Message; $result.passed=$false }
        if($result.runtimeStopped -and $workerAttempted -and $admission){
            try {
                $proof=& $inventory -Phase Complete -RunDirectory $base -Headset $target -ExpectedHash $admission
                $result.driverIsolation=$proof.driverIsolation
                $result.inventorySha256=$proof.inventorySha256
            } catch { $result.inventoryFailure=$_.Exception.Message; $result.passed=$false }
        }
    }
    if($result.evidence){
        try {
            if($result.saveFailure){throw 'Preserving staged copy after save isolation failure'}
            if($result.shutdownFailure){throw 'Preserving staged copy after uncertain shutdown'}
            if(Test-Path -LiteralPath $root){
                $dir=Get-Item -LiteralPath $root
                if($dir.FullName -ne [IO.Path]::GetFullPath($root) -or
                   $dir.Parent.FullName -ne $base -or $dir.Name -ne $Game -or
                   $dir.Parent.Name -notmatch '^smoke-[a-f0-9]{32}$' -or
                   ($dir.Parent.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                   ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                   (Get-ChildItem -LiteralPath $root -Force -Recurse -Attributes ReparsePoint) -or
                   (Get-Process Firewatch,OuterWilds -ErrorAction SilentlyContinue) -or
                   ($workerAttempted -and !$result.worker.restored)){throw 'Preserving staged copy for inspection'}
                Remove-Item -LiteralPath $dir.FullName -Recurse -Force
                $result.copyRemoved=$true
            }
        } catch { $result.cleanupFailure=$_.Exception.Message; $result.passed=$false }
    }
    if($owned){$lock.ReleaseMutex()}
    $lock.Dispose()
}
$result.totalMs=$clock.ElapsedMilliseconds
$json=$result|ConvertTo-Json -Depth 5 -Compress
if($result.evidence){$json|Set-Content -LiteralPath "$base/report.json" -Encoding utf8}
$json
if(!$result.passed){exit 1}
