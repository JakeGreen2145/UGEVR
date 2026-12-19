# HandPulseProbe

This standalone Windows diagnostic requests the fixed stimulus checked by
`diagnostics/hand_trace.py`. It uses the production legacy pair reader and
pulse output on axis 0. The sequence is left 1000 µs, right 3000 µs, left
2000 µs, with at least 150 ms after each completed call before the next.
The first refusal or uncertain result ends the sequence without retry.

## Offline checks

From the repository root with .NET 10 installed, run

```powershell
dotnet build diagnostics/HandPulseProbe -c Release -p:NuGetAudit=false
dotnet run --project diagnostics/HandPulseProbe/Checks -c Release -p:NuGetAudit=false
```

The checks compile the same stimulus and validation code with scripted
IVRSystem and IVRInput tables and temporary JSON files. They exclude the runtime entry
point and native library.

## Separately authorized simulator use only

Keep the Release build in its normal output directory in this checkout.
The legacy mode requires the single argument `--send-isolated-pattern`.
It expects an already running isolated server in the dedicated shell set up
by `scripts/Use-IsolatedTestHeadset.ps1 -SimulateHands -RecordHandHaptics`
without a named profile. Keep physical devices disconnected. Use a fresh isolated directory for each run. The probe
checks the server path and requires exactly one matching startup in the log before background initialization.
It pins the session and pair, checks settings and all OpenVR slots before
each request, and rejects even disconnected slots with a device class.
Only the diagnostic HMD and two role-matched hands with the haptic input
profile are accepted.

Capture stdout for per-attempt UTC timestamps, widths and results, and
stderr for startup or cleanup failures. Exit 0 requires three Requested
results and successful client shutdown. Compare the separate server log
with the trace verifier after driver cleanup. The probe does not stop the
server. Sequential runtime reads cannot exclude changes after the last
check, identify spoofed devices, or detect hardware outside OpenVR.
Requested indicates a returned API call. Driver receipt, width translation
and physical actuation each require independent evidence.

## Read-only action inspection

Use only `--inspect-isolated-actions` under the same isolated server and
inventory restrictions. This mode registers the same private manifest
and returns before constructing the pulse adapter. It never sends a pulse.
Inspect both hand routes before updating the action set and after five
updates targeted at 0, 50, 250, 1000 and 2000 ms from manifest return.
Elapsed times are measured at each query result. A three-second deadline
between calls bounds observation, with the separate client process timeout
covering stalled native calls.

Each JSON line reports binding metadata and origin identity independently.
A final ready result requires exactly one matching device and haptic path
and one origin with the pinned source and index on each hand in the last
sample. Missing data cannot pass. A conflicting path, ambiguous identity,
changed handle, legacy mode or lost isolation stops observation. Check the
driver log separately for two active bindings, zero events, no drops or
binding failures and graceful cleanup. The pulse replay requires actual
events and cannot certify a read-only run.

### Paired button control

The separate `--inspect-isolated-controls` mode uses a different manifest.
It adds two boolean actions bound to the simulated left and right A buttons
in the same set as the vibration outputs. Each sample inspects outputs
first, then inputs. The control tests binding visibility only. It neither
presses buttons nor submits haptics. All four routes must independently
resolve to qualify. No input origin can substitute for an output origin.

## Finite action mode (separate authorization required)

The single argument `--send-isolated-finite-actions` opts into production
`OpenVrActionFeedback.Policy.FiniteWithoutCancellation` under the same
server, settings, pair and inventory restrictions. The probe requests
left 0.25 at 80 Hz, right 0.75 at 160 Hz, then left 0.5 at 80 Hz.
Each request lasts 100 ms. Calls are spaced at least 150 ms from the
previous return. A submitted pulse cannot be cancelled by this mode.

Each process creates a fresh `probe-<guid>` directory under the isolated
session and retains its action manifest and explicit `unityvrtest` binding
there for inspection. It sets the manifest only for this client and updates
only its own set. It never edits game bindings or registers an application.
Both hand origins must resolve uniquely to the pinned sources and indices.
The action client pins the role indices and checks exact simulated serials
and profiles before and after reading both hands through
`GetDeviceToAbsoluteTrackingPose`. It requires connected, valid and finite
hand poses and joystick metadata. It consumes no stick values and never
calls `GetControllerStateWithPose`. The legacy stimulus retains its original
joint controller-state and pose checks. This separates client input modes
without assuming the earlier legacy reads caused the missing origin.
If the runtime loses either hand after manifest setup, refuses
the action set or has no ready binding, the probe stops without retry or
legacy fallback. The observed runtime refusal is documented below.

Capture stdout for the manifest path, step parameters, UTC results and
first refusal, and stderr for startup and shutdown errors. The process
uses synthetic context IDs and compiles the same adapter contracts as the
offline feedback checks. It does not acquire a Unity gamepad. Requested
records API acceptance only. After shutdown use `python -m diagnostics.hand_trace --actions PATH_TO_VRSERVER_LOG`. Keep driver evidence separate from the
legacy width trace and from any physical actuator observation.

## Isolated startup refusal

Run `openvr-c0cd767d2b3a4309a8e9090ba2d901b0` used SteamVR 2.19.7,
the unnamed diagnostic HMD and two simulated hands. The only loaded
server driver was `unityvrtest` (SHA-256
`8eff64d408130295bb4b7f070a1d678c969621bdf6144e706230eca0e0aafbd8`).
The client exited 1 before OpenVR initialization. Its default log reader
conflicted with the server's write handle. Stdout was empty. The driver
bound left index 1 and right index 2, recorded no events and reported
zero binding failures and drops. Shutdown was graceful. Replay correctly
refused the incomplete trace. This run provides no pulse delivery evidence.

The client now opens the live log read-only with `FileShare.ReadWrite`
and checks the server identity before and after reading. The offline
checks cover an active writer, wrong PID, wrong configuration and an
exclusive lock. The [subsequent legacy run](../test-hmd-driver/hand-haptics.md#observed-steamvr-translation) read the log and reached both hands. The driver changed all three durations.

## Finite action binding refusal

For `BindingChanged`, the client reports the first failed predicate in
`reason=binding_<check>` and its `route=Set|Left|Right`. The requested
hand and the failing route may differ. The adapter checks the set, then
the left and right routes in order. It performs no extra input calls to
collect these diagnostics. A nonzero API error remains in `error`.

On SteamVR 2.19.7, isolated run `openvr-5ac21d7fd80145c1be11ee812050306e`
refused the first left action with `BindingChanged`. Instrumented run
`openvr-6ea9ceb9ad7d41e5bbe59e7af5495f03` used the same diagnostic
driver, action manifest and controller binding hashes in a fresh registry.
Both hands bound in the driver, and the server loaded the controller
binding file. The first left request (0.25, 80 Hz, 100 ms) stopped at
`binding_MissingOrigin route=Left`. The set, action and hand source
handles matched. GetActionOrigins returned success with a zero first
slot. The right route was never evaluated. The logs do not establish
why the origin was missing.

The server logged legacy classification both before manifest registration
and while loading the new binding. This does not establish the client's
input mode during origin lookup. The updated probe checks
`IVRInput.IsUsingLegacyInput()` after the first successful state update,
including after pose reads before binding validation and again before
submission. A positive result stops the sequence with
`reason=legacy_input_active`. Offline checks cover legacy mode before
origin lookup, after both origins resolve and on the second update.

The single isolated run at `8b26be2` (SteamVR 2.19.7,
`openvr-1068c3f761634524857e8400ba146378`) removed legacy controller
state reads. The driver, manifest and hand binding hashes matched the
previous run. Only the simulated HMD and hands were present. Both hands
bound at indices 1 and 2. The server loaded the hand binding at
20:00:06.823 local time on December 18, 2026. Its missing binding warning
named the separate HMD controller type. The client logged manifest setup
at .892 and legacy classification at .893. The first admission check
passed, so `IsUsingLegacyInput()` returned false after the state update.
The first left request still failed at `binding_MissingOrigin` at .924,
about 101 ms after the server loaded the file. Neither the right lookup
nor the final submission gate ran. Shutdown was graceful in 41.23 s.

Removing the legacy reads alone did not restore the origin. These logs
cannot distinguish an unavailable vibration origin from a binding that
was still pending.

All three clients exited 1 without submitting a pulse. All servers exited
gracefully, recorded zero haptic events and failed the independent
`--actions` replay with an incomplete trace. Keep the single-origin
requirement. Loading a binding file alone cannot prove routing.

### Read-only observation on SteamVR 2.19.7

In `openvr-4bf52af79cf1497880be79fe0b6e6a46`, both binding and origin
queries returned `NoData` before the first update (left 17 ms, right
28 ms). After one update the left queries succeeded at 54 ms. The binding
count was one with empty device and input paths, and the origin count was
zero. Legacy mode was false throughout. The initial inspector stopped on
this empty row with exit 1 before sampling the right hand again. The driver
recorded zero events, drops and binding failures. Shutdown took 41.21 s.

An offline unmanaged callback populated the 544-byte IVRInput_011 binding
record and verified that the wrapper returns both paths and the source
type. This does not reveal what SteamVR wrote. The updated inspector
records mode, slot and source type, and treats two empty paths as missing
data for continued observation only. The retained run cannot establish
whether the paths or origins become available later.

### Paired observation on SteamVR 2.19.7

In `openvr-0fad225969944b4784f4c0ae921442a5`, the control manifest
(SHA-256 prefix `7bc050178aef`, binding `4f385d82cce1`) produced 24
observations with stable action and source handles. Legacy mode was false.
All four actions returned `NoData` for both queries before the first update
(22-39 ms). At each subsequent sample (76-78, 113-115, 271-273,
1030-1031 and 2026-2028 ms), both queries succeeded for every action.

| Route | Binding metadata | Origin |
| --- | --- | --- |
| Left and right A | One button/click row per hand with exact device and /input/a paths | One per hand matching its source and index (1, 2) |
| Left and right vibration | One haptic/vibration row per hand with empty device, input path and source type | Zero for each hand |

The inspector completed with `ready=False` and exit 1. Driver cleanup
recorded zero events, drops and binding failures. Shutdown was graceful
in 41.44 seconds. Waiting through two seconds exposed no vibration identity
in this setup despite resolved button bindings. This does not establish
whether other runtimes or manifests support vibration origin lookup.
The vibration-only delivery requirements remain unchanged.
