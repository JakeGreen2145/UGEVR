# No Unity or runtime process. Exercise the same reader as -RunPlayer.
$ErrorActionPreference = 'Stop'
$reader = Join-Path $PSScriptRoot 'Read-UnityOpenXRProbe.ps1'
$log = [IO.Path]::GetTempFileName()
$cleanup = 'OPENXR_PROBE_CLEANUP phase=Drained tick=10 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=10 color=0 space=0 session=0 instance=0 '
$ok = 'OPENXR_PROBE_OK pairs=8 time=88888888 passes=35 '

function Read-Fixture([string[]]$lines, [int]$code=0, [switch]$FocusCycle, [switch]$RestartCycle, [switch]$ResizeCycle, [switch]$Jitter, [switch]$Injected, [switch]$MatchedDepth, [switch]$ScaledDepth, [switch]$SleepCycle) {
    [IO.File]::WriteAllLines($log, $lines)
    & $reader -Log $log -ExitCode $code -FocusCycle:$FocusCycle -RestartCycle:$RestartCycle -ResizeCycle:$ResizeCycle -Injected:$Injected -Jitter:$Jitter -MatchedDepth:$MatchedDepth -ScaledDepth:$ScaledDepth -SleepCycle:$SleepCycle
}

try {
    $route = 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable'
    $start = '[Info   :Unity VR injector proof of concept] OpenXR Built-in D3D11 selected.'
    $stop = $cleanup.Replace('OPENXR_PROBE_CLEANUP','[Info   :Unity VR injector proof of concept] OpenXR cleanup')
    if (!(Read-Fixture @($start,$stop,$route,$cleanup,$ok) -Injected).passed) { throw 'Injected evidence rejected' }
    # Never pass RunPlayer. A second recipient must be rejected before staging.
    foreach ($flag in 'LocalActionClient','BindingClient','ActionClient') {
        $extra = @{ $flag = $true }
        try {
            & "$PSScriptRoot\Test-UnityOpenXRProbe.ps1" -JitterProfile Touch @extra
            throw "Jitter accepted $flag"
        } catch {
            if ($_.Exception.Message -cne 'Choose only one action recipient.') { throw }
        }
    }
    $long = @($start,$stop.Replace('=10','=24'),$route.Replace('pairs=8','pairs=22'),
        $cleanup.Replace('=10','=24'),'OPENXR_PROBE_OK pairs=22 time=244444442 passes=45 ')
    if (!(Read-Fixture $long -Injected -Jitter).passed -or (Read-Fixture $long -Injected).passed -or
        (Read-Fixture @($start,$stop,$route,$cleanup,$ok) -Injected -Jitter).passed) { throw 'Wrong jitter projection isolation' }
    foreach ($key in 'tick=24','pairs=22','time=244444442') {
        if ((Read-Fixture ($long.Replace($key,'bad')) -Injected -Jitter).passed) { throw "Jitter accepted altered $key" }
    }
    $frames = 2,3,4,5,6,12,13,14
    $times = 11111111,22222222,33333333,44444444,55555555,5122222221L,5133333332L,5144444443L
    $sleepTrace = @($start) + @(0..7 | ForEach-Object {
        "OPENXR_PROBE_SLEEP_PAIR pair=$($_+1) generation=1 frame=$($frames[$_]) time=$($times[$_]) unity=$($frames[$_]+10) left=-7 right=5 eyes=$(2*($_+1)) "
    }) + @($stop.Replace('=10','=15'),$route,$cleanup.Replace('=10','=15'),
        'OPENXR_PROBE_SLEEP visible=2 empty=4 resumed=2 generation=1 begins=1 ends=0 invalid=1 eyes=16 ',
        $ok.Replace('88888888','5144444443'))
    $observed = Read-Fixture $sleepTrace -SleepCycle -Injected
    if (!$observed.passed -or $observed.sleepCycle.gapNs -ne 5000000000L -or $observed.tick -ne 15) {
        throw "Valid sleep trace rejected $($observed.failure)"
    }
    if ((Read-Fixture $sleepTrace -Injected).passed -or (Read-Fixture $sleepTrace 1 -Injected -SleepCycle).passed) {
        throw 'Unexpected sleep trace or wrong process outcome accepted'
    }
    foreach ($mutation in @(
        @('unity=22','unity=21'), @('left=-7','left=5'), @('eyes=12','eyes=10'), @('invalid=1 eyes=16','invalid=1'),
        @('generation=1','generation=2'), @('frame=12','frame=7'), @('5122222221','122222221'),
        @('5144444443','5144444444'), @('empty=4','empty=3'), @('invalid=1','invalid=0'),
        @('begins=1','begins=2'), @('=15 ','=14 '), @('session=0','session=-1')
    )) {
        if ((Read-Fixture ($sleepTrace -replace $mutation[0],$mutation[1]) -Injected -SleepCycle).passed) {
            throw "Invalid wake accepted $mutation"
        }
    }
    foreach ($indices in @((0..5 + 7..13), (0..6 + 6..13), (0..5 + 7,6 + 8..13),
        (0..10 + 12,11,13), (0..11 + 13), (0..13 + 12))) {
        if ((Read-Fixture $sleepTrace[$indices] -Injected -SleepCycle).passed) {
            throw "Invalid wake order accepted $indices"
        }
    }
    Write-Output 'Sleep replay passed same-session timing, invalid wake, stale pair and cleanup controls.'
    # Build retained evidence entirely from synthetic files. Re-pin mutations
    # to distinguish semantic checks from byte identity checks.
    $run = 'unity-openxr-' + [guid]::NewGuid().ToString('N')
    $dir = Join-Path ([IO.Path]::GetTempPath()) $run
    $null = New-Item -ItemType Directory -Path $dir
    try {
        $archive = 'a' * 64
        $observed.run = $run
        $observed.archiveSha256 = $archive
        $observed.evidence = 'controlled-unity-scripted-openxr'
        $sourcePin = (Get-FileHash -LiteralPath "$PSScriptRoot\..\diagnostics\UnityOpenXR\Sleep\OpenXRSleepEyes.cs").Hash
        $observed.binaries = @{sleepEyesSource=$sourcePin}
        $observed.logs = [ordered]@{}
        $result = "$dir\result.json"
        $sleepTrace | Set-Content -LiteralPath "$dir\player.log" -Encoding UTF8
        foreach ($name in 'editor.log','LogOutput.log','distribution.yaml') {
            'synthetic' | Set-Content -LiteralPath "$dir\$name" -Encoding UTF8
        }
        foreach ($phase in 'editor','player') {
            $intent = [ordered]@{run=$run; project="C:\fixture\build\$run"; log="C:\fixture\evidence\$run\$phase.log"
                path='C:\fixture\Unity.exe'; seconds=240}
            if ($phase -eq 'player') { $intent.path = "$($intent.project)\Player\Probe.exe"; $intent.seconds = 90 }
            $intent | ConvertTo-Json | Set-Content -LiteralPath "$dir\$phase.log.intent.json"
            $intent.pid = $intent.seconds + 1
            $intent.startUtc = if ($phase -eq 'editor') {'2026-12-19T00:00:01.0000000Z'} else {'2026-12-19T00:00:03.0000000Z'}
            $intent | ConvertTo-Json | Set-Content -LiteralPath "$dir\$phase.log.owned.json"
            $intent.exitCode = 0
            $intent.status = 'exited'
            $intent | ConvertTo-Json | Set-Content -LiteralPath "$dir\$phase.log.outcome.json"
        }
        function Pin-Sleep {
            foreach ($file in Get-ChildItem -LiteralPath $dir -File | Where-Object Name -ne 'result.json') {
                $observed.logs[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
            }
            $observed | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $result -Encoding UTF8
            (Get-FileHash -LiteralPath $result).Hash
        }
        function Refuse-Sleep($pin, $zip, $reason) {
            try { & $reader -SleepResult $result -ResultSha256 $pin -ArchiveSha256 $zip | Out-Null }
            catch { if ($_.Exception.Message -like "$reason*") { return }; throw }
            throw "Accepted invalid sleep evidence $reason"
        }
        $pin = Pin-Sleep
        $replayed = & $reader -SleepResult $result -ResultSha256 $pin -ArchiveSha256 $archive
        if (!$replayed.passed -or $replayed.run -cne $run) { throw 'Missing bound sleep result' }
        # Model a redirected pathname after the initial result resolution.
        # A second JSON read or player path resolution would see editor.log.
        & {
            function Get-Content([string]$LiteralPath, [switch]$Raw) {
                [IO.File]::ReadAllText("$dir\editor.log")
            }
            function Resolve-Path([string]$LiteralPath) {
                if ($LiteralPath -ne $result) { $LiteralPath = "$dir\editor.log" }
                Microsoft.PowerShell.Management\Resolve-Path -LiteralPath $LiteralPath
            }
            $bound = & $reader -SleepResult $result -ResultSha256 $pin -ArchiveSha256 $archive
            if (!$bound.passed -or $bound.pairs -ne 8) { throw 'Replay followed a redirected path' }
        }
        Refuse-Sleep ('b' * 64) $archive 'Changed sleep evidence'
        Refuse-Sleep $pin ('b' * 64) 'Missing successful sleep result'
        $observed.binaries.sleepEyesSource = 'b' * 64
        Refuse-Sleep (Pin-Sleep) $archive 'Wrong sleep eye observer'
        $observed.binaries.sleepEyesSource = $sourcePin
        $observed.sleepCycle.eyeRows[5].unity = 999
        Refuse-Sleep (Pin-Sleep) $archive 'Disagreeing sleep result sleepCycle'
        $observed.sleepCycle.eyeRows[5].unity = 22
        $pin = Pin-Sleep
        Add-Content -LiteralPath "$dir\player.log" -Value 'unrelated line' -Encoding UTF8
        Refuse-Sleep $pin $archive 'Changed sleep evidence'
        $observed.tick = 16
        Refuse-Sleep (Pin-Sleep) $archive 'Disagreeing sleep result tick'
        $observed.tick = 15
        foreach ($case in @(
            @('pid',82,'Expected integer'), @('run','another-run','Wrong player identity'),
            @('status','timeout','Unconfirmed player'), @('exitCode','0','Expected integer'),
            @('exitCode',1,'Expected integer'), @('startUtc','2026-12-19T00:00:04.0000000Z','Unconfirmed player'),
            @('startUtc','invalid','Invalid process UTC')
        )) {
            $copy = @{} + $intent
            $copy[$case[0]] = $case[1]
            $copy | ConvertTo-Json | Set-Content -LiteralPath "$dir\player.log.outcome.json"
            Refuse-Sleep (Pin-Sleep) $archive $case[2]
        }
        $intent.startUtc = '2026-12-19T00:00:00.0000000Z'
        $intent | ConvertTo-Json | Set-Content -LiteralPath "$dir\player.log.outcome.json"
        $intent.Remove('status')
        $intent.Remove('exitCode')
        $intent | ConvertTo-Json | Set-Content -LiteralPath "$dir\player.log.owned.json"
        Refuse-Sleep (Pin-Sleep) $archive 'Unconfirmed player'
        Write-Output 'Bound sleep replay passed result, archive, log, run, ownership and exit controls.'
    } finally {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
    $device = 'OPENXR_PROBE_DEPTH_DEVICE api=Direct3D11 vendor=1414 device=008c renderer=Microsoft Basic Render Driver '
    $depth = 'OPENXR_PROBE_DEPTH d24=8 reversed=yes near=0.05 far=10 drain=yes '
    $source = 'UGEVR OpenXR depth source DXGI left=19 right=19 writeRefusal=none '
    $pairs = @(1..8 | ForEach-Object {
        "OPENXR_PROBE_DEPTH_PAIR pair=$_ frame=$($_+1) time=$($_*11111111) pass=$($_*4+3) "
    })
    $prefix = @($start,$device,$source)
    $suffix = @($stop,$route,$depth,$cleanup,$ok)
    $matched = $prefix + $pairs + $suffix
    if (!(Read-Fixture $matched -Injected -MatchedDepth).passed) { throw 'Matched depth evidence rejected' }
    $immediate = @(1..8 | ForEach-Object {
        "OPENXR_PROBE_DEPTH_PAIR pair=$_ frame=$($_+1) time=$($_*11111111) pass=$($_+2) "
    })
    $fast = Read-Fixture ($prefix + $immediate + ($suffix -replace 'passes=35','passes=10')) -Injected -MatchedDepth
    if (!$fast.passed -or ($fast.matchedDepth.pairPasses -join ',') -ne '3,4,5,6,7,8,9,10') {
        throw 'Immediate depth completion sequence rejected'
    }
    if ((Read-Fixture $matched -Injected).passed) { throw 'Unexpected depth evidence accepted' }
    $binding = 'UGEVR OpenXR D24 bound generation=1 near=0.05m far=10m reversed=True. Submitted range 0.0625/12.5m. '
    $arm = 'OPENXR_SCALE_ARM pairs=8 draws=16 near=0.05 far=10 ipd=0.064 staleNear=0.1 '
    $stale = '[Error  :Unity VR injector proof of concept] OpenXR stopped. System.InvalidOperationException: OpenXR depth mismatch. Expected 0.05/10 m reversed=True, observed 0.1/10 m reversed=True.'
    $scaled = 'OPENXR_SCALE_RESULT near=0.0625 far=12.5 raw=2050062 samples=7056 staleDraws=0 empty=2 drain=yes '
    $early = @($start,$device,$binding,$source) + $immediate
    $late = @($stop.Replace('10','11'),$route.Replace('disable','stale-clip'),$scaled,
        $cleanup.Replace('10','11'),$ok.Replace('35','11'))
    $chart = $early + @($arm,$stale) + $late
    $receipt = Read-Fixture $chart -Injected -MatchedDepth -ScaledDepth
    if (!$receipt.passed -or [math]::Abs($receipt.scaledDepth.submittedMeters - .49375) -gt .000125 -or
        (Read-Fixture $chart -Injected -MatchedDepth).passed) { throw "Scaled depth isolation failed $($receipt.failure)" }
    foreach ($bad in @(
        $matched, ($early + $arm + $late), ($early + @($stale,$arm) + $late),
        ($early + @($arm,$stale,$stale) + $late), ($chart -replace 'raw=2050062','raw=1000'),
        ($chart -replace 'ipd=0.064','ipd=0.08'), ($chart -replace 'near=0.0625','near=0.05'),
        ($chart -replace 'observed 0.1','observed 0.2'), ($chart -replace 'generation=1','generation=2'),
        ($chart -replace 'empty=2','empty=1'), ($chart -replace 'staleDraws=0','staleDraws=1'),
        ($chart -replace 'passes=11','passes=10'), ($chart -replace 'tick=11','tick=10')
    )) {
        if ((Read-Fixture $bad -Injected -MatchedDepth -ScaledDepth).passed) { throw 'False scaled depth pass' }
    }
    foreach ($lines in @(
        ($prefix + $pairs[0..6] + $suffix),
        ($prefix + $pairs[0] + $pairs + $suffix),
        ($matched -replace 'frame=9','frame=8'),
        ($matched -replace 'time=22222222','time=11111111'),
        ($matched -replace 'pass=11 ','pass=7 '),
        ($matched -replace 'passes=35','passes=36'),
        ($matched -notmatch 'depth source'),
        ($prefix + $source + $pairs + $suffix),
        ($matched -replace 'writeRefusal=none','writeRefusal=depth-format'),
        ($matched -replace 'right=19','right=44'),
        ($matched -notmatch 'd24=8'),
        ($matched -replace '008c','0000'),
        ($prefix + $pairs + @($stop,$route,$depth,$depth,$cleanup,$ok)),
        ($prefix + $pairs + @($stop,$depth,$route,$cleanup,$ok)),
        ($matched -replace 'near=0.05','near=0.5')
    )) {
        if ((Read-Fixture $lines -Injected -MatchedDepth).passed) { throw 'Invalid depth evidence accepted' }
    }
    if ((Read-Fixture @($start,$stop.Replace('Skipped','Submitted'),$route,$cleanup.Replace('Skipped','Submitted'),$ok) -Injected).passed) {
        throw 'Submitted final prediction accepted'
    }
    if ((Read-Fixture @($route,$cleanup,$ok)).passed) { throw 'Unexpected injection accepted' }
    foreach ($lines in @(@($cleanup,$ok),@($route,$route,$cleanup,$ok),@($cleanup,$route,$ok),
        @($route.Replace('absent','loaded'),$cleanup,$ok),@($route.Replace('main','decoy'),$cleanup,$ok))) {
        if ((Read-Fixture (@($start,$stop) + $lines) -Injected).passed) { throw 'Invalid injector receipt accepted' }
    }
    foreach ($prefix in @(@($start),@($stop),@($stop,$start),@($start,$stop.Replace('color=0','color=1')))) {
        if ((Read-Fixture ($prefix + @($route,$cleanup,$ok)) -Injected).passed) { throw 'Missing or inconsistent host evidence accepted' }
    }
    $end = $cleanup.Replace('tick=10','tick=11').Replace('finished=10','finished=11')
    $cycle = 'OPENXR_PROBE_FOCUS visible=2 empty=1 resumed=2 generation=1'
    $recovered = $ok.Replace('88888888','99999999')
    $report = Read-Fixture @($end,$cycle,$recovered) -FocusCycle
    if (!$report.passed -or $report.focusCycle.resumed -ne 2) { throw 'Focus cycle rejected' }
    if ((Read-Fixture @($end,$cycle,$recovered)).passed) { throw 'Unexpected focus cycle' }
    foreach ($lines in @(
        @($end,$recovered), @($end,$cycle,$cycle,$recovered), @($end,$cycle,$ok),
        @($end,$cycle.Replace('resumed=2','resumed=0'),$recovered),
        @($end,$cycle.Replace('empty=1','empty=0'),$recovered),
        @($end,$cycle.Replace('generation=1','generation=0'),$recovered)
    )) {
        if ((Read-Fixture $lines -FocusCycle).passed) { throw "Invalid recovery accepted $lines" }
    }
    $restartEnd = $cleanup.Replace('tick=10','tick=15').Replace('finished=10','finished=15')
    $restart = 'OPENXR_PROBE_RESTART visible=2 empty=3 resumed=2 generation=1 next=2 begins=2 ends=1'
    $after = $ok.Replace('88888888','122222221')
    $report = Read-Fixture @($restartEnd,$restart,$after) -RestartCycle
    if (!$report.passed -or $report.restartCycle.next -ne 2) { throw 'Restart cycle rejected' }
    if ((Read-Fixture @($restartEnd,$restart,$after)).passed) { throw 'Unexpected restart cycle' }
    foreach ($lines in @(
        @($restartEnd,$after), @($restartEnd,$restart,$restart,$after), @($restartEnd,$restart,$recovered),
        @($restartEnd,$restart.Replace('next=2','next=1'),$after),
        @($restartEnd,$restart.Replace('ends=1','ends=0'),$after),
        @($restartEnd,$restart.Replace('empty=3','empty=1'),$after),
        @($restartEnd,$restart,$cycle,$after), @($restartEnd.Replace('space=0','space=-1'),$restart,$after)
    )) {
        if ((Read-Fixture $lines -RestartCycle).passed) { throw "Invalid restart accepted $lines" }
    }
    $final = $cleanup.Replace('tick=10','tick=6').Replace('finished=10','finished=6')
    $old = $final.Replace('PROBE_CLEANUP','PROBE_RETIRED')
    $resize = 'OPENXR_PROBE_RESIZE first=256x256 second=256x320 generations=1,2 pairs=4,4'
    $report = Read-Fixture @($old,$final,$resize,$recovered) -ResizeCycle
    if (!$report.passed -or !$report.drained -or !$report.retired) { throw 'Resize cycle rejected' }
    if ((Read-Fixture @($old,$final,$resize,$recovered)).passed) { throw 'Unexpected resize cycle' }
    foreach ($lines in @(
        @($final,$resize,$recovered), @($old,$resize,$recovered), @($final,$old,$resize,$recovered),
        @($old,$old,$final,$resize,$recovered), @($old,$final,$resize,$resize,$recovered),
        @($old.Replace('space=0','space=-1'),$final,$resize,$recovered),
        @($old,$final.Replace('session=0','session=-1'),$resize,$recovered),
        @($old,$final,$resize.Replace('1,2','1,1'),$recovered),
        @($old,$final,$resize.Replace('256x320','256x256'),$recovered), @($old,$final,$resize,$ok)
    )) {
        if ((Read-Fixture $lines -ResizeCycle).passed) { throw "Invalid resize accepted $lines" }
    }
    $report = Read-Fixture @($cleanup, $ok)
    if (!$report.passed -or !$report.drained -or $report.pairs -ne 8 -or
        $report.lastDisplayTime -ne 88888888 -or $report.passes -ne 35) { throw 'Valid projection rejected' }
    foreach ($lines in @(
        @($ok), @($cleanup), @($ok,$cleanup), @($cleanup,$cleanup,$ok), @($cleanup,$ok,$ok),
        @($cleanup.Replace('finished=10','finished=9'),$ok),
        @($cleanup.Replace('color=0','color=-1'),$ok),
        @($cleanup.Replace('restart=None','restart=Device'),$ok),
        @($cleanup,$ok.Replace('pairs=8','pairs=7')),
        @($cleanup,$ok.Replace('88888888','88888889')),
        @($cleanup,$ok.Replace('88888888','122222221')),
        @($cleanup,$ok.Replace('passes=35','passes=361')),
        @('OPENXR_PROBE_BEFORE_DRAIN phase=Failed',$cleanup,$ok),
        @('OPENXR_PROBE_CLEANUP_FAILED timeout',$cleanup,$ok),
        @($cleanup,$ok,'OPENXR_PROBE_FAILED release failed'),
        @('Shader error in probe',$cleanup,$ok),
        @('System.InvalidOperationException: injected',$cleanup,$ok)
    )) {
        if ((Read-Fixture $lines).passed) { throw "Accepted contradictory evidence $lines" }
    }
    $report = Read-Fixture @($cleanup,$ok) 1
    if ($report.passed -or !$report.drained) { throw 'Exit failure lost' }
    $first = 'OPENXR_PROBE_FAILED original failure'
    $report = Read-Fixture @('OPENXR_PROBE_BEFORE_DRAIN phase=Failed',
        $cleanup.Replace('color=0','color=-1'),$first,'OPENXR_PROBE_FAILED later failure') 1
    if ($report.passed -or $report.failure -ne $first -or !$report.beforeDrain -or
        !$report.cleanupFailure -or $report.drained) { throw 'Primary failure or cleanup evidence lost' }
    Write-Output 'Probe report passed projection, timing, exit, cleanup and first-failure checks.'
} finally {
    Remove-Item -LiteralPath $log
}
