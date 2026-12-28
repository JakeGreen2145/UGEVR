#requires -Version 7.0
# Run after dotnet build controller/UGEVR.Controller -c Release.
param([string]$ControllerPath = "$PSScriptRoot/../controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll")
$ErrorActionPreference = 'Stop'
$controller = (Resolve-Path -LiteralPath $ControllerPath).ProviderPath
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$current = Get-Process -Id $PID
$ticks = $current.StartTime.ToUniversalTime().Ticks
$folder = Join-Path ([IO.Path]::GetTempPath()) ("UGEVR wait " + [guid]::NewGuid().ToString('N'))
$session = [ordered]@{
    schema_version='1'; run_id=[guid]::NewGuid().ToString(); state='active'; executable=$current.Path
    process_id="$PID"; process_start_utc_ticks="$ticks"; owned_process='true'; last_error=''; cleanup_complete='false'
}
$heartbeat = [ordered]@{
    schema_version='1'; run_id=$session.run_id; process_id="$PID"; engine_ready='true'
    runtime='openvr'; runtime_ready='true'; rendering_active='true'; acknowledged_revision='7'; submitted_pairs='123'
}
$passed = 0

function Write-Fixture($Name, $Fields) {
    $lines = foreach ($entry in $Fields.GetEnumerator()) {
        "$($entry.Key): " + (ConvertTo-Json -Compress -InputObject $entry.Value)
    }
    Set-Content -LiteralPath "$folder/fixture.tmp" -Value $lines -Encoding utf8NoBOM
    # wait-session may still have the previous receipt open on Windows.
    # Keep publication atomic and bound the retry as in Test-Frontend.ps1.
    for ($attempt = 0; ; $attempt++) {
        try { [IO.File]::Move("$folder/fixture.tmp", "$folder/$Name.yaml", $true); break }
        catch [IO.IOException], [UnauthorizedAccessException] {
            if ($attempt -ge 9) { throw }
            Start-Sleep -Milliseconds 20
        }
    }
}
function Get-FixtureSnapshot {
    $items = foreach ($item in Get-ChildItem -LiteralPath $folder -Force | Sort-Object Name) {
        $digest = if ($item.PSIsContainer) { 'directory' } else { (Get-FileHash -LiteralPath $item.FullName).Hash }
        "$($item.Name) $($item.LastWriteTimeUtc.Ticks) $digest"
    }
    return $items -join "`n"
}
function Assert-Selected($Output) {
    $expected = @{
        operation_result='session_selected'; state='active'; run_id=$session.run_id; process_id="$PID"
        process_start_utc_ticks="$ticks"; process_identity='matched'; process_alive='true'
        injector_status='fresh'; engine_ready='true'; runtime_ready='true'; rendering_active=$heartbeat.rendering_active
        acknowledged_revision='7'; submitted_pairs='123'; owned_process='true'; runtime='openvr'
    }
    foreach ($field in $expected.GetEnumerator()) {
        if ($Output -notmatch ('(?m)^' + $field.Key + ': "' + [regex]::Escape($field.Value) + '"\r?$')) {
            throw "Missing or wrong $($field.Key) in selection output: $Output"
        }
    }
}
function Test-CallbackStatus([string]$Name, $Fields, [string]$ExpectedStatus) {
    Write-Fixture injector-status $Fields
    $before = Get-FixtureSnapshot
    $lines = & $dotnet $controller status --session-dir $folder
    if ($LASTEXITCODE -or (Get-FixtureSnapshot) -cne $before) { throw "$Name failed read-only status." }
    $status = @{}
    foreach ($line in $lines) {
        $key, $value = $line -split ': ', 2
        $status[$key] = ConvertFrom-Json -InputObject $value
    }
    if ($status.injector_status -cne $ExpectedStatus) { throw "$Name reported $($status.injector_status)." }
    foreach ($key in 'engine_ready','runtime_ready','rendering_active') {
        $expected = if ($ExpectedStatus -eq 'fresh') { $Fields[$key] } else { 'false' }
        if ($status[$key] -cne $expected) { throw "$Name returned incorrect $key." }
    }
    foreach ($key in $callback.Keys) {
        if ($ExpectedStatus -eq 'fresh' -and $Fields.Contains($key)) {
            if ($status[$key] -cne $Fields[$key]) { throw "$Name did not report $key." }
        } elseif ($status.ContainsKey($key)) { throw "$Name leaked unverified $key." }
    }
    $script:passed++
}
function Test-Selection([string]$Name, [int]$ExitCode, [string[]]$Options = @(),
                        [string]$Exe = $current.Path, [int]$Timeout = 3, [scriptblock]$Publish) {
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($value in @($controller, 'wait-session', '--session-dir', $folder, '--exe', $Exe,
                         '--timeout-seconds', "$Timeout") + $Options) {
        $start.ArgumentList.Add($value)
    }
    $before = Get-FixtureSnapshot
    $child = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        if ($Publish) {
            if ($child.WaitForExit(900)) { throw "$Name finished before the fixture changed. $($stderr.Result)" }
            if ((Get-FixtureSnapshot) -cne $before) { throw "$Name changed files while waiting." }
            & $Publish $child
            $before = Get-FixtureSnapshot
        }
        if (!$child.WaitForExit(10000)) { throw "$Name exceeded the test deadline." }
        if ($child.ExitCode -ne $ExitCode) {
            throw "$Name returned $($child.ExitCode), expected $ExitCode. $($stdout.Result) $($stderr.Result)"
        }
        if ($ExitCode -eq 0) { Assert-Selected $stdout.Result }
        elseif ($stdout.Result.Contains('session_selected')) { throw "$Name reported a selection on failure." }
        if ((Get-FixtureSnapshot) -cne $before) { throw "$Name changed session files." }
        $script:passed++
    } finally {
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
        $child.Dispose()
    }
}

$null = New-Item -ItemType Directory -Path $folder
try {
    Test-Selection 'late receipt and staged readiness' 0 -Timeout 8 -Options @(
        '--expected-run-id', $session.run_id, '--process-id', "$PID", '--process-start-utc-ticks', "$ticks",
        '--wait-for-render', 'true'
    ) -Publish {
        param($Child)
        Write-Fixture session $session
        $heartbeat.runtime_ready = 'false'
        $heartbeat.rendering_active = 'false'
        Write-Fixture injector-status $heartbeat
        if ($Child.WaitForExit(350)) { throw "Exited before runtime readiness. $($stdout.Result) $($stderr.Result)" }
        $heartbeat.runtime_ready = 'true'
        Write-Fixture injector-status $heartbeat
        if ($Child.WaitForExit(350)) { throw "Exited before rendering readiness. $($stdout.Result) $($stderr.Result)" }
        $heartbeat.rendering_active = 'true'
        $heartbeat.submitted_pairs = '0'
        Write-Fixture injector-status $heartbeat
        if ($Child.WaitForExit(350)) { throw 'Exited before the first stereo submission.' }
        $heartbeat.submitted_pairs = '123'
        Write-Fixture injector-status $heartbeat
    }
    $session.state = 'waiting_for_injector'
    Write-Fixture session $session
    Test-Selection 'supervisor activation' 0 -Timeout 6 -Publish {
        $session.state = 'active'
        Write-Fixture session $session
    }
    $pin = 'a1' * 32
    Test-Selection 'legacy receipt cannot prove a pin' 3 -Options @('--expected-adapter-sha256',$pin)
    Test-Selection 'invalid requested pin' 2 -Options @('--expected-adapter-sha256','invalid')
    $session.adapter_route = 'mono_candidate'
    Write-Fixture session $session
    Test-Selection 'incomplete receipt pin' 2
    $session.adapter_inputs_sha256 = $pin
    Write-Fixture session $session
    Write-Fixture injector-status $heartbeat
    Test-Selection 'matching adapter inputs' 0 -Options @('--expected-adapter-sha256',$pin.ToUpperInvariant())
    Test-Selection 'wrong adapter inputs' 3 -Options @('--expected-adapter-sha256',('f' * 64))
    $session.state = 'waiting_for_injector'
    Write-Fixture session $session
    Test-Selection 'adapter changed during activation' 3 -Publish {
        $session.state = 'active'
        $session.adapter_inputs_sha256 = 'b' * 64
        Write-Fixture session $session
        Write-Fixture injector-status $heartbeat
    }
    $session.Remove('adapter_route')
    $session.Remove('adapter_inputs_sha256')
    Write-Fixture session $session
    Write-Fixture stop-request @{run_id=$session.run_id; force='false'}
    try { Test-Selection 'pending stop' 3 }
    finally { Remove-Item -LiteralPath "$folder/stop-request.yaml" }
    $heartbeat.rendering_active = 'false'
    Write-Fixture injector-status $heartbeat
    Test-Selection 'ready without rendering' 0 -Options @('--wait-for-render','false')
    Test-Selection 'cancel during rendering wait' 130 -Timeout 6 -Options @(
        '--wait-for-render','true','--cancel-after-seconds','1')
    Test-Selection 'replaced run' 3 -Timeout 6 -Options @('--wait-for-render','true') -Publish {
        $session.run_id = [guid]::NewGuid().ToString()
        $heartbeat.run_id = $session.run_id
        $heartbeat.rendering_active = 'true'
        Write-Fixture session $session
        Write-Fixture injector-status $heartbeat
    }
    Test-Selection 'wrong expected run' 3 -Options @('--expected-run-id',[guid]::NewGuid().ToString())
    Test-Selection 'wrong executable' 3 -Exe (Join-Path $env:WINDIR 'System32/cmd.exe')
    Test-Selection 'wrong requested PID' 3 -Options @('--process-id', "$($PID+1)", '--process-start-utc-ticks', "$ticks")
    Test-Selection 'wrong requested creation time' 3 -Options @('--process-id', "$PID", '--process-start-utc-ticks', "$($ticks+1)")
    Test-Selection 'PID without creation time' 2 -Options @('--process-id', "$PID")
    Test-Selection 'creation time without PID' 2 -Options @('--process-start-utc-ticks', "$ticks")
    Test-Selection 'timeout too small' 2 -Timeout 0
    Test-Selection 'timeout too large' 2 -Timeout 301
    $session.process_start_utc_ticks = "$($ticks+1)"
    Write-Fixture session $session
    Test-Selection 'receipt no longer matches live process' 3
    $session.process_start_utc_ticks = "$ticks"
    $session.owned_process = 'false'
    Write-Fixture session $session
    Test-Selection 'unowned process' 3
    $session.owned_process = 'true'
    foreach ($state in 'stopped','failed') {
        $session.state = $state
        Write-Fixture session $session
        Test-Selection "$state receipt" 3
    }
    $session.state = 'active'
    Write-Fixture session $session
    $heartbeat.process_id = "$($PID+1)"
    Write-Fixture injector-status $heartbeat
    Test-Selection 'mismatched producer' 3
    $heartbeat.process_id = "$PID"
    Write-Fixture injector-status $heartbeat
    [IO.File]::SetLastWriteTimeUtc("$folder/injector-status.yaml", [datetime]::UtcNow.AddMinutes(-2))
    Test-Selection 'stale heartbeat' 4 -Timeout 1
    [IO.File]::SetLastWriteTimeUtc("$folder/injector-status.yaml", [datetime]::UtcNow.AddHours(1))
    Test-Selection 'future heartbeat' 4 -Timeout 1
    $session.cleanup_complete = 'true'
    Write-Fixture session $session
    Write-Fixture injector-status $heartbeat
    Test-Selection 'cleanup already completed' 3
    $session.cleanup_complete = 'false'
    Write-Fixture session $session
    Write-Fixture injector-status $heartbeat
    Test-Selection 'fresh again' 0

    $callback = @{
        engine_callback_state='running'; engine_callback_epoch='1'; engine_update_count='2'
        engine_end_frame_count='0'; engine_thread_id='42'
    }
    # Receipt values cannot substitute for the optional group on the live producer.
    $session.engine_callback_epoch = '999'
    Write-Fixture session $session
    Test-CallbackStatus 'legacy heartbeat' $heartbeat 'fresh'
    $running = $heartbeat + $callback
    Test-CallbackStatus 'second engine update' $running 'fresh'
    Test-Selection 'running callback heartbeat' 0
    foreach ($key in $callback.Keys) {
        $partial = $running + @{}
        $partial.Remove($key)
        Test-CallbackStatus "missing $key" $partial 'invalid'
    }
    foreach ($change in @(
        @{engine_callback_state='unknown'}, @{engine_callback_epoch='0'}, @{engine_callback_epoch='9223372036854775808'},
        @{engine_update_count='-1'}, @{engine_update_count='1'}, @{engine_end_frame_count='-1'},
        @{engine_end_frame_count='1.5'}, @{engine_thread_id='0'}, @{engine_thread_id='2147483648'},
        @{engine_ready='false'}
    )) {
        $invalid = $running + @{}
        foreach ($key in $change.Keys) { $invalid[$key] = $change[$key] }
        Test-CallbackStatus "inconsistent $key $($change[$key])" $invalid 'invalid'
    }
    Test-Selection 'malformed callbacks block selection' 3
    $inactive = $running + @{}
    $inactive.engine_ready = $inactive.runtime_ready = $inactive.rendering_active = 'false'
    foreach ($state in 'suspended','stopped') {
        $inactive.engine_callback_state = $state
        Test-CallbackStatus "$state callbacks" $inactive 'fresh'
        foreach ($key in 'engine_ready','runtime_ready','rendering_active') {
            $invalid = $inactive + @{}
            $invalid[$key] = 'true'
            Test-CallbackStatus "$state claiming $key" $invalid 'invalid'
        }
    }
    $inactive.engine_callback_state = 'running'
    $inactive.engine_callback_epoch = '2'
    foreach ($count in '0','1') {
        $inactive.engine_update_count = $count
        Test-CallbackStatus "warming up after $count updates" $inactive 'fresh'
    }
    Test-Selection 'warming up is not selectable' 4 -Timeout 1
    Write-Output "PASS: $passed read-only session selection and callback scenarios."
} finally {
    Remove-Item -LiteralPath "$folder/session.yaml","$folder/injector-status.yaml","$folder/fixture.tmp" -Force -ErrorAction SilentlyContinue
    [IO.Directory]::Delete($folder)
}
