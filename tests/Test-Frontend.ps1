#requires -Version 7.0
# Run after dotnet build frontend/UGEVR.Frontend -c Release.
param([string]$FrontendPath = "$PSScriptRoot/../frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe")
$ErrorActionPreference = 'Stop'
$frontend = (Resolve-Path -LiteralPath $FrontendPath).Path
$folder = Join-Path ([IO.Path]::GetTempPath()) ("UGEVR frontend " + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
$current = Get-Process -Id $PID
$session = [ordered]@{
    schema_version='1'; run_id=[guid]::NewGuid().ToString(); state='active'; executable=$current.Path
    process_id="$PID"; process_start_utc_ticks="$($current.StartTime.ToUniversalTime().Ticks)"
    owned_process='false'; last_error=''; cleanup_complete='false'
}
$heartbeat = [ordered]@{
    schema_version='1'; run_id=$session.run_id; process_id="$PID"; engine_ready='true'
    runtime='openvr'; runtime_ready='false'; rendering_active='false'; acknowledged_revision='0'; submitted_pairs='0'
}
function Write-Receipt($Name, $Fields, [scriptblock]$WaitForReader = { Start-Sleep -Milliseconds 20 }) {
    $lines = foreach ($field in $Fields.GetEnumerator()) {
        "$($field.Key): " + (ConvertTo-Json -Compress -InputObject $field.Value)
    }
    Set-Content -LiteralPath "$folder/fixture.tmp" -Value $lines -Encoding utf8NoBOM
    # Windows can report access denied when an open reader disallows replacement.
    for ($attempt = 0; ; $attempt++) {
        try { [IO.File]::Move("$folder/fixture.tmp", "$folder/$Name.yaml", $true); break }
        catch [IO.IOException], [UnauthorizedAccessException] {
            if ($attempt -ge 9) { throw }
            & $WaitForReader
        }
    }
}
function Test-ReceiptReplacement {
    # Hold the same destination across exactly one retry, then across the entire budget.
    $path = "$folder/session.yaml"
    Write-Receipt session @{sample='old'}
    $reader = [IO.File]::OpenRead($path)
    try {
        Write-Receipt session @{sample='new'} { $reader.Dispose() }
        if ($reader.CanRead -or (Get-Content -LiteralPath $path) -cne 'sample: "new"') {
            throw 'Receipt was not replaced after the reader closed'
        }
    } finally { $reader.Dispose() }
    $reader = [IO.File]::OpenRead($path)
    $waits = [ref]0
    try {
        try {
            Write-Receipt session @{sample='blocked'} {
                if (++$waits.Value -gt 9) { throw 'Exceeded receipt retry budget' }
            }
            throw 'Overwrote a locked receipt'
        } catch [IO.IOException], [UnauthorizedAccessException] {
            if ($waits.Value -ne 9) { throw }
        }
    } finally { $reader.Dispose() }
    if ((Get-Content -LiteralPath $path) -cne 'sample: "new"') { throw 'Lost the prior receipt' }
    Remove-Item -LiteralPath $path,"$folder/fixture.tmp"
    'PASS transient receipt replacement and bounded persistent refusal'
}
function Assert-Contains($Output, $Expected) {
    foreach ($item in $Expected) {
        if (!$Output.Contains($item)) { throw "Expected '$item' in $Output" }
    }
}
function Read-SessionView {
    $out = '' | & $frontend session $folder | Out-String
    if ($LASTEXITCODE) { throw $out }
    return $out
}
function Start-FrontendPrompt($Mode) {
    $start = [Diagnostics.ProcessStartInfo]::new($frontend)
    $start.ArgumentList.Add($Mode)
    $start.ArgumentList.Add($folder)
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    return [Diagnostics.Process]::Start($start)
}
function Read-Prompt($Child, $Prefix) {
    $lines = @()
    do {
        $line=$Child.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        if ($null -eq $line) { throw "Missing prompt '$Prefix' in $lines" }
        $lines += $line
    } until ($line.StartsWith($Prefix))
    return $lines -join "`n"
}
function Wait-Disable($Child, $Revision) {
    $deadline=[datetime]::UtcNow.AddSeconds(8)
    do {
        if ($Child.HasExited -or [datetime]::UtcNow -gt $deadline) { throw "No disable command for revision $Revision" }
        Start-Sleep -Milliseconds 30
        $command=Get-Content -LiteralPath "$folder/command.txt" -Raw -ErrorAction SilentlyContinue
    } until ($command -match "(?m)^revision=$Revision$")
    Assert-Contains $command @("run_id=$($session.run_id)", 'enabled=false')
}
function Test-Disable($Case, $Revision, $Expected, $ExitCode, $Retry='') {
    $heartbeat.rendering_active='true'
    Write-Receipt session $session
    Write-Receipt injector-status $heartbeat
    $child=Start-FrontendPrompt disable
    try {
        $null=Read-Prompt $child 'Type DISABLE'
        $answer="DISABLE $($session.run_id)"
        if ($Case -eq 'replace') {
            $session.run_id=[guid]::NewGuid().ToString()
            $heartbeat.run_id=$session.run_id
            Write-Receipt session $session
            Write-Receipt injector-status $heartbeat
        }
        $child.StandardInput.WriteLine($(if ($Case -eq 'cancel') { 'yes' } else { $answer }))
        if ($Revision -gt 0) {
            Wait-Disable $child $Revision
            if ($Case -ne 'pending') {
                $heartbeat.acknowledged_revision="$Revision"
                if ($Case -eq 'ack') { $heartbeat.rendering_active='false' }
                Write-Receipt injector-status $heartbeat
            }
        }
        if ($Retry) {
            $failure=Read-Prompt $child 'R checks'
            Assert-Contains $failure @("revision $Revision")
            $child.StandardInput.WriteLine('R')
            if ($Retry -ne 'pending') {
                $prompt=Read-Prompt $child 'Type DISABLE'
                Assert-Contains $prompt @('First result', "revision $Revision", 'retry once')
                if ($Retry -eq 'late') {
                    $heartbeat.rendering_active='false'
                    Write-Receipt injector-status $heartbeat
                }
                if ($Retry -eq 'changed') {
                    $session.run_id=[guid]::NewGuid().ToString()
                    $heartbeat.run_id=$session.run_id
                    Write-Receipt session $session
                    Write-Receipt injector-status $heartbeat
                }
                if ($Retry -eq 'newer') {
                    $Revision++
                    $replacement="run_id=$($session.run_id)`nrevision=$Revision`nenabled=true`n"
                    [IO.File]::WriteAllText("$folder/command.txt", $replacement)
                }
                $child.StandardInput.WriteLine($(if ($Retry -eq 'cancel') { 'yes' } else { $answer }))
                if ($Retry -eq 'success') {
                    $Revision++
                    Wait-Disable $child $Revision
                    $heartbeat.acknowledged_revision="$Revision"
                    $heartbeat.rendering_active='false'
                    Write-Receipt injector-status $heartbeat
                }
            }
        }
        $child.StandardInput.Close()
        $text=$child.StandardOutput.ReadToEndAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        Assert-Contains $text @($Expected)
        if (!$child.WaitForExit(2000) -or $child.ExitCode -ne $ExitCode) { throw "Wrong result for $Case" }
        if (!$Revision -and (Test-Path -LiteralPath "$folder/command.txt")) { throw "Unexpected command for $Case" }
        if ($Revision -gt 0 -and (Get-Content -LiteralPath "$folder/command.txt" -Raw) -notmatch "(?m)^revision=$Revision$") {
            throw "Unexpected revision for $Case $Retry"
        }
        if ($Retry -eq 'newer' -and [IO.File]::ReadAllText("$folder/command.txt") -cne $replacement) {
            throw 'Overwrote a newer command'
        }
    } finally {
        if (!$child.HasExited) {
            # The fixture owns both this prompt and the controller command holding command.lock.
            $child.Kill($true)
            $child.WaitForExit()
        }
        $child.Dispose()
    }
}
$previousHome=$env:UGEVR_FRONTEND_HOME
try {
    $env:UGEVR_FRONTEND_HOME=Join-Path $folder 'isolated-preferences'
    if ($IsWindows) { Test-ReceiptReplacement }
    $out = '' | & $frontend inspect $frontend | Out-String
    Assert-Contains $out @('Engine        unconfirmed', 'Provider handoff requires a trusted cooperative launcher',
        'Runtime support and loader compatibility are unverified')
    if ($out -notmatch '(?m)^Adapter route +(unknown|architecture_unsupported|managed_launcher)\r?$' -or
        $out -notmatch '(?m)^Next step +\S' -or $out -notmatch '(?m)^Inputs SHA256 +([0-9a-f]{64}|unavailable)\r?$') {
        throw "Missing file-only adapter evidence for the non-Unity frontend executable in $out"
    }
    $out = '' | & $frontend inspect "$folder/missing.exe" | Out-String
    Assert-Contains $out @('Inspection refused', 'read access')
    Write-Receipt session $session
    Assert-Contains (Read-SessionView) @('Injector      missing', 'Engine ready  unknown')
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Process       matched', 'Engine ready  true', 'Runtime ready false', 'Stream        unavailable')
    $heartbeat.runtime_ready='true'
    $heartbeat.rendering_active='true'
    $heartbeat.submitted_pairs='12'
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Runtime ready true', 'Rendering     true', 'Pairs so far  12', 'Headset image unverified')
    # Drive consecutive reads through the public prompt. Do not trust a partial heartbeat.
    $sample = $heartbeat + @{
        engine_callback_state='running'; engine_callback_epoch='7'; engine_thread_id='3'
        engine_update_count='1'; engine_end_frame_count='0'
    }
    $sample.engine_ready='false'
    $sample.runtime_ready='false'
    $sample.rendering_active='false'
    $sample.submitted_pairs='0'
    Write-Receipt injector-status $sample
    $child=Start-FrontendPrompt session
    try {
        function Read-CallbackRefresh {
            Write-Receipt injector-status $sample
            $child.StandardInput.WriteLine('r')
            return Read-Prompt $child 'R refreshes'
        }
        Assert-Contains (Read-Prompt $child 'R refreshes') @('Waiting for two Unity updates', 'Epoch         7')
        $sample.engine_ready='true'
        $sample.engine_update_count='5'
        $sample.engine_end_frame_count='2'
        Assert-Contains (Read-CallbackRefresh) @('+4 updates, +2 end-of-frame callbacks', 'Thread        3')
        Assert-Contains (Read-CallbackRefresh) @('No change observed')
        $sample.engine_update_count='4'
        Assert-Contains (Read-CallbackRefresh) @('Counters decreased')
        $sample.engine_callback_epoch='8'
        Assert-Contains (Read-CallbackRefresh) @('New epoch or thread')
        $sample.engine_thread_id='9'
        Assert-Contains (Read-CallbackRefresh) @('New epoch or thread')
        $sample.engine_callback_state='suspended'
        $sample.engine_ready='false'
        $out=Read-CallbackRefresh
        Assert-Contains $out @('Callbacks     suspended','Resume the player')
        if ($out.Contains('Check the VR runtime')) { throw 'Misdiagnosed suspended player' }
        $sample.engine_callback_state='running'
        $sample.engine_ready='true'
        $sample.engine_callback_epoch='9'
        if ((Read-CallbackRefresh).Contains('Since refresh')) { throw 'Compared across suspension' }
        $sample.Remove('engine_thread_id')
        $out=Read-CallbackRefresh
        Assert-Contains $out @('Injector      invalid')
        if ($out.Contains('Callbacks     running')) { throw 'Trusted partial telemetry' }
        $sample.engine_thread_id='9'
        if ((Read-CallbackRefresh).Contains('Since refresh')) { throw 'Compared across invalid heartbeat' }
        $sample.process_id='0'
        $out=Read-CallbackRefresh
        Assert-Contains $out @('Injector      identity_mismatch')
        if ($out.Contains('Callbacks     running')) { throw 'Trusted mismatched telemetry' }
        $sample.process_id="$PID"
        $sample.engine_callback_state='stopped'
        $sample.engine_ready='false'
        Assert-Contains (Read-CallbackRefresh) @('Unity callbacks have stopped')
    } finally {
        $child.StandardInput.Close()
        if (!$child.WaitForExit(2000)) { $child.Kill() }
        $child.Dispose()
    }
    'PASS callback progress, suspension, new epoch, stale identity and partial report'
    $profile = $session + @{
        requested_eye_near_clip_limit_meters='0.04'
        profile_game_id='steam:123'; requested_Tracking_UnitsPerMeter='2'
        requested_Tracking_RetainGamePitchAndRoll='false'; requested_render_scale='auto'; requested_pose_completion_wait_ms='12'
    }
    $live = $heartbeat + @{
        Tracking_UnitsPerMeter='2'; Tracking_RetainGamePitchAndRoll='false'
        live_Tracking_UnitsPerMeter='1.25'; live_Tracking_RetainGamePitchAndRoll='true'
        eye_near_clip_limit_meters='0.04'
        tracking_revision='3'; pose_completion_wait_ms='12'; camera_offset='custom:5,-10,0'; render_scale='auto'
        recommended_width='1400'; recommended_height='1600'; eye_width='1225'; eye_height='1400'
    }
    $live.acknowledged_revision='4'
    Write-Receipt session $profile
    Write-Receipt injector-status $live
    Assert-Contains (Read-SessionView) @('Units/meter   1.25','Keep tilt     true','Camera (mm)   custom:5,-10,0',
        'Command ack   4','Render scale  auto','Pose wait (ms) 12',
        'Eye projection asymmetric','Near clip limit (m) 0.04','Near clip control restart','Matched depth unavailable_openvr')
    $live.eye_near_clip_limit_meters='0.1'
    Write-Receipt injector-status $live
    $invalid=Read-SessionView
    Assert-Contains $invalid @('Injector      invalid')
    if ($invalid.Contains('Near clip limit (m)')) { throw 'Unacknowledged near clip displayed as current' }
    $live.eye_near_clip_limit_meters='0.04'
    $live.pose_completion_wait_ms='0'
    Write-Receipt injector-status $live
    $invalid=Read-SessionView
    Assert-Contains $invalid @('Injector      invalid')
    if ($invalid.Contains('Pose wait (ms)')) { throw 'Unacknowledged pose wait displayed as current' }
    $live.pose_completion_wait_ms='12'
    $live.tracking_revision='5'
    Write-Receipt injector-status $live
    $invalid=Read-SessionView
    Assert-Contains $invalid @('Injector      invalid')
    if ($invalid.Contains('Units/meter')) { throw 'Unacknowledged settings displayed as current' }
    Write-Receipt injector-status $heartbeat
    $session.executable=$frontend
    Write-Receipt session $session
    Assert-Contains (Read-SessionView) @('executable mismatch', 'Runtime ready unknown', 'Pairs so far  unknown',
        'review the handoff receipt', 'Late attachment is unavailable')
    $session.executable=$current.Path
    $session.process_start_utc_ticks='1'
    Write-Receipt session $session
    Assert-Contains (Read-SessionView) @('creation time mismatch', 'Runtime ready unknown')
    $session.process_start_utc_ticks="$($current.StartTime.ToUniversalTime().Ticks)"
    Write-Receipt session $session
    [IO.File]::SetLastWriteTimeUtc("$folder/injector-status.yaml", [datetime]::UtcNow.AddMinutes(-1))
    Assert-Contains (Read-SessionView) @('Injector      stale', 'Runtime ready unknown')
    $heartbeat.process_id='0'
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Injector      identity_mismatch', 'Runtime ready unknown')
    $heartbeat.process_id="$PID"
    $heartbeat.run_id=[guid]::NewGuid().ToString()
    Write-Receipt injector-status $heartbeat
    Assert-Contains (Read-SessionView) @('Injector      identity_mismatch', 'Runtime ready unknown')
    $child=Start-FrontendPrompt session
    try {
        do {
            $line=$child.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            if ($null -eq $line) { throw 'No refresh prompt' }
        } until ($line.StartsWith('R refreshes'))
        $session.run_id=$heartbeat.run_id
        Write-Receipt session $session
        $child.StandardInput.WriteLine('r')
        $child.StandardInput.Close()
        $text=$child.StandardOutput.ReadToEndAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        Assert-Contains $text @('Session identity changed', 'First refusal')
        if ($text.Contains('Runtime ready true')) { throw 'Accepted a replacement run' }
    } finally {
        if (!$child.HasExited -and !$child.WaitForExit(2000)) { $child.Kill() }
        $child.Dispose()
    }
    if (@(Get-ChildItem -LiteralPath $folder -Force).Count -ne 2) { throw 'Unexpected session writes' }
    'PASS frontend inspection, partial readiness, process identity, heartbeat freshness and run replacement'
    $out = "DISABLE $($session.run_id)" | & $frontend disable $folder | Out-String
    Assert-Contains $out @('Disable requires an active owned process')
    if (Test-Path -LiteralPath "$folder/command.txt") { throw 'Disabled an unowned session' }
    $out = "STOP $($session.run_id)" | & $frontend stop $folder | Out-String
    Assert-Contains $out @('Stop requires a matching live process')
    if (Test-Path -LiteralPath "$folder/stop-request.yaml") { throw 'Stopped an unowned session' }
    $session.owned_process='true'
    Test-Disable cancel 0 'Cancelled. No command sent' 2
    Test-Disable replace 0 'Session identity changed' 2
    Test-Disable pending 1 'Revision 1 still pending. No retry sent' 4 pending
    Test-Disable stillRendering 2 'No matching acknowledgement with rendering inactive' 2
    Test-Disable ack 3 'Disable acknowledged for revision 3' 0
    Test-Disable stillRendering 4 'Cancelled. No retry sent' 2 cancel
    Test-Disable stillRendering 5 'Rendering reported inactive. No retry sent' 0 late
    Test-Disable stillRendering 6 'Session identity changed' 2 changed
    Test-Disable stillRendering 7 'Disable acknowledged for revision 8' 0 success
    Test-Disable stillRendering 9 'Command changed or unavailable. No retry sent' 2 newer
    'PASS disable ownership, confirmation, pending, deliberate retry, changed command and late acknowledgement'

    $out = '' | & $frontend stop $folder | Out-String
    Assert-Contains $out @('Cancelled. No command sent')
    if (Test-Path -LiteralPath "$folder/stop-request.yaml") { throw 'Stop sent without confirmation' }

    # A disposable process exits on stdin close. No game or VR runtime is started.
    $fixture=Start-FrontendPrompt session
    try {
        $session.executable=$frontend
        $session.process_id="$($fixture.Id)"
        $session.process_start_utc_ticks="$($fixture.StartTime.ToUniversalTime().Ticks)"
        $session.state='failed'
        $session.deployment_restored='false'
        Write-Receipt session $session
        $child=Start-FrontendPrompt stop
        try {
            $child.StandardInput.WriteLine("STOP $($session.run_id)")
            $child.StandardInput.Close()
            $deadline=[datetime]::UtcNow.AddSeconds(10)
            while (!(Test-Path -LiteralPath "$folder/stop-request.yaml")) {
                if ($child.HasExited -or [datetime]::UtcNow -gt $deadline) { throw 'Missing stop request' }
                Start-Sleep -Milliseconds 30
            }
            $request=Get-Content -LiteralPath "$folder/stop-request.yaml" -Raw
            Assert-Contains $request @($session.run_id,'force: "false"')
            $fixture.StandardInput.Close()
            if (!$fixture.WaitForExit(2000)) { throw 'Fixture remained alive' }
            $session.state='stopped'
            $session.cleanup_complete='true'
            $session.deployment_restored='true'
            Write-Receipt session $session
            $text=$child.StandardOutput.ReadToEndAsync().WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            Assert-Contains $text @('Game exited and controller cleanup completed', 'Files restored true', 'Disable       pending')
            if (!$child.WaitForExit(2000) -or $child.ExitCode) { throw 'Stop failed' }
        } finally {
            if (!$child.HasExited) { $child.Kill() }
            $child.Dispose()
        }
    } finally {
        if (!$fixture.HasExited) { $fixture.Kill() }
        $fixture.Dispose()
    }
    'PASS confirmed graceful exit, ownership, cancellation and independent cleanup receipt'
} finally {
    $env:UGEVR_FRONTEND_HOME=$previousHome
    foreach ($name in 'session.yaml','injector-status.yaml','command.txt','command.lock','stop-request.yaml','fixture.tmp') {
        $file = Join-Path $folder $name
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    [IO.Directory]::Delete($folder)
}
