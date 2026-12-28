function Invoke-OwnedPhase {
    param(
        [Parameter(Mandatory)] [ValidateSet('build', 'player')] [string] $Phase,
        [Parameter(Mandatory)] [string] $Executable,
        [Parameter(Mandatory)] [string] $Arguments,
        [Parameter(Mandatory)] [string] $RunDirectory
    )

    $ErrorActionPreference = 'Stop'
    $limit = if ($Phase -eq 'build') { 180000 } else { 15000 }
    $log = Join-Path $RunDirectory "$Phase-phase.json"
    if ($Phase -eq 'player') {
        $build = Get-Content -Raw -LiteralPath (Join-Path $RunDirectory 'build-phase.json') | ConvertFrom-Json
        if ($build.status -ne 'passed') { throw 'Player phase requires an on-time successful editor exit.' }
    }

    # Exclusive use of the test machine is required. The reservation also prevents
    # a second invocation of this phase against the same evidence directory.
    $reservation = [IO.File]::Open((Join-Path $RunDirectory "$Phase.started"), 'CreateNew')
    $reservation.Dispose()
    $conflicts = @(Get-Process -Name Unity,LocalGameplay,Turning,Roomscale,HeadContact,HeadContactGraphics,
        vrserver,vrcompositor -ErrorAction SilentlyContinue)
    if ($conflicts.Count -gt 0) {
        [ordered]@{
            phase = $Phase; status = 'conflict'; checkedUtc = [DateTime]::UtcNow.ToString('o')
            conflicts = @($conflicts | Select-Object ProcessName,Id)
        } | ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 -LiteralPath $log
        throw "$Phase refused because a conflicting process is active. See $log."
    }

    $requestedUtc = [DateTime]::UtcNow
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $owned = Start-Process -FilePath $Executable -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    } catch {
        [ordered]@{
            phase = $Phase; status = 'launch_failed'; executable = $Executable
            requestedUtc = $requestedUtc.ToString('o'); error = $_.Exception.Message
        } | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath $log
        throw
    }

    $identity = [ordered]@{
        phase = $Phase; executable = $Executable; pid = $owned.Id
        requestedUtc = $requestedUtc.ToString('o'); startedUtc = $owned.StartTime.ToUniversalTime().ToString('o')
        timeoutMilliseconds = $limit; status = 'started'
    }
    $startLog = Join-Path $RunDirectory "$Phase-start.json"
    $identity | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath $startLog
    try {
        $remaining = [Math]::Max(0, $limit - $timer.ElapsedMilliseconds)
        $exited = $owned.WaitForExit([int]$remaining)
    } catch {
        $identity.status = 'wait_failed'
        $identity.elapsedSeconds = $timer.Elapsed.TotalSeconds
        $identity.error = $_.Exception.Message
        $identity | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath $log
        throw
    }
    $elapsed = $timer.Elapsed.TotalSeconds
    $identity.elapsedSeconds = $elapsed
    if (!$exited -or $elapsed * 1000 -ge $limit) {
        $identity.status = 'timeout'
        $identity | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath $log

        # Observe the captured process handle only. Do not replace the timeout
        # result, launch another phase or terminate from a process-name match.
        $lateExit = $exited -or $owned.WaitForExit(15000)
        [ordered]@{
            phase = $Phase; pid = $owned.Id; startedUtc = $identity.startedUtc
            observedExit = $lateExit; exitCode = $(if ($lateExit) { $owned.ExitCode })
            observedElapsedSeconds = $timer.Elapsed.TotalSeconds
            checkedUtc = [DateTime]::UtcNow.ToString('o')
        } | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $RunDirectory "$Phase-timeout-cleanup.json")
        throw "$Phase timed out. Stop this attempt and keep the machine reserved until owned cleanup is confirmed."
    }

    $identity.exitCode = $owned.ExitCode
    $identity.status = if ($owned.ExitCode -eq 0) { 'passed' } else { 'failed' }
    $identity | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath $log
    if ($identity.status -ne 'passed') { throw "$Phase exited with code $($owned.ExitCode). See $log." }
}
