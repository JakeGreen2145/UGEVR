# Injector session protocol, version 1

The controller clears inherited `UGEVR_CAMERA_PRESETS` for every game process. A profiled launch sets it to the three resolved comma-separated offset vectors in slot order, joined by `|`. The [optional controller shortcuts](gameplay-input.md#camera-shortcuts) use that snapshot. Their status carries an immutable `startup_camera_offset`, the current `camera_offset` and a separate `camera_shortcut_count`. A physical input event does not advance `acknowledged_revision`. A pending desktop command takes priority over a new gesture. A shortcut reports a change to the injector's camera settings only. It provides no evidence of game action delivery or physical headset presentation.

The production session controller starts a game with `UGEVR_SESSION_ID` set to a GUID and `UGEVR_SESSION_DIRECTORY` set to an absolute per-session directory. The Mono plugin has no dependency on Frame Testbench. Without either environment variable it operates standalone; an incomplete or invalid session configuration prevents initialization and logs the reason.

At launch the controller clears inherited `UGEVR_EYE_NEAR_CLIP_LIMIT_METERS`
and passes only an explicit validated profile override. A supporting injector
publishes `eye_near_clip_limit_meters` as an invariant decimal string.
The controller checks the selected value with the game and rendering presets
on a runtime-ready heartbeat. Missing acknowledgment of an explicit value,
a mismatch or a positive limit with a game preset invalidates the report.
A legacy producer without an override may omit the field. Its eye controls
remain unknown. The [session fields](session-controller.md#eye-projection-and-near-clipping)
describe the startup selection and application phase. They do not count
rendered frames or confirm depth submission.

The plugin atomically replaces `injector-status.yaml` at least once per second while Unity's `Update` callback runs, including when VR rendering is disabled. Paused or blocked engine callbacks can make the status stale. The controller treats a file older than ten seconds as stale. A heartbeat does not prove GPU progress or a physical headset connection.

A fresh heartbeat can include `feature_admission`, for example
`openvr Pacing=enabled Coordinator=off Vrs=d3d11_host_unavailable`.
Each entry reports the last startup, reattachment or pipeline validation decision.
The injector resolves launch settings once per session. It reads input routing
again when attaching a host and refreshes the performance policy when dynamic
resolution changes. A pipeline change invalidates reuse for that pipeline. `off` means
the feature was not requested, `enabled` means the startup check passed,
and any other value gives the refusal reason. Missing entries are unknown.
Use the frame counters to check progress. Admission alone cannot confirm
that a feature affected a draw or reached a device.

The controller omits this optional field for stale sessions and ignores
values over 1,024 characters or containing anything beyond ASCII letters,
digits, spaces, underscores, hyphens and equals signs. Standalone sessions
log decisions as `SESSION_FEATURE`. The `SESSION_FAILURE` log identifies
the route, operation, exception type and whether the runtime refused startup
or stopped. Existing error fields retain their detailed messages.

The injector retries atomic replacement after 5, 10 and 20 milliseconds on transient Windows contention. Exhaustion preserves the previous complete status file, cleans the temporary file and reports an error for the next heartbeat. A subsequent successful publication clears the transient write error.

The controller opens the heartbeat with read, write and delete sharing. It gets the timestamp, size and contents from the same open file so a newer replacement cannot make an older reading appear fresh. It retries I/O errors after 2, 4, 8 and 16 milliseconds. If the file remains absent the controller reports `missing`. Parse errors, stale timestamps and identity mismatches still fail the readiness check.

```yaml
schema_version: 1
run_id: '00000000-0000-0000-0000-000000000001'
process_id: 1234
unity_version: '2017.4.40f1'
engine_ready: true
runtime: 'openvr'
runtime_ready: true
rendering_active: false
submitted_pairs: 42
acknowledged_revision: 3
last_error: ''
```

`engine_ready` requires at least two recurring `Update` callbacks. `runtime_ready` means OpenVR initialized and the compositor and targets are available. `rendering_active` requires a recent acknowledged, successful paired submission while enabled. `submitted_pairs` is the bridge's count of successful paired submissions, not evidence of game images on a headset. The controller validates both `run_id` and `process_id` against its owned target identity. Timestamp freshness is distinct from all readiness fields.

A launch may set `UGEVR_RENDER_SCALE` on the child. After checking both allocated textures, the injector publishes `render_scale`, `recommended_width`, `recommended_height`, `eye_width` and `eye_height`. The controller records `requested_render_scale` in the session and checks the scale and dimensions before reporting readiness. Missing fields on a legacy producer are allowed only without an explicit request. See [eye texture resolution](session-controller.md#eye-texture-resolution).

The controller clears inherited `UGEVR_RENDER_PRESET` and supplies only the explicit `requested_render_preset` on the child. The injector reports `render_preset` after settings validation. A runtime-ready producer must match the request, with absence equivalent to no preset. An unrequested preset also invalidates readiness. See [experimental rendering presets](session-controller.md#experimental-rendering-presets).

For [camera viewpoints](profiles.md#saved-camera-viewpoints), the controller clears inherited `UGEVR_CAMERA_OFFSET` and passes the selected launch value on profiled runs. The startup variable, status field `camera_offset` and optional command field `camera` share the format `slot:X,Y,Z`. Components are signed integer millimeters in the game camera basis after applying the game tilt policy. Slot 0 requires a zero vector. Slots 1 through 3 use the resolved launch snapshot. The controller sends `custom` for unsaved adjustments. For example, `camera=2:40,0,-80` requests slot two with 40 mm right and 80 mm back. Camera commands require enabled rendering. The plugin waits for a valid tracked pose, applies any simultaneous recenter and offset, then acknowledges the revision. This confirms the active settings. Check a subsequent capture for the resulting eye positions.

For [startup profiles](profiles.md#apply-at-startup), the controller clears inherited `UGEVR_TRACKING_UNITS` and `UGEVR_TRACKING_TILT` on every game launch. It supplies both together only for a selected profile. The injector reads the invariant positive float and lowercase Boolean before VR initialization. A partial or invalid pair fails initialization. A runtime-ready injector must echo both applied values for a profiled launch. The controller compares scale numerically at single precision and tilt exactly. A mismatch invalidates readiness. Profile revisions describe the launch snapshot independently of live command revisions.

The external producer atomically replaces `command.txt` with flat UEVR-style `key=value` lines. It serializes revisions within one run. The file is at most 4096 bytes; unknown or duplicated keys, malformed values and a mismatched run are rejected with `last_error` and no acknowledgment.

```ini
run_id=00000000-0000-0000-0000-000000000001
revision=4
enabled=true
recenter=yaw
```

`revision` is a positive signed 64-bit integer. `enabled` is exactly `true` or `false`. Optional `recenter` supports `true` for full tracked position and yaw, `position`, `horizontal`, `yaw`, `height`, `horizon`, `rotation`, `reset-horizon`, and `false` for no operation. Recenter needs enabled rendering and a valid tracked head sample. A disabled command with recenter remains unacknowledged with an error. Stale revisions have no side effects. A received command is acknowledged only after application, not after parsing. Disable waits for the native render callback to release its owned texture references; recenter waits for a valid sample.

A live eye resize uses a standalone enabled command with `render_scale=0.75`, for example. The producer publishes `startup_Rendering_RenderScale`, `live_Rendering_RenderScale` and `render_scale_revision`. The controller validates the launch scale independently, recomputes both eye dimensions and waits for active submission after the drain. Event 3 acknowledges released native references. Only a matching `GetFencedDrainGeneration` permits freeing the older retired set.

A standalone enabled component command contains one or more allowlisted fields such as `component_Motion_Turn=snap`. The producer reports `component_revision` and the corresponding `startup_*` and `live_*` values. A rejected runtime change consumes its revision and reports `reload_error` while preserving the prior successful tier revision. Commands cannot combine either tier with tracking, extensions or panel placement.

Profiled sessions accept optional `units_per_meter` (positive finite single) and `retain_game_tilt` (`true` or `false`) with `enabled=true`. Validation covers the entire command before application. A valid pose applies the supplied fields together with any camera and recenter request. Omitted fields retain their current values. The startup report remains immutable. After an edit, `tracking_revision` identifies the last tracking command and accompanies both [live values](profiles.md#adjust-tracking-during-a-session). Its value can lag the acknowledged revision after unrelated commands. Acknowledgment can precede the first submitted pair with the new settings. After resume, wait for fresh active rendering and an increased pair count before recording recovery.

The initial origin captures head position and yaw once. A game-camera replacement never recalibrates tracking. `UnitsPerMeter`, configured in the plugin's `Tracking` section, scales both head translation and eye separation. It defaults to one and must be finite and positive. Game position and horizontal yaw provide the default anchor. `RetainGamePitchAndRoll` explicitly permits game tilt; tracked head tilt and full eye-to-head orientation always remain live. Composition uses world-space position/rotation, so nonuniform parent scale does not stretch eye separation.

Built-in Mono OpenVR heartbeats report `calibration_state` and `calibration_camera_selection`. A calibrated snapshot adds horizontal X/Z and height in tracking-space meters, yaw in degrees, and the horizon quaternion in X/Y/Z/W order. `calibration_source` identifies the current snapshot as `initial`, `shortcut` or `session`. `calibration_revision` and `calibration_operation` identify the last session calibration command, with `0` and `none` before the first command. Local shortcuts can update the snapshot while preserving that last command receipt. The camera token reflects valid camera ownership at publication. It is zero after camera loss or while the session is disabled, and the calibration snapshot remains available. The snapshot can precede a rendered pair.

For producers that report calibration, the public controller requires a recenter command's calibration revision and operation to match its acknowledgment. Earlier producers continue to provide the generic command acknowledgment. The controller exposes calibration only from a fresh matching producer and rejects malformed or incomplete snapshots.

Each eye pair borrows one selected camera after the normal game frame. Both eyes use the same anchor and tracked sample. A restoration scope restores transform, target, projection, view, viewport, occlusion, background and clear flags even when rendering throws. This does not prove arbitrary game render callbacks have no gameplay side effects. Those effects and per-eye temporal history need runtime probes. `Application.runInBackground` is borrowed while VR is enabled and restored on disable/failure when the value still matches the injector's assignment.

For a single perspective camera in a fixed split-screen layout, set `CameraViewport = 0,0.5,0,0.5,1` under `[Rendering]` in the injector configuration and restart. This selects the right half of display zero. The fields are the zero-based display index (0–7) followed by normalized left, bottom, width and height, with decimal points and no spaces. Match the `targetDisplay` and `rect` in the desktop camera diagnostics. Empty retains automatic main-camera selection and depth fallback.

Without a stack, explicit selection requires exactly one active, loaded perspective camera with that exact rectangle and no target texture. The selected camera renders each eye at full eye size and regains its desktop rectangle afterward. A missing or ambiguous match suspends selection. A change detected after restoration discards the pair before submission. The selector does not separate shared HUDs or identify a player whose camera moves between rectangles.

For an experimental Built-in two-camera stack, supply both exact camera names in scene-first order. For example, a full-screen scene camera named Player with a child named Hands uses

```ini
[Rendering]
CameraViewport = 0,0,0,1,1
CameraStack = Player,Hands
```

Both names must resolve uniquely on the selected display and viewport. The viewmodel must be a direct child at zero local position and identity rotation with greater camera depth, depth-only clearing and a nonempty layer mask disjoint from the scene and any separate UI pass. The injector renders the scene first, then draws the child into the same eye target with the tracked view, asymmetric eye frustum and child's near/far planes. It restores the child's camera settings before separate UI rendering. A missing or duplicate child pre-render callback, changed culling or conflicting camera state rejects the pair.

Leave desktop jitter, the Outer Wilds TAA adapter and the current-camera restoration experiment off. Borrowed overlay canvases require `OverlayAfterImageEffects`. An empty `CameraStack` disables the extra render. This path does not support independent viewmodel offsets, extra stack members, scriptable pipelines or isolation of game callback side effects.

Controlled checks use `dotnet run --project tests/ManagedBoundary -c Release -- --camera-lifetime` for camera selection, render arguments and restoration.

For the experimental Universal Render Pipeline (URP) route, select one base camera with an exact desktop viewport. For example, the controlled Unity 2019.4.31f1 Mono player uses

```ini
[Rendering]
CameraViewport = 0,0,0,0.5,1
UseUniversalCameraPass = true
```

This restart setting defaults to false. It checks the Unity version, active pipeline asset, retained camera-data properties and render events. The injector checks API availability and asset type, not the package patch number. Keep canvas borrowing, culling override, desktop jitter, Outer Wilds TAA and current-camera experiment off. Leave post-processing off on both cameras. With an empty `CameraStack`, the base camera must have no overlays. An unsupported route fails explicitly and leaves those game settings alone.

For a URP viewmodel, add `CameraStack = Player,Hands` with the exact base and overlay names. The same aligned depth-only child and viewport restrictions apply as above. The base camera's existing URP stack must contain just that child, configured as Overlay with Clear Depth enabled. The injector temporarily matches the overlay target and viewport to the eye and applies its own clip range to the eye projection. URP renders the overlay within the base call. The injector restores the child after each eye.

The injector calls `Camera.Render` on the base separately for each eye. Each camera must emit one ordered begin/end event pair, base first, while retaining its expected target, projection, view and pipeline asset. A changed asset between eyes, nested rendering, or missing or changed callbacks invalidate the result. Capture mode samples the eye view at the SRP begin event. This route does not establish compatibility with custom renderer features, HDRP or other Unity releases.

### High Definition Render Pipeline

For the experimental Unity 2019.4.31f1 Mono HDRP path, select a single desktop viewport and opt in at startup. The controlled scene uses HDRP 7.7.1.

```ini
[Rendering]
CameraViewport = 0,0,0,0.5,1
UseHighDefinitionCameraPass = true
```

Leave URP, camera stacks, canvas borrowing, desktop jitter, culling overrides, the Outer Wilds TAA adapter and the current-camera experiment off. The selected camera must have HDAdditionalCameraData with anti-aliasing set to None or TemporalAntialiasing, dynamic resolution off, no custom render and no fullscreen passthrough. The injector checks Unity version, pipeline type and retained APIs. It does not check the exact HDRP patch version.

Each disabled eye camera copies the selected camera and HD settings and retains its own HDRP history. The injector detaches the eye target after rendering and releases both cameras on failure, camera replacement or disable. The route checks for a single begin/end callback per eye with the expected view, projection, target and pipeline. Camera-specific gameplay scripts and custom render hooks are not copied. Changing the anti-aliasing mode starts a fresh pair of cameras. A change between eyes invalidates the pair.

When the selected camera uses temporal anti-aliasing (TAA), HDRP supplies its own projection jitter and sharpening. The injector checks for synchronized nonzero jitter, separate read and write handles, and continuity from each eye's previous write to its next read. A camera configured for TAA with the effective post-processing pass disabled can fail these checks. The injector does not enable missing effects or change the game's pipeline settings.

When Unity advances multiple frames between eye pairs, object motion can refer to a newer frame than the retained image. The optional startup setting `[Rendering] ResetHdrpHistoryOnFrameGap = true` requests an HDRP post-processing history reset on the two private TAA cameras after each such gap. This defaults to false. A reset can also affect exposure and motion blur. At a steady one-pair-per-two-frames cadence every pair starts fresh, so there is no multi-frame smoothing. The desktop history is untouched. `EarlyPose` can shorten the gap but does not guarantee consecutive rendering.

### Pose completion wait

A [profile pose budget](profiles.md#saved-pose-completion-wait) takes precedence over the plugin and preset. Without a render preset, the plugin setting `[Rendering] PoseCompletionWaitMs` accepts an integer from 0 to 15. Zero keeps asynchronous polling and is the default. A positive value allows the end-of-frame callback to consume a render-thread pose in the same Unity frame as the request. The injector checks completion first. If necessary it flushes pending graphics commands and waits once for that request's exact generation and frame. The budget applies to the native condition wait. Graphics dispatch, lock acquisition and thread scheduling can add time. A timeout keeps the same request pending. The existing tracking, camera, texture and submit checks remain in force. Pair the plugin with the corresponding native bridge.

This option can stall the game thread. Capture JSON reports the configured budget, cumulative wait attempts and completions during those waits, and total measured game-thread milliseconds including the flush. Requests already complete at the first check do not count as waits. The counters span disable and resume within the same injector instance.

### OpenVR frame pacing

The Mono injector enables `[Rendering] SteadyStatePose` and `RuntimePacing` by default. With both enabled, the first valid OpenVR pose with a selected camera saves the desktop settings, sets `Application.targetFrameRate` to ?1 and sets `QualitySettings.vSyncCount` to zero. The render thread waits for the next pose after a successful pair even when the game thread uses `PoseCompletionWaitMs = 0`. This can increase load or cause tearing. Actual cadence depends on the game and compositor.

Set `RuntimePacing = false` to keep desktop limits. Disabling the handoff also disables automatic pacing. The legacy `-ugevrRuntimePacing` switch explicitly enables pacing regardless of those settings. Repeated switches are refused. The standalone OpenXR D3D11 route also supports the explicit switch.

Tracking interruption, camera loss or eye-target replacement restores the limits until a valid pose and camera return.
Disable, failure and shutdown restore changed fields still at their owned
values. If the game changes either setting, the next observation preserves
the edit, releases the other override and stops overriding until VR is
disabled and enabled again. Identical writes and changes reversed between
observations cannot be distinguished. The injector never adjusts time scale
or physics steps for this option.

Run `dotnet run --project tests/ManagedBoundary -c Release -- --eye-controls`
for the simulated 90 Hz pose source, 30 Hz desktop and half-speed game
clock. Both schedules must advance 0.5 game seconds and 25 physics steps
per simulated second. This does not measure actual player cadence.

### VR quality and dynamic resolution

Set `DynamicResolution = true` in the Mono injector's BepInEx `[Rendering]` section for adaptive eye rendering on OpenVR and OpenXR D3D11 (Built-in, URP or HDRP) or V5 Mono (Built-in). This works independently of `SrpUnifiedCoordinator`. Keep Unity's own HDRP camera dynamic resolution off. The defaults are `DynamicResolution = false` and `VrQualityPreset = Off`. Restart after editing the config file. In-memory switch changes take effect between pairs.

The injector uses the launch `RenderScale` (including the `auto` cap) as 1.0. `DynamicResolutionMinScale` defaults to 0.7 (range 0.5–1) and `DynamicResolutionMaxScale` to 1 (range 0.5–1.5). Presets can narrow that interval. The controller smooths the time between completed stereo pairs, including runtime waits. It requests 0.05 steps after 60 over-budget pairs or 90 pairs with headroom, with at least 60 samples between changes. `TargetFrameRateHz` sets the timing budget (45–240, default 0 for automatic detection with a 90 Hz fallback). It leaves headset refresh unchanged.

OpenXR uses the negotiated eye dimensions as 1.0, including V5's launch scale. Automatic timing estimates refresh from consecutive predicted display timestamps and measures elapsed time between confirmed submissions or V5 retirements. OpenXR matched depth and V5 4× MSAA keep the base pair because their native paths require the original depth or multisampled attachments.

Both eyes switch together before either draw. At a scaled size each eye gets one sRGB-aware GPU blit into its original submission texture. At 1.0 the cameras render directly into the base pair. The native texture revision, full UV bounds and prefetched pose remain valid. The session's `eye_width`, `eye_height` and `render_scale` describe the submission pair. On OpenVR, check `eyeRender` in `VR_FRAME` for the current camera dimensions. The desktop SRP asset's `renderScale` stays untouched.

The injector preallocates the scaled levels when their estimated total is at most 192 MiB, including diagnostic copies. Above that budget it creates a replacement before releasing the previous level on each size change. HDRP rebuilds both private camera histories on a target change. Allocation failure falls back to the base pair. Application pause, session replacement, VR disable and shutdown release private scaled textures after any active eye pair unwinds. The submission textures keep their normal drain lifetime.

| Preset | Built-in (OpenVR, OpenXR D3D11 and V5 Mono) | Initial adaptive eye scale before limits |
| --- | --- | --- |
| Quality | Cap MSAA at 4x | 1.0 |
| Balanced | Cap MSAA at 2x and cascades at 2, disable soft particles | 1.0 |
| Performance | Cap cascades at 2, limit shadows to hard, disable MSAA, soft particles and realtime reflection probes | 0.85 |

`UGEVR_SRP_DYNAMIC_RESOLUTION` and `UGEVR_SRP_QUALITY_PRESET` override their switches with 1 or 0. Dynamic resolution alone uses Balanced timing without applying Built-in caps. Enabling presets without a selection chooses Balanced. Built-in caps can also affect desktop rendering. VR shutdown restores owned settings and preserves individual fields changed by the game. A pipeline swap stops adjustment for that session. Check `VR_PERFORMANCE` for activation and restoration.

### Shared rendering and culling settings

The S1 adapter rejects a non-x64 or non-D3D11 process before passing any texture pointer to the native bridge. It retains the game's near/far clip and occlusion setting by default. Invalid clip distances fail with an actionable error. `Rendering.DisableOcclusionCulling=false` is an explicit, logged fidelity remedy when enabled; it affects eye rendering and restores the game value afterward. Runtime correctness still needs frustum-edge and culling probes.

For a Built-in camera with a fixed desktop frustum, set `UseEyeCullingMatrix = true` under `[Rendering]` in the injector configuration and launch without a render or game preset. This option defaults to false. It asks Unity to compute culling from each eye's view and projection. It leaves the occlusion setting and layer mask alone. The private UI camera always resets its own culling matrix after copying scene settings.

The opt-in path requires exactly one observed scene camera pre-render callback per eye. A missing or repeated callback, or a culling matrix mismatch observed there or after rendering, rejects the pair before submission. The injector restores the desktop override or automatic behavior on disposal. Unity exposes values, so a fixed override identical to both automatic desktop and first-eye matrices is indistinguishable from automatic behavior. The checks cannot detect a temporary override that disappears before observation or prove what geometry the engine actually culled.

Run `dotnet run --project tests/ManagedBoundary -c Release -- --eye-culling` for asymmetric edge-point, callback and restoration fixtures. Live visibility and occlusion still need independent game evidence.

The offline sweep moves a vertical bar across ten instances of one quad over
35 stereo pairs. A synthetic one-frame-old visibility mask simulates stale
occlusion. The camera's culling matrix and occlusion flag select which
instances reach the draw. Independent current-frame bounds require 204
visible instances per eye, including 68 on each eye's outer edge.

| UseEyeCullingMatrix | DisableOcclusionCulling | Missed visible instances across both eyes | Submitted instances |
| --- | --- | ---: | ---: |
| false | false | 144 | 272 |
| false | true | 136 | 280 |
| true | false | 12 | 408 |
| true | true | 0 | 420 |

The last setting sends twelve currently occluded instances through for depth
testing. These are modeled work counts. They do not measure Unity batching,
GPU time or the game's actual occlusion algorithm.

### Shared desktop jitter sample

For a Built-in perspective camera that exposes its current sample after desktop rendering, set `UseDesktopJitter = true` under `[Rendering]` without a game or render preset. Leave this experimental option off unless the game's projection difference is known to be temporal jitter. A small lens shift can look identical. Games that clear their sample before the manual eye pair will supply zero jitter.

At pair entry the injector compares the scene camera's projection and non-jittered projection. Only horizontal and vertical perspective offsets of at most one desktop pixel per axis are accepted. Both eyes receive the same displacement in pixels at the current eye dimensions, each relative to its own asymmetric projection. The private after-effects UI camera retains its stable projection including any oblique depth slice. The scene camera's two desktop matrices are restored when the pair ends.

A missing or repeated scene pre-render observation, or a change to either matrix observed at pre-render or after the render, rejects the pair. This mode leaves temporal filtering, motion vectors and effect history buffers under game control. It cannot prevent a game effect from sharing history between eyes. The managed fixture `dotnet run --project tests/ManagedBoundary -c Release -- --eye-jitter` checks projected pixel displacement, callback failures and restoration. Live temporal image quality remains unverified.

### Outer Wilds temporal anti-aliasing history

The experimental `[Compatibility]` setting `OuterWildsSeparateTaaHistory = true` is off by default. Use it only with the inspected Outer Wilds Mono build. It requires `UseDesktopJitter` and `UseEyeCullingMatrix` to be off. It never enables anti-aliasing. Cameras without an active desktop TAA history skip this adapter. The startup log records selection separately from the first verified pair.

The adapter checks the loaded `Assembly-CSharp-firstpass` module ID `b429b490-3062-4760-8a79-df71bad3cdec` and file SHA-256 `ce30bc71c71b2b7455dc6d2fb98a36fc79dbbe78f6d8701e71587fd358b5c6f5`. Static inspection found that `PostProcessingBehaviour.OnPreCull` initializes the current TAA component and passes the projection delegate to it. The component generates a pixel offset, advances an eight-sample sequence and replaces its temporary history during rendering. Its disable method releases the held history. These are build-specific assumptions.

During each manual scene render the adapter borrows the component slot and the unoccupied jitter delegate. Two separate effect instances retain independent history textures. The delegate adds the same pixel offset to each asymmetric frustum. Verification requires one projection call, one matching camera pre-render observation, synchronized sample advancement and distinct fresh textures of the expected dimensions. Cancellation defers component restoration until the render unwinds. Camera or owner changes, generation changes, size changes, interrupted pairs and gaps in frame IDs invalidate history. Drain releases the injector's histories through their own disable methods.

After verifying each eye, the adapter retains the texture identity and sample index. It rechecks both histories at pair commit and before reuse, including allocation, dimensions, reset flags and desktop aliases. Loss between frames starts both eyes fresh. A changed history immediately before borrowing it or a failed commit retires the pair and refuses that submission. Cleanup preserves replacement desktop components and delegates and returns a shared eye texture at most once.

Run `dotnet run --project tests/ManagedBoundary -c Release -- --taa-history` for controlled component checks. No live activation or image-quality pass is established. Other post-processing state, motion-vector generation and shaders remain game-owned. Live validation needs an active TAA camera, moving geometry, separate desktop and eye observations, and cleanup checks.

OpenVR raw projection bounds keep their original signs. Its `top` output describes the -Y edge and `bottom` the +Y edge, as documented in [Valve's projection contract](https://github.com/ValveSoftware/openvr/blob/master/docs/Driver_API_Documentation.md). Unity receives `Frustum(left*near,right*near,top*near,bottom*near,near,far)`. Negating and swapping those Y bounds incorrectly reflected Steam Frame's vertical asymmetry; symmetric simulated-headset tests did not expose it. Controlled checks compare both eyes against independently observed runtime projection matrices. Physical alignment still requires the corrected distribution to be exercised.

Matrix restoration preserves automatic Unity projection/view updates when the original values match the engine's `ResetProjectionMatrix` / `ResetWorldToCameraMatrix` results. Distinct custom matrices are restored explicitly. Unity's public API does not expose its internal override flags, so a custom matrix exactly equal to an automatic matrix cannot be distinguished. This probe occurs without rendering. It avoids freezing an ordinary camera's future view or FOV by restoring every matrix as a setter override. Exact custom/default behavior, including temporal-jitter callbacks, remains a runtime validation case.

Native event 0 waits for poses, event 1 submits, event 2 optionally captures a compositor image, and event 3 clears the bridge's references. The managed producer associates waits/submissions with a monotonically increasing generation and frame ID. It waits for explicit completed identities before consuming poses or reusing the state for another pair. Callback posting is not completion. The initial conservative producer spans engine frames rather than blocking the engine thread on an undocumented texture-query synchronization assumption; prediction and timing need measured runtime validation.

Pose errors report both native bridge status and the OpenVR wait result. Bridge rejection for a removed device or invalid texture can happen before `WaitGetPoses`; its not-ready wait value must not be described as an OpenVR wait failure.

An acknowledged native `BridgeInvalidPose` result with a successful wait is a bounded tracking interruption. The producer requests fresh pose frames in the same runtime/resource generation for up to five seconds from the first invalid sample. It does not render, submit or apply recenter while the HMD is invalid. A valid native wait permits reading the managed pose; valid managed flags and matrix must also be confirmed before the window resets. A managed invalid sample after a valid native wait keeps the original deadline. All other bridge statuses and nonzero wait errors retain the failure path.

When the deadline expires, VR pauses and queues the existing reference drain. Heartbeats remain live with `rendering_active: false` and an actionable tracking diagnostic. Wake or reconnect the headset, then explicitly retry with F8 or a new controller `enabled=true` revision. A pending old recenter command cannot silently reopen the window, and recenter is never acknowledged from an invalid sample. A late valid callback cannot resume the paused window. Recovery does not reinitialize OpenVR, unload the DLL or change texture/GPU ownership; an unresolved native callback or drain still requires its existing lifetime precautions.

Disable stops new pairs and restores owned game/background state. OpenVR submission targets remain alive until process teardown because the reference-drain API does not establish GPU idle. The plugin does not call `OpenVR.Shutdown` or unload its DLL while queued callbacks can use runtime/resources. If drain takes longer than five seconds, status reports the unresolved operation and recommends a game restart. This initial lifetime policy supports disable/reenable, not safe DLL unloading or complete runtime-restart recovery.

Image collection is opt-in through `Diagnostics.CaptureImages=false` by default. When explicitly enabled, a `UnityVR-evidence/capture-request` file requests the next eye-pair images and compositor capture. No automatic frame-120 capture or image directory is created by default. Existing JSON pose records remain the prototype evidence format. Capture failures restore `RenderTexture.active` and destroy the temporary image, then fail the VR pipeline with an actionable log.

Each requested capture also attempts `capture-diagnostics-N.json`, with at most 64 enabled cameras and 64 active root canvases. It includes orthographic status, depth, masks, clear flags, target, viewport, stereo properties and camera component type names, plus known engine-owned canvas render modes and world cameras. It records OpenVR raw tangents and each matrix assigned before the game's render callbacks. This snapshot changes no game settings and does not claim what a later game callback renders. A diagnostic-query failure is logged separately and does not stop VR. Camera/canvas counts expose truncation; `FindObjectsOfType` still queries the engine's complete active canvas inventory and this explicit diagnostic can have a measurable cost.

Read-only engine context also records `Application.isFocused`, `Application.runInBackground` and the current screen dimensions. It does not inspect or override game-specific focus/input consumers. UI root snapshots record known standard `CanvasScaler` and `GraphicRaycaster` properties before borrowing, during each eye and after restoration. Custom component getters are not invoked.

`Diagnostics.CaptureNativeUiState=false` separately controls native UI state observations. Only an image request admitted before the eye pair samples the selected roots' bounded CanvasRenderer references and render-context identities. Culling/clipping/local alpha and available inherited alpha are observed without writes or extra inventory queries; this does not establish complete native batch state or desktop rendering correctness.

`Diagnostics.CaptureLayoutInputs=false` separately controls UI layout input investigation and requires `CaptureImages=true`. When enabled, up to 8192 selected hierarchy nodes, 32 components per node and 1024 known input components are admitted. Only exact standard `UnityEngine.UI.Text`, `HorizontalLayoutGroup`, `VerticalLayoutGroup`, `GridLayoutGroup`, `ContentSizeFitter`, `AspectRatioFitter` and known TMP text types from their expected assemblies provide inputs. Unknown component type names remain metadata; their getters are not invoked. Preferred-size, generator and material getters are excluded. Queries only read cached text, font identity/size/style, wrapping/alignment and layout controller settings. They add no canvas rebuild or restoration write.

`Diagnostics.LayoutInputRootRectIds` defaults to an empty string, which retains full diagnostic coverage. For a targeted investigation, supply up to 16 comma-separated nonzero signed Int32 runtime RectTransform IDs. Negative IDs are valid. Zero, overflow, duplicate IDs, malformed entries and selectors longer than 256 characters produce an `invalid-selector` diagnostic status with no component queries. A valid missing ID remains explicitly unmatched and does not expand coverage. Selection errors change no rendering or restoration policy.

The filter matches against the existing rectangle snapshot before any component inventory or reflection. Each matched subtree admits at most 256 snapshot nodes and adds up to eight existing ancestors. The evidence records each requested ID, its actual matched name and parent identity, missing/destroyed counts and the unvisited subtree frontier count. Runtime IDs are specific to the current scene and launch. Verify the observed name and parent before interpreting a requested widget's data. Neither the profile nor the adapter treats an ID as a portable game identity.

Filtered captures include `layoutInputDiagnostic.selectedContexts` even without a restoration mismatch. At most 64 nodes with known engine inputs receive contexts; dropped contexts are explicit. Summary counters report admitted nodes, component inventory calls, actual cached-property reads, and metadata cache hits/misses. A shared cache holds at most 256 immutable type schemas, including excluded types, without retaining Unity object instances. Exact type and assembly checks still apply. The filter reduces diagnostic sampling work; it does not reduce the complete rectangle restoration snapshot or its guards. Full coverage can be expensive and can alter transition timing, so diagnostic runs do not qualify performance.

Input samples cover the original snapshot, each applied eye, each returned manual render, direct rectangle restoration, camera restoration before the final rebuild, and the final rebuild. For up to 64 mismatched rectangles, `layoutInputDiagnostic.mismatchContexts` includes their own and up to eight ancestor nodes' known inputs, observed size/position, canvas mode and native scale factor. Inventory drops, absent properties, destroyed components and query failures are explicit. Text is serialized only as UTF-8 SHA-256 and UTF-16 length. Inputs exceeding 65536 UTF-16 code units expose the hash's truncated scope. Samples retain immutable text references during the eye pair; hashing occurs only when evidence is serialized. This diagnostic adds bounded CPU/allocation work and is intended for short investigations, not performance qualification.

These observations can separate changed semantic inputs from derived reflow and identify which phase changes geometry. They do not read private layout queues or font atlas caches, so unchanged input hashes alone cannot prove whether a desktop rebuild was pending before borrowing or was dirtied by conversion. Existing strict restoration checks remain active; this diagnostic introduces no tolerance, extra restore or layout-driver suppression.

`UI.CaptureOverlayCanvases=false` is the default. Enabling it activates an experimental adapter for active root `ScreenSpaceOverlay` uGUI canvases on the selected camera's display. It temporarily converts only those roots to one common `WorldSpace` panel per root before the first eye. Both eyes view the same geometry. `OverlayPlaneDistanceMeters=2` scales with world units and is bounded strictly inside the game's near/far clips. `OverlayPanelWidthMeters=1.8` explicitly controls physical width while preserving each root's original desktop logical dimensions, aspect and pivot. At two meters this is about 48 degrees wide; game FOV and asymmetric eye frustums do not lay out the UI. Existing screen-camera UI, world-space UI and unknown custom UI keep their modes. The default common panel uses the game camera; the separate after-effects option below creates an owned UI camera. Neither path replays `OnGUI`. Positive uniform parent scales are supported without reparenting; nonuniform/negative parent scales require an explicit adapter.

`UI.FlushDesktopLayoutBeforeBorrow=false` is an explicit experimental fallback requiring overlay capture. Enabling it calls `Canvas.ForceUpdateCanvases` once while the camera and UI still have their original desktop state, before camera selection, base-anchor capture or any authoritative restoration snapshot. The adapter then discovers the current camera and roots afresh. Canvas callbacks may replace the camera, change UI activity or change gameplay state; the injector owns no earlier camera/canvas snapshot to restore across this call. A failure of this requested engine flush stops rendering. Existing strict checks still reject changes after the authoritative snapshot.

When `CaptureImages` and `CaptureLayoutInputs` are enabled with a nonempty explicit `LayoutInputRootRectIds` selection, `overlayCapture.desktopLayoutFlush` records separate `beforeDesktopFlush` and `afterDesktopFlush` input contexts. Each stage captures cached inputs, rectangle size/position, canvas mode and scale before state ownership begins. It admits at most 64 loaded active overlay roots, inspects at most 8192 rectangle inventory entries and records their unique rectangles. It inspects at most 4096 native canvas inventory entries. Counts expose dropped/uninspected entries and skipped root inventories. Native inventory APIs still allocate their returned arrays before these processing bounds apply. Invalid/missing selectors and diagnostic discovery failures remain diagnostic status and do not prevent the requested flush or camera reselection. Empty default selectors add no pre/post sampling. Evidence is serialized only through the existing requested capture or bounded restoration-failure paths; ordinary frames discard these samples without text hashing or file writes.

This fallback addresses a snapshot taken while a game text update still has pending derived layout. A controlled fixture changes layout in desktop mode before the snapshot and preserves strict later checks. It does not establish that every rebuild observed during gameplay is safe or that unchanged public inputs expose private layout/font cache state. Actual transition behavior and callback effects need runtime validation.

Selected canvas properties and up to 8192 descendant RectTransforms are snapshotted before conversion and restored in an exception-safe scope. Every property restoration is attempted even when another setter fails. Destroyed objects and values that fail restoration are recorded; restoration conflicts stop the VR pipeline with an error. Canvas callbacks and layout updates are explicitly invoked once to prepare the common panel and after restoring overlay mode. This can run game canvas callbacks; it is an experimental fidelity remedy requiring runtime validation, not proof of side-effect-free UI capture. State snapshots cannot undo arbitrary gameplay changes made by callbacks. Converted world panels can be depth-tested against game geometry; readable menus, clipping and overlay occlusion need physical validation.

`UI.IncludeOverlayLayers=false` keeps the original camera mask. If selected overlay renderer layers are excluded, the diagnostics report them. Explicitly enabling this separate option includes only the selected canvases' renderer layer bits for the borrowed eye render, then restores the original mask. Other scene geometry on those layers can become visible, so no automatic layer remedy is applied.

Capture diagnostics include original/applied masks, effective plane distance, selected roots, per-eye applied canvas geometry and restoration conflicts. Camera-mode conversion does not by itself prove a common physical UI plane, correct binocular convergence, readable text through the runtime crop or preserved pointer mapping. The controlled fixture checks selection and restoration code; host eye and physical headset captures plus original game input are required before accepting the adapter.

With diagnostic capture explicitly enabled, a restoration conflict writes a bounded `ui-restoration-failure-G-F.json` even if no successful capture request has completed. At most eight are written per plugin run. They are failure records with `pairSubmitted=false`, not successful image/frame evidence. Rectangle mismatches identify the name, current-run instance ID, field, expected and observed numeric values, finiteness, maximum absolute delta and acceptance tolerance.

The first physical failure recorded `SpecialFeaturesMask.anchoredPosition3D.y` changing from `2.3` to `2.29999924` after the adapter assigned both coupled position fields. Restoration saves the canonical `anchoredPosition3D` value, restores local Z when it changed and writes `anchoredPosition` XY last. This order avoids the anchor subtraction that can occur when the 3D setter writes local position after XY. Anchor bounds, pivot, size, scale and anchored Z retain strict checks. Anchored XY is exact except on a portal rectangle where the canonical setter itself can quantize a component by one float ULP. The corresponding local coordinate must be identical or move by the same delta within one local ULP. A discrepancy first observed during the final rebuild or a change to a different rounded value still fails. Camera and guarded parent rectangles always require exact anchored values. Derived `localPosition` permits at most four float ULPs per component, recording any accepted roundoff separately from restoration conflicts. A controlled coupled-field fixture reproduces the observed subtraction loss and checks canonical restoration. This bound does not excuse layout or callback changes beyond floating-point representation.

A later physical run recorded one-ULP normalization of the save spinner's quaternion. Quaternion restoration therefore validates finite, near-unit inputs with squared norm within `0.000002` of one, aligns equivalent quaternion signs and permits at most four float ULPs per component. Accepted normalization is counted and retains raw expected/observed values and unit checks. Zero, nonfinite, nonunit or materially different orientations fail; other rectangle fields are not relaxed by this rule.

`UI.OverlayAfterImageEffects=false` is a separate experimental opt-in. When enabled with overlay capture, the adapter selects an unnamed layer unused by loaded scene objects, including inactive objects. It temporarily moves only selected canvas roots, nested canvases and canvas renderer objects to that layer. The borrowed game eye camera excludes that private bit while retaining its effects and all other masks. A separate disabled camera, with no copied game components or image effects, then renders the UI into the same eye texture using forward rendering and a depth-only clear. This preserves the original overlay's order after depth of field/bloom instead of disabling those game effects. Private-layer and pipeline behavior require physical validation.

The isolated pass checks layer occupancy again immediately before borrowing. Every later exclusivity boundary takes one fresh, complete `GameObject` inventory, including inactive loaded scene objects. A component's scene and layer belong to its GameObject, so this covers renderer owners, canvas renderer owners and non-renderers through the same query. Objects on other layers skip scene and instance-ID queries. Inventories are never cached across render callbacks. No unused layer, an oversized query or a new unowned object on the selected layer fails explicitly. A selected overlay hierarchy containing an initially active independently rooted canvas requires an explicit adapter before any mutation. Scope cleanup restores owned object layers and masks; a newer conflicting layer change is preserved and reported. Other manual cameras or global render callbacks can still observe temporary state, so source-level isolation alone does not prove broader gameplay safety. The disabled UI camera releases its borrowed target after every pass and on failure. After the surrounding game camera has been restored, the adapter rebuilds desktop canvas geometry and verifies the saved rectangle state again.

`UI.OverlaySceneScanLimit=100000` retains the default inspection limit. A per-launch configuration may explicitly raise it through `1000000` after reviewing the scene's diagnostic counts. Values outside that range fail startup validation. The same limit applies to each GameObject query in layer inventory and exclusivity checks. An incomplete inventory never establishes that a layer is unused; raising the limit does not permit occupied layers or suppress later collision checks. Unity's `Resources.FindObjectsOfTypeAll` still allocates each complete result array before this managed inspection bound applies. The option bounds inspections, not native query allocation or total query cost.

Layer-selection failure YAML schema version 2 records `inspection_object_kind: 'GameObject'`, `discovered_gameobject_count` from the complete returned array, `scan_limit`, `scanned_gameobjects` and `scan_complete`, including on a cap failure. Earlier schema version 1 used transform counts; those field names do not label the new object inventory. Occupancy counts in an incomplete inventory cover only inspected entries. Its fixed 32-layer rows and existing scalar bounds remain unchanged, and the existing four-record, no-clobber diagnostic writer still applies. The discovered count can support an explicit later launch with sufficient bounded capacity, but does not prove that the next scene or frame will fit.

With `CaptureImages=true`, each overlay scope also measures the current eye pair's CPU wall time through `Stopwatch`. Existing capture and restoration-failure JSON include `overlayCapture.wallTiming`, with at most 16 inventory/exclusivity records, explicit dropped-record counts and separate query/inspection ticks. The two game and two UI `Camera.Render` calls have separate wall ticks, attempted flags and returned flags. Layer-selection failure YAML includes the inventory's query and inspection ticks with clock frequency. Divide ticks by frequency for seconds. Measurements cover these calls, including time spent inside them; they do not establish GPU completion, frame deadlines or the cost of unmeasured canvas/layout work. Timing is absent when image diagnostics are disabled and does not defer or remove guard checks.

`Diagnostics.CompareHierarchyInventory=false` separately permits at most two explicitly requested scene hierarchy comparisons per controller launch. It requires image capture opt-in, runs before eye/UI borrowing, and reports sequential loaded-object ID differences and query costs. It never replaces the production Resources-based layer guards.

Concrete runtime guards identified an inactive world-space confirmation popup in Firewatch and an inactive world-space blocker in Outer Wilds beneath selected overlay roots. Up to 64 such independent inactive canvases are now protected boundaries. Their canvas mode, camera, scale, sorting, display and other settings are snapshotted and verified without assignments; their activity is never toggled. Their descendant rectangles and UI object layers already belong to the borrowed ancestor hierarchy and restore through that scope. An enabled world renderer on an active descendant object rejects this path, even if the canvas component is disabled. Renderer inventories are bounded to 8192 entries.

Protected boundaries must remain inactive with unchanged settings and no active world renderers before borrowing, after each game render, after each UI render and after desktop restoration. A violation prevents submission, restores owned transforms/layers and preserves the game's newer activity or settings. Diagnostics record `protectedInactiveCanvases` and successful `inactiveCanvasValidationPasses`. Arbitrary callback changes that activate and deactivate a canvas wholly between those checks cannot be proven absent by this adapter. Initially active world-space or camera-space descendants remain unsupported; this change introduces no conversion for them. Physical launch, pause-menu and focus-transition tests remain required.

`appliedEyes` and `afterRenderEyes` report root geometry and standard UI context on both sides of the manual render. A changed snapshot is reported explicitly. These engine property queries do not independently prove what the GPU drew or establish headset readability.

A loading-scene camera can itself be a descendant RectTransform of a selected overlay. In that case the outer camera scope writes its world position after the UI scope restored its local values. A controlled float roundtrip reproduces the recorded loss of a `0.0000305175781` local Y offset when the world Y is near 1080. After the outer camera scope, the adapter restores only that already-owned camera rectangle's saved local rotation and canonical anchored position before rebuilding desktop geometry. It records `selectedCameraRectRestorations`; all rectangle comparisons remain unchanged. Mismatch records include `verificationPhase` to distinguish scope restoration from the final camera/layout rebuild. A later layout callback changing even that small anchored offset still fails strict verification.

Run `dotnet run --project tests/ManagedBoundary/ManagedBoundary.csproj -c Release` for known transform, scale/recenter, canted-eye and restoration checks, plus a separate producer process that writes commands through the external file boundary. The camera fixture verifies the restoration code's assignments but does not simulate Unity's native camera lifetime. Clean managed builds against both game assembly sets do not establish same-binary runtime compatibility; the physical gameplay gate remains outstanding.

## Stereo capture correlation v1

For opt-in controller captures the v2 eye JSON carries a `correlation` object. The timeline advertises `capture_correlation_version: 1`. The capture records the acknowledged command revision and elapsed Stopwatch ticks at metadata collection, using the timeline's UTC anchor and frequency. This time describes the application checkpoint. Compositor and streaming timestamps remain unavailable. Use the outer generation and vrFrameId for native frame identity, frame for filenames and gameFrame for the Unity callback.

`diagnostics.measure_simulated_eyes.audit` checks run, PID, adapter module, runtime, capability and clock against the session records. Within a run, ticks and acknowledged revision cannot decrease in numeric capture order. Its local compatibility summary carries the receipt's build hashes and Unity/runtime details. Missing dimensions are null and require independent evidence before assigning a compatibility cell. The join detects accidental mismatches. It does not authenticate files or prove which pixels the runtime displayed.

Older captures without either version marker remain readable. A missing marker on just one side fails the audit. A standalone injector without a controller writes null correlation and cannot satisfy this session audit. Raw identifiers stay in local evidence and are excluded from the curated support timeline.
