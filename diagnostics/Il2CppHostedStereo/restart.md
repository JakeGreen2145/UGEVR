# Attach after a controlled desktop restart

`hosted-chart restart-attach` attaches to a **separately started**, opted-in replacement desktop. Select the completed session by directory and the trusted SHA-256 of its final `chart.yaml`. Select the replacement by its own directory, run ID, PID and UTC creation ticks. Neither an executable name nor a provider can select the target. The command never starts, stops, adopts or searches for a process. The desktop still exits on its own schedule.

The predecessor must have an unowned, detached, clean, zero-exit receipt, an exited PID, matching finished inventory and a complete ordered one-pair and drain log. Keep the original directory in place. The replacement needs a fresh staged image path and run ID, a different PID and creation time later than the previous exit receipt's write time. A reused previous PID, changed receipt, mismatched logs, inconclusive process identity or unverified cleanup disqualifies this sequence. Use trusted private directories without concurrent writers and an unchanged system clock.

## Offline preflight

Use the [accepted predecessor](receiver.md#controlled-result-at-5b35615) directly. Do not launch the predecessor again. Use the [two-payload check](session.md#check-shared-source-changes-offline) and [receiver preparation](receiver.md#offline-preparation) on the candidate checkout with a fresh output and replacement session. Keep the original, interop, predecessor and new private inventories. Use the same `$d`, `$cli` and `$s` as preparation.

~~~powershell
$old = 'X:\chart-attach-5b35615'
$sha = '3755ddfb003549295b91b8bf8d853ce66dc6194232a2f419393b9cc8a77facbc'
if ((Get-FileHash -LiteralPath "$old\chart.yaml").Hash -ne $sha) { throw 'Previous receipt changed' }
dotnet $cli hosted-chart status --session-dir $old
dotnet $cli hosted-chart status --session-dir $s
dotnet run --project "$d\ReceiverOffline" -c Release -- "$s\Hosted" $old $sha
~~~

Require the old status to show detached, cleanup complete, exit code zero, unowned and exited. Require the replacement prepared with PID zero. The offline harness reads the retained logs and files, simulates the predecessor exit and uses its own PID for both pipe endpoints. It covers stale selectors, identity replacement, wrong digest, duplicate attachment, failed drain and loss of the client. Require both successful simulated restart and rejection of a simulated fast detach despite clean drain. These checks do not authorize a graphical run.

## One separately authorized replacement

Only the exclusive validator may run the graphical sequence after obtaining authorization and a lease. Use the same Windows user and elevation in each client. Prepare the commands in advance. Capture each command's arguments, exit code, stdout and stderr separately outside the sessions. Allow 90 seconds total. Stop at the first unexpected result without retrying, forcing an exit or claiming cleanup. The two intentional stale commands below must be refused.

1. Start exactly one passive replacement with `dotnet $cli hosted-chart desktop --session-dir $s --allow-attach true`. Keep the desktop command in the foreground. Obtain `invited` from `dotnet $cli hosted-chart status --session-dir $s`. Check the new prepared ID, matched live identity, confirmed receiver, unchanged pins and unowned process. Use the new receipt's exact strings for `$run`, `$playerId` and `$ticks`. The invitation normally lasts about 16 seconds.
2. In the attachment client present the **old** selector to the **new** directory. Require exit 2 and a stale invitation error. Then use the fresh selector for restart attachment.

~~~powershell
$stale = @('--expected-run-id', 'ca51dc9da0df46b3ad0284ed106d4820',
           '--process-id', '64680', '--process-start-utc-ticks', '639332499172420045')
$target = @('--session-dir', $s, '--expected-run-id', $run,
            '--process-id', $playerId, '--process-start-utc-ticks', $ticks)
dotnet $cli hosted-chart attach --session-dir $s @stale
if ($LASTEXITCODE -ne 2) { throw 'Expected stale attach refusal' }
dotnet $cli hosted-chart restart-attach @target --previous-session-dir $old --previous-receipt-sha256 $sha
~~~

3. Wait for the restart client's **Ready to detach** message and keep that client connected. In another client use the same variables. Present the old detach selector, require exit 2 and the stale invitation error, and check the replacement remains attached. Explicitly detach the replacement and immediately capture its live status during the five-second post-drain window.

~~~powershell
dotnet $cli hosted-chart detach --session-dir $s @stale
if ($LASTEXITCODE -ne 2) { throw 'Expected stale detach refusal' }
dotnet $cli hosted-chart status --session-dir $s
dotnet $cli hosted-chart detach @target
dotnet $cli hosted-chart status --session-dir $s
~~~

4. Require restart and detach exits zero with the same live matched replacement, unowned, detached and cleanup complete. The restart receipt must bind the previous digest, ID, PID and ticks. Require `restart_confirmed` true, `invited_callbacks` equal to 2 and `attached_callbacks` at least 2. Each count represents a new challenge on a distinct pipe connection with a verified server PID and creation identity. The pinned receiver handles at most one request per LateUpdate. Attached responses begin only after pair 1 and trailing tick 3. These counts establish separate callbacks, without claiming a particular frame rate or additional stereo pairs.
5. Wait for natural zero exit and desktop command success. Capture final status with the new PID exited. Independently replay the [receiver acceptance checks](receiver.md#one-authorized-desktop-and-one-attachment) for the new run. Require a single activation, one verified pixel pair, restored camera, tick 3 Skipped, all four destroy results zero, no OpenVR and 480 unchanged desktop updates. Compare the retained predecessor and original inventories, interop and immutable private files again. Neither a clean early detach with insufficient callbacks nor an abnormal lease-loss drain counts as a pass.
