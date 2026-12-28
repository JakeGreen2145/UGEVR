# UGEVR software status

## December 2026 development results

The strongest gameplay evidence is for **Windows x64, Mono, Direct3D 11 and OpenVR**. Firewatch and Outer Wilds used separate builds. The five headset names below refer to simulated profiles. Physical gameplay, comfort, roomscale in these games and sustained 90 FPS remain open.

| Test | Observed result | Limit |
| --- | --- | --- |
| Firewatch, 23 December | After a turn and walk, a development build submitted 1,468 unique stereo pairs in 30 seconds at 1252 x 1252 per eye with a 120 Hz simulator. That is 48.93 accepted pairs/s. A 90 Hz simulator run recorded 43.03 pairs/s. | These are application submissions on specific test builds. The simulator refresh rate and Unity update rate are different measurements. |
| [Outer Wilds and earlier Firewatch tests](#headset-coverage) | Five simulated profiles per title, 25 stereo checkpoints per game | The historical sessions loaded two drivers. See the [driver audit](driver-isolation-audit.md). |
| [Unity rendering matrix](compatibility-matrix.md) | All 24 combinations exercised in controlled players across multiple builds | A game can still have different shader, camera or input requirements. |
| [Ori](../diagnostics/OriLoaderProbe/README.md) and [PowerWash Simulator](../diagnostics/PowerWashLoaderProbe/README.md) | Each IL2CPP probe submitted 30 accepted pairs. | Ori failed during exit. PowerWash left SteamVR processes at shutdown. |

The [feature audit](software-coverage.md) records evidence and gaps for 149 targets. It is a historical engineering record. For current implementation entry points, use the [developer guide](README.md).

## Engineering notes from 19 December 2026

The remaining sections preserve earlier test conditions, failures and follow-up work. Later results above supersede the corresponding status summaries.

- **Build and release.** The [full contributor build](contributor-build.md) now checks five Unity references, including PhysicsModule. Older four-reference exports remain usable for packaging. An earlier reproducibility check matched 13 of 14 outputs across two paths. Only the native PDB differed. A [private candidate](release-candidate.md) with the optional console passed inspection, preview, cancellation and rollback of 26 files on a synthetic player. The player never launched.
- **Validation.** Workers run self-contained tests and builds in private worktrees. Only GPU or shared-resource jobs belong in the exclusive [desktop queue](../tools/validation_queue/USAGE.md). The [ZIP report](release-readiness.md) checks evidence against a specific archive. [New gameplay and stack receipts](smoke-driver-inventory.md) must link the player to its private server. [Five-profile replay](headset-profile-replay.md) also requires distinct diagnostic sessions on one pinned build.
- **Review and merge.** At this checkpoint main required `UGEVR / readiness` and `UGEVR / independent review` from UGEVR-Reviewer (App `6294629`), including for administrators. [#328](https://github.com/JakeGreen2145/UGEVR/pull/328), [#322](https://github.com/JakeGreen2145/UGEVR/pull/322) and [#329](https://github.com/JakeGreen2145/UGEVR/pull/329) demonstrated the repository-only workflow. [#292](https://github.com/JakeGreen2145/UGEVR/pull/292) at `1f3b14c` was the first merged PR to combine worker checks and an exclusive GPU result through both App checks. [Offline job and evidence utilities](https://github.com/JakeGreen2145/UGEVR/pull/330) are integrated at `861e46a`.
- **Feature integration.** GitHub allows branches behind main. An unrelated merge alone does not require a rebase or another GPU run. The [review process](agents/pr-validation.md) still checks the current plan, source revisions and applicable evidence. Check for conflicts or functional overlap and rerun affected tests. Earlier observations retain their original scope.

The Firewatch observed Continue step binds the confirmation to the inspected left-eye image SHA-256.
At this checkpoint, a fresh isolated gameplay run was pending.

## Headset coverage

[Single-profile replay](headset-profile-replay.md#single-profile-replay) checks the 13 inputs before and after reading one retained simulator session. It rejects extra probe connections, scene focus or a nonzero renderer. This offline check cannot authorize a new session or replace the five distinct runs required for the matrix.

**Retained results.** The five diagnostic passes, ten gameplay passes and three stack results remain valid for the tested builds. The [driver audit](driver-isolation-audit.md) recorded both unityvrtest and SlimeVR. These sessions do not prove exclusive driver loading. Retest affected scenarios when changes warrant it. The audit alone requires no replacement runs.

**SteamVR admission reopened on 19 December.** Under [Option A on #24](https://github.com/JakeGreen2145/UGEVR/issues/24#issuecomment-7872699271), simulated SteamVR sessions and external OpenXR clients using SteamVR on current main are eligible for individual review and an exclusive lease. The stale Firewatch calibration request for `e956c17` was retired. No new client result is implied.

The [7798e8c boot](isolated-boot-check.md#isolated-boot-at-7798e8c) loaded only `unityvrtest` and quit automatically in 71 seconds. Both sibling `vrwebhelper` renderers disconnected. No owned processes remained. Global settings, registry, pose, driver and all 7,668 shared capture entries were unchanged. The strict verifier still rejects the controller-binding alias because different renderer PIDs assigned and cleared it. The [earlier shutdown attempts](#earlier-shutdown-attempts) retain their original outcomes.

Verify exclusive simulator loading before client activity and again at shutdown. Keep shared capture suppressed under [#284](https://github.com/JakeGreen2145/UGEVR/issues/284) and [#303](https://github.com/JakeGreen2145/UGEVR/pull/303), check clean shutdown and account for every owned process. Gameplay requires pinned disposable saves and verified restoration. Do not uninstall SlimeVR or poll physical hardware.

| Simulated gameplay checks | Quest 3 | Quest 2 | Quest 3S | Index | Steam Frame |
|---|---|---|---|---|---|
| [Firewatch, 795ad9e](simulator-feedback.md#firewatch-five-profile-software-matrix-2026-12-18) | Pass | Pass | Pass | Pass | Pass |
| [Outer Wilds, d0e1882](simulator-feedback.md#outer-wilds-ordered-shutdown-separate-package) | Pass | Pass | Pass | Pass | Pass |

Each row covers 25 correlated stereo checkpoints across five runs. Firewatch Index and Quest 2 used historical save hashes. The other eight runs used disposable copies. All new smoke runs require pinned fixtures, journaled restoration and a complete inventory check. Stop on any mismatch. [Run IDs, timings and failed attempts](software-evidence-2026-12-18.md#headset-coverage)

The [five historical diagnostic logs](driver-isolation-audit.md#diagnostic-probe-lifecycle) each recorded three background probe connections. Each saved sample came from the second connection. A single-client diagnostic still needs separate validation.

## Controlled compatibility evidence

| Rendering path | Strongest evidence | Next gate |
|---|---|---|
| [Mono, OpenVR, D3D11](#openvr-gameplay) | Ten simulated gameplay passes across two games. The desktop controller can preview the optional startup flag for HDR suppression. | Revalidate changed builds and extend game coverage. |
| [Mono, OpenXR, D3D11](#openxr-on-mono) | The scripted player passed focus, restart and resize. The edge fixture matched both eyes across eight pairs. | Verify sleep recovery and qualify two runtime families. |
| [IL2CPP, OpenXR, D3D11](#openxr-on-il2cpp) | The cooperative player handled camera replacement, a timed LOCAL reference-space change and scene unload with late callbacks. | Test reference-space changes with an external runtime. |
| [Hosted IL2CPP, Windows x64](#hosted-il2cpp) | The replacement player rejected stale commands, restored a stereo pair and detached while running. | Use [offline interop inspection](il2cpp-admission.md) to identify missing APIs and stubs before testing existing games. Verify attachment in supported games and external runtime behavior. |
| [Mono, D3D12, Unity 2019](#d3d12-on-mono) | Scripted players passed baseline rendering, opt-in 4× resolve, resize, same-size eye target replacement and session reset on a healthy device. | Verify sustained game rendering, device loss and external compositor submission. |
| D3D12, OpenVR and OpenXR | [Unity v7 plugin](unity-d3d12-plugin.md) passed scripted OpenVR and [OpenXR](openxr-d3d12-session.md) submission with CPU WARP. | Unity 6 verified one plugin-owned pair and one Unity-owned pair in separate v7 tests. Sustained rendering remains open. OpenVR also needs independent compositor and GPU release evidence. |

## Evidence and next software work

The [feature evidence table](software-coverage.md) maps all 149 targets to available evidence and the next test or implementation gap. It links to the original audit for comparison.

| Workflow | Current evidence | Remaining work |
|---|---|---|
| [Install, configure, launch and recover](#installation-and-recovery) | The desktop tools support reversible installation, rollback and importing selected settings. | Extend [UEVR conversion](uevr-profile-conversion.md) beyond resolution scale. Verify live provider recovery and code revocation in a running game. |
| [Route input and feedback](#input-and-feedback) | One selected OpenXR component received input across 16 eye callbacks. Restart cancelled delivery once. | Verify the separate Input System fixture, game bindings and feedback in supported games. |
| [Point and recenter](#panel-interaction) | Synthetic uGUI replay passed 151 handler checks. Desktop and panel controls share fixed and follow placement. | Verify panel visibility and input isolation in the simulator. |
| [Move and detect contact](#movement-and-contact) | All 20 turning phases passed. The D3D11 contact fixture verified 96 images. | Verify collision and recovery in a game. |
| [Select and adapt objects](#object-authoring) | The attachment reset fixture matched 11 images and preserved saved calibration. | Establish in-game pose and target ownership. |
| [Display and performance](#desktop-output) | D3D11 replay verified two sequential and 13 alternating presentations. | Verify desktop output in games, sustained 90 Hz and effect quality. |

The [matched depth test](controlled-matched-depth.md) ran on the D3D11 software renderer. The player reported three pairs, but the original reader rejected a trailing space in the device record. The corrected reader accepted the pinned logs offline. The original run remains failed.

**Controlled OpenXR depth.** The [first packaged WARP attempt](controlled-matched-depth.md#packaged-openxr-depth-refusal-at-4d57148) failed at tick 2 and reported native cleanup errors. At `b86dd8f`, replay confirmed eight D24 pairs, but the runner exit code was missing. A separate attempt recorded exit 1 for the wrapper, runner and player. It stopped at tick 8 before the required tick 10 drain. The frozen `71b7ee1` build on base `e645fd6` passed with eight ordered matched D24 pairs on scripted WARP (`1414:008c`) and a `Skipped` drain at tick 10. The wrapper, runner and player each exited zero, and no owned processes remained. A [depth compatibility review](https://github.com/JakeGreen2145/UGEVR/pull/258) against `1f3b14c` verified the same 17 probe inputs and byte-identical native DLLs. The managed injector differed in camera mount and V5 code outside the exercised path. The validator replayed the original D24 evidence without launching a new player. The result covers that path only.

The [OpenXR depth path](openxr-d3d11-depth.md) rejects a stereo pair when a private camera's clip distances change even if its projection matrix stays intact. Offline checks covered both depth directions and recovery on a later pair.

The optional [metric depth check](openxr-d3d11-depth.md#require-a-metric-match) compares physical clip distances and depth direction before submission. CPU WARP tests covered mismatched units, stale predictions and swapped attachments. The [controller preview](openxr-d3d11-depth.md#discover-and-preview-the-check) shows which routes support the check and prints startup arguments without launching a player. The earlier D24 player pass did not exercise this check.

## Current work

**HUD placement and opacity.** The [private D3D11 overlay run](https://github.com/JakeGreen2145/UGEVR/pull/580) at `a92f73b` added eight stereo pairs to the prior 73 captures. With a 30 cm lateral head movement, the fixed panel shifted by about 80 pixels in each eye. The head-follow panel held its per-eye position. Replay checked the half-opacity green patch over black and matched both zero-opacity frames byte for byte to ordinary rendering. Camera and world-space UI remained visible in their original masks. The desktop IMGUI marker stayed out of the eye renders. Only the screen-overlay Canvas was captured.

**Ordinary world-space Canvas rendering.** Independent [retained replay](ui-capture-boundaries.md#retained-ordinary-world-space-rendering)
verified the cyan world marker's projected position and solid pixel mask
across all 16 #580 HUD-presentation images. A 30 cm head translation moved
the patch in both eyes and clipped its right-eye image at the left viewport
edge. Corresponding world masks stayed identical across HUD placement and
opacity changes. The owned world-Canvas isolation control remains managed
evidence. Private-target pixels and IMGUI extraction are still unverified.

**Cooperative IMGUI target.** The [managed draw and replay control](ui-capture-boundaries.md#desktop-imgui-control)
exercises a host-owned immediate-mode routine on a private target. It
checks ordinary-pass exclusion, target and graphics-state restoration on
failures, and an authored synthetic image. Read-only replay of all 16 #580
eye images separately confirmed desktop repaint exclusion. [Managed HUD recovery replay](ui-capture-boundaries.md#cooperative-hud-frame-recovery)
also verified that a partial replacement leaves the prior complete image
visible, recovery promotes a complete replacement, and source or target
loss revokes stale frames. [Managed presented-frame input replay](ui-capture-boundaries.md#confirm-input-for-the-presented-hud-frame)
verified one synthetic confirm edge for a current frame and neutral rearm
after focus, source, target, reset or resource loss. A failed draw kept the
receipt for the still-visible image. Old receipts stayed invalid even when
the backing texture was reused. Managed input-only source and target changes
also revoked the old output until a fresh draw and neutral sample. The managed
recovery fixture rejects an in-flight draw after observed resource loss, even
if the target is recreated before the callback returns. Managed controls
also cover opt-in Cancel, chord suppression and shared neutral rearm.
Receipt-scoped withdrawal keeps a HUD hidden through failed redraws and
requires a fresh frame and neutral before input returns. Opt-in ordered
input ignores delayed samples before they can affect that state.
Opt-in release activation cancels on chords, button swaps, focus loss or
frame retirement before release. A gap in ordered release input drops the
pending gesture and requires fresh neutral. Private
IMGUI pixels from a Unity player remain unverified.

The separate [screen-camera adapter](screen-camera-hud-capture.md) requires an authored Canvas, dedicated camera, private layer and target. Managed tests exercised ownership, restoration and refusal. At [`12d6d76`](https://github.com/JakeGreen2145/UGEVR/pull/610), the editor and player exited successfully, but replay rejected the half-opacity capture. Every one of the 3,600 interior pixels had RGBA `(128, 0, 0, 64)`. Both red and alpha had to fall between 126 and 129. The opaque interior matched `(255, 0, 0, 255)`. The capture remains unqualified.

**Flat display and HUD isolation.** The [#532](https://github.com/JakeGreen2145/UGEVR/pull/532) private Mono D3D11 player at `379f978` failed its unrelated desktop HUD check. Staging and the editor exited successfully. The player exited 1 before hiding the HUD or entering flat mode. Of the 62 retained RGB24 files, only the initial stereo pair belongs to the display transition test. Replay did not start. Two cleanup checks found no remaining owned processes. The original log did not identify the field.

In the successor `a26eb80`, Unity changed the unrelated canvas position and size during the first render, before the fixture borrowed any canvas. The size changed from 5120 x 1440 to 3840 x 2160. A second unborrowed render preserved that layout. The test also detected a deliberate sorting-order change. Staging, editor, player and replay all exited zero. Replay covered 60 panel images and 13 display images including the mono source, hidden HUD, moved view and return to stereo. Isolation on the unrelated display is a canvas state check. The fixture does not measure native OpenVR presentation timing. Both cleanup checks found zero remaining owned processes. The first successful run used the assigned validator ID where the publication check expected its role name. The next preparation stopped before admission when Windows refused the selected interpreter.

A fresh qualification of the same source verified the required role name before the claim. It reproduced the warmup resize and passed all four phases with 73 images. Replay verified the authored transitions, restoration and teardown. Both cleanup observations found zero owned processes. The earlier records are preserved.

**IL2CPP.** The [cooperative SRP contract](../adapters/Il2Cpp/SrpCapture.md) restored two authored cameras before handoff and refused array, mipmapped and dynamically scaled targets in synthetic URP and HDRP tests. Live pipeline and native fence evidence remain open. The [cooperative camera inventory](il2cpp-admission.md#inventory-cooperative-metadata-declarations) matched four public and three private method declarations in Unity 2019 metadata. The reader also found the field name behind two interop accessors. The [callback inspection](il2cpp-admission.md#camera-pre-render-callback) found a public `Invoke` declaration and a generated dispatch marker. The field type and wrapper accessors remain unresolved. Only the first callback marker carried a `StartupCamera.LateUpdate` stack. The graphics-free run leaves `Camera.onPreRender` delivery and stripping unresolved. For [Disco Elysium](il2cpp-disco-admission.md#what-would-resolve-the-gap), the reader needs verified Unity 2020.3.12f1 table definitions, a known build from that revision and a matching copy of the game's metadata. The version 27 header alone cannot establish the layout. [Ori shares metadata version 24](il2cpp-candidate-inventory.md#can-ori-use-the-cooperative-declaration-reader) with the cooperative fixture, but its Unity 2018 build also needs a separately qualified layout.

[Callback replay](../diagnostics/UnityIl2Cpp/README.md#optional-callback-and-teardown-evidence) separately checked the retained cooperative build against its linker settings and generated source. Replay paired eight generated `CameraScenario.Read` call sites with the ordered sample sequences before cleanup. Each sample had its own `Read` and `Update` stack. The generated code checks for drained state after two disable calls. The log records final verification without individual post-disable read counts. This evidence applies only to that build.

[Loader preflight](installed-player-inspection.md#choose-the-x64-loader) checks the x64 Mono release before deployment. The disposable deployment restored the original files after an intentional executable mismatch. IL2CPP launch remains limited to the controlled chart.

The [retained Disco record](il2cpp-disco-admission.md#record-the-adapter-refusal-offline) lists the exact camera APIs unavailable on the approved build and keeps both legacy input alternatives disabled.

[Four installed builds](il2cpp-candidate-inventory.md) lack all eight loader files checked by the admission inspector. The 21 method bodies remain unknown for each game. Missing wrappers do not establish stripping. Car Mechanic Simulator 2021 has the smallest inspection inputs. A [follow-up manifest comparison](il2cpp-renderer-candidates.md) favors Disco Elysium for renderer investigation. All 17 startup entries resolve to listed assemblies and none identify HDRP or URP. Car Mechanic lists two HDRP startup entries. Neither manifest proves the active renderer. The [Disco Elysium report](il2cpp-disco-admission.md) maps each unresolved method to its renderer requirement. All four capability groups lack the matching CoreModule wrapper. The [offline inspector](il2cpp-admission.md#compare-shipped-declarations) now compares startup entries with assembly names on request. Its [capability summary](il2cpp-admission.md#separate-dependency-failures-from-wrapper-gaps) counts 42 distinct signatures and distinguishes an unavailable dependency from a missing wrapper method. The [generated-source reader](il2cpp-admission.md#check-the-generated-source-reader) targets Unity 2019. The selected 2020.3 build requires a separately verified reader and matching original source. No game was launched.

The [retained report comparison](il2cpp-admission.md#compare-retained-reports) rejected all six pairings of different builds. Each of the four reports compared with itself had 42 unchanged unknown wrapper observations and zero comparable generated methods. Synthetic comparisons detected two throwing stubs when a wrapper was added and named changed scene removers and texture accessors even when totals stayed equal. No shipped wrapper was available to test those transitions.

The [callback accessor check](il2cpp-admission.md#check-paired-callback-accessors) identified which synthetic scene event lost its removal method despite unchanged totals. The [wrapper identity check](il2cpp-admission.md#check-wrapper-identity-before-interpreting-a-change) withheld markers from a differently named assembly at the same path and refused contradictory observations for one hash. All four shipped reports lacked a wrapper, leaving callback delivery and teardown unverified.

[Generated callback comparison](il2cpp-admission.md#compare-generated-callback-dispatch) detected a missing pre-render delegate call and a wrong scene-unload field in synthetic C++ while all 42 wrapper rows stayed unchanged. None of the four shipped reports supplied generated source.

The [scene lifecycle check](il2cpp-admission.md#check-scene-subscription-and-teardown) found four throwing subscription wrappers in the cooperative camera snapshot despite intact dispatcher markers. The graphics snapshot had all five static observations for each event. Neither result proves delivery or removal.

The [command buffer check](il2cpp-admission.md#check-command-buffer-disposal) distinguishes a broken caller link from a missing or duplicated internal target in synthetic source. The retained cooperative graphics snapshot records both disposal bodies but lacks the call argument and separate initialization and recording target observations. Shipped execution and resource release remain unverified.

The [buffer ownership reader](il2cpp-admission.md#check-command-buffer-ownership) matched pointer storage, finalizer routing, release followed by clearing and the release receiver in retained #370 source. These observations leave actual native release and render-thread drain unknown.

The [texture binding checks](il2cpp-admission.md#trace-active-texture-save-and-restore) traced six calls through the retained #370 camera and active texture methods. The four saved title reports lack source evidence for these paths. Runtime restoration remains unknown.

The [Unity object checks](il2cpp-admission.md#check-unity-object-equality) matched six patterns in retained #370 source. Synthetic changes to null handling and cached pointer reads were detected. Live camera identity remains unknown.

The [camera return checks](il2cpp-admission.md#trace-the-camera-return-values) matched five calls and two type pairs in retained #370 source. Synthetic cases caught discarded results and mismatched output types. The four saved title reports lack this source evidence.

The [callback reader](il2cpp-admission.md#check-callback-arguments-and-subscription-fields) matched three argument paths and four subscription field updates in retained #370 source. Delivery and removal in shipped players remain unknown.

The [render event reader](il2cpp-admission.md#check-render-event-arguments) matched five call patterns in retained #370 source. Synthetic controls caught swapped callback and data pointers despite unchanged body markers. Shipped callback delivery remains unverified.

Both cooperative snapshots contain the four [camera read markers](il2cpp-admission.md#check-camera-pose-reads). Synthetic checks distinguish a broken rotation link from a missing injected method. Shipped camera identity and same-frame pose remain unknown.

The [eye target check](il2cpp-admission.md#check-eye-target-restoration) caught a throwing restoration setter in a compiled fixture. All four retained title reports lack the ten wrapper markers and matching generated source evidence. Restoration and release remain unverified.

The [allocation check](il2cpp-admission.md#check-eye-texture-allocation) detected an incompatible texture constructor and a throwing mipmap setter in a compiled fixture. It leaves actual allocation and linear ARGB32 output unverified.

The [texture lifetime reader](il2cpp-admission.md#check-generated-texture-lifetime) found format forwarding, creation on the same receiver and zero-delay destruction in the retained #370 cooperative source. These markers cannot establish execution in a shipped player.

**OpenXR.** The [external scene receipt checker](openxr-steamvr-preflight.md#external-scene-receipt-contract-offline-only) compares one private server, client session and projection. Synthetic D3D11 and D3D12 tests check adapter and feature requirements and reject [frame events from another session](openxr-steamvr-preflight.md#selected-frame-and-session), even with matching pixels. It returns `openXRBindingVerified=false` even for consistent records. The [offline collector](openxr-steamvr-collector.md) can correlate a synthetic scene timeline with both eyes on a single image. A SteamVR run still needs independent observation of the connection and a synchronized final image from the compositor. The current simulator driver supplies display geometry only. A [second runtime family](openxr-steamvr-collector.md#second-family-feasibility) also needs verified software graphics sharing and a compositor that produces observable stereo frames.

**Compositor evidence.** [Stereo support replay](openxr-steamvr-preflight.md#default-stereo-support) checks the default swapchain size against both eyes and verifies opaque blending. [LOCAL space replay](openxr-steamvr-preflight.md#local-reference-space) checks the origin lifetime. D3D11 can render before a pending change takes effect. [Synthetic recovery replay](openxr-steamvr-preflight.md#local-recovery-replay) checks the skipped boundary, stale request and first resumed stereo submission. The [two-surface collector](openxr-steamvr-collector.md#d3d11-recovery-witness) checks that each synthetic presentation identifies the correct stereo pair across both generations, including a focus gain or loss while the session stays visible. The [D3D11 end-frame inventory](openxr-steamvr-collector.md#d3d11-end-frame-inventory) derives the grid search from every projected frame in a pinned range. [Frame cycles](openxr-steamvr-collector.md#wait-to-end-frame-cycles) distinguish runtime skips from host suppression at a LOCAL boundary. The [image series](openxr-steamvr-collector.md#d3d11-image-series) checks acquire through release on every submitted cycle and rejects changed descriptors on texture reuse. [Render callback replay](openxr-steamvr-collector.md#stereo-render-callbacks) matches both located views and returned textures to each submission. D3D12 retires on notification. [Session replay](openxr-steamvr-preflight.md#session-history) checks a stable visible or focused frame between session begin and shutdown, including the V5 exit request. [Color replay](openxr-steamvr-preflight.md#color-image-ownership) follows one acquired texture through release and projection. [Format checks](openxr-steamvr-preflight.md#color-format-selection) distinguish an exact RGBA8 copy from the linear D3D11 fallback to sRGB. [D3D11 replay](openxr-steamvr-preflight.md#d3d11-eye-textures) checks both source textures against the producer pair and rejects aliases with any swapchain image. [Synthetic stereo replay](openxr-steamvr-preflight.md#stereo-projection-views) checks that the flat projection preserves each located eye?s pose and field of view on D3D11 and D3D12. A [private D3D11 WARP fixture](../diagnostics/SteamXRVirtualDisplay/Warp.md) read back a 2048 by 1024 stereo image with both tight and padded rows. The saved pixels survived a verified overwrite of the source. The reader matched synthetic presentation 1200 to client frame 7 and rejected a different adapter, a missing frame and swapped eyes. A real compositor must still supply an independently identified image and a guarantee that it cannot be overwritten during capture.

**D3D12.** The [offline presentation check](../diagnostics/v5_projection_evidence.py) compares one observed stereo image with all 48 ordered frame retirements and 96 draws in a player log. Only synthetic inputs have passed this check. External submission work continues on the private v5 queue. The [Unity 2019.4.31f1 probe](../diagnostics/UnityD3D12/README.md) remains the v5 baseline. Its scripted registry now rejects stale results when a lookup triggers unload or replacement.

**Unity 6 host.** The validation desktop now has Unity 6000.0.64f1 alongside 2019.4.31f1. The Windows x64 IL2CPP playback engine and compiler are installed. The new PluginAPI header declares `IUnityGraphicsD3D12v7`. The [first private queue test](https://github.com/JakeGreen2145/UGEVR/pull/593) at `f3ca34d` built a Windows x64 Mono player. Its log confirmed Direct3D 12 and split graphics jobs. The startup guard reported `V7_QUEUE incompatible host` before the first queue request. The player and observer exited 1 without timing out. Replay did not run. Two process checks found no remaining owned processes. The log does not distinguish the failed condition. That attempt never reached the queue.

The second build at `53350d5` logged `graphicsJobs=False MTRendering=True` and exited successfully. The generated `boot.config` still contained `gfx-threading-mode=6`. The observer rejected that value before launching the player. Cleanup found no remaining owned processes.

At `914a2dd`, the same generated mode value remained in the untouched boot file. The engine reported `kGfxThreadingModeThreaded` at startup and the player reported `MultiThreaded` before requesting v7 access. Two configured callbacks identified the same DIRECT queue and device. One 13 by 7 stereo pair matched all 91 pixels per eye and retired on the original queue. The editor, player, observer and independent replay exited zero. Two cleanup checks found no owned processes. This result covers plugin-owned textures in a private Mono player.

The [Unity-owned target run](https://github.com/JakeGreen2145/UGEVR/pull/612) at `a1811f2` transferred one 13 by 7 pair of render textures. The original Unity frame fence advanced from 591 past the required 592 to 593. The plugin used the configured DIRECT queue after that fence completed. Replay matched both texture identities and every pixel in both eyes. The player released the textures after queue retirement. All four processes exited zero and two cleanup checks found no owned processes. The fixture used uploaded patterns. Sustained camera rendering, global exclusivity and external compositor delivery remain unverified.

The [OpenVR pacing option](injector-session-protocol.md#optional-openvr-frame-pacing) removes desktop limits only after a valid pose. Tracking interruption restores them. If the game changes a setting, the injector preserves that edit and releases the other override. Simulated schedules tested ownership and game time. Player cadence remains unmeasured.

The [profile attachment host](visual-attachment.md#save-startup-activation-and-smoothing) can remember an opt-in startup preference across launches. A saved rule still requires approval for the current target. In the moving-head regression, smoothing affected the rendered pose while calibration used the raw sample, so filter lag did not become a saved offset.

The [binocular grid test](../tests/ManagedBoundary/BinocularGridChecks.cs) modeled a screen effect that ignores off-center terms. Cropping a symmetric source preserved 1,840 shared cells. Moving the crop one pixel broke all 220 boundary comparisons per eye. The model runs on the CPU and adds no runtime crop setting.

A [moving rectangle test](simulator-feedback.md#measure-history-isolation-offline) distinguishes trails from the same eye from pixels copied across eyes. Of 128 newly exposed pixels, 80 retained same-eye history and 48 were clear after resets. Deliberately feeding the left history into the right eye contaminated 24 pixels, eight of them newly exposed. This used a synthetic filter and stand-in textures. A [separate timing test](retained-timeline.md#moving-target-and-replacement-images) detected stale images even when the replacement reused timestamps and frame numbers.

An [embedded Windows PowerShell example](../sdk/examples/powershell/README.md) subscribed to an existing synthetic pose session. The script observed three frames across two generations and stopped receiving frames after detachment. A separate client received the next frame. A managed client still received updates after the script runspace closed.

An approved support ZIP can include a [per-eye report](support-bundle.md#diagnose-rendering-from-the-zip). It separates timing, projection and submitted pixel comparisons. Offline tests read the ZIP after removing the original session files and distinguished invalid timing values from missing observations.

In the [synthetic stereo delay test](retained-timeline.md#check-a-known-stereo-delay-offline), using the latest pose missed the marker by 5 pixels with one frame of delay and 14 pixels with two. Matching the two eye stamps to the recorded pose removed both errors. Real captures still need an independent measurement of source pose age.

The [offline timeline](retained-timeline.md) can be included in a locally approved support ZIP. Export omits raw logs and media from the timeline and uploads nothing. [Manual Lua registration](../sdk/lua/Injector.md) passed on the compiled bridge with a controlled host. The same controlled host verified profile-local settings bound to the script digest. A [headless Mono player](../diagnostics/UnityLuaPose/Validation.md) at `aa8c732` passed synthetic pose delivery, profile isolation, revocation checks and cleanup. Settings panels and game-driven Lua callbacks remain open.

Current work includes [SteamVR OpenXR isolation](openxr-steamvr-preflight.md), sustained D3D12 game rendering, [isolated panel controls](../diagnostics/RecenterPanelValidation/README.md) and [cooperative launcher handoff](session-controller.md#launch-through-a-cooperative-provider). Separating Mono calibration restored both hosted DLL hashes. The [offline identity check](../diagnostics/Il2CppHostedStereo/check_identities.py) rejects swapped variants. The [session console](session-command-console.md) has offline coverage for tilt controls, phased startup commands and calibration continuity across camera replacement. Keep [controlled evidence](compatibility-matrix.md), named gameplay receipts and physical observations separate. See [#24](https://github.com/JakeGreen2145/UGEVR/issues/24) and the [coverage map](wayfinder/spec-coverage.md) for the full scope.

## Earlier shutdown attempts

Both the [earlier boot](isolated-boot-check.md#controlled-boot-and-cleanup-refusal-at-084d8b4) and the [startup and teardown test](https://github.com/JakeGreen2145/UGEVR/pull/303) at `c25dfda` loaded only unityvrtest. The latter refused automatic shutdown because four private browser children had no client connection records.

Separate recovery accounted for those children, nine connections and two browser aliases. The original monitor initiated a graceful shutdown. No owned processes remained, and global settings, pose and shared capture metadata were unchanged. The attempt failed. The [c4a0fc3 boot](isolated-boot-check.md#isolated-boot-at-c4a0fc3) also loaded only the simulator.

Automatic shutdown refused a process or log change. Separate recovery shut down cleanly with no owned processes left. The [shutdown reader update](https://github.com/JakeGreen2145/UGEVR/pull/364) passed offline tests for binding-load messages from the original Steam process and matching rate-limit errors.

The reader still requires an unchanged log prefix and stable process identities.

## Rendering evidence

### OpenVR gameplay

Five-profile gameplay above. [Optional HDR suppression](session-controller.md#disable-hdr-for-scene-eyes) applies only during Built-in OpenVR scene draws. The [controller preview](https://github.com/JakeGreen2145/UGEVR/pull/368) prints the player argument only when suppression is selected on a supported route. It leaves the profile and running session unchanged. Offline tests covered restoration and panel placement. Separate [Unity 2019.4.31f1 inventory](compatibility-matrix.md) covers Built-in, URP 7 and HDRP 7, three of 24 combinations.

### OpenXR on Mono

**Same-session recovery.** The [sleep and wake diagnostic](openxr-sleep.md) exercised four empty frames, a five-second jump in predicted time and an invalid first wake pose on CPU WARP. It recovered eight stereo pairs in one session and rejected stale images and a new marker rendered from the old pose. A packaged Unity player still needs to reproduce this sequence.

**Validation order.** Finish sleep and wake recovery for [the frame lifecycle](https://github.com/JakeGreen2145/UGEVR/issues/43) first. Then verify [input delivery](https://github.com/JakeGreen2145/UGEVR/issues/45) through a Unity Input System fixture and Steam Input. The [cooperative Steam Input adapter](steam-input-cooperative.md) passed synthetic digital-action checks for duplicate delivery, cancellation and reconnect. The [Unity fixture](steam-input-unity-fixture.md) compiled against Unity 2019 references. In the managed test, a competing press arrived only after cancellation cleared the previous hold. A live remap still needs verification. Player checks still need to cover CLI-edited bindings, public aim and grip components, and West and Confirm behavior near their thresholds. External compositor validation follows these checks. The Unity 6 D3D12 queue work and IL2CPP admission work proceed independently.

The optional [D3D11 depth multiplier](openxr-d3d11-depth.md) defaults to 1. At 1.25, a surface decoded at 2 metres represents 2.5 metres. The adjustment scales the submitted depth endpoints and leaves the camera projection, tracking scale and IPD unchanged. The [scripted D3D11 player](openxr-scaled-depth-probe.md) at `051ca901` exercised 1.25 with a private scripted loader and WARP device. The camera kept its 0.05 and 10 metre clips and 64 mm eye spacing across eight stereo pairs. The color markers stayed aligned. The observer checked 7,056 reversed D24 samples against the expected 0.49375 metres for a surface 0.395 metres away.

The [offline loader check](../tests/native/OpenXRProbeContract.cpp) drained the first host before creating its replacement. A synthetic forward-depth chart with clips at 0.1 and 8 metres produced scaled endpoints of 0.125 and 10 metres. The replacement rejected the old generation even when frame number and display time matched. This test used CPU WARP. The Unity player used reversed depth.

Changing the near plane to 0.1 metres triggered the expected refusal before another draw. Two empty frames followed and the player drained at tick 11. Replay and cleanup passed. The first preparation was withdrawn before launch because source line endings differed. The replacement used a clean checkout. The result covers the tested package only. No external compositor displayed the depth layer.

The [Touch and Index resolver](https://github.com/JakeGreen2145/UGEVR/pull/426) at `9ed046b` selected per-game overrides ahead of global and built-in bindings in offline tests. A separate scripted D3D11 player used the packaged defaults. Replay verified eight stereo pairs, 18 ordered action markers and two neutral cancellations. The player exited cleanly.

The [per-game binding probe](https://github.com/JakeGreen2145/UGEVR/pull/440) at `7987b25` used the packaged controller to select Touch mask 5 and Index mask 10 for `steam:1001`. The private D3D11 loader recorded all 24 expected suggestion paths. Replay confirmed eight stereo pairs, nine syncs, two neutral cancellations and a clean drain. The disposable project was removed. An external OpenXR runtime can choose different bindings.

[Scripted Unity player](openxr-probe-loader.md) passed baseline, focus, restart and resize. The [packaged injector](openxr-d3d11-host.md#standalone-injector-startup) passed eight pairs in 11 passes with OpenVR absent. Build a85896f separately rendered before and after one scripted session loss, then drained on a second loss.

[D3D11 Gamma fallback](openxr-d3d11-transfer.md) preserved midtones and alpha on CPU WARP for sRGB-only 29 and 91. A fresh player matrix and independent external compositor observation are pending.

The `9ea4534` color matrix passed four render cases and four expected refusals across Linear and Gamma builds. The [origin-change probe](openxr-local-probe.md) at `ade46cc` reused package `9ea4534`. One change produced eight pairs across two generations. In a separate [SDK run at 10975de](../tests/OpenXRPose/Validation.md#controlled-result-at-10975de), all eight pairs had matching callbacks.

The host skipped the empty transition frame and refused registration after shutdown. Overlapping changes stopped after one pair with clean teardown. After the [first edge test failed](openxr-edge-occlusion.md#controlled-refusal-at-66740a4), the revised fixture at `b358eba` passed eight pairs on package `9ea4534`.

Both eyes matched three scanlines and shared one input update per pair.

### OpenXR on IL2CPP

[Cooperative startup](../diagnostics/UnityIl2Cpp/README.md) passed eight camera samples and four generations. The [633b462 stereo player](../diagnostics/UnityIl2CppStereo/README.md) passed eight pairs in 18 passes with a scripted loader. The [replacement scenario](https://github.com/JakeGreen2145/UGEVR/pull/351) at `11c5bf1` passed four pairs per camera in 19 passes.

The player rejected the retired camera, restored both desktop views and drained at tick 10. Independent replay matched and no owned processes remained. The [LOCAL reference-space test](https://github.com/JakeGreen2145/UGEVR/pull/365) at `4617bb4` left frame 3 empty and rejected a stale generation on frame 4.

After recalibration both eyes shifted 125 mm. Replay confirmed eight pairs in 20 passes, desktop restoration and a clean drain at tick 11.

The [scene-unload fixture](https://github.com/JakeGreen2145/UGEVR/pull/370) at `639a265` built successfully. A desktop conflict stopped the first attempt before the player started. Cleanup found no owned processes. The attempt failed and provided no scene-unload evidence.

A separately authorized player run used the unchanged build. It rendered four stereo pairs in each scene. During the transition the old camera handle became invalid and the player published no camera sample. It rejected late callbacks and restored the desktop. Independent replay confirmed the drain at tick 10 and four successful destroy calls. The player and runner exited zero with no owned processes left.

### Hosted IL2CPP

[BepInEx 6 on a staged player](../diagnostics/Il2CppHosted/validation.md#controlled-result-at-2e913cd) passed 40 camera readbacks, six frame checkpoints, four generations and clean drain. Pristine files stayed unchanged. The [graphics fixture](../diagnostics/Il2CppHostedStereo/fixture.md) passed pristine and inactive checks.

The [hosted plugin](../diagnostics/Il2CppHostedStereo/active.md) at `ca06681` passed eight scripted OpenXR pairs in 11 passes on Linear D3D11. The chart stayed unchanged for 480 updates, and shutdown drained at tick 10. [Controller sessions](../diagnostics/Il2CppHostedStereo/session.md) at `644584a` completed eight pairs normally and stopped cooperatively after one pair in a separate run.

Both preserved the original files. In a separate [attach and detach test](../diagnostics/Il2CppHostedStereo/receiver.md) at `5b35615`, the running chart accepted one scripted pair through its preinstalled receiver. All four teardown calls succeeded at tick 3. The chart stayed unchanged for 480 updates and exited naturally.

The [restart test](https://github.com/JakeGreen2145/UGEVR/pull/286) at `9f559b0` lost the status command exit code before attach. The invitation expired and the player exited normally. At `9483a63`, a staging error stopped the first attempt before launch. The corrected [restart test](../diagnostics/Il2CppHostedStereo/restart.md) rejected both stale commands, restored one stereo pair and detached while the replacement was still running.

It exited naturally after 480 updates. The predecessor remained unchanged. [Saved invitation selection](../diagnostics/Il2CppHostedStereo/restart.md) and cooperative stop have offline coverage. The hosted wrapper report distinguishes missing API groups from present markers. Markers alone cannot establish native callability.

The hosted controller rechecks process and session identity while waiting for the first callback. Offline tests verified cancellation and pipe cleanup even when the receiver connected but never sent its challenge.

### D3D12 on Mono

A [D3D12 WARP fixture](../diagnostics/UnityV5Shared/README.md) used two queues on one software device. [Writer checks](../diagnostics/UnityV5Shared/README.md#writer-identity) rejected a substitute texture and a different fence already reporting 17 while the original writer was pending. Only one import of the offered pair succeeded. The [surface owner](../diagnostics/UnityV5Shared/README.md#surface-reuse-across-offers) also blocked new offers when the reader dropped its reference during readback or the writer fence changed after retirement. After readback, an acknowledgement with the wrong generation, adapter, frame or fence value left both imported references held. Only an acknowledgement matching the original key could release them, and late cleanup produced no image. [Fence continuity controls](../diagnostics/UnityV5Shared/README.md#fence-continuity-and-reuse) blocked publication after an observed 17 to 18 to 17 reversal during pending readback. After normal retirement, the same allocation accepted a second image at 18. The first 8,388,608 packed bytes remained unchanged while every RGB channel inverted in the second image. [Reader checks](../diagnostics/UnityV5Shared/README.md#reader-identity-and-pixel-refusal) kept the import alive when a different readback completed first. Duplicating the left viewport left only eight matching pixels on the right and blocked export. [Stereo checks](../diagnostics/UnityV5Shared/README.md#stereo-agreement-across-readbacks) detected a stale viewport despite a new writer signal. A duplicated packed row also blocked export when both eye slices matched. The fixture owned the writer and synchronization protocol. External compositor ownership remains unverified.

[External scene preparation](../diagnostics/UnityV5External/README.md) checked the managed references, overlay exports, shader entry points and synthetic receipts offline. A separate [private Mono run](https://github.com/JakeGreen2145/UGEVR/pull/562) used the default single-sample RGBA8 scene. It produced 48 pairs and 96 draws with all 8,192 pixels correct per eye. Replay confirmed stable bindings, restoration and drain. The external scene and loader were absent from the tested package. [Offline presentation checks](../diagnostics/UnityV5External/README.md#optional-latest-return-correlation) compare a pinned surface with a 48-frame submission history. The optional timing check requires an independent trace of projection returns on the same clock. A [separate interior check](../diagnostics/UnityV5External/README.md#optional-grid-interior-check) verified 17,424 synthetic pixels per eye and rejected a gray image that matched only the 16 centers per eye. [Overlay checks](../diagnostics/UnityV5External/README.md#player-file-inventory) compared every packaged file with the staged directory. Synthetic player tests rejected changed bootstrap files and unexpected plugins. [Module history replay](../diagnostics/UnityV5External/README.md#optional-module-history-replay) rejected synthetic loader substitutions and mismatched instance lifetimes. An independent observer still needs to capture those events. [Transfer replay](../diagnostics/UnityV5External/README.md#optional-transfer-replay) checked 48 synthetic pairs against the original queue and both fences. It rejected stale staging textures, a substituted queue and early retirement even when the visible image stayed unchanged. [Image lifetime replay](../diagnostics/UnityV5External/README.md#optional-image-lifetime-replay) matched all 48 synthetic acquisitions to copy destinations, releases and projection returns. It rejected overlapping leases and retirement after exit was requested. [Projection replay](../diagnostics/UnityV5External/README.md#optional-projection-series-replay) checked the same 48 pairs for overlapping frame waits, stale predictions, changed eye poses and incorrect projection rectangles. [D3D12 resource replay](../diagnostics/UnityV5External/README.md#optional-d3d12-resource-replay) checked 96 fresh staging allocations and rejected wrong eye views, partial copies and a missing final target restoration. [Prediction replay](../diagnostics/UnityV5External/README.md#optional-prediction-history-replay) accounted for two zero-layer frames among 50 synthetic predictions without advancing the private fence. [Callback replay](../diagnostics/UnityV5External/README.md#optional-callback-and-shutdown-replay) checked issuer and renderer ownership across 48 synthetic transfers through final eye release. Unity shader import for that scene and compositor delivery remain unverified.

[Recovery checks at `ce811ad`](v5-mono.md#eye-resize-and-graphics-reset) covered simulated fullscreen changes and a failed fence on CPU WARP. A separate healthy Unity Mono player with the private scripted runtime completed 48 single-sample RGBA8 pairs and 96 draws. Both eyes matched all 8,192 pixels per frame. The binding stayed stable, state was restored and replay passed. Two cleanup observations found no remaining owned processes. That run did not change the desktop or remove a device.

The [offline optics test](../diagnostics/UnityV5Transport/Validation.md#r09-offline-ipd-and-eye-orientation) varies eye spacing, outward eye rotation and head yaw over 48 stereo pairs. The host projects three markers per eye. CPU WARP draws the markers, and a separate table predicts their positions. The test compares all 8,192 pixels per eye and catches both missing eye rotation and swapped images. This test uses a simulated camera surface.

The [Unity optics fixture](../diagnostics/UnityV5Mono/Validation.md#r09-center-and-edge-optics-profile) rendered 48 stereo pairs in 96 draws with the private Mono D3D12 player. It cycled through 54 and 72 mm eye spacing with and without outward cant. Each eye used an asymmetric frustum. The loader checked every pixel against rays from the raw views. Independent replay matched the position and area of all five markers per eye and confirmed desktop restoration, target release and shutdown. The identical top and bottom markers could not distinguish vertical inversion.

**First upright check.** The [follow-up chart at `2032260`](https://github.com/JakeGreen2145/UGEVR/blob/2032260d0a07874a0ff6b0d110e1218c44eb2389/diagnostics/UnityV5Mono/BuildV5Player.cs) moved only the upper marker to the right. On the first pair, each eye matched 8,128 of 8,192 expected pixels. Reflecting the rows matched all 8,192 in both eyes. The private D3D12 loader refused the pair. The player and observer exited with code 1, with no accepted pairs or replay. This established a vertical inversion on that scripted path.

**Corrected upright check.** [The Mono camera correction](https://github.com/JakeGreen2145/UGEVR/pull/507) reverses the hidden camera's vertical frustum bounds and changes winding only during each render. With the same upper-right marker, the private single-sample D3D12 player matched the direct positive-Y image in both eyes across all four poses (48 pairs, 96 draws). All 8,192 pixels matched per eye on the first pair. The reflected image differed at 64 pixels in each eye. Independent replay confirmed winding restoration, target release and shutdown. All four processes exited with code zero and cleanup found no remaining owned processes. The observer never flips the result to make it pass. CPU WARP tests separately rejected one-eye and two-eye inversions and exercised odd-sized viewports. This run did not test multisampling or an external compositor.

Two private single-sample D3D12 runs used the same scripted recommendations. The [comparison](https://github.com/JakeGreen2145/UGEVR/pull/451) at `510729f` checked the new 1.25 run against the retained [0.75 run](https://github.com/JakeGreen2145/UGEVR/pull/443). Both used packages prepared from `ab0b866`.

| Eye scale | First 60 pairs | Last 3 pairs | White pixels per eye before and after resize |
| --- | --- | --- | --- |
| 0.75 | 96 × 48 | 192 × 96 | 2,448 then 9,792 |
| 1.25 | 160 × 80 | 320 × 160 | 6,800 then 27,200 |

All 63 pairs matched across runs for projected grid coverage, 2:1 aspect ratio and viewing frustum. Each run recorded 126 draws, rejected stale input after resize, restored and released the targets and exited cleanly. These runs used the private loader without an external XR runtime.

The [WARP lifetime test](../diagnostics/UnityV5Mono/Validation.md) checked 180 four-sample pairs across a resize and simulated reset. The old eye targets stayed leased while the producer fence was pending. The test also refused stale callbacks and checked all six releases. The original Unity fixture in #409 used a fixed size.

The [four-sample recovery player](../diagnostics/UnityV5Mono/Validation.md#controlled-4x-recovery-at-67647b4) at `67647b4` completed 66 stereo pairs and 132 draws on a healthy D3D12 device. Each eye had 256 mixed chart pixels before the resize at pair 61 and 1,024 afterward. Pair 64 used the recreated session. The player rejected stale serials 60 and 63 and an old reset request. Replay matched, the desktop was restored and no owned processes remained. This test did not remove the device or use an external compositor.

The [v5 player](../diagnostics/UnityV5Camera/Validation.md) rendered three scripted OpenXR pairs in six draws. Pose and fence identities matched, all 8,192 pixels per eye matched on every pair, and the session drained. The [48-pair test](../diagnostics/UnityV5Transport/Validation.md#controlled-transport-refusal-at-ff4e978) at `ff4e978` exited before the first pair and supplied no native drain receipt.

The [corrected player at 746c820](../diagnostics/UnityV5Transport/Validation.md#controlled-issuer-result-at-746c820) passed 48 scripted pairs in 96 draws. Both eyes matched and fence 853 completed. The player restored the camera and drained the session. The [packaged Mono run for #292](../diagnostics/UnityV5Mono/Validation.md#controlled-result-at-9395c68) verified 48 scripted pairs in 96 draws, all 8,192 pixels per eye, desktop restoration and ordered shutdown.

The [recovery build at `6b674bf`](https://github.com/JakeGreen2145/UGEVR/pull/338) repeated the 48-pair baseline with identical pixel counts. Replay confirmed restoration and drain. The 13 CPU WARP checks include reset, render-thread replacement, lost targets and resize. The [scripted Unity resize](https://github.com/JakeGreen2145/UGEVR/pull/347) at `4a3980a` passed 60 pairs at 128 by 64 pixels per eye and three at 256 by 128.

The player rejected stale serial 60 at pair 61. Replay confirmed all 126 draws, desktop restoration and clean shutdown. The [same-size target test](https://github.com/JakeGreen2145/UGEVR/pull/363) at `c1ea95f` released the inactive right eye after both fences completed. It replaced both targets and rejected stale serial 3 at pair 4.

Six pairs matched all 8,192 pixels per eye across 12 draws. Replay confirmed restoration and drain.

The [session reset test](https://github.com/JakeGreen2145/UGEVR/pull/369) at `85d81ff` recreated the session on a healthy device. The player rendered three pairs before the reset and three after it. The session generation and target revision advanced while the graphics epoch stayed fixed. The player rejected the old reset and stale frame. Independent replay confirmed 12 draws, 8,192 matching pixels per eye, desktop restoration and complete drain. All three processes exited zero and cleanup found no owned processes.

The [format checks](https://github.com/JakeGreen2145/UGEVR/pull/382) at `ab53a04` recheck linear RGBA8 while the player owns the eye targets. Offline controls changed the reported format during rendering and while work was pending on each queue. A separate healthy-device player run verified 48 pairs, 96 draws, 8,192 pixels per eye, restoration and drain. Replay matched and all three exits were zero. The validator missed the player PID sample and verified cleanup using the direct child exit and a fresh process inventory. No live format transition or device fault was exercised.

The publisher stopped after posting readiness for #393. The two #393 results below apply only to its tested revision.

The [standalone BGRA8 tests](https://github.com/JakeGreen2145/UGEVR/pull/466) at `139e298` checked single-sample copying and four-sample resolve on CPU WARP. The two eyes used different channel values to catch swaps. An RGBA-only runtime refused BGRA before swapchain creation. The separate Mono player used the default single-sample RGBA8 path. It verified 48 pairs, 96 draws and 8,192 pixels per eye, restored and released the targets, and exited cleanly.

The [single-sample sRGB copy test](../diagnostics/UnityV5OpenXR/Resolve.md#single-sample-srgb-copy-on-cpu-warp) checked both 13 x 7 eye images on CPU WARP. RGBA8 and BGRA8 preserved encoded midtones and linear alpha. Mismatched formats were refused before scheduling. Four-sample sRGB resolve remains unsupported.

The [standalone reuse check](../diagnostics/UnityV5OpenXR/Resolve.md#reusing-typeless-eyes-across-sessions) used the same eye textures across three CPU WARP sessions. Switching from linear to sRGB and back preserved the expected color bytes and linear alpha. Each session rejected stale identities. The Mono player still requires a linear RGBA8 view.

The [standalone four-sample resolve](https://github.com/JakeGreen2145/UGEVR/pull/393) at `9a26b43` passed on CPU WARP. Each 13 by 7 eye used a different sample pattern. Readback matched the expected red and blue averages in every pixel of both scripted OpenXR slices. The packaged player at that revision excluded this export and required single-sample eyes.

A separate single-sample Mono player run at the same revision verified 48 pairs, 96 draws and 8,192 pixels per eye. The desktop was restored and the session drained. All three processes exited zero, independent replay matched and no owned processes remained.

The [opt-in 4× player](../diagnostics/UnityV5Mono/Validation.md#controlled-resolve-at-66cb621) at `66cb621` passed 48 scripted pairs and 96 draws. Each eye matched all 8,192 pixels per pair, including 256 chart pixels with the expected blend of one red and three blue samples. Replay confirmed stable ownership, desktop restoration, target release and ordered drain. All three exits were zero and no owned processes remained. Single-sample remains the default. External compositor delivery remains unverified.

## Workflow evidence

The managed [uGUI navigation fixture](ugui-pointer.md) exercises opt-in
release submission, ordered-input gaps, and foreign selection protection.
Managed pointer tests also cover cancellation of a press or drag when a
buffered sample is missing. Callback edits to public hover data cannot add
foreign exit recipients or suppress owned cleanup. Managed scroll tests
also cover stale hits after callbacks and preservation of the authored delta.
Press tests check same-canvas handler changes before down and drag initialization.

### Installation and recovery

[Version 1 settings ZIPs](profile-packages.md#version-1) can use a flat layout or one enclosing folder. The two files must retain their canonical contents. Import requires the reviewed plan for those exact archive bytes and destination state. Offline tests verified rollback and rejected ambiguous roots and extra bytes after a compressed entry. Version 2 component packages still use the canonical format.

[Two disposable stores](profile-packages.md#portable-adaptation-scope) exchanged every typed shared setting and reproduced the original settings ZIP byte for byte. Version 2 preserved the declared component bytes without selecting or loading them. UI layouts, controller bindings and scene attachments remain separate. The package suite refused nested and disguised executable paths without changing prior shared settings, personal settings or component selections.

The [console profile tests](../tests/check_frontend_profile_fields.py) saved all 14 rendering and tracking fields in a disposable personal profile. Each invalid replacement left the file unchanged. For a [whole-scope reset](console-frontend.md#edit-saved-settings), the controller rechecks the confirmed values under the global, personal and shared writer locks. A competing writer or a changed fallback requires a fresh review. Separate [CLI checks](profiles.md) showed that a personal reset exposed the global value for one game. A later global reset restored the built-in value while the other game kept its personal setting.

Integrated [desktop controls](console-frontend.md), [profiles](profiles.md), [rollback](profile-packages.md), [reversible installation](persistent-installation.md) and [support export](support-bundle.md). Import can preserve selected shared settings and roll back the result. V2 packages disclose executable components.

The [session view](console-frontend.md#check-unity-callback-progress) shows Unity callback state, epoch and thread from a fresh heartbeat. Refreshing compares update and end-of-frame counts within the same running epoch and thread. A repeated heartbeat alone cannot establish a stall.

The [Lua action example](../sdk/lua/Actions.md) checks script approval at load and before each callback. Readers expire after one invocation, even when cancellation arrives on the same frame. Offline tests covered revocation and resource limits on both managed runtimes. The example uses synthetic input and requires explicit activation. Its limits do not sandbox untrusted code.

An approved Lua action script can receive a [read-only snapshot of profile settings](../sdk/lua/Actions.md#opt-into-a-read-only-settings-snapshot). The offline example changed the displayed travel from 25 mm to -40 mm after reload. Revocation cleared the display without another Lua callback. The [host settings panel](../sdk/lua/Actions.md#host-settings-panel) rechecks approval before showing values and again before saving. A typed edit survives reopening a disposable profile. Only the host writes the settings.

A [synthetic stereo host](../sdk/lua/Offline.md#synthetic-stereo-fault-isolation) attributed callback and explicit garbage collection time to separate Lua states. When one subscription failed on the second frame, its peer still delivered all five pairs. The soft time limit is checked after the call returns, so this test cannot establish a frame deadline.

To [replace an action script](../sdk/lua/Actions.md#replace-an-active-script), the host must stop the old subscription before preparing a new binding. An unconfirmed stop blocks replacement. If the new script fails its approval check after the stop, the old script stays stopped.

The [controlled Lua host](../tests/LuaHandoff/Handoff.md) rechecks selection before each protected command. The [cooperative launcher](frontend-provider.md) passed seven offline cases.

### Input and feedback

The [legacy trackpad diagnostic](legacy-controller-profiles.md) requires an explicit profile and a declared right-hand trackpad. In offline traces, lifting the thumb cleared movement even when the last coordinates remained cached. Pad clicks did not send West. A separate [dual-stick diagnostic](legacy-trigger-interact.md) sent West only on a declared trigger click. Touch and pressure alone had no effect. The fixtures refused missing capabilities and invalid poses. These tests did not measure game input.

The [two-stick trace](openxr-local-player.md#two-stick-receiver-trace) exercised both handedness settings for synthetic Touch and Index inputs. The cooperative receiver saw signed extrema and simultaneous diagonals. Each stick clipped independently and could return to neutral while the other stayed held. The test used the default 0.2 deadzone.

A cooperative host can [choose separate Move and Look deadzones](openxr-local-player.md#choose-independent-openxr-stick-deadzones) before the first sample. Offline tests exercised custom radii and neutral admission. The private Mono D3D11 player used the defaults. Replay confirmed eight stereo pairs, 14 action markers, neutral cancellation and shutdown at tick 10. The first archive check failed an invalid near-clip acknowledgment assertion. An isolated diagnostic and the full unmodified verifier passed on the same archive. The original cause remains unknown.

[Cooperative OpenXR button mapping](openxr-local-buttons.md) accepts up to six distinct primary, trigger or grip inputs before the first sample. Trigger and grip levels press at 0.8 and release below 0.6. Offline Touch and Index traces exercised all eight output choices, including logical stick clicks and shoulders. Reconnecting while held required a fresh neutral sample. Player delivery of custom maps remains unverified.

The [West and Confirm fixture](openxr-west-confirm-jitter.md) compared 17 ordered events per profile on synthetic Touch and Index inputs. Trigger jitter left West held independently. Cancelling the binding cleared both actions, and a held reconnect stayed silent until fresh neutral admission. The test reader rejected early reactivation and cancellation recorded as an ordinary release. Player verification remains open.

A cooperative player can [reserve West for Select and Pause](openxr-local-player.md#split-west-into-select-and-pause). Release before one second sends Select. At or after one second the first accepted sample sends Pause once, even if it is the release. A direction mapping cannot reserve the same button. The tests used synthetic Touch and Index samples.

The [hand pose mapper](openxr-actions.md#independent-hand-pose-checks) received distinct aim and grip poses as the left and right hands moved on alternate ticks. Offline checks covered both handedness modes. Losing right-grip position or left-aim orientation cleared the pair once. Fresh poses with a held button did not restore input until three neutral samples arrived. Public component delivery remains unverified.

A local binding can [set separate Confirm thresholds](openxr-local-player.md#map-a-digital-confirm-action). With a press threshold of 0.625 and a release threshold of 0.375, a held press remains active at 0.375 and releases below it. Pressure must return to 0.02 or less to rearm. Offline checks preserved the analog trigger values. The default thresholds remain 0.8 and 0.6.

A cooperative player can [reserve one modified stick direction](openxr-local-player.md#map-one-modified-stick-direction-to-an-action) before neutral admission. For example, holding West and pushing Move right can produce Confirm. Releasing West clears Confirm immediately. Movement stays suppressed until the stick returns to center. A replacement binding needs its own mapping.

The [binding editor](openxr-binding-resolver.md#edit-bindings-offline) can display, set and remove Touch and Index overrides or reset one hand. Offline checks verified persistence in a fresh process, game isolation and all 24 suggested paths. Apply changes by relaunching with a newly resolved selection.

The [pose feedback example](../sdk/examples/pose-feedback/README.md) tested a trusted extension on .NET 3.5 and .NET 10. With explicit permission for one hand, a matching pose callback can request a pulse. The recorder consumes an accepted request once. Revocation drops pending requests. These tests used synthetic input and a software recorder without an actuator.

The [camera shortcut test](gameplay-input.md#camera-shortcuts) observed gameplay controls independently during four viewpoint changes, four nudges and one recenter. The ApplicationMenu chord suppressed ordinary input through release. Movement resumed after neutral. The [optional right-trigger modifier](gameplay-input.md#opt-in-right-trigger-modifier) reserves trigger pressure on the paired analog profile. It activates at 0.8 and releases below 0.6. The offline checks required fresh neutral input before gameplay resumed. ApplicationMenu remains the default.

A cooperative player can [shift either stick to four directions](openxr-local-player.md#shift-a-stick-to-a-four-way-d-pad). Holding the modifier suppresses its ordinary action and the selected stick. South cannot also serve as Confirm. The [local aim toggle](../diagnostics/UnityLocalGameplay/Validation.md#opt-in-aim-toggle) starts in Game mode and returns there if tracking is lost. Switching back requires neutral input and a fresh press. Both changes have offline coverage.

The [desktop action SDK](../sdk/examples/actions/README.md) passed independent C and C++ client checks and C# checks on .NET Framework 3.5 and .NET 10. The private host delivered synthetic Index input and refused the mismatched Touch profile. Clients read a snapshot during the callback on the frame owner thread. The host rejects mismatched bindings and stale samples and delivers cancellation with neutral controls. Existing pose clients passed their regression suites. The action example does not sample devices or run inside a game.

With the [local bridge](../sdk/local/README.md), a cooperating player can mirror its accepted OpenXR events to an SDK client. The combined example passed offline on both managed runtimes. The selected player can also opt into a [software feedback recorder](openxr-local-player.md#record-cooperative-feedback-in-software). It commits a reply only after acceptance and cancels feedback on ownership loss. Live delivery and actuator behavior remain unverified.

[OpenXR actions](openxr-actions.md) drove a paired analog mapper in a scripted consumer. The [packaged actions test](https://github.com/JakeGreen2145/UGEVR/pull/291) at `4310366` produced eight pixel pairs and drained at tick 10. A trailing ASCII space on the first action record caused the reader to reject it.

The editor and player exited zero, the runner exited 1 and cleanup found no owned processes. The [fresh run at `081df76`](openxr-action-client.md#controlled-result-at-081df76) passed all 18 ordered action records, including neutral cancellation and removal for both scripted recipients. The [opt-in local component](openxr-local-player.md) binds to one recipient.

The [controlled player](openxr-local-player.md#controlled-component-delivery) at `3ba5921` delivered the mapped sample to that component alone. Restart cancelled the binding once and left the next generation unbound. [Action haptics](../diagnostics/HandPulseProbe/README.md) refused missing vibration origins.

**Unity Input System 1.0.2.** All three [editor attempts](../diagnostics/UnityLocalInput/Validation.md#editor-dynamicmethod-compilation-refusal) stopped before a player was built. The latest failed to compile `DynamicMethod`. Preparation now selects .NET 4.x. Four [offline replay tests](../diagnostics/UnityLocalInput/test_verify.py) checked two successive local pairings and one independent peer. They rejected missing or duplicate records, changed identities, an incorrect log digest and a failed exit. A fresh player build must still demonstrate delivery and recovery.

Offline tests covered [switching one player between OpenXR and cached gamepad input](openxr-local-player.md#explicit-local-source-handoff). [Menu capture](openxr-local-player.md#menu-capture) cancels local delivery and blocks new bindings until the last menu closes. The player must bind again and supply three fresh neutral samples. Live handoff and menu capture still need player verification.

The [software feedback host](openxr-local-player.md#consume-feedback-with-a-software-host) consumes the latest accepted reply once and keeps its original 100 ms deadline. The host reports unassigned hands and stops output on menu capture or ownership loss. For devices that share a component, [address each command](openxr-local-player.md#filter-commands-addressed-to-a-source) with its originating source and device ID. Offline tests switched gamepad slots from 42 to 43 and back. A mismatched command left the current offer available. Tests used simulated outputs only.

### Panel interaction

An opt-in host can [navigate the placement editor](recenter-panel.md#navigate-the-placement-editor) with directional input. Moving focus leaves the applied placement unchanged. Submit previews Fixed or Follow, Apply commits the preview, and Back discards it. Offline tests check that holding a direction cannot repeatedly move focus and a pointer press cancels navigation. The host must reserve the controls before gameplay.

The first [panel player check](https://github.com/JakeGreen2145/UGEVR/pull/472) at `3922e87` stopped after staging. The validator passed the Mono dial build method and the staging root to Unity instead of the panel build method and the staged `Project` directory. The editor exited with code 1. No player or replay ran, and cleanup found no remaining processes.

A separate attempt used `BuildPanelNavigation.Build` and the correct staged project. Unity stopped at `PanelNavigationScenario.cs` with `CS1069`. The fixture reads `XRSettings`, but its staged project lacked the required `UnityEngine.VRModule` reference. Both direct processes exited. A Unity compiler server started during the attempt, but the available records could not establish whether it belonged to this build.

The [corrected panel fixture](https://github.com/JakeGreen2145/UGEVR/pull/472) at `ae36c30` staged the missing module. Replay checked 26 pairs of 800 x 600 RGB images on Built-in Mono D3D11. Focus moved independently of the preview. Back and source loss discarded the preview, a held Submit required neutral input, and Apply committed Head Follow in the fixture. Hidden frames matched the background and the renderer released its texture. The player used scripted input and private placement records. That run left gameplay routing and session persistence open.

The [owned panel session](../diagnostics/UnityPanelNavigation/Validation.md) added a cooperative input feed and a private injector session. Replay verified both traces and 30 stereo image pairs, including preview, source loss, Apply and reopening. Losing ownership discarded the preview. Apply saved Head Follow in the session heartbeat and the menu reopened with that choice. The reserved button produced no gameplay edge while an unreserved stick click reached the separate test receiver. Real game input routing and persistence across process restarts remain unverified.

The controlled host can [set panel distance and size](recenter-panel.md) for one opening. Distance ranges from 0.05 to 5 metres. Scale ranges from 0.25 to 4 times the standard width and height. Offline checks compared stereo corners and hit testing while the game HUD camera, viewport and target stayed unchanged. Closing the panel discards the custom values.

A controlled host can [reserve keyboard or stick-click input](recenter-panel.md#opt-in-menu-entry) for the recenter panel or placement editor. Offline checks covered a held button at binding, opening once per press, dismissal and cancellation on loss of context. A new render generation needs a new binding. Long presses and saved open state remain open.

For a [cylindrical capture](ugui-pointer.md#cylindrical-captures), the pointer ray must start inside the cylinder. Switching between flat and curved mapping cancels capture until input returns to neutral. The offline fixture uses the original event camera's pixel rectangle.

A host can send committed text and backspace to one [owned single-line input field](ugui-pointer.md#optional-committed-text). Offline checks covered neutral input, field selection, loss of capture, and ordered-feed gaps that suppress stale text and backspace. The host supplies text without activating a native keyboard. An explicit
replacement requires an exact match against the current value and fresh neutral.

The corrected [synthetic uGUI scene](ugui-pointer.md#corrected-headless-trace-pass) passed 151 handler checks, including both replacement events.

Offline [pointer checks](ugui-pointer.md#contract) verified cancellation when the host replaces a capture. A host can opt into drops within the selected canvas. Changing the target during pointer release suppresses the drop.

[Keyboard and controller navigation](ugui-pointer.md#optional-keyboard-or-controller-navigation) uses explicit links inside one selected canvas. Offline checks covered submit, cancel and loss of focus or tracking. The host must provide neutral input before taking selection again.

[Fixed, head-follow and wrist placement](recenter-panel.md) passed offline tests. A host can [arm the wrist panel](recenter-panel.md#opt-in-wrist-gaze-activation) to open when the head points at it and both pointer buttons are neutral. Looking away cancels a pending press. The managed fixture also checked panel hit locations and HUD camera state as the viewer moved. Head direction serves as a gaze proxy. A host can [preview Fixed or Follow](recenter-panel.md#preview-and-apply-the-default-placement) and apply or cancel the choice for this injector instance.

The [desktop controller](session-controller.md#controlled-panel-placement) shares the fixed and head-follow choices with the panel. It requires a current session and rejects stale or pending commands. Moving panels hide on tracking loss. Recovery requires a successful scene submission after tracking returns and a neutral pointer within 250 ms.

### Movement and contact

The [managed trajectory test](../tests/ManagedBoundary/TrackingMatrixOracleChecks.cs) follows a moving head from standing to seated and back. It checks which coordinates stay fixed when position, height or yaw is recentered separately. Full recenter at each reference change preserved the expected pitch and roll. A live origin change remains unverified.

Headless Unity passed [20 roomscale phases](../diagnostics/UnityRoomscale/Validation.md#controlled-result-at-f2693d6) and [20 contact and opacity observations](../diagnostics/UnityHeadContact/Validation.md#controlled-result-at-1abfc85). Opening a door did not reapply blocked motion. The [local gameplay fixture](../diagnostics/UnityLocalGameplay/Validation.md#completed-headless-gameplay-validation) passed after an earlier editor timeout.

[All 20 turning phases](turning-validation-evidence.md) passed, including blocked pivots and roomscale rebasing. The [D3D11 contact fixture](../diagnostics/UnityHeadContactGraphics/Validation.md) at `dd199f9` passed 16 paired observations and 96 images covering world fade, panel visibility, pointer action and restoration.

### Object authoring

An [opt-in transform scope](phase-owned-transform.md) lets a cooperative host move an approved child for one synchronous simulation callback. The managed fixture checked muzzle and collider-child positions and preserved a scale edit and its change flag. The host still owns physics synchronization. No Unity collision query ran.

A [managed scene replacement](camera-mount.md) invalidated both attachment and camera mount approvals even when their old wrappers remained available. Renewing the attachment did not renew the mount. Both saved revisions stayed intact. Verification in a running player remains open.

A [nearby-object query](object-authoring.md#select-a-nearby-object) checks pivots within a supplied radius and excludes the protected player subtree. Ambiguous matches return no handle. A unique candidate still requires approval. In a [separate Lua example](../sdk/examples/lua-hand/README.md), an approved script requested pose updates for one authored target. The host rechecked the target before committing each update. Both examples used managed stand-ins.

A host can [preview a group detach](visual-attachment.md) for up to 32 explicitly selected targets. Confirmation stops the entire group only if every approval is still current and no owner is busy. Detaching leaves saved rules intact. Each removal requires a separate revision check and preserves personal calibration. These checks used managed stand-ins.

An author can [save separate selectors](object-authoring.md) for an attachment and a camera mount in the same game and build. Each has its own revision. In a fresh managed process, neither target inherited approval. Replacing or removing one target left the other active. Omitting the role preserves the original selector.

The [headless IL2CPP dial player](../diagnostics/UnityIl2CppDial/README.md) at `7aa96da` retained the `Level` property and `Capture()` method. The approved call captured 37 once. Unloading the scene invalidated an unused approval. A replacement with the same selector rejected the old handle and accepted a fresh approval once. Replay verified nine events. This fixture preserves a known type explicitly. It does not establish access to stripped methods or other applications.

The [component lookup example](../sdk/examples/component-lookup/README.md) accepts one explicitly supplied dial. The owner can permit one attempt to set an exact level and invoke `Capture()`. Offline checks rejected ambiguous or destroyed targets, scene replacement and off-thread calls.

The first [Mono dial check](https://github.com/JakeGreen2145/UGEVR/pull/475) at `8b60ed7` failed replay. Staging, the editor and the player exited successfully. Each of the five expected log messages ended with one ASCII space, which the exact reader rejected. Cleanup found no remaining processes. That attempt remains failed.

A fresh headless Mono player at `1a5a319` passed all five replay checks. The reader now accepts the exact marker with or without one trailing ASCII space. Unloading the scene invalidated the unused approval. The replacement rejected the stale handle and captured level 37 once with fresh approval. Staging, build, player and replay all exited successfully.

[Saved renderer visibility](renderer-scope.md#save-eye-color-visibility-for-an-explicit-profile-host) requires fresh approval after reload. The managed fixture preserved unrelated material slots. The [separate-pass player](../diagnostics/UnityRendererVisibility/README.md) at `e17c7ff` used its own controller build and a disposable profile. Replay checked 17 ordered 160 by 120 RGB frames on Built-in Mono D3D11. Only the selected body disappeared from the two eye images. The sibling stayed visible, and the shadow receiver and additional camera matched their baselines even after a color draw threw. Turning the caster off brightened the shadow region without changing the lit control.

Reload without renewed approval restored ordinary visibility. Removing the rule left a deletion record. The private controller, project and store were removed. This result covers draws where the host can schedule eye color separately from shadow and additional work.

The [two-slot player](https://github.com/JakeGreen2145/UGEVR/pull/478) at `fb1fece` exercised a green and cyan body with a sibling sharing the green material. Replay checked 17 frames. Suppressing the body in both eyes preserved the sibling pixels. Both material references survived normal and throwing draws, and shadow and additional-camera images matched their baselines. Inseparable rendering passes remain unverified.

The [profile attachment host](visual-attachment.md#use-a-saved-hmd-rule-with-the-software-pose-feed) starts disabled and invalidates approval when the pose feed changes generation. A disposable store reproduced confirmed headset calibration after simulated relaunch and recenter. The [cooperative rig](../sdk/examples/UnityTrackedRig/README.md) pairs a head callback with two grips supplied by the frame owner. Offline tests on both managed runtimes exercised reset, destruction of one target and replacement.

[Private headless Mono and IL2CPP players](../diagnostics/UnityTrackedRig/README.md) then exercised the same Unity coroutine. The first rig received three callbacks. After deferred destruction of the right target, the remaining targets stayed unchanged. The first scene unloaded before a replacement received two callbacks. Both players rejected stale publication, reset and stop requests. Each unload destroyed the targets in that scene. Independent replay matched all nine events in each run. The IL2CPP run also verified the backend and matched the prelaunch hashes of the executable, UnityPlayer, GameAssembly, metadata and private pose publisher. These fixtures used synthetic poses and three explicitly authored targets. They provide no evidence about stripping in a shipped game.

[Desktop selection and camera edits](../diagnostics/UnityCameraSelection/README.md), [visual offsets](../diagnostics/UnityAttachment/README.md) and [pose callbacks](../diagnostics/UnityPoseHost/README.md) passed controlled players. [Object and bone mounts](camera-mount.md) passed offline composition tests.

A host can [render both eyes with an approved camera](camera-mount.md#render-with-an-approved-camera). The managed fixture switched from a shaken chase pose to first-person views anchored to a bone. Head motion moved both eyes. Changing chase shake alone left them fixed. The original chase pose, including its current shake, returned even after a failed first-eye draw. This has offline coverage.

A [material override](material-scope.md) can require the approved slot count and original material. If either changes, the renderer skips the override and its draw.

[Typed probe anchors](authoring-references.md) passed offline save, unsave and ambiguity checks. Unsaving removes future intent. Restoring a live change requires a separate ownership check.

The [object browser](object-authoring.md#inspect-the-selected-camera) can inspect a selected camera on the Unity thread. It reports active and enabled state, projection mode, render depth and culling mask. The offline fixture rejects stale or ambiguous selections without returning partial data. The [Transform inspector](object-authoring.md#inspect-a-transform-or-socket) reports local and world poses. Managed checks compared both with independent values as the parent moved and rotated.

With explicit approval, the browser [exports up to 64 field declarations](object-authoring.md#export-the-selected-components-field-declarations) from a selected component. It returns public instance field names and types without reading values or invoking getters.

A Mono host can also [trace clicks on one approved uGUI button](object-authoring.md#trace-clicks-on-one-selected-ugui-button). The trace stores up to 128 timestamps and counts dropped events. A click alone cannot tell you whether the cause was a pointer, a submit action or a direct invocation.

An author can [change camera render order](authoring-operations.md) from an inspected depth. The host checks the selection and value again before writing. If the game changes the value afterward, the host refuses restoration.

An author can explicitly approve a [camera view reset](authoring-operations.md). The host rechecks the selected camera at execution. Reset discards the custom view matrix without editing the transform or projection. Offline checks covered ambiguity, destroyed targets and recycled object IDs. [Visual reattachment](visual-attachment.md) now requires explicit confirmation after the scene or target changes.

This opt-in behavior has offline coverage. [Renderer and shadow overrides](renderer-scope.md) apply to one selected mesh during a draw. Offline tests with a Unity stand-in verified restoration after failure and protection against conflicting edits. Independent shadow overrides still need player verification. The [material scope](material-scope.md) rechecks each renderer after assigning up to 16 approved slots. In offline tests, a hierarchy change that made the selection ambiguous skipped the draw and restored the borrowed slots. An author can also [reset one session offset](visual-attachment.md#reset-one-live-session-adjustment) after preview and confirmation.

Offline checks verified restoration, stale preview refusal and preservation of saved calibration. The [stored-rule fixture](../diagnostics/UnityAttachment/README.md) passed offline controller checks. At `7802262` the player exited normally, but replay rejected trailing spaces on four markers.

The original attempt remains failed. The merged [#324 reader](https://github.com/JakeGreen2145/UGEVR/pull/324) at `849a390` replayed the retained D3D11 evidence offline. Six RGB byte comparisons and the original diagnostic image hashes matched, stored revisions and ordered markers verified, and all 18 evidence files remained unchanged.

The [reset fixture](https://github.com/JakeGreen2145/UGEVR/pull/366) at `4a67075` passed a fresh scripted D3D11 player run. All 11 images matched. A stale preview was refused, the confirmed reset used saved calibration, and both normal and throwing draws restored the external pose. Saved records were unchanged.

### Desktop output

[OpenVR eye controls](session-controller.md#eye-projection-and-near-clipping) report per-eye frusta and support a restart-only near clip limit. The profile CLI passed offline tests. A separate [CPU WARP check](openxr-d3d11-depth.md) clipped a sloping quad at 0.25 metres. It compared the visible color and D24 samples with independent ray intersections for both depth directions and verified restoration after a right-eye failure. The fixture applies the profile directly. Standalone OpenXR still takes its clips from the camera.

[Spectator output](spectator.md) integrated. Earlier player verified 12 readbacks. [Timing studies](simulator-feedback.md#end-of-frame-pose-wait) cover selected configurations.

The controller can preview a [shadow distance cap](session-controller.md#preview-a-scene-shadow-distance-cap) at the declared tracking scale. Its [visibility preview](session-controller.md#preview-scene-visibility-settings) separates per-eye frustum selection from occlusion culling. Both previews are read-only.

A [managed visibility test](injector-session-protocol.md) moved a simulated occluder across ten instances over 35 stereo pairs. With a one-frame-old visibility mask, the default settings missed 144 visible instances. Using the eye culling matrix reduced misses to 12. Disabling occlusion as well reduced misses to zero while increasing submissions from 272 to 420. These counts measure simulated draw work. GPU time remains unmeasured.

Run `UGEVR eye-clip-controls` to [preview the effective near and far limits](session-controller.md#preview-the-near-and-far-planes-together) in game units at the declared tracking scale. The preview rejects a collapsed range. Its precision estimate does not measure image quality.

`UGEVR eye-history-controls` [previews a history reset](session-controller.md#preview-a-private-hdrp-history-reset) for a private eye under Unity 2019.4.31f1, OpenVR and HDRP 7 with temporal anti-aliasing. With reset enabled, moving from frame 120 to 122 requests a reset. Moving from 120 to 121 keeps history. The command does not inspect a running player or change pose prediction.

An optional [far plane limit](session-controller.md#shorten-the-scene-far-plane) shortens the Built-in OpenVR scene range at the current tracking scale. Offline checks covered the asymmetric projection and restoration. Enabling the limit can hide distant geometry. Visual quality and performance still need game evidence.

The [alternating-eye comparison](../diagnostics/UnityAlternatingEyes/README.md) stopped at the sequential baseline on `70c6a97`. Unity reported no supported shader passes and the first geometry check failed. The [D3D11 follow-up](../diagnostics/UnityAlternatingEyes/Result-e8f5f08.md) passed at `e8f5f08`.

Replay confirmed two sequential and 13 alternating presentations.
