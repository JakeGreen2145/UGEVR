# Attach after a controlled desktop restart

`hosted-chart restart-attach` attaches to a **separately started**, opted-in replacement desktop. Select the completed session by directory and the trusted SHA-256 of its final `chart.yaml`. Select the replacement by its own directory, run ID, PID and UTC creation ticks. Neither an executable name nor a provider can select the target. The command never starts, stops, adopts or searches for a process. The desktop still exits on its own schedule.

The predecessor must have an unowned, detached, clean, zero-exit receipt, an exited PID, matching finished inventory and a complete ordered one-pair and drain log. Keep the original directory in place. The replacement needs a fresh staged image path and run ID, a different PID and creation time later than the previous exit receipt's write time. A reused previous PID, changed receipt, mismatched logs, inconclusive process identity or unverified cleanup disqualifies this sequence. Use trusted private directories without concurrent writers and an unchanged system clock.

## Wait before startup and select a live desktop

Use a fresh [prepared receiver](receiver.md#offline-preparation) and the run ID from its prepared receipt. This shorter workflow selects one live desktop. Use the separate restart procedure below to prove continuity with a previous desktop. All player commands still require a separately admitted exclusive run.

In a private directory outside the session, choose a fresh absolute filename for `$invite`. In terminal A start the wait first. In terminal B explicitly opt in with `dotnet $cli hosted-chart desktop --session-dir $s --allow-attach true` before the wait expires. Keep B open through natural exit. The wait never launches the desktop or activates stereo.

~~~powershell
dotnet $cli hosted-chart wait-invitation --session-dir $s --expected-run-id $run --timeout-seconds 30 |
    Out-File -FilePath $invite -Encoding utf8 -NoClobber -ErrorAction Stop
if ($LASTEXITCODE -ne 0) { throw 'No confirmed invitation' }
Get-Content -LiteralPath $invite
~~~

While the loader starts, the wait rechecks the selected run, PID, creation time
and executable even if the pipe has connected but the first callback has not
answered. It sends at most one status request. If the desktop exits, the
receipt changes identity or the invitation window closes, the wait closes its
connection and fails without attaching. Discard any output from a failed wait.
Check `hosted-chart status --session-dir $s` and the desktop's startup opt-in.
Use a fresh prepared session if the window closed.

Check the invited run, executable, PID and creation ticks. In A explicitly select it and keep the attachment client connected. Once it reports attachment after pair 1 and tick 3, use terminal C for status and cooperative stop. Set `$cli`, `$s` and `$invite` identically in each terminal.

~~~powershell
# A
dotnet $cli hosted-chart attach --session-dir $s --invitation $invite
# C
dotnet $cli hosted-chart status --session-dir $s --invitation $invite
dotnet $cli hosted-chart stop --session-dir $s --invitation $invite
~~~

The file supplies a selection only. Every command rechecks the live session, process creation identity, pinned private files and responding pipe server. Never mix the file with manual selectors. The full `--expected-run-id`, `--process-id` and `--process-start-utc-ticks` tuple also works. The existing `detach` command remains available. A selected stop asks the receiver to drain stereo and leaves the unowned process alive. Require detached, cleanup complete, matched and unowned in both receipts. Use plain `status --session-dir` after natural exit. A missed or consumed invitation cannot activate stereo again. Inspect the final status and use a fresh prepared copy for a separately authorized attempt.

For an offline check, run the following against the accepted inactive source and receiver payload. The harness prepares a private copy, simulates the process identity and submission barrier, and uses the public chart command parser and a real same-process pipe. It checks stale selection, duplicate attachment, early stop, drain, replay and missing interop. It never starts the copied player.

~~~powershell
dotnet run --project "$d\ReceiverOffline" -c Release -- --selection "$chart\Hosted" "$out\HostedStereo"
~~~

## Offline preflight

Use the [accepted predecessor](receiver.md#controlled-result-at-5b35615) directly. Do not launch the predecessor again. Use the [two-payload check](session.md#check-shared-source-changes-offline) and [receiver preparation](receiver.md#offline-preparation) on the candidate checkout with a fresh output and replacement session. Keep the original, interop, predecessor and new private inventories. Use the same `$d`, `$cli` and `$s` as preparation.

~~~powershell
$old = 'X:\chart-attach-5b35615'
$sha = '3755ddfb003549295b91b8bf8d853ce66dc6194232a2f419393b9cc8a77facbc'
if ((Get-FileHash -LiteralPath "$old\chart.yaml").Hash -ne $sha) { throw 'Previous receipt changed' }
dotnet $cli hosted-chart status --session-dir $old
dotnet $cli hosted-chart status --session-dir $s
python -B "$d\test_capture_chart.py" $cli $s
dotnet run --project "$d\ReceiverOffline" -c Release -- "$s\Hosted" $old $sha
~~~

Require the old status to show detached, cleanup complete, exit code zero, unowned and exited. Require the replacement prepared with PID zero. The offline harness reads the retained logs and files, simulates the predecessor exit and uses its own PID for both pipe endpoints. It covers stale selectors, identity replacement, wrong digest, duplicate attachment, failed drain and loss of the client. Require both successful simulated restart and rejection of a simulated fast detach despite clean drain. These checks do not authorize a graphical run.

## One separately authorized replacement

Only the exclusive validator may run the graphical sequence after obtaining authorization and a lease. Use the same Windows user and elevation in each client. Prepare the commands in advance. Capture each command's arguments, exit code, stdout and stderr separately outside the sessions. Allow 90 seconds total. Stop at the first unexpected result without retrying, forcing an exit or claiming cleanup. The two intentional stale commands below must be refused.

Use `capture_chart.py` for each foreground command below. Set $out to an existing private output directory outside both sessions. Each invocation creates a new subdirectory with arguments.json, stdout, stderr and exit.json. Use the child exit integer in exit.json and require a matching wrapper exit. A missing receipt fails the sequence. Keep the foreground processes connected in separate terminals. Read stderr directly from the restart directory for readiness. A redirected Windows PowerShell 5.1 Start-Process object can lose ExitCode even when a prepared snapshot prints correctly.

1. Set $run to the exact prepared run_id from preflight. Start one passive desktop in terminal A. Immediately run the second command in terminal B.

~~~powershell
python -B "$d\capture_chart.py" "$out\desktop" $cli desktop --session-dir $s --allow-attach true
python -B "$d\capture_chart.py" "$out\invite" $cli wait-invitation --session-dir $s --expected-run-id $run
~~~

Require exit 0 and invited in the invite receipt, matched live identity, confirmed receiver, unchanged pins and unowned process. Copy $playerId and $ticks from that same response as exact strings. The wait shares one deadline across prepared state and pipe startup (20 seconds by default, adjustable with --timeout-seconds from 1 to 30). It never attaches or extends the invitation, which normally lasts about 16 seconds. A plain status snapshot can still report prepared before startup.

2. In the attachment client present the **old** selector to the **new** directory. Require exit 2 and a stale invitation error. Then use the fresh selector for restart attachment.

~~~powershell
$stale = @('--expected-run-id', 'ca51dc9da0df46b3ad0284ed106d4820',
           '--process-id', '64680', '--process-start-utc-ticks', '639332499172420045')
$target = @('--session-dir', $s, '--expected-run-id', $run,
            '--process-id', $playerId, '--process-start-utc-ticks', $ticks)
python -B "$d\capture_chart.py" "$out\stale-attach" $cli attach --session-dir $s @stale
if ($LASTEXITCODE -ne 2) { throw 'Expected stale attach refusal' }
python -B "$d\capture_chart.py" "$out\restart" $cli restart-attach @target --previous-session-dir $old --previous-receipt-sha256 $sha
~~~

3. Wait for the restart client's **Ready to detach** message and keep that client connected. In another client use the same variables. Present the old detach selector, require exit 2 and the stale invitation error, and check the replacement remains attached. Explicitly detach the replacement and immediately capture its live status during the five-second post-drain window.

~~~powershell
python -B "$d\capture_chart.py" "$out\stale-detach" $cli detach --session-dir $s @stale
if ($LASTEXITCODE -ne 2) { throw 'Expected stale detach refusal' }
python -B "$d\capture_chart.py" "$out\attached" $cli status --session-dir $s
python -B "$d\capture_chart.py" "$out\detach" $cli detach @target
python -B "$d\capture_chart.py" "$out\detached" $cli status --session-dir $s
~~~

4. Require restart and detach exits zero with the same live matched replacement, unowned, detached and cleanup complete. The restart receipt must bind the previous digest, ID, PID and ticks. Require `restart_confirmed` true, `invited_callbacks` equal to 2 and `attached_callbacks` at least 2. Each count represents a new challenge on a distinct pipe connection with a verified server PID and creation identity. The pinned receiver handles at most one request per LateUpdate. Attached responses begin only after pair 1 and trailing tick 3. These counts establish separate callbacks, without claiming a particular frame rate or additional stereo pairs.
5. Wait for natural zero exit and desktop command success. Capture final status with the new PID exited using `python -B "$d\capture_chart.py" "$out\final" $cli status --session-dir $s`. Independently replay the [receiver acceptance checks](receiver.md#one-authorized-desktop-and-one-attachment) for the new run. Require a single activation, one verified pixel pair, restored camera, tick 3 Skipped, all four destroy results zero, no OpenVR and 480 unchanged desktop updates. Compare the retained predecessor and original inventories, interop and immutable private files again. Neither a clean early detach with insufficient callbacks nor an abnormal lease-loss drain counts as a pass.

## Controlled restart evidence from [#286](https://github.com/JakeGreen2145/UGEVR/pull/286)

* `chart-restart-9f559b0` stopped when a redirected status client printed prepared and the wrapper lost its numeric exit code. No stale or attach command ran. The invitation expired and the player exited naturally with code zero. Cleanup remained unconfirmed.
* `chart-restart-9483a63` stopped before the first child. The validator tried to create the existing capture directory and received Windows error 183. The prepared PID remained zero, the original files were intact and no runtime remained.
* `chart-restart-9483a63-b` v3 attempt 1 passed in 11.265 seconds at `9483a6345201698ed1fb3bb06644d81c146530f1` against the [accepted predecessor](receiver.md#controlled-result-at-5b35615). The corrected sequence checked the existing empty capture directory and read both stale errors from stdout with numeric exit 2. The replacement recorded two invited and seven attached callbacks, one restored pair, trailing tick 3 Skipped and four successful destroys. It detached while matched, alive and unowned, finished 480 unchanged updates and exited naturally with zero owned processes remaining. OpenVR was absent. Original and interop inventories matched. The independently verified individual record digest was `7291daad5fc2f89acee768ad52ebb1851fbf338e03525be9d41e3ff7ddf61049`.

This pass covers manual selectors and explicit detach on one controlled Windows x64 Unity 2019.4.31f1 Built-in D3D11 chart with the private scripted loader. It predates saved invitation selection and selected stop. Those additions have offline coverage only. The result establishes no support for arbitrary players, stripped APIs, providers, physical hardware or external XR runtimes.
