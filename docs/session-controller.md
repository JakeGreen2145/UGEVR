# Session controller

The standalone Windows controller requires the .NET 10 runtime and PowerShell 7 on PATH. It has no Unity or Frame Testbench dependency. The frontend and external test tools can call the same CLI. Frame Testbench remains in its own repository.

## Inspect Unity callback lifetime

Only the first UGEVR injector in the current Mono application domain can start a session. A duplicate logs a warning and never takes over the session files or runtime. This reservation survives failed initialization and component destruction. Keep one installation and restart the player to retry.

Before OpenVR initialization, the injector checks loaded Unity modules for the public static `XRSettings.isDeviceActive` getter. Only if no current getter exists does it try `VRSettings.isDeviceActive`. Some Unity builds retain the legacy name as a stub that always throws. An active device or a failed read of the selected API produces an `initialization_error`. Use a player configured for flat-screen startup. The injector leaves the game's XR state alone. Missing getters provide no evidence either way. This check cannot detect other application domains, native-only XR clients or devices activated later.

The Mono injector binds its managed thread in `Awake`. A fresh `status` reports five fields together. Older injectors omit the group. Partial or inconsistent reports invalidate the heartbeat.

| Field | Meaning |
| --- | --- |
| `engine_thread_id` | Managed owner thread ID within the current player process |
| `engine_callback_state` | `running`, `suspended` or terminal `stopped` |
| `engine_callback_epoch` | Starts at 1 and increments each time the Unity component resumes |
| `engine_update_count` | Owner-thread Update callbacks in this epoch. Two are required for engine readiness. |
| `engine_end_frame_count` | Owner-thread end-of-frame continuations admitted in this epoch, including frames without stereo submission |

Disabling the Unity component withdraws readiness, cancels pending enable work and requests native drain. A resumed component starts fresh counts and rejects continuations from earlier epochs. Use an explicit enable after drain to resume VR. F8 and controller disable leave the component running so it can process commands and observe drain completion. Quit and destroy share one terminal cleanup path. Final callback status cannot prove GPU idle, safe module unload or successful native teardown.

For offline verification run `dotnet run --project tests/ManagedBoundary -c Release -- --engine-callbacks`. With the controller built, run `dotnet run --project controller/checks/UGEVR.Controller.Checks -c Release -- controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll --callbacks-only` for a disposable producer and public CLI. These exercise the managed gate and protocol. Live Unity scheduling and scene replacement require separate checks.

## Wait for an existing or upcoming session

An observer can start before another client issues `launch`. Choose an unused session directory together, or use the path of the running session. Use absolute paths for both arguments.

```powershell
scripts/UGEVR.ps1 wait-session --session-dir 'X:\Sessions\run-002' --exe 'X:\Games\Example\Example.exe' --timeout-seconds 45 --wait-for-render true
```

The read-only observer pins the run when the first receipt appears, then pins the PID and creation time. For a known target pass `--expected-run-id` with a canonical lowercase GUID and optionally both `--process-id` and `--process-start-utc-ticks`. A PID alone is insufficient. The default deadline is 30 seconds, with a range of 1–300. Cancellation exits 130 and leaves the launch alone.

To select a particular inspected build, pass `--expected-adapter-sha256 HASH` from the inspection report's `engine_adapter.inputs_sha256`. The observer compares this with the launch receipt. A missing or different fingerprint yields `adapter_mismatch`. Even without this option the recorded fingerprint must stay consistent throughout the wait. The observer does not rescan a running player's files.

Exit 0 returns `operation_result: "session_selected"` and the matching active status. A fresh heartbeat with engine and runtime readiness is required. The render option additionally requires active rendering and at least one submitted pair. Exit 3 indicates refusal, including changed identity or a stop request. Exit 4 indicates timeout. Both carry a `reason`. Invalid options or a malformed session return 2. Use [the frontend](console-frontend.md#select-a-controller-session) for interactive refresh.

This observes a game started through the controller. It cannot adopt a provider's arbitrary replacement process or initialize a second injector. Another PID or run requires a new selection.

## Launch through a cooperative provider

Use only a trusted local launcher that implements the contract below. The player must already have the startup loader and injector installed. A provider may start a player after a timeout, so the controller refuses transient deployment for this route.

```powershell
scripts/UGEVR.ps1 launch --prepared true --provider-exe 'X:\Tools\MyLauncher.exe' --exe 'X:\Games\Example\Example.exe' --session-dir 'X:\Sessions\run-003' --timeout-seconds 45 --wait-for-render true
```

1. The controller starts the provider in the player's directory with the absolute player path as its first argument followed by each `--game-arg`. The provider receives the same startup environment as a direct launch. Preserve it in the new player, including `UGEVR_SESSION_ID` and `UGEVR_SESSION_DIRECTORY`. The provider handles its own stdout and stderr.
2. Start the selected player once. Publish a single immutable `provider.yaml` in the session directory by renaming a completed temporary file. Use the flat protocol with four string fields. Set `schema_version` to `"1"`, `run_id` to the inherited session ID, `process_id` to the player's decimal PID and `process_start_utc_ticks` to its decimal .NET `StartTime.ToUniversalTime().Ticks`. The provider may exit immediately.
3. The controller pins both executable builds through handoff and checks the new player's path, PID and creation time against the live process. Ownership requires a fresh injector heartbeat matching that player and run. Normal readiness checks still apply. A parallel `wait-session` can observe the startup.

Until handoff, `owned_process` stays false. Cancellation, a mismatch or a missing receipt leaves unverified processes alone. The supervisor records `failure_kind` as `provider_handoff` on rejection. The CLI readiness timer can expire before the supervisor's own handoff timer (both use `--timeout-seconds`). Check final status and inspect any separately running game before launching again. The protocol assumes a trusted provider and private session directory. It does not support Steam client URLs or arbitrary running processes.

## Retry a launch explicitly

Inspect the previous session first. After its owned process has exited and restoration and cleanup have completed, supply the full launch arguments again with a **new** session directory. Add the following two options to that launch, using the reviewed session path and its run ID.

```text
--retry-session-dir X:\Sessions\run-001 --retry-run-id 1abc1234-0000-4000-8000-123456789abc
```

The controller checks the previous executable path, executable SHA-256 and profile game ID before creating the new session. If the previous receipt records an adapter fingerprint, retry automatically requires the same inspected inputs. Supplying a different fingerprint cannot override it. Legacy receipts without either adapter field provide only the older identity checks. Direct startup also checks and holds the selected executable open across process creation after deployment.

The new receipt records `retry_of_run_id`, `previous_process_id`, `previous_process_start_utc_ticks` and `previous_failure_kind`. The old receipt stays in place. The controller never copies arguments, profile locations or replacement permissions from it. Supply any required choices explicitly. If the game build changed, use a separately reviewed launch.

## Readiness and identity

Use `launch --wait-for-render true` when the caller needs the first stereo submission. This requires a fresh, active engine and runtime snapshot with rendering active and at least one submitted pair. By default launch waits for the engine and runtime only. A render timeout returns code 4 and leaves the owned session available for status and stop. Neither mode establishes stream or headset readiness.

Status reports `process_identity`. A match requires the recorded PID, creation time and executable path. A mismatch or inaccessible process suppresses readiness even with a fresh heartbeat. A live command checks again under the command lock. A provider that starts another executable needs a separate handoff mechanism. The controller does not follow another PID or infer ownership from the executable name.

Use `--expected-run-id` on configure, disable and stop when acting on a previously displayed session. Pass the canonical lowercase GUID from status. A changed run refuses the action. Compare `requested_revision` with `acknowledged_revision` on a successful disable. The [console frontend](console-frontend.md) also checks live process identity and asks for confirmation.

For a deliberate disable retry, check the status field `last_command_revision` against the acknowledged revision before prompting. Zero means no command exists. Pass the reviewed value as `--expected-command-revision` alongside the run ID. The controller compares it again under the writer lock and refuses to overwrite any intervening command. The initial disable can still preempt a pending enable.

For public configuration and disable commands, a fresh injector acknowledgement can arrive while the supervisor still reports `waiting_for_injector`. If both readiness flags are true, the CLI checks up to five more times at 100 ms intervals within the original deadline. It keeps the last fresh matching acknowledgement and never promotes the supervisor state itself. A receipt can therefore still show a waiting session. The preliminary disable during stop skips this extra wait.

### Local injector timeline

Controller launches write `injector-timeline.yaml` in the session directory. Match `run_id` and `process_id` with the session before using a snapshot. The adapter assembly's module version ID identifies the managed build. Use the deployment receipt for file hashes. The timeline records changes in session state, acknowledged revision, gameplay input state, selected camera instance ID and exceptions delivered through Unity's main-thread log callback. Only null and missing reference exceptions get named categories. Other exceptions share one category. Camera names, message bodies, stacks, images and raw input are excluded. The file stays local.

Each event includes generation, frame, cumulative submitted pairs and the last acknowledged revision at observation. Divide ticks by `ticks_per_second` for elapsed seconds from the timeline origin. The UTC start is an approximate wall-clock anchor. These are observations on the game thread. They cannot establish which draw caused an artifact, catch every game error or measure compositor or streaming latency. Keep game logs and separately requested captures for those investigations.

The last 128 events are held in memory. A changed snapshot is serialized and replaced synchronously on status publication (one-second heartbeat or forced update). A failed write leaves the snapshot dirty until another publication. Check `timeline_total`, `timeline_written` (last persisted sequence), `timeline_dropped` (events evicted from the ring) and `timeline_write_failures` in `injector-status.yaml`. Sudden process termination can lose events after the last successful write. Older builds and launches without a controller session may have no timeline.

The [installed-player inspection command](installed-player-inspection.md) reports bounded file evidence before launch without establishing runtime support.

The controller checks the Mono adapter before creating a session when the player has a matching `_Data` directory or adjacent `GameAssembly.dll`, the selected payload or prepared installation has the injector DLL, or the caller supplies a game preset or `--expected-adapter-sha256 HASH`. Use the fingerprint from a reviewed inspection to reject a changed installation. Only `mono_candidate` proceeds. The supervisor repeats the check under the game directory lease before deployment or prepared startup. Receipts record `adapter_route` and `adapter_inputs_sha256`. The fingerprint describes predeployment files, so a persistent install or update can require a fresh inspection. Standalone non-player helpers without these signals do not require Unity metadata.

Use [startup profiles](profiles.md#apply-at-startup) with `launch --game-id ID --storage-root PATH` and an optional `--session-config PATH`. The resolved tracking values take precedence over the tracking defaults of any render preset. Editing a profile leaves running sessions unchanged.

Build with `dotnet build controller/UGEVR.Controller -c Release`. Invoke `scripts/UGEVR.ps1` or run the compiled executable directly. An extracted distribution places the controller under `controller/` and deployment scripts under `scripts/`. Only its `payload/` directory belongs in `--distribution-root`.

```powershell
scripts/UGEVR.ps1 launch --exe 'X:\Games\Example\Example.exe' --game-root 'X:\Games\Example' --distribution-root 'C:\UGEVR\payload' --deployment-script 'C:\UGEVR\scripts\Deploy-Session.ps1' --session-dir 'C:\UGEVR\sessions\example-001' --game-arg '-force-d3d11' --timeout-seconds 30
scripts/UGEVR.ps1 status --session-dir 'C:\UGEVR\sessions\example-001'
scripts/UGEVR.ps1 configure --session-dir 'C:\UGEVR\sessions\example-001' --enabled true --recenter yaw --wait-for-render true
scripts/UGEVR.ps1 disable --session-dir 'C:\UGEVR\sessions\example-001'
scripts/UGEVR.ps1 stop --session-dir 'C:\UGEVR\sessions\example-001'
```

Each launch requires an empty session directory outside the game and distribution roots. A hidden supervisor holds a lease on the game directory through deployment, process lifetime and restoration. Launch succeeds when the actual injector reports engine and runtime readiness and the owning supervisor has persisted `state: active`. Fresh ready injector flags can arrive before that durable acknowledgment; launch remains pending during that interval. The decision and returned receipt use one status view, without promoting durable waiting, preparing, stopping or failed states. The supervisor continues after the CLI exits. An explicit `--prepared true` development mode skips deployment and requires an already prepared executable. It cannot be mixed with deployment options.

For direct startup with deployment, the controller requires the selected executable to be inside the explicit game root and rejects reparse points along that path before creating a session or deploying files. Late attachment, discovery and a graphical frontend remain unavailable. `--steam-app-id 753640` sets `SteamAppId` and `SteamGameId` in the launched child only, overriding inherited values while preserving the caller's environment. Without this option, the child inherits existing values. This can supply application identity to a Steam-dependent direct launch. It does not implement Steam provider launch.

Repeat `--game-arg VALUE` to pass exact child arguments. Repeat `--replace-path RELATIVE_PATH` to select exact deployment conflicts. The controller passes selections as a PowerShell array without interpreting their contents as code. Unselected conflicts fail before game launch. Deployment receipts and backups remain in the session directory for recovery after controller or machine failure. Automatic restart recovery is not implemented; inspect the receipt and use the deployment script's explicit Restore operation after verifying the game has exited.

The controller records the chosen executable and SHA-256, run GUID, PID and process creation ticks. It verifies PID and creation time on every status/command operation. An exited process invalidates readiness even if its last heartbeat file remains. The actual injector must produce a matching run and PID and a heartbeat no older than ten seconds. Process existence alone never sets engine, runtime or stream readiness. This version always reports stream readiness as unavailable; an external test tool must collect peer, returned-image and input evidence separately.

Disable requests the injector's own restoration/drain path and requires a revision acknowledgment. It does not unload the DLL. See [calibration](#calibration) for recenter operations. Both controller and injector reject a disable combined with a recenter operation. An explicit `recenter=false` is valid on disable. An enabled recenter stays attached to its command revision until applied with a valid pose or superseded by a newer command. The controller cannot substitute an acknowledgment for engine or GPU safety proof.

F9 and controller shortcuts require the focused game and active rendering. A local recenter expires after 250 ms and is discarded on tracking interruption, disable or a new session command. F9 does not increment the controller shortcut counter.

Stop requests disable first, then requests `CloseMainWindow` on the exact owned process. A console fixture or a game without a closeable window may remain running. The command reports pending when its deadline expires. `--force true` explicitly permits termination of that process. It does not kill child process trees, original unrelated processes or SteamVR. Stop waits for the supervisor's deployment cleanup, so game exit alone is not successful cleanup. Cleanup failures return a failure and preserve receipts. Monitoring failure stays visible while a live game runs and still permits an explicit owned stop.

A held writer lease or command-file I/O failure can make the preliminary disable request unavailable. Stop still posts its explicit graceful or forced request to the owning supervisor. Its result separately reports `disable_result` as `acknowledged`, `pending`, `unavailable`, `process_exited` or `not_requested`, with `disable_error` for I/O failure. An unavailable disable does not become a successful injector drain. Termination requires `--force true` and applies only to the already verified owned process. Process exit and deployment cleanup remain the stop completion boundary.

Ctrl+C cancels the current CLI operation. Cancelling launch records a graceful stop request without forcing termination. `--cancel-after-seconds N` provides the same cancellation path with a bounded timer for automation. `--timeout-seconds N` accepts 1 through 300. Deployment operations have a separate 60-second limit. Process stdout and stderr are retained locally up to 65,536 characters each, and remaining output is drained without retention.

## Test game presets

Use one of these optional session presets to reproduce the simulated headset configuration with paired controller input. They require the tested Windows executable name, SHA-256 and matching Steam ID. The executable hash does not cover the game's data or managed assemblies. Use the normal launch path for other builds.

| Launch options | Eye scale | World units per meter | Game changes during VR |
| --- | --- | --- | --- |
| `--game-preset firewatch-v1 --steam-app-id 383870` | 1.25 | 1.25 | Paired Rewired Confirm input, loading camera release and recovery, headset FOV, temporary scene-root camera rendering and wedding ring filter |
| `--game-preset firewatch-observed-v1 --steam-app-id 383870` | 1.25 | 1.25 | Same behavior with the [observed Firewatch controller layout](gameplay-input.md#firewatch-confirmation-and-loading) including axis 2 |
| `--game-preset firewatch-observed-pause-v1 --steam-app-id 383870` | 1.25 | 1.25 | Observed Firewatch layout with left A for Pause and right A for Confirm |
| `--game-preset firewatch-observed-menu-v1 --steam-app-id 383870` | 1.25 | 1.25 | Experimental left-stick UI navigation with the observed pause layout. Selection can skip rows. |
| `--game-preset outer-wilds-v1 --steam-app-id 753640` | 0.75 | 0.875 | Paired analog trigger input, permission to make the session gamepad current, desktop layout flush and full-view loading fade |
| `--game-preset outer-wilds-right-confirm-v1 --steam-app-id 753640` | 0.75 | 0.875 | Right B plus right trigger for Confirm, right B plus left trigger click held one second for Pause |

Outer Wilds has an optional workaround for a scene teardown exception. To enable it in a disposable copy, set `OuterWildsDestroyedCloudGuard = true` under `[Compatibility]` in `BepInEx/config/dev.codex.unityvrinjector.cfg` before launching with an Outer Wilds game preset. This setting persists in the copy. Set it to `false` to restore the default. Enabling it without the matching preset and tested game assembly fails initialization.

The guard uses BepInEx's Harmony library to patch `QuantumMoon.OnDisable` in memory. While VR is active, it skips that method only if the detached cloud transform is a destroyed Unity wrapper. A live transform or an unassigned field still runs the original method. The prefix passes through while VR is disabled and is removed at injector shutdown. It does not edit game assemblies. See the [simulated test and assembly identity](simulated-openvr-regression.md#outer-wilds-cloud-teardown-guard-2026-12-17). Report this as game-specific assistance.

Named Outer Wilds smoke runs also opt into `OuterWildsOrderedCloudShutdown = true`
in the same section. It defaults off and depends on the verified guard above.
Only during application quit, the injector disables the single active
QuantumMoon component while its detached cloud still exists. Unity can then
run the original callback before scene destruction. Component unload, VR
disable and session restart do not initiate this action. The smoke verifier
requires observation of the callback before guard removal and rejects Unity
exceptions through the end of the player log.

From the extracted distribution in PowerShell, set `$root` to a disposable game copy. Start the intended SteamVR runtime first. For Outer Wilds use `OuterWilds.exe` and one of the Outer Wilds rows.

```powershell
$session = Join-Path $env:TEMP ("UGEVR-" + [guid]::NewGuid())
.\controller\UGEVR.Controller.exe launch --exe "$root\Firewatch.exe" --game-root $root `
  --game-preset firewatch-v1 --steam-app-id 383870 --session-dir $session `
  --distribution-root "$PWD\payload" --deployment-script "$PWD\scripts\Deploy-Session.ps1" `
  --wait-for-render true --timeout-seconds 120 --game-arg -force-d3d11
.\controller\UGEVR.Controller.exe status --session-dir $session
# After play
.\controller\UGEVR.Controller.exe stop --session-dir $session --timeout-seconds 80
```

All presets enable eye position and view refinement, repeated neutral input admission and camera shortcuts. Defaults include retained tilt and initial slot 2. Slots 1 through 3 are `0,50,0`, `40,0,-80` and `-30,25,50` mm. Keep input experiments off. BepInEx can still create or update its normal config file. Capture settings remain independent.

Use `--render-scale 0.625` to override resolution for one launch. To use [saved settings](profiles.md#saved-render-scale), append `--game-id steam:383870 --storage-root C:\VR\profiles` for Firewatch or substitute `steam:753640` for Outer Wilds. The profile must match the preset's Steam ID. Explicit settings from any profile layer override the corresponding defaults, including tilt, tracking units and individual camera slots. The game preset still selects the input mapping and rendering path. Combining it with `--render-preset` is rejected. Use a controller and injector from the same build.

Check that `game_preset` matches `requested_game_preset` and inspect `gameplay_input_state` for controller admission. Preset acknowledgement confirms configuration only. Physical tracking, controller compatibility and gameplay require separate checks. See [gameplay input](gameplay-input.md) for bindings.

## Calibration

Use [saved camera viewpoints](profiles.md#saved-camera-viewpoints) to change the camera position independently of tracking calibration.

Run `UGEVR.Controller configure --session-dir PATH --enabled true --recenter horizontal` while tracking is valid. Replace the last argument with one operation below. The first valid pose sets position and yaw. Later adjustments stay in memory across game camera changes within this process.

| Operation | Effect |
| --- | --- |
| `horizontal` | Use current tracking X and Z, keeping height. |
| `height` | Use current tracking Y, keeping horizontal position. |
| `position` | Use all three tracking coordinates, keeping rotation. |
| `yaw` | Take heading after correcting for stored headset tilt. |
| `horizon` | Treat current headset pitch and roll as level, keeping stored heading. |
| `rotation` | Use the complete current headset orientation, keeping position. |
| `reset-horizon` | Remove headset tilt correction while retaining heading. |
| `true` | Recenter position and yaw, keeping horizon correction. F9 uses this operation. |
| `false` | Leave calibration unchanged. |

For horizon or rotation calibration, face forward in the pose you want to treat as level. The correction rotates the tracking basis for both eyes and the UI, including subsequent positional motion. It is separate from the game's `RetainGamePitchAndRoll` setting. Calibration does not change the runtime play area, physical scale or render resolution.

## Preview a private HDRP history reset

`UGEVR eye-history-controls` describes the experimental startup setting
`[Rendering] ResetHdrpHistoryOnFrameGap`. It defaults to false. This read-only
command models one private eye on the [HDRP camera route](injector-session-protocol.md)
using your declarations. It does not inspect a player, change configuration
or enable temporal anti-aliasing (TAA).

Use the number of Unity frames since the **same eye** last wrote history in
this camera generation. Use `first` after creation or replacement. This interval
is independent of the number of submitted pairs and the headset refresh rate.

Suppose the left eye last wrote history on Unity frame 120. The following
examples show selected lines from the Release controller's offline output.

**Consecutive frames.** Rendering that eye on frame 121 gives a delta of 1.
The option is enabled, but the eye can reuse its previous write.

```text
UGEVR eye-history-controls --route openvr --pipeline hdrp --unity-version 2019.4.31f1 --hdrp-major 7 --aa taa --reset-on-frame-gap true --frame-delta 1
```

```yaml
operation: "preview"
runtime_verified: "false"
pose_prediction_changed: "false"
reset_on_frame_gap: "true"
frame_delta: "1"
reset_requested: "false"
decision: "consecutive"
```

**One skipped frame.** If the same eye skips frame 121 and next renders on
frame 122, the delta is 2. Keep the same settings and change only the interval.

```text
UGEVR eye-history-controls --route openvr --pipeline hdrp --unity-version 2019.4.31f1 --hdrp-major 7 --aa taa --reset-on-frame-gap true --frame-delta 2
```

```yaml
operation: "preview"
runtime_verified: "false"
pose_prediction_changed: "false"
reset_on_frame_gap: "true"
frame_delta: "2"
reset_requested: "true"
decision: "nonconsecutive"
```

| Prior write | Decision when enabled |
| --- | --- |
| `first` | No retained write to reset |
| `1` | Consecutive frame, no reset request |
| `2` or more | Request a private post-processing reset before this eye renders |
| `0` | The same-frame case also satisfies the renderer's nonconsecutive test |

False never requests a reset. The preview reports the request only. The
desktop camera is untouched. Repeated resets can reduce temporal smoothing
and affect exposure and motion blur. They do not change pose prediction.
`EarlyPose` changes request scheduling and cannot guarantee consecutive frames.
The [controlled HDRP test](simulator-feedback.md#hdrp-temporal-anti-aliasing)
recorded 732 resets in 764 transitions while meeting the marker position
limit. It did not qualify exposure, motion blur or general image quality.

The preview requires OpenVR, Unity 2019.4.31f1, HDRP 7 and TAA. The player
also needs `UseHighDefinitionCameraPass`, a single `CameraViewport`, standard
HD camera data, the retained reset API and a working TAA pass. The injector
does not verify a specific HDRP patch. Declare conflicts from the
`incompatible` list as Boolean switches, for example `--dynamic-resolution true`.
Unsupported descriptions return a reason. Incompatible or incomplete previews
exit with code 2. The command never checks live jitter or buffer continuity.

## Preview the near and far planes together

Run `UGEVR eye-clip-controls` to see the combined Built-in OpenVR controls.
For a preview, supply the original camera planes in game units, the tracking
scale in game units per physical meter and both limits in meters.

```text
UGEVR eye-clip-controls --route openvr --pipeline builtin --camera-near-units 0.5 --camera-far-units 80 --units-per-meter 0.875 --near-limit-meters 0.1 --far-limit-meters 20
```

This example reports `effective_near_units` of 0.0875 and `effective_far_units`
of 17.5. Neither limit increases the original distance. The controller only
prints YAML. It does not read a player's camera or profile, save settings,
launch a game or request depth submission.

* Near uses the restart-only profile setting `Rendering.EyeNearClipLimitMeters`.
  Its default, `plugin`, defers to injector configuration. Enter the actual
  limit for the preview, using 0 to preserve the camera plane or a canonical
  decimal from 0.01 to 1. Moving the near plane closer may reduce depth precision.
* Far defaults to `off`. Enter `off` to omit the player argument or a decimal
  from 1 to 10000 to receive `player_argument` for the next launch. Shortening
  the far range may hide distant objects. A zero far limit is invalid.

The preview requires a positive ordered camera range and checks the effective
range after scaling and single-precision rounding. With a far limit enabled,
it also estimates whether the perspective matrix can represent a finite far
plane. The player checks its actual projection separately.

Declare incompatible settings with `--game-preset NAME`, `--render-preset NAME`,
`--camera-stack true`, `--capture-overlay-canvases true`, `--desktop-jitter true`
or `--outer-wilds-taa true`. Descriptions explain unavailable combinations.
Unsupported or incomplete previews exit with code 2 without a player argument.
These restrictions cover the combined preview. They do not change independent
near-limit profile support.

## Isolate a single-view camera script

For a known Built-in OpenVR camera script that overwrites both eye projections
with the desktop lens, supply the launch argument
`--game-arg -ugevrSingleViewScript=Namespace.Type@module-guid`. Substitute the
exact full type name and its assembly module's `ModuleVersionId` from the game
build. Remove the argument and restart to turn off the remedy. No script is
selected by default. A module ID identifies a build and does not establish
that a script is safe to suppress. Review the callback first. Any other work
it performs will also be skipped for those draws.

For two independent callbacks, repeat the argument with a different type
and its module ID. Both must resolve before either is changed. Duplicate
pins and a third argument are refused. Use this only for work already
performed by the ordinary game render. For example, an `OnPreCull` particle
driver and a separate camera event can both advance again on each extra
eye draw. Suppression does not create a missing game tick or control
Unity's automatic particle simulation.

For each pin the selected camera must have exactly one matching direct MonoBehaviour
subclass with a parameterless `void OnPreCull()`. The remedy rejects enable,
disable and additional rendering callbacks, presets, stacks, overlay
capture, temporal adapters and other pipelines. It temporarily disables
only the selected instances around each scene eye render and restores each prior
enabled state on exit, including failed draws. An already disabled script
stays disabled. An observed re-enable or changed projection rejects the draw.
The check requires one matching pre-render callback and a matching projection
after rendering. It cannot see temporary changes between observations.

Run `dotnet run --project tests/ManagedBoundary -c Release -- --eye-controls`
to reproduce a desktop lens replacing both asymmetric views in a stand-in,
then check both repaired views, an unrelated effect, another camera and the
next desktop draw. Over four simulated ticks totaling 50 ms, each unguarded
callback runs 12 times. Pinning both reduces particle steps and camera
events to four each. The unrelated effect still runs 12 times. The test
also isolates each callback separately. This fixture does not establish compatibility with a
specific game script or Unity callback order.

## Shorten the scene far plane

For a Built-in OpenVR scene with an excessively distant far plane, add
`--game-arg -ugevrEyeFarClipMeters=20` to the controller's `launch` command,
or pass `-ugevrEyeFarClipMeters=20` directly to the player. Supply one decimal
distance from 1 through 10000 meters, using a period and at most 12 characters
for the number. Remove the argument and restart to restore the default.
There is no live edit. **Distant geometry and effects may disappear.**
The cap does not change the tracking scale or request runtime depth submission.

The injector samples the selected camera's far plane and the tracking scale
for each pair. With 0.875 world units per meter, a 20-meter cap shortens an
80-unit range to 17.5 units. A 10-unit range stays at 10. Both eyes use the
same far distance with their own asymmetric view bounds. The existing near
limit applies first. The resulting near plane must stay below the far plane,
and the projection must still represent a finite far plane at single precision.

Use a single scene camera without game or render presets, camera stacks,
overlay canvas capture, desktop jitter or the Outer Wilds TAA adapter. OpenXR,
URP and HDRP are unsupported. A malformed or incompatible request stops
injector initialization. Look for `EXPLICIT_FIDELITY_REMEDY EyeFarClipMeters`
at selection. The first pair to pass both eye checks logs `EYE_FAR_CLIP`
with generation, frame, original and effective distances in game units, and
scale. This records the draw checks only. It does not confirm submission.

Each eye needs exactly one scene pre-render callback. A missing callback,
a duplicate or an observed clip or projection mismatch rejects the pair.
The injector restores its far-plane write when the pair scope ends, including
on render failure. If the game takes over the far plane, the injector preserves
the observed edit and refuses further overrides until restart. Same-value
writes and changes between observations cannot be distinguished.

Offline coverage runs the production clip scope and projection builder against
camera and matrix stand-ins with
`dotnet run --project tests/ManagedBoundary -c Release -- --eye-controls`.
Actual player visibility and depth precision have not been measured.

## Preview scene visibility settings

Use `UGEVR eye-culling-controls` to discover two independent Built-in OpenVR
remedies. Each defaults to false. Preview one at a time to isolate a problem.

```text
UGEVR eye-culling-controls --route openvr --pipeline builtin --use-eye-culling-matrix true
UGEVR eye-culling-controls --route openvr --pipeline builtin --disable-occlusion-culling true
```

| Symptom to investigate | Setting under `[Rendering]` | What true changes |
| --- | --- | --- |
| Objects disappear near the edge of one eye with a fixed desktop frustum | `UseEyeCullingMatrix` | Unity computes a frustum from each eye's view and projection. |
| Objects disappear behind an occluder when the viewpoint moves | `DisableOcclusionCulling` | The scene camera skips occlusion culling. More objects may draw. |

The flat YAML preview echoes only requested edits. Omit a switch to leave that
setting unspecified, or pass false to preview removing the override. Neither
setting changes the layer mask. The controller does not inspect or edit the
player configuration. Set the selected values in the injector configuration
and restart the player. The injector restores the borrowed desktop camera
after the pair.

Declare a game or render preset with `--game-preset NAME` or
`--render-preset NAME`. Both bypass these settings. The preview also refuses
OpenXR, hosted IL2CPP and any explicit route without a confirmed Built-in
pipeline. If using `OuterWildsSeparateTaaHistory`, pass
`--outer-wilds-taa true`. That adapter prevents enabling the matrix remedy.
An incompatible request exits with code 2 and prints no partial preview.

The matrix remedy requires one scene pre-render callback per eye. A missing
or duplicate callback or an observed matrix mismatch rejects the pair. The
[camera checks](injector-session-protocol.md) cannot prove which objects Unity
actually drew. Offline tests cover the controller and camera stand-ins only.

## Preview a scene shadow distance cap

Use `UGEVR eye-shadow-controls` to discover the experimental Built-in OpenVR
preview. Supply the current game shadow distance in world units and your
tracking scale in world units per meter. The controller reads neither from a
running game. It prints flat YAML and changes no settings.

```text
UGEVR eye-shadow-controls --route openvr --pipeline builtin --cap-meters 20 --units-per-meter 0.875 --current-distance-units 80
```

This example reports `before_units` of 80, `during_draw_units` of 17.5 and
`effect` of `shorten`. A current range of 10 would stay at 10. A zero cap
reports `disabled`, which leaves the game's shadows alone. The preview uses
the renderer's calculation with the supplied inputs. It cannot measure a
frame, verify the pipeline or predict a performance improvement.

To opt in, set `EyeShadowDistanceMeters` under `[Rendering]` in the injector
configuration and restart the player. The default is 0. Positive caps must be
1 through 10000 meters. The injector recomputes the limit at the current scale
for each scene eye. Distant shadows may disappear, including on nested cameras
because Unity's shadow distance is global. The injector restores its own change
before separate UI rendering, even on a draw failure. A game edit during the
draw takes precedence and ends further overrides.

Pass `--game-preset NAME` when checking a game preset. Presets force the cap
off. An undeclared pipeline on an explicit route, URP, HDRP, OpenXR and hosted
IL2CPP are outside this preview. Unsupported descriptions give a reason and
preview requests exit with code 2. The earlier
[simulator comparison](simulated-openvr-regression.md#outer-wilds-shadow-distance-2026-12-17) failed placement and
timing with a 12-meter cap. Keep the default unless diagnosing a specific issue.

## Disable HDR for scene eyes

Use the desktop controller to inspect the startup option and preview the player
argument before launching. These commands only print a flat YAML description.

```text
UGEVR eye-hdr-controls
UGEVR eye-hdr-controls --route openvr --pipeline builtin --disable-eye-hdr true
UGEVR eye-hdr-controls --route openvr --pipeline builtin --disable-eye-hdr false
```

Only the true preview returns `player_argument: "-ugevrDisableEyeHDR"`. False
means omit the flag and preserve the game's setting. Neither preview modifies
a profile, launches a player or changes a running session. The route and
pipeline are declarations. The controller does not inspect the active camera
or verify adapter compatibility. Check the listed exclusions before use.

An explicit OpenVR route with an omitted or unknown pipeline, URP, HDRP,
standalone OpenXR D3D11, OpenXR V5 and hosted IL2CPP report
`disable_eye_hdr_apply: "unavailable"` with a reason. Requesting a preview
on any of those combinations returns exit code 2 without a launch argument.

If the Built-in OpenVR eye image has problems with HDR-dependent effects, add
`-ugevrDisableEyeHDR` once to the **player** launch arguments. Remove the
flag and restart to return to the default. The injector normally leaves the
camera's HDR setting alone. This startup option has no live controller toggle.

Look for `EXPLICIT_FIDELITY_REMEDY DisableEyeHDR` in the injector log. It
reports selection, not a visual fix. Immediately before each synchronous scene
eye draw the injector clears `Camera.allowHDR` if enabled. It restores the
original value on return or render failure, before any separate UI draw.
Already-disabled cameras receive no writes. Bright highlights may clip and
bloom or exposure may change. This does not disable individual post-processing
components, change desktop display HDR or isolate effect histories.

OpenXR (including V5), scriptable pipelines, game or render presets, camera
stacks, desktop jitter and the Outer Wilds TAA adapter are refused. The injector
checks for Built-in again before each draw. If the camera disappears or a
callback enables HDR, the injector leaves the game value alone, rejects the
pair and refuses subsequent overrides until restart. A failed restore also
stops the override. Writes of the same value cannot be distinguished.

Offline coverage uses camera stand-ins in
`dotnet run --project tests/ManagedBoundary -c Release -- --eye-controls`.
Image quality and player behavior have not been validated for this option.

## Experimental rendering presets

For cameras whose world position loses precision through a transform hierarchy, `RefineEyePosition = true` in `[Rendering]` enables up to three correction passes before each eye render. It converts only the measured world position error into a local vector, without translating through the parent again. It skips unparented cameras and errors outside one micrometer to two millimeters. If a full step stalls above ten micrometers, the last pass tries half the step and, if needed and within bounds, one and a half times the step. Each trial must reduce the measured distance to the target or the injector restores the prior local position. This option defaults to false and does not change camera restoration policy or the pose verifier tolerance.

When a translation-only chain above the camera parent cancels a large offset, `RefineEyePosition` can stop at the nearest representable point instead of repeating local writes. This shortcut checks up to eight ancestors beginning at the grandparent. It requires exact identity rotations, unit scales and no additional translation along the affected axes above the cancelling offset. Other cases retain the measured correction path.

For private diagnostic captures, `CaptureEyeHierarchy = true` under `[Diagnostics]` requires a controller session and `CaptureImages`. Each eye records up to 32 camera-to-root local transforms as position XYZ, quaternion XYZW and scale XYZ. The receipt flags a truncated chain and records whether the refinement stopped at the translation limit. Names and siblings are omitted. This is off by default.

The optional `[Rendering]` setting `RefineEyeView = true` preserves the engine's view basis and recomputes its translation from the requested eye position in double precision. It writes only when rounding the result to floats improves the original translation by reducing a residual of at most two millimeters in camera space. It defaults to false. It can be used alongside `RefineEyePosition`. Game code that reads the transform directly can still see rounding errors. Captures record `eyeViews` and `eyeViewReads` at Unity's pre-render callback. Use `verify_captures.py --check-render-view` to check both measurements and retain the transform failure count. See [the Firewatch experiment](simulated-openvr-regression.md#firewatch-render-time-eye-placement-on-view48).

### Eye projection and near clipping

For a controller-owned OpenVR session, inspect `status` on a fresh runtime-ready heartbeat.
`eye_projection` reports the asymmetric per-eye frustum. The
`slice-copy-tilt-fov-v1` launch preset also adjusts scalar FOV during the
eye pair (`asymmetric_with_eye_fov`). The preset bundles other rendering
changes described below. Arbitrary projection matrices, far-plane changes
and live FOV edits are unavailable. `matched_depth: unavailable_openvr`
refers to compositor submission. The UI depth slice is a separate feature.
The controller rejects standalone OpenXR and depth flags in game arguments.
For sessions reporting eye controls, `depth_check_apply` is `unavailable`.
`depth_check_supported_route` identifies the separate standalone route.
Use [depth-controls](openxr-d3d11-depth.md#discover-and-preview-the-check)
to inspect its near and far distances in metres and its depth direction.
The preview cannot apply a change to a running session.

To diagnose near clipping, run `profile resolve` first. For example, on a
new personal layer with revision 0, save a four-centimetre upper limit.

```powershell
UGEVR profile save --game-id steam:383870 --scope personal --expected-revision 0 --setting Rendering.EyeNearClipLimitMeters --value 0.04
```

Use the same game ID and storage root for launch. The setting accepts
`plugin` (the default, read the plugin's `[Rendering]` setting), `0`
(preserve the game plane even with a configured plugin cap), or a decimal
from `0.01` to `1` metre. Use a leading zero and omit trailing fractional
zeros. A game preset disables the cap and refuses positive profile limits.
Use `profile preview` to see pending changes. A changed limit requires a
restart and cannot be applied by a live command.

Check `eye_near_clip_limit_meters` for the selected startup limit. It is
not a measurement of the camera plane. Each pair converts the limit with
the current units per metre before building the eye projection. An already
closer plane stays unchanged. The scope restores its own change on success
or failure and preserves conflicting game writes. A smaller plane can reduce
depth precision or expose unfinished geometry. See the
[Firewatch comparison](simulated-openvr-regression.md#firewatch-near-clipping).
These controls have offline session and camera tests. No new game or
headset validation is claimed.

For diagnosis, `CaptureNearbyRenderers = true` under `[Diagnostics]` with `CaptureImages = true` scans active scene renderers on capture. The camera diagnostics record up to 64 enabled candidates with bounds within one metre of the restored camera and layers in its mask. This scan can stall a frame. It does not establish which objects drew pixels.

Append one of these combinations to a launch for the corresponding simulator settings. Resolution is independently selectable. These presets apply only to this game process and override the rendering, tracking and UI fields below. Omit the preset for normal plugin configuration. No executable or game name selects a preset automatically.

| Test case | Launch arguments |
| --- | --- |
| Firewatch with headset FOV | `--render-preset slice-copy-tilt-fov-v1 --render-scale 1.25` |
| Firewatch with original camera FOV | `--render-preset slice-copy-tilt-v1 --render-scale 1.25` |
| Outer Wilds | `--render-preset slice-flush-tilt-v1 --render-scale 0.75` |

For games with a dedicated full-screen fade, the flush preset also reads the optional `FullViewCanvasName` key in the plugin's `[UI]` section. In Outer Wilds, set `FullViewCanvasName = LoadManagerFadeCanvas` in `BepInEx/config/dev.codex.unityvrinjector.cfg` before launch. This setting persists in that game configuration. Clear the value to disable it. No game name selects it automatically.

Use the exact name of one active root screen-space overlay canvas. The setting enlarges its entire contents to cover the union of both eye frusta, preserving aspect and adding a 1% margin. Avoid canvases containing prompts or menus. An absent name match leaves the normal panel layout intact. Multiple active matches stop the render pair. This option requires depth slicing and is incompatible with panel-only copying.

All three enable early pose requests, guarded local camera restoration, one unit per meter, game pitch and roll, and a 3.6 m wide overlay at 2 m rendered after image effects with a depth slice. All three leave panel clipping, extra overlay layers, Camera.current restoration and the occlusion remedy off. Copy restricts the composite to whole pixels inside the shared projected panel and requires basic texture copy support. Flush runs pending desktop layout callbacks before selecting the camera. Only one of those two options runs.

The headset FOV preset temporarily sets the scalar camera field of view to twice the larger absolute vertical half-angle of each eye. The full asymmetric projection matrix still controls the view. This removed a circular lighting boundary in [Firewatch tests](simulated-openvr-regression.md#firewatch-lighting-and-truck-transition). Physical lens cameras are refused. An unexpected FOV write during rendering stops the pair and preserves the foreign value.

The [offline grid check](../tests/ManagedBoundary/BinocularGridChecks.cs)
models a separate remedy for an effect that ignores off-center projection
terms. Run `dotnet run --project tests/ManagedBoundary -c Release -- --eye-controls`.
Only the fixture opts into a symmetric 80×56 source and crops to 64×48
at bottom-left origins (0, 8) and (16, 0). It refuses fractional offsets.
At 1.024 m, a 32 mm grid with 64 mm eye separation gives 1,840 shared
cells. Each eye must match every original cell, including 220 boundary
pixels. Skipping the remedy or shifting the crop one pixel breaks all 220
boundary comparisons per eye. There is no runtime crop setting or game
shader evidence from this CPU model.

The depth slice supports canted eyes with or without panel-only copying when all frustum corners face the panel with sufficient clearance. See [depth slicing](overlay-layer-isolation.md). Game tilt can affect comfort and unrelated geometry may enter the slice. These switches leave diagnostics and input permissions unchanged. No preset values are written back to the plugin configuration. BepInEx can still generate configuration files during launch.

## Eye texture resolution

Launch with `--render-scale 1` for the complete OpenVR per-eye recommendation or a decimal from 0.25 through 2 to scale each dimension before creating either target. For example, `--render-scale 0.75` requests 75% of each recommended dimension, about 56% of the original pixel count. The injector rounds half pixels up and rejects zero or unsupported dimensions. Projection tangents, physical eye spacing and world scale stay independent. Changing this setting requires relaunch.

The controller passes this override only to the game process. Without the option, the injector reads `[Rendering] RenderScale` from the BepInEx configuration. The default `auto` preserves the prototype's 1400-pixel long-edge cap. Selecting `auto` explicitly also overrides a local numeric setting. A request requires a matching heartbeat before readiness. Older injectors can still launch without the option.

## Controlled panel placement

Use the placement-only configure command on an already rendering session.
The controller requires a fresh matching injector status with placement
support and no pending command.

```powershell
UGEVR configure --session-dir PATH --expected-run-id GUID --enabled true --panel-placement head-follow
```

`fixed` and `head-follow` are the session defaults available from the
desktop and the [panel settings editor](recenter-panel.md#preview-and-apply-the-default-placement).
The optional `panel_placement` status field reports the committed choice.
A desktop placement command adds `panel_placement=fixed` or
`panel_placement=head-follow` to the revisioned command file. Success
requires both the matching acknowledgment and applied value.
A valid desktop command retires any open panel draft. Explicit host
placements apply only to that open panel, including wrist pose selection.

## External protocol

Every successful status or pending result is a flat YAML scalar mapping with `schema_version: "1"`. Fields include `run_id`, `executable`, `executable_sha256`, `process_id`, `process_start_utc_ticks`, `state`, `process_alive`, `engine_ready`, `runtime_ready`, `rendering_active`, `injector_status`, `cleanup_complete` and `deployment_restored`. The injector adds `unity_version`, `runtime`, `submitted_pairs`, `acknowledged_revision` and `injector_error`. Identity fields remain in stopped session records. Early argument errors return an `error` scalar without creating a session; later deployment failures retain the session identity.

The producer inherits `UGEVR_SESSION_ID` and `UGEVR_SESSION_DIRECTORY`. It atomically writes `injector-status.yaml` with the schema, run and PID, Unity version, readiness flags, runtime name, counters and `last_error`. It refreshes this file at least once per second even when disabled. Controller readers accept the protocol's plain scalars and single or JSON-style double quoted strings. The parser permits a bounded, flat mapping rather than arbitrary YAML aliases, tags, sequences or objects.

The optional `initialization_error` field reports a terminal setup failure separately from ordinary warnings. The managed adapter sets it only when initial adapter or runtime setup fails. It remains after normal command acknowledgments, which can clear `last_error`. A fresh, identity-valid nonempty initialization error immediately returns exit 3 with `state: "failed"`, `failure_kind: "initialization"` and `operation_result: "initialization_failed"`. The controller keeps the owned game alive for inspection or explicit stop. It preserves observed engine readiness and reports runtime/render readiness false. Camera, tracking and command warnings do not become terminal failures. Older producers without this field remain compatible; their freeform errors continue to wait for readiness or timeout.

`command.txt` uses flat `key=value` settings including `run_id`, a positive increasing `revision`, `enabled`, and optional `recenter`. Acknowledgment means the producer applied that exact revision. The CLI never infers application from writing a command file. Command and metadata writers replace files atomically with bounded retries for transient Windows file sharing conflicts.

The controller serializes enabled requests with `enable.lock` through acknowledgment. It holds `command.lock` only while assigning their revision and publishing the command. A disable, including the preliminary disable during stop, can therefore replace a recenter waiting for a pose. It holds the writer lease through drain acknowledgment or timeout. If a newer disable is on disk when a queued enable reaches the writer, the CLI rejects that stale enable before publication. Issue a fresh enable to resume. A posted stop request prevents further enables.

For re-enable or calibration checks, use `configure --enabled true --wait-for-render true`. The controller saves the submitted count in `pairs_at_ack` when it first observes the requested revision applied. Success requires a later fresh snapshot with the same revision, an active session, ready engine and runtime, active rendering and a larger `submitted_pairs` count. This verifies host submission progress only. Check compositor focus and both headset images separately.

The controller releases the enable lease at acknowledgment. Exit code 4 with `render_timeout` means the command was acknowledged but progress was unconfirmed by the original deadline. Inspect status before retrying a recenter. A newer acknowledged or cancelled revision observed while waiting for acknowledgment or rendering returns `superseded`. Session shutdown during the render wait returns `render_interrupted`. Both return code 3. Omitting the flag preserves acknowledgment-only behavior.

Turning VR off with F8 or encountering a fatal runtime error cancels a pending enable, including any recenter or calibration waiting for a pose. The injector reports `cancelled_revision` until a newer command is acknowledged. The matching CLI request returns `operation_result: "cancelled"` and exit code 3. Retry with a new revision. An automatic pause after tracking loss preserves the pending edit for manual restart. A pending disable still waits for the render bridge to drain.

Exit codes are 0 for success, 2 for invalid arguments or file access errors, 3 for session or cleanup failure, 4 for timeout or a pending operation, and 130 for client cancellation. Pending results include `operation_result` and, for configuration, `requested_revision`. Structured failures can retain `state: "failed"` with a run identity. Clients should inspect the session before requesting cleanup.

## Checks and evidence limits

Run the public CLI checks against controlled children:

```powershell
dotnet run --project controller/checks/UGEVR.Controller.Checks -c Release -- controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll scripts/Deploy-Session.ps1
```

The helper links the actual `InjectorSession` source used by the managed injector. It tests identity, freshness, environment propagation, command acknowledgments, cancellation, ownership, monitoring failure and graceful versus explicit forced stop. Deployment checks call the real deployment script against temporary directories. They cover multiple selected replacements, restoration, cleanup pending after natural exit and cleanup failure. The helper never launches Unity, SteamVR or a headset. These checks validate the control contract; physical gameplay and streaming gates remain separate.
