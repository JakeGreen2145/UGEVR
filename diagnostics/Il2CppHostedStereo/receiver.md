# Attach to a running controlled IL2CPP desktop

Only the exclusive validator may start the desktop, after authorization and a lease for this exact build. Use one disposable copy of the retained d967fdd graphics chart. This tests late activation of an already loaded, explicitly enabled receiver with the private scripted D3D11 loader. There is no game discovery, injection, provider, SteamVR or physical runtime. Generic attach and IL2CPP launch remain unavailable.

## Offline preparation

Start with the toolchain and retained input paths from [chart sessions](session.md). Use trusted local paths without links, concurrent writers or unrelated processes. Use a separate fresh session for each operation. Keep captures outside the session. The ordinary active plugin cannot serve an invitation.

~~~powershell
$d = "diagnostics\Il2CppHostedStereo"
$chart = "X:\u41chart-d967fdd"
$native = "X:\u41st-ca06681\Build\HostedStereo"
$out = "X:\chart-receiver-build-01"
$s = "X:\chart-receiver-01"
$cli = "$PWD\controller\UGEVR.Controller\bin\Release\net10.0\UGEVR.Controller.dll"
dotnet build controller/UGEVR.Controller -c Release
python -B "$d\build.py" $out --receiver --cache "$chart\cache" --interop "$chart\Hosted\BepInEx\interop" --accepted-native $native
dotnet $cli hosted-chart prepare --source "$chart\Hosted" --payload "$out\HostedStereo" --session-dir $s --receiver true
dotnet $cli hosted-chart status --session-dir $s
dotnet run --project "$d\ReceiverOffline" -c Release -- "$s\Hosted"
~~~

Require successful exits. Save the prepared run ID, pinned receiver SHA-256, controller hash and preflight inventories of the original chart, pristine player and generated interop. Require a fresh copy, prepared state, PID zero and no player log. The offline test uses its own PID for both ends of a real Windows pipe, a simulated render barrier and a read-only payload check. Its simulated pixel failure is intentional. It must end with the successful foreground attachment check. The controller checks the complete private copy again before startup. The live check excludes only the existing mutable chainloader cache contents and two loader logs.

## One authorized desktop and one attachment

Use three clients under the same Windows user and elevation. Have the status and command clients ready before startup. Set `$cli` and `$s` identically in each. The first command starts the passive desktop only. Keep it in the foreground until natural exit.

~~~powershell
dotnet $cli hosted-chart desktop --session-dir $s --allow-attach true
~~~

In the second client check status until `invited` with `process_identity: "matched"`, `receiver_confirmed: "true"`, `owned_process: "false"`, and the exact prepared run ID. Allow up to 30 seconds for startup. The invitation lasts at most 160 LateUpdates (roughly 16 seconds) or 30 seconds from receiver creation, whichever comes first. Capture the current PID and UTC creation ticks as decimal strings. A running process alone gives no authority to attach.

~~~powershell
dotnet $cli hosted-chart status --session-dir $s
# Set $run, $playerId and $ticks to the three exact strings from the invited receipt.
$target = @("--session-dir", $s, "--expected-run-id", $run, "--process-id", $playerId, "--process-start-utc-ticks", $ticks)
dotnet $cli hosted-chart attach @target
~~~

Keep the attach client open. In the third client use the identical target values. Check status for `attached` after the submitted pair and trailing tick. Detach promptly. Capture both command outputs and status again immediately, while the desktop still runs.

~~~powershell
dotnet $cli hosted-chart status --session-dir $s
dotnet $cli hosted-chart detach @target
dotnet $cli hosted-chart status --session-dir $s
~~~

Require both clients to exit 0 with `detached`, matched live process, same run and creation identity, unowned process and complete cleanup. The receiver holds the desktop for about five seconds after drain before allowing the remaining chart updates to finish at normal speed. The original desktop command must exit 0 after the player exits naturally. Allow 90 seconds total for the validation sequence. Never force a close on timeout.

Retain separate controller outputs, chart.yaml, player.log and Hosted/BepInEx/LogOutput.log. Require exactly one ordered CHART_RECEIVER sequence for this run (invited, Starting, Attached, Draining, Detached). Verify no HOST_STEREO activation before Starting. Check the independent Linear Direct3D11 chart start and 480 unchanged updates, inactive camera plugin, one restored pair, tick 3 Skipped, four zero destroys, one valid pixel result, absent OpenVR and verified drain. Recheck all original and interop hashes. The eight-pair replay script targets the separate complete mode.

## Failure boundaries

A command selects one session and one exact PID, creation time and image. The OS pipe server PID must agree. Requests use fresh challenges in both directions and a final confirmation after identity checks. Only status, one attach and a subsequent detach are supported. Same-user access assumes a trusted account and private staging directory. These checks provide no protection from a hostile administrator or another program controlling that account.

Connections have a 2.5 second connect limit and a one second receiver handshake limit. Client communication deadlines are 4 seconds for status, 35 for attach and 10 for detach. Losing the foreground client or reaching 20 seconds of lease time or receiver frame 300 requests cooperative drain. A verified abnormal drain reports `client_lost` or `lease_expired` and exits nonzero. A failed or uncertain drain must never be counted as clean. Preserve the existing session and logs on refusal. No detach path stops the player or transfers process ownership. A consumed or expired invitation requires a fresh authorized desktop.

Before the first completed pair and trailing tick, a lost lease seals the owner immediately. The receiver records whether an owner existed, stops pumping, and drains only issued work. A bound owner requires a Drained snapshot and desktop verification. Only tick zero can report all four destroy results as never acquired. Later ticks require four successful destroys. No pair or pixel check is required for this abnormal cleanup. The outcome stays nonzero and cannot count as an attachment pass. The offline harness exercises loss before initialization, disconnection before submission and expiry with a pending pair.

## Controlled result at 5b35615

One claimed passive desktop completed an explicit attach and detach in
9.97 s. The prepared run ID and live PID and creation time matched
through invitation, attachment and the detached receipt. The desktop
remained alive at detach and then exited naturally. All three controller
commands and the player exited zero.

The log replay confirmed one pixel-checked pair and its trailing tick
before attachment acknowledgement. Detach drained tick 3 with a skipped
frame and four zero destroy results. Desktop state was unchanged for
480 updates, OpenVR was absent, and the source chart, pristine player,
interop and required private inputs matched. The queue recorded a pass.

The session is retained in X:\chart-attach-5b35615 and the replay in
X:\chart-attach-5b35615-replay.json.

| Artifact | SHA-256 |
| --- | --- |
| Final chart.yaml | 3755ddfb003549295b91b8bf8d853ce66dc6194232a2f419393b9cc8a77facbc |
| player.log | 16b71c9a20c59ebc1bd16598e59972a02edb1c37d2fae2937688cff44425eb74 |
| BepInEx/LogOutput.log | 93268c7ebf3b928bfdd2c7169d16536e8fadf7ac1c3903d3ed04e742adf863aa |
| Replay JSON | 7215308a0777d88c735a0bfa061566f6109d70e83fc7c251bb703f354c43313f |
