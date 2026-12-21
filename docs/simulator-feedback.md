# Simulator feedback

> **Historical SteamVR evidence.** The [driver audit](driver-isolation-audit.md) found both unityvrtest and SlimeVR in all five named diagnostic sessions, ten gameplay runs and three example stack sessions. These historical results do not establish driver isolation. See [current simulator admission requirements](software-status.md#headset-coverage).

Use the cheapest check that exercises the change. A passed smoke test covers its route only. Physical evidence is deferred under [#30](https://github.com/JakeGreen2145/UGEVR/issues/30). Software milestones proceed independently.

## Five simulated headset profiles

The [November 2026 Steam hardware survey](https://store.steampowered.com/hwsurvey/) sets the order for [profile manifest v1](../diagnostics/test-hmd-driver/profiles.json). Each entry cites the panel size and a selected refresh mode. The driver uses the panel dimensions for the viewport and recommendation. SteamVR scales the actual render target.

| Simulated profile | Per-eye viewport | Observed render target | Observed Hz | Synthetic IPD |
| --- | --- | --- | ---: | ---: |
| Meta Quest 3 | 2064x2208 | 2528x2704 | 90 | 64 mm |
| Oculus Quest 2 | 1832x1920 | 2244x2352 | 72 | 63 mm |
| Meta Quest 3S | 1832x1920 | 2244x2352 | 90 | 68 mm |
| Valve Index HMD | 1440x1600 | 1764x1960 | 119.99999 | 64 mm |
| Valve Steam Frame | 2160x2160 | 2644x2644 | 90 | 66 mm |

All use raw tangents (-1, 1, -1, 1), identity lens distortion and horizontal offsets of half the selected IPD. The Index case adds five degrees of outward yaw per eye. These synthetic stress cases leave vendor optics, lens profiles and user calibration unknown. Both roles use the [diagnostic controls](../diagnostics/test-hmd-driver/driver/resources/input/unityvrtest_profile.json) and [legacy binding](../diagnostics/test-hmd-driver/driver/resources/input/legacy.json). Controller type and role availability are observed. Vendor actions, physical tracking, transport, game input and latency are outside this readback.

Run the full matrix for major milestones. For an incremental edit replay the fixture and use `-Profile index` or the affected profile for a live readback. Launch in a dedicated process from the repository root.

```powershell
python -B -m unittest discover -s tests -p test_hmd_profiles.py
& ./diagnostics/test-hmd-driver/build.ps1
dotnet build diagnostics/VRProbe -c Release
powershell.exe -NoProfile -File scripts/Test-HeadsetProfiles.ps1
```

The runner takes the smoke mutex and starts one isolated runtime at a time. Each simulated model embeds a SHA-256 digest of the manifest and binding files. Each session checks the same driver and probe hashes before launch and after shutdown. Inspect `probe.json` and `receipt.json` under the printed isolated directory. A failed startup, mismatch or shutdown stops the batch. Leave the profile unspecified in the original isolated setup script to preserve the 1024x1024 fixture.

On 2026-12-18 all five runtime readbacks and graceful stops passed in 74.176 s summed across sessions using driver SHA-256 `EA01C7A4E3937D1059FB370B855DAB0F5DE37D4405F4B8BF53C540136CE191EB`. An earlier exact comparison rejected 119.99999 Hz. The verifier allows less than 0.001 Hz rounding error. [Observed fields](../tests/fixtures/headset-profiles-v1.json) support offline replay. Regenerate them only from reviewed runtime observations when changing the manifest or bindings.

### Named headset gameplay

Add `-HmdProfile index` to the standard Firewatch or Outer Wilds smoke command. The
game uses the existing observed Quest 2 compatibility layout for both
diagnostic hands on every simulated headset. The worker checks the two
model strings, joystick and two trigger axes, headset geometry and manifest
fingerprint before scripted input. This layout differs from the standalone
readback above. It makes no claim about vendor bindings.

The same clean Firewatch distribution from 795ad9e was used for the original
square fixture and the simulated Index on 2026-12-18. Package manifest
SHA-256 was `ab6c22b9ccd59e02b4290fdeaac8b318e60c3fd93b6bc2ff0f58cabf96f7c105`.
The first Index attempt stopped before confirmation. Both 2205x2450 images
on the 3840x1440 desktop showed Continue highlighted. The reviewed masks
reject swapped eyes and a one-pixel horizontal shift. Unreviewed layouts
stop before confirmation.

`smoke-bdd58940e6d646c8805b8fe811122600` passed five submitted checkpoints,
turned 9.19 degrees, walked 0.962 units and released input. All three save
hashes, deployment restoration, shutdown and copy removal passed. Live time
was 184.622 s and postflight replay took 3.573 s. The 12 ms budget matched
766/1856 waits through walk, costing 20619.231 ms total. Four of five poses
were requested that tick. This is a gameplay result with a measured wait
cost, without a frame-rate or latency guarantee.

**Firewatch Quest 2 passed on 2026-12-18.** Both 2805x2940 eyes showed
Continue selected on the 3840x1440 desktop. The initial gameplay report
`smoke-de0065b0d1f147b09150e46c2e938c29` rejected a second selection of
ActualCamera during the handoff. Retained timeline events 22 through 26
showed the same camera ID, an interruption at 1350 submissions, rendering
at 1351 and fresh input admission at 1416 after 2.218 s. Replay passed
after checking that sequence, but the original failed report stays excluded.

`smoke-f776e9b60d21423fa59013ae5babeead` passed live in 215.927 s and
replayed in 6.979 s. Five stereo checkpoints, 9.29 degrees of turn, 0.951
units of travel, four neutral readbacks, three save hashes and cleanup
passed. The 12 ms wait matched 714/1917 callbacks at a cost of 20628.616 ms
through walk. Four checkpoints used same-tick poses. The verified manifest,
game components, settings and standard route match the Index run.

#### Firewatch five-profile software matrix, 2026-12-18

All five live reports passed on the same 795ad9e package, profile settings
and standard route. Combined replay verified 25 submitted checkpoints,
the reviewed title selection, handoff, movement, neutral input and cleanup.
It took 31.626 s summed across the five postflight checks versus 1033.630 s
for the five passing live runs. These totals exclude title calibration and
failed attempts. Replay reuses the recorded input and save evidence.

| Profile | Live seconds | Turn (degrees) | Walk (units) | Same-tick poses | Wait hits / attempts | Save checks |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| Quest 3 | 210.439 | 9.52 | 0.934 | 4/5 | 666/2029 | Isolated |
| Quest 2 | 215.927 | 9.29 | 0.951 | 4/5 | 714/1917 | Historical hashes |
| Quest 3S | 208.655 | 9.34 | 0.957 | 4/5 | 578/2008 | Isolated |
| Index | 184.622 | 9.19 | 0.962 | 4/5 | 766/1856 | Historical hashes |
| Frame | 213.987 | 9.45 | 0.972 | 3/5 | 712/2126 | Isolated |

The Quest 3, Quest 3S and Frame runs also passed independent checks of
the restored directory identity, complete original inventory, disposable
directory identity and retained save contents. Index and Quest 2 predate
the isolation journal. The matrix reports this distinction per profile.
The 12 ms wait incurred 20.62 to 24.08 seconds cumulatively per run through
the last checkpoint. This establishes neither sustained performance nor
physical latency. All five use the diagnostic controller layout.

```powershell
python -B -m diagnostics.replay_smoke smoke-8725554afc1544088efb2d4b3b46f714 dist/UGEVR-profile38-795ad9e `
  --matrix smoke-f776e9b60d21423fa59013ae5babeead smoke-fe94a20b608b42a1992678687667e4f3 `
  smoke-bdd58940e6d646c8805b8fe811122600 smoke-fe907d02806541d884356ee4094daa13
```

#### Outer Wilds Index failed at shutdown on 2026-12-18

The first attempt
stopped before confirming an unreviewed title. Both 1103x1225 images at
1280x720 showed New Expedition. The updated guard checks both arrows and
letter groups. The subsequent run `smoke-6258c8401bec4bb7b0c25a4cd0eb697c`
used the same 795ad9e package and 0.625 render scale. Five checkpoints,
two input admissions, input release and a 9-pixel disparity change on the
939-pixel reference grid passed. The route took 284.610 s with all six
save hashes, deployment restoration, runtime shutdown and copy removal
verified.

The original automated verdict was a false positive. In the retained player
log the cloud guard was removed at line 584. Unity then cleared references
and logged a NullReferenceException in QuantumMoon.OnDisable at lines
600-602. A control without UGEVR or SteamVR (`ow-control96c`) recorded
the same exception, getter, callback and assembly ID at lines 437-439.
That control used BepInEx and a synthetic keyboard helper to enter the world.
The earlier smoke audit only rejected unhandled exception headers. It now
checks Unity exception lines through shutdown and records bounded cloud
guard markers. Named Outer Wilds replay requires this evidence. The original
report remains intact and does not qualify for the matrix. No change to
the runtime guard or its ownership lifetime was made in this check.

#### Outer Wilds ordered shutdown, separate package

Build `d0e1882` adds a second opt-in to the assembly-specific guard.
See [session compatibility](session-controller.md#test-game-presets).
The new Outer Wilds series uses package manifest SHA-256
`b4294f12f3aba13e8ea49fb3d5f6f77ede83d2ee64df4a6dfac7f37b87e761d1`.
It does not inherit results from the earlier package.

Index run `smoke-6dd209aa3fde40bab8913a477343fe1d` passed in 291.608 s
and replayed in 2.022 s. The player observed the original disable callback
at line 580, removed the guard at 584 and cleared references at 597.
There were no Unity exceptions. The five captures matched the session
and timeline. Stick extension changed disparity by 8.5 reference pixels.
Input release, deployment restoration, isolated save recovery and all
six save files passed. This is an assisted result on one specific build.

All four other simulated profiles first stopped before confirmation at
the unreviewed title guard. At 1280 x 720 desktop resolution, both eyes
showed New Expedition selected between the two arrows. These retained
title pairs passed offline placement checks and rejected swapped eyes
and horizontal or vertical shifts. They are preflight evidence only.

| Profile | Eye pixels | Title run |
| --- | --- | --- |
| Quest 2 | 1403 x 1470 | `smoke-7011b093c11f4715ae9de691ca669405` |
| Quest 3S | 1403 x 1470 | `smoke-6925ac1d6c1e422e9fa583a2e57a755f` |
| Quest 3 | 1580 x 1690 | `smoke-dbb8578db1584064bfd4074e5cc99e38` |
| Frame | 1653 x 1653 | `smoke-8cf3aa1a54874ddba2d2e9fc3b340f3a` |

Keep separate per-eye outlines keyed by profile, eye size and desktop
even where sizes coincide. Named Outer Wilds gameplay also requires
version 1 capture correlation with the session receipt and timeline.

The five standard simulated gameplay routes passed on this one package.
The profile manifest fingerprint was
`2655494e35db89a05052f01ed0c4c4da4e4b0a978bc40cd228d139ffeeb56137`.
Each run had five correlated stereo checkpoints, two input admissions,
verified release, ordered shutdown without exceptions and six restored
save hashes. A separate inventory check matched each original directory
and its retained disposable copy to the isolation record.

| Simulated profile | Gameplay run | Total seconds | Stick disparity change (reference px) |
| --- | --- | ---: | ---: |
| Index | `smoke-6dd209aa3fde40bab8913a477343fe1d` | 291.608 | 8.5 |
| Quest 2 | `smoke-5b5fef0bfe8c45b4855db5db0d991e10` | 293.265 | 5.5 |
| Quest 3S | `smoke-708333f3c60b48ce8d3d3bcf2fd6f76a` | 290.902 | 5.0 |
| Quest 3 | `smoke-973b46cfd4874e7f8e90237d265040dd` | 295.387 | 7.0 |
| Frame | `smoke-d30adf9330df4e21b9a46d09ad7f1a4c` | 291.079 | 5.0 |

The five live runs took 1,462.241 s including staging and cleanup.
Combined postflight replay took 12.159 s on the retained evidence.
Replay checks recorded behavior. It cannot establish current runtime
performance, physical comfort or vendor compatibility.

For a complete game matrix use
`python -m diagnostics.replay_smoke RUN1 PACKAGE --matrix RUN2 RUN3 RUN4 RUN5`.
Supply one passing standard run per profile. The verifier reconstructs each
route hash from the launch receipt and the selected profile, rejects any
optional switch and compares the common Unity version, runtime, requested
graphics API, game components, settings, package and headset manifest.
Each route must also pass its own postflight replay. A standalone runtime
readback cannot fill a missing game route.

## Incremental edits

For command parsing, delivery and status locking, run `dotnet run --project tests/ManagedBoundary -c Release -- --session-checks`. Use the in-process atomic writer for parser fixtures, including invalid and stale inputs. Keep two external producer launches for enable/recenter and disable delivery. Windows status contention uses two additional real lock holders. The 34 parser-only child launches removed in `92a5713` and `62053a1` checked process exit in addition to the parser outcome. The two changes reduced median session time from 3.606 s to 1.282 s and then from 1.196 s to 0.643 s in separate three-run measurements.

### Reporting managed checks

Report the behavior exercised, any failure and elapsed time. Assertion totals are diagnostic. They include grouped invariants and do not count independent scenarios. Use `--taa-history` for temporal history ownership and `--camera-lifetime` for continuous camera submission and input binding. After a Release build, use `dotnet run --no-build --project tests/ManagedBoundary -c Release -- --taa-history` to isolate execution time. Rebuild after source edits.

Keep independent fault cases and lifecycle transitions separate. For an ordered invariant use `Series.Check` or `Series.Verify` with an exclusive upper bound. The first failing sample stops the series and identifies its index. A pose compares all twelve matrix entries at the original tolerance and reports the first bad coordinate. The TAA wrap check renders all six remaining pairs in order and checks both eyes on each frame. Each injected fault still starts with a fresh history. Preserve intermediate observations when grouping checks so a transient failure cannot disappear behind a correct final state.

### Recorded regressions

Restore once with `dotnet restore tests/ManagedBoundary`. Then run

```powershell
python diagnostics/replay_failures.py
```

This compiles linked production eye refinement and replays the captured binary32 parent chains for Outer Wilds frames 7078, 6391, 6279 and 6332. It checks original positions and correction outcomes. Frame 7078 also uses two perturbed starting points. No Unity process, GPU, SteamVR or saved game is required. For the recorded negative timing control, append `--matrix129b-timing evidence/matrix129/ow-matrix129b/timing-platform.json`. A passing replay requires the original timing rejection to recur. It never changes the result of that window.

For changes to OpenVR conversion, recentering and stereo composition, run the recorded tracking sweep with the local Matrix129 evidence directory.

```powershell
python diagnostics/replay_tracking.py evidence/matrix129
```

This requires the original session receipts and capture JSON files plus each sweep's frame pointers, capture JSON and runtime probes. It uses no game files, raw bitmaps or running headset. The reader binds all nine sweeps to their original sessions, checks the requested poses and verifies the simulated renderer identity. The managed test executable converts each OpenVR head and eye matrix, recenters on the recorded reset pose and composes both eyes using the recorded camera anchor. The checker compares those results to Unity's transforms and pre-render views and also runs the independent matrix calculation.

The six recorded launches cover Firewatch at 1.25 and Outer Wilds at 0.875 game units per meter, with retained game tilt and camera slot 2. Each sweep covers three translations, yaw, pitch, roll and reset. Three warm runs took 1.844, 1.862 and 1.898 seconds. All 63 pairs passed with maximum position error 0.0132 mm on any axis across transforms and views. Swapping eyes, shifting head X by 1 mm or changing the left view translation by 0.001 game units failed at each of three checkpoints. These are replay results from simulated poses. They establish neither live delivery nor physical headset accuracy.

Use `dotnet run --project tests/ManagedBoundary -c Release` for wider managed changes. The full suite includes the Outer Wilds refinement replay and the six explicit input and scene policies. The controller and injector share the preset identity. Only the injector uses `GameCompatibility` to resolve scene selectors, input backend and eligibility for the optional cloud guard. Scenario navigation belongs to diagnostics.

For overlay inventory, pair preparation and restoration edits, append `-- --overlay-pair` to the managed command. It measures allocations on the calling thread after warming the snapshot buffer. The fixture models the storage returned by Unity queries. It does not measure native Unity work or headset cadence.

## Standalone Built-in camera stack

Use this route after changes to `CameraViewport`, `CameraState` or `ViewmodelPass`. It requires Windows, D3D11 and an activated Unity 2019.4.31f1 editor with Windows Mono build support. Set `UGEVR_GAME_MANAGED` to the reference game's Managed directory.

```powershell
dotnet build src/UnityVRInjector.csproj -c Release -t:Rebuild
if ($LASTEXITCODE -ne 0) { throw 'Injector build failed' }
./scripts/Test-UnityCameraStack.ps1
```

Use `-Editor` for a different installation path or `-Injector` to check a specific DLL. The script builds a disposable project and player under `build` and retains logs and a compact result under `evidence/unity-stack-*`. Editor and player timeouts are 240 s and 60 s. It requires neither SteamVR nor game saves.

The player loads the injector DLL by reflection and supplies raw OpenVR transforms and tangents to production optics, tracking composition and camera projection. It uses the viewport selector, camera restoration scope and viewmodel pass. It first changes the child's depth clear to a color clear during pre-render and requires rejection and restoration. For each of six Update ticks it renders a moving red scene quad and a nearer green viewmodel quad to two independent 256 × 256 eye targets. The measured manual pre-render sequence must be scene, child, scene, child. Both images are read after the second draw. The unrelated blue layer must be absent. A same-name offscreen camera must retain its target, mask and desktop rectangle.

The first three pairs use parallel eyes. Each quad must cover 256 pixels with horizontal center error at most 0.51 pixels. The remaining three use five degrees of outward cant per eye, asymmetric horizontal and vertical tangents, a translated head and 0.875 game units per metre. An extra control draw requires the fixed desktop culling matrix to hide the left edge marker while retaining the scene quad. Each measured eye then uses the production culling correction. The desktop matrix must return after each pair. An independent calculation projects the quad corners onto the D3D11 subpixel grid and compares the expected color class of every pixel, including the yellow left-only and magenta right-only markers.

Run `unity-stack-1780449415fe4cf1b9cfe554d5008eee` passed on Unity 2019.4.31f1 D3D11 with the Outer Wilds reference DLL (SHA-256 `60fe4f636250320153b519249070cd2d8271158a5b9cd30c8f706f0e216bdab7`). The player took 2.833 s after an 18.605 s build. The parallel-eye maximum horizontal error was 0.1921 pixels rounded up. All 393,216 canted pixel classifications matched. This verifies controlled rendering with simulated calibration. Plugin startup, automatic frame scheduling, real tracking, native submission and physical presentation remain outside the probe.

Run `unity-stack-17bfc9f31d344cb08b35e83782d64927` passed on Unity 2019.4.31f1 D3D11 with the Outer Wilds reference build of `2c12083` (DLL SHA-256 `8b1f55a4a1bcf274d228a6a4aa90742efbd0995ae315479e133516f521265681`). Build time was 18.389 s and player time was 2.724 s. Maximum horizontal error was 0.1921 pixels rounded up. This exercises real camera draws with fixture-supplied matrices. It bypasses plugin startup, the injector's frame loop, tracking and native submission. It cannot establish shipped-game compatibility or headset acceptance.

### Packaged stack with the simulated headset

Use this mode to check controller deployment, plugin startup, automatic stereo scheduling, disable and restart, and native submission together. It requires the isolated simulator, the Release VRProbe build, external raw bitmap storage on X: and a clean [development package](development-distribution.md). Close SteamVR before starting. The script uses an isolated child process and the same exclusive lock as the shipped-game scenarios. Supply the extracted package directory.

```powershell
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -Package dist/UGEVR-stack42-35c4d30
python -B -m diagnostics.injected_stack --replay unity-stack-c6c225d96c7041678fba1743b2ad7c97
```

The injected player moves the scene quad in Update and records camera callbacks. It leaves rendering to the plugin. Three captures must show the scene/child order twice per sampled update, restored desktop state and moving geometry. Both eyes must match the submitted compositor bitmaps and the independent pose audit. The scene and child horizontal centers must be within one pixel of their expected positions under the observed view and simulator frustum. The third pair must come from generation 3 after acknowledged disable and re-enable in the same process. The player log must confirm native reference drains at disable and stop. This does not establish GPU idle.

Run `unity-stack-c6c225d96c7041678fba1743b2ad7c97` used the clean Firewatch-reference package at `35c4d30` (archive SHA-256 `cce92b7a2a5da4bb7a71de61051667915e4a120c414156a77bf5c61ed44a28a1`). It submitted 793 pairs and sampled 184, 356 and 632. The three positions differed and the largest horizontal error was 0.321 pixels rounded up. Controller restoration and isolated shutdown passed. Total time was 97.504 s including 24.561 s building the player. The recorded frame audit took 0.47 s locally. Replay requires retained raw bitmaps and does not launch the player or repeat cleanup. A run without confirmed deployment restoration preserves its staged project for inspection. This controlled scene establishes neither shipped-game stack compatibility nor physical headset acceptance.

### Universal Render Pipeline base camera

Pass `-Universal` to `scripts/Test-UnityCameraStack.ps1` to build a Unity 2019.4.31f1 D3D11 player with URP 7.7.1 and a forward renderer. The scene and moving geometry share one base camera. The probe leaves the other display layers and offscreen camera separate. The two modes use the same prerequisites as their Built-in counterparts.

```powershell
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -Universal
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -Universal -Package dist/UGEVR-urp42-7ac78bc
```

The first renderer build lacked the shader and post-processing references required by the forward renderer. The builder now reloads package resources before saving the asset. Standalone run `unity-stack-5a0f745b55474b38a2071491b7e3457f` rejected a projection override during a begin-camera callback and restored the desktop camera. Six simulation ticks then produced six stereo pairs with one begin/end sequence per eye. The three parallel pairs had a maximum horizontal error of 0.1921 pixels rounded up. All 393,216 canted pixel classifications matched, including the edge markers. Build time was 75.788 s and player time was 3.431 s. The Built-in fixed-culling negative control is skipped on URP.

Packaged run `unity-stack-815aa16f42a84a01a25bd7e00ca632e7` used clean revision `7ac78bc` (archive SHA-256 `647f0a4073fc9a05bfeb5cca3dc52a4c9badf2d984a9ed01bec5d2c7f3a0424b`). The controller disabled and restarted rendering in the same player. Three captured pairs across generations 1, 1 and 3 showed three moving positions with a maximum horizontal error below 0.437 pixels. Both native reference drains passed. Deployment was restored and the isolated simulator stopped. The run took 150.774 s including a 75.093 s build. Replaying the recorded frames took 0.62 s. This covers a single URP base camera. URP overlays, post-processing, HDRP and physical headset presentation remain unverified.

### Universal Render Pipeline viewmodel

Use `-UniversalOverlay` in place of `-Universal` to put the green near-field object on a separate depth-clearing overlay. The base camera excludes that layer. The probe requires base begin/end followed by overlay begin/end, once per eye, and checks that the unrelated blue minimap stays out of the eye images.

```powershell
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -UniversalOverlay
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -UniversalOverlay -Package dist/UGEVR-overlay42-4dfdcc9
```

Run `unity-stack-e7c00936fa684254801c596601abda9f` found zero Built-in pre-render callbacks on the URP overlay. The culling check now takes its single observation from the overlay's SRP begin event. Standalone run `unity-stack-1e947ea8707a4e48aa9655e24761096e` rejected an overlay projection override and restored both cameras. Six ticks produced six pairs. The parallel centroids were within 0.193 pixels and all 393,216 canted pixel classifications matched. Build time was 79.495 s and player time was 3.721 s. The Built-in fixed-culling control remains specific to that renderer.

Packaged run `unity-stack-30d5c2d05dda40d2ad67a878eb595ba9` used clean revision `4dfdcc9` (archive SHA-256 `c53cfa16935a44a909e86ce2627959901f32bd5cd0739a6564a7b9dc7be62cfb`). Three moving pairs across generations 1, 1 and 3 passed the image audit with a maximum horizontal error under 0.490 pixels. Both native reference drains, deployment restoration and isolated runtime shutdown passed. Total time was 151.605 s including the 76.376 s build. Recorded frame replay took 0.523 s. This verifies a controlled single aligned overlay without post-processing. Shipped games and physical presentation require separate evidence.

### High Definition Render Pipeline eye cameras

```powershell
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -HighDefinition
powershell.exe -NoProfile -File scripts/Test-UnityCameraStack.ps1 -HighDefinition -Package dist/UGEVR-hdrp42-9cb8073
```

The disposable player uses Unity 2019.4.31f1, Windows Mono, D3D11, linear color and HDRP 7.7.1. Allow up to 600 seconds for the editor build. Run `unity-stack-723ba1aac84c48d39126493a5fb514a2` with the default volume failed the layer test with 3,189 red, 3,397 green and 642 blue pixels. The probe now disables post-processing and exposure in its own pipeline asset. The injector leaves the game's asset untouched. Pixel thresholds are unchanged.

Standalone run `unity-stack-426bf124215d42efbf5fe82aeee453c2` rejected a projection change during the begin callback and recovered. The probe observed two distinct disabled cameras with separate stable HDCamera objects across six simulation ticks and six pairs. Eye targets detached after each draw. The parallel centroids were within 0.193 pixels and all 393,216 canted pixel classifications matched. Build time was 211.066 s and player time was 4.326 s. Unity logged stripped-pass warnings for HDRP/Lit and HDRP/Unlit at startup. The image oracle covers the rendered marker colors and geometry only. Lit materials, temporal effects, custom camera scripts, shipped HDRP titles and physical presentation still need separate evidence.

Packaged run `unity-stack-683fad1aa11f439faadb1129cbee3628` used clean revision `0f86767` (archive SHA-256 `adfc6627197f4ea1fa86c17993868e7f30fc04957f88d952f5748250c696e8e9`). Three moving stereo captures across generations 1, 1 and 3 had a maximum horizontal error below 0.389 pixels. The sampled left/right camera IDs stayed distinct and stable before disable and both changed after restart. Both native reference drains, deployment restoration and isolated shutdown passed. Total time was 291.431 s including a 214.359 s build. Recorded frame replay took 0.633 s.

#### HDRP temporal anti-aliasing

The standalone `-HighDefinition` route now runs the six geometry pairs first, then switches the source camera to temporal anti-aliasing for 16 additional parallel pairs. It enables post-processing, anti-aliasing and motion vectors on the controlled camera while leaving exposure, bloom and tonemapping off. The packaged route enables TAA at startup and uses the simulator?s canted eyes.

Run `unity-stack-7b2ca70967ce45239b7ba82625b056b2` passed 22 pairs in 22 ticks. The probe verified replacement of both HDCamera objects at the mode switch, two complete eight-sample Halton jitter cycles in each eye and four distinct alternating history textures. The red marker advanced two pixels per tick alongside a fixed green marker. The test requires the inner 12?12 pixels of each marker to remain visible, rejects channel values above 128 outside its 20?20 region and rejects blue contamination. Maximum horizontal centroid error was 1.126 pixels rounded up against a 1.5-pixel limit. The separate geometry test retained its 0.51-pixel limit and exact canted classifications.

Build time was 231.791 s and player time was 4.604 s. Built-in regression `unity-stack-f48d16d5683b4b82be85c52b49208fb4` passed six pairs and the fixed-culling control in 2.834 s after build. The packaged route requires a full jitter cycle on each side of a controller restart. For every logged pair the player checks both Halton offsets and all four alternating history textures. Replay verifies the sequence numbers, camera IDs, read/write texture IDs and their replacement on restart. For each of the six captured images it projects the two markers through the recorded eye view. The check requires the marker core inside a two-pixel border and rejects channel values above 128 beyond a two-pixel outer margin. The horizontal center check retains its one-pixel limit at the original threshold of 200.

Packaged run `unity-stack-3385a7c8f20e4da0871ba1a7c9757fb2` on `d79022e` failed the horizontal test. The moving marker trailed by up to 1.437 pixels rounded up. The static marker stayed within 0.321 pixels. The player logged one eye pair every two Unity frames. History rotation passed, deployment was restored and the simulator stopped. The follow-up fixture explicitly selects `EarlyPose` to request poses sooner. The injector sets the depth and motion flags on its own TAA cameras before rendering. The one-pixel limit stays unchanged.

Run `unity-stack-9bb62ca33d2645398866b6960c47e06f` on `5f544c4` used `EarlyPose` and still failed the marker check at 1.327 pixels rounded up. The two generations contained 699 two-tick gaps and 34 continuous transitions. All 46 sampled eye motion vectors matched the previous Unity tick within 0.00000118 normalized units. Both earlier runs restored deployment and shut the simulator down. The current packaged fixture explicitly enables `ResetHdrpHistoryOnFrameGap`. Replay checks the observed HDRP reset flags against the actual Unity frame numbers, including uninterrupted transitions.

The probe samples HDRP?s shared motion buffer at both marker centers before the next camera replaces it. It compares signed horizontal and vertical values against the projected movement from the preceding Unity tick and zero for the stationary marker. The packaged route samples pair 8 and every 32 pairs thereafter in each generation. Error must stay below 0.0001 in normalized image coordinates. These checks do not quantify faint trails below threshold or cover lit materials or physical presentation.

Run `unity-stack-39c102e432be44aaa5f160614f6d09d8` on clean `27516f8` passed the original image limit with a maximum error of 0.491 pixels rounded up. The controller restart separated 365 and 401 logged pairs. All 50 sampled eyes stayed within 0.00001471 normalized units of the expected motion. Of 764 transitions within generations, 732 required a reset and 32 retained history. This is a positioning remedy with limited temporal accumulation at this cadence. Exposure, motion blur and lit material quality remain unqualified. The two native reference drains, deployment restoration and isolated shutdown passed. Total time was 287.291 s including a 210.971 s build. Recorded replay took 0.700 s. Archive SHA-256 was `efaa4d2e0130975caeff419efd1cb9b100fe5b4ca96dc3e11fb2d704b8e779a2`.

#### End-of-frame pose wait

The packaged HDRP probe selects `PoseCompletionWaitMs = 12` in addition to early pose and frame-gap resets. Other profiles keep their current defaults. The following comparison uses one run per setting. Both runs used the same controlled HDRP scene and simulator. The 12 ms run was `unity-stack-f6dda503113f4890b83be5ce92e6bb4f` on clean `9cb8073` (archive SHA-256 `40f5dbbcb718b4def542f0347f81a877f950f7fa86e4d6fcedb790d20a4e8d48`).

| Observation | Asynchronous baseline | 12 ms budget |
| --- | ---: | ---: |
| Submitted pair delta / active seconds | 764 / 6.955129 | 831 / 6.217543 |
| Submitted pairs per active second | 109.847 | 133.654 |
| Continuous history transitions | 32 / 764 | 833 / 833 |
| Longest uninterrupted sequence in pairs | 2 | 476 |
| Gap resets | 732 | 0 |
| Maximum horizontal marker error, rounded up | 0.491 px | 0.817 px |
| Added game-thread wait through last capture | Disabled | 1,356.739 ms over 596 waits |

Replay sums the submitted counter changes and stopwatch durations between the first rendering event and the next runtime-ready event for each active generation. It excludes startup and the disable pause. The 12 ms run logged 835 rendered pairs and a final counter of 834 submissions. One render at disable lacked a corresponding submission count. The rate uses the observed counter deltas, excluding submissions already counted at the start of each window.

Through capture 627 all 596 waits returned a matching callback, averaging 2.276 ms including dispatch. All three captures used a pose requested that Unity tick. Unity tick spans across both rendering sequences fell from 1,496 to 833 intervals, or approximately 215 to 134 per active second using the same timeline windows. These spans have slightly different endpoints from the submission counters. The added wait reduced Unity tick throughput even as more stereo pairs were submitted per second. The simulator does not establish headset latency or a general performance gain.

All 52 sampled eye motion checks passed. Native references drained twice, deployment was restored and isolated shutdown passed. Total time was 301.493 s including 225.203 s building the player. Replay took 0.731 s. New wait runs require all three cumulative wait receipts. Older asynchronous captures replay without those fields.

## Affected-game integration

### Compare recorded build and profile identities

For two new smoke reports, run `python diagnostics/smoke_evidence.py smoke-REFERENCE smoke-CANDIDATE` with directory names under `evidence`. The command refuses older reports that lack the identity fields. It never updates earlier verdicts. A change to the game, component fingerprint, package manifest, profile or route sets `revalidationRequired`. Each side derives its own stereo, input release and pause-panel observations. Missing observations remain untested even if the fingerprints match.

The worker hashes the executable, UnityPlayer.dll, globalgamemanagers, Assembly-CSharp.dll and UnityEngine.CoreModule.dll before launch. It compares the executable hash with the controller receipt. Profile identity covers resolved launch settings, presets and layer revisions. Route identity covers reported Unity version and runtime, requested D3D11 graphics and smoke switches. These fingerprints omit other game assets, driver versions and physical devices. An experimental result describes a successful simulator report with the relevant metrics and cleanup. It cannot establish full build equivalence, graphics API selection, support in another game or physical behavior.

### Firewatch profile acknowledgment

On 2026-12-18 the first run on 993565d stopped before confirmation. Its
3840x1440 desktop produced a different highlighted Continue mask than
3840x2160. Both layouts were reviewed in both eyes. The guard now checks
the complete digest per eye and layout. The first log also contained a
BepInEx disk listener exception on exit. Package with
`-DisableBepInExDiskLog` for this route. New smoke runs reject an unhandled
player exception during shutdown.

Clean build 795ad9e passed `smoke-16d9da1d2fb547e093a306fca74ba267` in
166.082 s with a disposable personal profile selecting render scale 1.25
and a 12 ms pose completion budget. Startup reported 1565x1565 from
1252x1252. All five submitted checkpoints used same-tick poses. Through
the walk checkpoint 434 of 434 waits matched, costing 1559.938 ms total
(3.594 ms mean). The route turned 9.80 degrees and moved 0.959 units.
Deployment restoration, three save hashes, simulator stop and copy removal
passed. Postflight replay took 2.026 s. This verifies profile application
on the diagnostic HMD only. The wait remains opt-in.

### Measure history isolation offline

Run `dotnet run --project tests/ManagedBoundary -c Release -- --taa-history`.
The Built-in adapter selects the history texture for a synthetic half-weight
filter. A six-by-four rectangle moves two pixels per frame with two pixels of
stereo disparity. Each eye has its own color channel. Across nine pairs the
independent coverage calculation expects 128 newly exposed pixels, 80 with
same-eye trails and 48 clean after generation change, resize or right texture
loss. No opposite-eye signal is allowed anywhere. Substituting left history
into the second right frame must contaminate 24 pixels including eight newly
exposed ones. Reusing stale same-eye history must also fail the reset check.
This measures the adapter's history selection with stand-in textures. Game
shader behavior and visible ghosting remain unmeasured.

### Observe Outer Wilds anti-aliasing

Add `-ObserveOuterAA` to the Outer Wilds smoke command to opt into the build-specific adapter and capture its effect selection. This writes only the staged injector configuration. It never changes the game's anti-aliasing preference. The game's `AntiAliasType` values are NONE, FXAA and SMAA (0, 1 and 2). The inspected post-processing library uses Fxaa, Smaa and Taa (0, 1 and 2). In particular a saved option of 2 cannot establish TAA use.

At each before-UI checkpoint the adapter reads the three components' active flags after each scene render, before restoring the desktop TAA slot. The capture records a method only when both eyes agree. The audit rejects missing, ambiguous, conflicting or unreadable observations. The ordered `aaMethods` list follows the expedition, walk, roast, partial-pressure and full-pressure captures. `taaCheckpoints` counts sampled pairs with active isolated TAA. `taaHistoryPairs` is the cumulative number of committed TAA render pairs through the last sample. It does not count compositor presentations. A successful scenario with both counts at zero verifies the inactive path only. These flags cannot prove shader execution or image quality.

Each sampled TAA pair must advance the committed count. Outer Wilds smoke runs also request `CaptureEyeHierarchy` for up to 32 local transforms per eye at each checkpoint. When a position misses tolerance, the audit reports the eye, axis, measured error and limit in millimetres alongside the independent pre-render view result. Either failure rejects the checkpoint.

#### Outer Wilds observation on 2026-12-18

The first launch at `eca763f` stopped during XR detection on a throwing legacy Unity getter. After the getter selection fix in `70b6078`, run `smoke-9d65477bc3864985b51ff330597541a5` submitted 4,934 stereo pairs. Both eyes reported SMAA at frames 2934, 4511, 4623, 4733 and 4863. No TAA history was committed. The staged copy was removed, deployment restored, SteamVR stopped and six save hashes preserved.

The route **failed** at full trigger pressure. Frame 4863 missed the left Z transform by 0.024541 mm against a 0.022998 mm limit. The pre-render view passed with 0.000018 mm maximum axis error. The original capture lacks the parent chain, so it cannot establish whether translation rounding made the requested transform unreachable. `tests/fixtures/outer-wilds-4863.json` retains the pose and eye matrices for an offline rejection test. Replaying the local postflight audit reproduced the failure in 1.61 s versus 289.19 s for the live scenario. Replay checks saved observations only.

#### Follow-up on the full-pressure residual

At `2cc3248`, a successful axis search with more than 20 micrometres remaining on a coordinate can take one damped step. The step must reduce total squared error or the previous local position is restored. When both readbacks are present, compare `beforeAxis` to `beforeFinish` for the first stage and `beforeFinish` to the final eye for the second.

The managed replay transferred the left-eye error vector from frame 4863 to 343 nearby starting positions on each of four previously captured hierarchies. Two cases on the frame 6332 hierarchy failed before the change. Both recovered and all 1,372 synthetic cases passed afterward. This exercises the correction without reconstructing the unknown original hierarchy.

Outer Wilds run `smoke-c4e58a62dadc4aed967bd7a6d044112d` passed all five checkpoints with ten complete hierarchies and SMAA throughout. The largest transform and view errors were 0.005185 mm and 0.004482 mm per axis. At full pressure (4797) the right-eye axis search reduced total error from 0.01296 mm to 0.00669 mm. No sampled eye needed the additional damped step. Live verification of that branch and active TAA remain open. Input released, deployment restored, SteamVR stopped, the staged copy was removed and six save hashes matched. The live run took 289.79 s including staging and shutdown. Local postflight replay took 1.67 s including Python startup.

### Replay a completed smoke audit

Run this from the repository root with a retained standard smoke directory and its original extracted distribution. Keep the adjacent archive if the original report recorded its hash.

```powershell
python -m diagnostics.replay_smoke smoke-088cd479bc6f4931917768ac07a298bb dist/UGEVR-camera41-f29d297
python -m diagnostics.replay_smoke smoke-caeedb5250724cc8809210bc2b0a2e3e dist/UGEVR-camera41-f29d297
```

The command checks the original cleanup record, matching stop identity, package and restored deployment, then repeats the input and stereo capture audits. It requires the retained image files. It never launches a game or changes the original verdict. Use the original runner for tracking interruption, timing or pause comparison variants. The replay does not repeat live navigation, pressure inputs or save hashing.

Both the smoke worker and replay now use PowerShell 7 to read the module version ID (MVID) from the verified injector DLL bytes without loading the assembly. The ID must match the injector timeline for the selected run and PID. The MVID correlates the reported managed module with the package. File integrity still depends on the separate SHA-256 checks.

When the injector reports callback counters, the launch receipt and terminal heartbeat must agree on the owner thread and activation. Both Update and end-of-frame counts must advance, and teardown must withdraw readiness. The Outer Wilds route also requires the title camera to give way to PlayerCamera, a neutral release for camera loss, renewed rendering and at least two seconds of settling before input returns. Each device must independently show clean removal. A tracking restart still requires its own release and explicit command receipts.

On 2026-12-18, the Outer Wilds run above used Unity 2019.4.39f1 and clean injector revision `f29d297`. The original 290.934 s run reached the campfire and measured 8 px disparity change. Its verifier rejected the second input admission because it expected a single device. The retained timeline showed release at pair 3657 and readmission at 3696. The revised postflight replay took 0.979 s including Python startup and verified two admissions, both releases, 4,939 additional updates, 4,940 additional end-of-frame callbacks and five stereo checkpoints. The original report remains failed. This covers the observed simulated camera handoff. It cannot distinguish which Unity destruction or scene event caused invalidation, or establish physical gameplay.

The Firewatch run above used Unity 2017.4.40f1 with the same package. The game turned 8.83 degrees and moved forward 0.966 world units. The original 184.540 s run failed its handoff audit after selecting LoadingCamera twice. The following evidence distinguished reselection from an unexpected controller restart.

- The menu controller released before loading. The same camera ID (9602) appeared at pairs 3389 and 3436. Rendering went inactive and resumed at pair 3437.
- ActualCamera appeared at pair 3462. Input remained released until pair 3559, 2.24 seconds later. The runtime generation and command revision stayed unchanged during loading.
- After the explicit VR restart, the third admission occurred at pair 3775. Shutdown cleared readiness, input cleanup completed and all three save hashes matched.

With the MVID check enabled, postflight replay took 2.546 s for Firewatch and 1.641 s for Outer Wilds including Python startup. The two original failed reports were unchanged. Both timelines reported module `ba2e41e7-eab2-413d-94f8-fc2fd48b7eaf` from the same Mono package. Firewatch passed five stereo checkpoints, four body-filter restorations and three neutral readbacks. These runs cover two pinned game builds using simulated OpenVR on Windows with D3D11. IL2CPP, late attachment, native GPU completion and physical headset acceptance remain unverified.

### Launch a short route

The short route requires an independently reviewed title component digest.
The digest covers the executable, UnityPlayer, global game managers,
Assembly-CSharp, and UnityEngine.CoreModule. Derive it from the reviewed
clean fixture using `fingerprint(game_components(root, game))` from
`diagnostics.smoke_evidence`. The launcher checks the private staged copy
before simulator startup and the worker checks again before controller launch.
This is a component identity check. Steam ownership and Cloud isolation
still require separate proof.


Use a dedicated Windows PowerShell process. Close other VR clients and games first.
Use only the test account with the pinned Firewatch Continue and Outer Wilds
New Expedition fixtures. Keep Steam Cloud sync and other game launchers idle
during testing. This local guard does not isolate remote services.

### Read-only disposable-profile preflight

Before considering an M5 save transaction, obtain a separate, original
approval for the dedicated Windows test account and its resolved LocalLow.
The smoke launcher requires the title-specific approval and its pinned digest before it reads the live save fixture. Steam account ownership and cloud isolation still require separate evidence.
Keep the approval JSON and reviewed seed staged outside the Windows user
profile tree. The JSON has five fields:

| Field | Required value |
| --- | --- |
| `purpose` | The chosen title-specific approval purpose listed below |
| `sid` | Exact Windows SID of the approved disposable account |
| `personal_sids` | Nonempty list of explicitly excluded personal SIDs |
| `local_low` | Canonical absolute local-drive LocalLow path for the disposable account |
| `seed` | Absolute path to the selected title's separately staged, pinned seed directory |

Choose the approval purpose for the title: `firewatch-disposable-profile-preflight`
for a `saves` seed, or `outer-wilds-disposable-profile-preflight` for an Outer Wilds
`SteamSaves` seed. The two approvals are distinct.

Run the preflight under the dedicated identity using the SHA-256 from the
authenticated original approval.
Use existing, plain absolute local-drive paths. The preflight verifies
filesystem identity and rejects links and reparse points before reading the
approval or hashing the seed. Stage both outside the Windows profile tree containing the approved account. The independently pinned approval supplies authority for the exact external seed path.

```powershell
python -B diagnostics/smoke_saves.py firewatch-disposable-preflight X:/private/approval.json <approved-sha256>
python -B diagnostics/smoke_saves.py outer-wilds-disposable-preflight X:/private/outer-approval.json <approved-sha256>
```

The validator compares the effective SID and Windows Known Folder, rejects
impersonation, path aliases and a pending journal, and hashes only the staged
seed. It does not open the live game save tree or create a profile. A passing
receipt covers that account and seed at readback. Steam identity, cloud
isolation, runtime and save-transaction approval remain separate. The existing
smoke launcher still performs its own save isolation checks before launch.

### Save transaction used by the smoke runner

The runner requires the corresponding local fixture in
`evidence/world40-originals/saves` or `evidence/world40-originals/SteamSaves`.
It checks the seed and current save inventory against the reviewed digest.
Missing, changed or additional entries prevent launch. It never enrolls the
current account automatically. The runner journals directory identities under
the game's LocalLow publisher folder, parks the whole original game directory
under `.ugevr-smoke-pending/original`, and installs a new directory populated
only with a verified copy of the seed. The worker rechecks ownership and bytes
immediately before launching. No saves belong in Git.

After exit the runner restores the original directory by identity and compares
its entire inventory. It separately checks the disposable save tree including
hidden files, new directories and deletions. It retains the disposable tree
in `.ugevr-retained-smoke-...` under the publisher folder, including on a
save mismatch. Keep these local. A mismatch fails the run. Older reports
with only `saveHashes` do not establish that this isolation took place.

After an interrupted run, a pending journal blocks another run of that game.
When the game and worker have exited, use the original run name from the
evidence directory or pending `owner.json`. For example, in a dedicated shell
run `powershell.exe -NoProfile -File scripts/Restore-SmokeSaves.ps1 -Game Firewatch -Run smoke-<32 lowercase hex digits>`.
Both wrappers and the Python restore command enforce the same check before
opening the save account. A separate save-operation mutex covers automatic
preparation through worker exit, and the restore command holds it from proof
through the save rename. Use the documented PowerShell invocation for manual
recovery. Only its exact immediate wrapper is excluded from the census.
A pre-launch rollback requires its retained marker.
With an attempted launch or a pre-upgrade run with no marker, recovery requires
the original controller launch and matching terminal stop receipts plus a fresh
process census. A missing marker never establishes that launch did not occur.

If a crash interrupted launch before receipt retention, or stop completed before
its receipt was saved, preserve the disposable tree, original tree, journal,
and session evidence for separate review. Session state alone cannot supply a
missing original receipt. Do not reconstruct a marker or fabricate a receipt.
The recovery script takes the same mutex and refuses an unrelated directory
or owner. It never merges or deletes save data. If the directory identity
has changed, preserve both trees for inspection.

Prerequisites include the simulator driver, Release VRProbe, Python 3.12 with the verifier dependencies, PowerShell 7 for deployment, SteamVR, an extracted development distribution and this workstation's configured external bitmap root. The fixtures directory contains Firewatch and OuterWilds subdirectories. Use the same populated controller storage root as the verified launch. Run only the affected game.

```powershell
powershell.exe -NoProfile -File scripts/Invoke-SimulatedSmoke.ps1 -Game Firewatch -Fixtures X:/Projects/UnityVRInjector/test-games -Package dist/UGEVR-smoke130 -Store evidence/matrix129/store -DisposableProfileApproval X:/private/approval.json -DisposableProfileApprovalSha256 <approved-sha256> -ExpectedTitleComponentsSha256 <approved-components-sha256>
```

The total Python worker deadline defaults to 600 seconds. Set `-WorkerTimeoutSeconds` to 1–86400 to change it. The clock includes imports, gameplay and audits. Staging, simulator startup and final PowerShell cleanup are measured separately in the overall elapsed time.

At the deadline, the supervisor records the last step and requests cancellation. The worker checks before each command and stage. In-flight scripts keep their own timeouts so input release and controller cleanup can finish. Shutdown can take up to 280 additional seconds during a game session (155 for launch, 10 for desktop restoration, 100 for stop and 15 for overhead), or five seconds outside it. If needed, the supervisor terminates only its Python child, waits up to five seconds and allows up to 100 seconds for a controller stop against the owned staged game. It never force-stops a game. A fallback stop cannot certify deployment hashes, so the wrapper preserves the copy when restoration is unverified. Original save hashes are checked on exit.

A timeout always fails. Inspect `worker.stage`, `worker.timedOut` and `worker.forcedWorkerExit` in `report.json`. The wrapper uses `timeout.json` even if the worker wrote a late `result.json`.

Use an unmodified extraction for `-Package`. Before launching, the worker checks the complete file list and SHA-256 values against `distribution.yaml`. When a ZIP with the same name sits beside the directory, it also compares every archived file, including the manifest. The report records `worker.package` with the source revision, dirty flag, manifest hash, payload file count and, when available, archive hash.

After launch, the worker checks the game executable path and hashes each deployed payload file in the running fixture before exercising controls. `worker.livePayloadVerified` means those on-disk bytes matched. After shutdown the deployment receipt must account for the same payload, including unchanged reused files and restored replacements. Compare archive hashes before grouping runs from one package. Matching hashes establish file identity only. Compositor focus, stereo output, input and cleanup are separate checks.

Use `-Game OuterWilds` for the second fixture. The runner serializes access, refuses existing games or VR sessions and uses a fresh isolated runtime. It checks increasing stereo submissions and the game's compositor focus twice. Both eyes must match the expected title selection at the pinned resolution before confirmation. A changed menu or fixture should fail closed. Inspect the failed checkpoint before recalibrating.

- Firewatch at 1.25 checks Continue, controller readmission across restart, turn and forward movement.
- Outer Wilds at 0.625 checks New Expedition, player camera, campfire interaction, held and released pressure and stereo stick extension.

After the game exits, each route checks the exact capture sequence, both submitted RGB images, camera restoration, visible UI changes and overlay geometry. The final JSON includes the number of submitted pairs checked, the range of rectangle counts, overall success, worker time, total wall time, restoration and cleanup. A nonzero exit requires inspection. Logs stay in the reported directory. If shutdown or ownership is uncertain, inspect the controller receipt and live processes before removing any preserved copy. The runner never force-kills a game or SteamVR.

The worker saves its accepted OpenVR readiness probes as `session/probe-smoke-*.json`. At least two must agree on the launched process and eye geometry. The submission audit checks the 64 mm simulated separation, five-degree outward cant, applied eye transforms, pre-render view matrices and oblique UI slice for every checkpoint. It uses the capture's reported head pose and origin, so this check alone cannot establish causal head tracking.

The compact result includes `maxEyeAxisErrorMm` and `maxViewAxisErrorMm` for the largest absolute error on any position axis, converted using the session's world scale. `maxSliceResidualUm` is the largest final translation residual in the scaled UI scene. Each eye must retain or improve its initial alignment. These maxima are diagnostic observations. The existing per-axis tolerances and projection checks determine acceptance.

### Input release

After the game stops, the worker saves the controller and camera selection lines from the game log in `session/input-lifecycle.txt`. The input audit checks the process and run identity against the session timeline, rejects dropped events, exceptions and write failures, and requires a final disabled state. The report includes `inputAdmissions`, `inputReleased` and `timelineEvents`.

- Firewatch must release its menu controller before loading, admit the gameplay controller, release it on disable, admit it again on resume and remove it at shutdown. The audit checks the four scripted pulses, restart receipts and owned resource removal. After the final gameplay checkpoint it also checks the nine owned raw axes and nine corresponding public Rewired actions for neutral values while the resumed controller and map are enabled.
- Outer Wilds must use the right-hand confirm profile without a restart. The audit requires observed neutral input and successful removal of the owned gamepad and layout after applied samples.

These observations establish the injector's input lifecycle. The movement, pressure and image checks supply separate evidence of game response. Earlier short runs without the retained log cannot establish controller removal from their timelines alone.

Firewatch saves the post-checkpoint controller reports in `session/release-readback.txt`. The first active sample sets a baseline because it can predate the checkpoint. The audit requires at least two newer neutral samples, rejects regressions and ignores repeated sample numbers and shutdown reports. The result includes `neutralReadbacks`. The stationary timing window provides this observation time. Untimed runs wait four seconds after the last checkpoint. The once-per-second samples cannot prove continuous neutrality between observations.

For the Firewatch elevator pause panel only, add `-PauseComparison`. This captures the owned game client after walking, during Pause and after unpausing. The diagnostic verifies both submissions at all three checkpoints, compares the projected panel with the window, and writes `panel.json` beside the worker report. Replay with `python diagnostics/verify_firewatch_panel.py <evidence-directory>/session` while the raw submissions remain available. The full-height dimming thresholds apply to this specific scene and menu. See [the panel findings](s1-ui-findings.md#firewatch-pause-panel).

### Stationary timing

Use `afterCapture` and `afterFrame` to identify the last verified image before the samples. The Firewatch timing file uses the `walk` checkpoint for both routes. The last image is `walk` on the short route and `unpause` with pause comparison. Outer Wilds uses the `camp` checkpoint after `fullBefore`.

For builds with overlay timing enabled, `overlayMedianMs` gives a breakdown for the same generation and frame IDs as the GPU samples. Older logs have a null breakdown. The parser rejects incomplete fields, mixed coverage in one window and subintervals that exceed the enclosing stage.

| Parent stage | Measured work inside it |
| --- | --- |
| Preparation | `inventoryMs` covers construction of the overlay scope and its snapshots. `panelMs` covers common panel preparation. |
| Eyes | `sceneWallMs` and `uiWallMs` each cover the two camera calls through their return. UI timing includes clearing the target reference. |
| Restoration | `rectRestoreMs` covers checking and restoring rectangles. `rectVerifyMs` covers checking them again after the final desktop rebuild. Both exclude the canvas rebuilds themselves. |

These are elapsed main-thread times. Other work in each parent stage is outside these subintervals. Compute totals or differences per frame before reducing them to medians.

The timing report includes `tickToSubmitMedianMs` and `tickToSubmitOverBudget` for the main-thread interval from observing the pose to just before issuing the submit event. Each correlated row combines preparation, both eye renders, restoration and submit texture setup. Compare the over-budget count with `eyeSamples`. This wall time can include engine waits and overlap the GPU timestamps.

Add `-MeasureTiming` to sample the stationary view after the last gameplay action. Outer Wilds uses the campfire after the full trigger sample. Firewatch uses the elevator after walking or unpausing. The runner enables GPU markers, verifies focus and waits for increasing stereo submissions before measuring. It captures 15 compositor probes with history separately from image requests. It retains the eye timing window and main-thread timing rows in the session for offline replay.

```powershell
python diagnostics/smoke_timing.py <evidence-directory>/session
```

The worker reports `metrics.timing`. The `valid` flag describes the compositor window. Missing or zero compositor history remains a failure. The separate `sampledP95WithinBudget` field compares four 95th percentiles with `budgetMs` (1000/90 ms). It is false if any exceeds budget and null if the window is invalid, an eye sampling slot was skipped, or a required duration series is unavailable. The comparison does not change the gameplay verdict.

| Field | Observation |
| --- | --- |
| `clientP95Ms` | SteamVR client frame intervals |
| `totalRenderGpuP95Ms` | SteamVR total render GPU time on the same deduplicated history |
| `tickToSubmitP95Ms` | Sampled Unity wall time from observing the pose to issuing submission |
| `eyesGpuP95Ms` | GPU intervals for the two scene and two UI passes summed per sampled pair |

Builds from `4ca5019` include three elapsed times for `Canvas.ForceUpdateCanvases` in `overlayMedianMs`. The calls may run game callbacks. Each duration belongs to an existing stage and includes any waits on the calling thread.

| Field | Location |
| --- | --- |
| `panelRebuildMs` | Inside `panelMs`, after moving canvases to world space |
| `restoreRebuildMs` | After restoring canvas properties and layers, before restoring rectangles |
| `desktopRebuildMs` | After restoring the desktop camera, before final rectangle verification |
| `restoreOtherMs` | Remaining restoration time after subtracting both restoration rebuilds and both rectangle loops from each pair |

The reader takes medians after per-pair subtraction. Older logs omit these fields. Mixed coverage within one measurement window fails validation.

Unity GPU and wall samples must match by generation and frame after the final capture. SteamVR history uses separate frame indices. CPU and GPU work can overlap. Do not sum these percentiles or infer time spent on desktop rendering from their difference. `framesWithDrops` and `framesWithoutPresents` count history records, not physical display deadlines. The simulated check cannot qualify native performance or replace the two stationary windows per game in a full regression.

### Brief headset tracking loss

Build the diagnostic driver with `diagnostics/test-hmd-driver/build.ps1` while SteamVR is stopped. Add `-TestTrackingLoss` to either smoke command. The route checks the owned process, simulator identity and scene focus before triggering a single 1.2-second invalid headset pose window in the isolated driver. Both hand devices remain connected. The driver ends the interruption on its own clock even if the worker exits.

Firewatch triggers the interruption after Continue and uses its existing disable and yaw recenter sequence. Outer Wilds triggers it after the player camera appears and before Wake. The runner disables and enables VR, then checks for a fresh controller acknowledgment, advancing stereo submissions and an active replacement gamepad before sending Wake. Both gamepads must each report a neutral release and successful removal of their device and layout. The subsequent campfire checks use the replacement.

The route waits up to ten seconds for two snapshots. In `tracking-lost.yaml` rendering must be inactive with a pose error and stopped gameplay input. In `tracking-returned.yaml` submissions must advance while input remains stopped. Both snapshots must belong to the current process and run before the disable revision. The normal disable and enable steps then have to restore input after fresh neutral samples. The report includes `trackingRestartVerified` only on this route. Ordinary smoke runs still reject an unexpected tracking loss.

### Tracking timeout and manual restart

Use `-TestTrackingPause` on the Firewatch smoke command in place of `-TestTrackingLoss`. Rebuild the diagnostic driver first. It invalidates only the headset pose for 6.5 seconds. After observing input stop, the route waits 1.8 seconds and requests a position recenter. The CLI must time out with revision 1 pending and the injector must log that request exactly once. The route sends no disable command. The timeline must show input becoming disabled near the original five-second deadline with the submission count and acknowledged revision unchanged.

The worker saves the automatic pause in `tracking-paused.yaml`. After the dropout a separate OpenVR client must report a connected, valid simulated headset with the game in focus. The worker retains that observation in `tracking-probe.json` and checks again after a status interval that rendering and input remain disabled. Only then does it send one enable with yaw recenter. This supersedes the pending request. The acknowledged revision must move directly from 0 to 2 with new stereo submissions and active input. The report includes `trackingPauseSeconds` from the injector's monotonic input timeline. This measures the interval from input stop to disable, excluding any delay before Unity observes the invalid pose.

### Manual disable during tracking loss

Select `-TestTrackingF8` instead of `-TestTrackingPause` for Firewatch. This uses the same 6.5-second interruption and requests a position recenter immediately after input stops. Once the controller reports revision 1 pending, the worker posts one F8 press and release directly to the staged game's window. It checks the simulated headset, session owner, process start time, executable path and window owner. There is no global keyboard fallback.

The injector must report F8 cancellation of revision 1 before the automatic pause deadline. The cancellation must persist through pose recovery with zero acknowledgments and no further submissions. Revision 2 must clear the cancellation and restart stereo and input. The `trackingF8Seconds` metric measures input stop to disable, including the controller wait. It does not measure keyboard latency.

### Controller disable during tracking loss

Select `-TestTrackingDisable` alone on the Firewatch smoke command with a controller from `0ecdd5d` or later. The route uses a 6.5-second simulated dropout. It starts an eight-second position recenter request and waits up to three seconds for Unity to log receipt. With that client still running, a second client requests disable with a two-second timeout. The disable must acknowledge revision 2 and the position recenter must report revision 1 superseded. The scenario saves both receipts in `tracking-disable.txt` and `tracking-request.txt`.

The input timeline must reach disabled before the automatic five-second pause. The report field `trackingDisableSeconds` measures from input stop to disable, including recenter startup. The submitted count must remain fixed through independent confirmation of pose recovery. Revision 3 then enables VR with yaw recenter and must demonstrate new submissions before the gameplay input check.

### Canvas borrowing in smoke captures

Firewatch smoke runs retain `EYE_BODY_FILTER` records in `session/input-lifecycle.txt`. The runner matches one record to each capture and checks the game frame, selected camera and camera restoration flag. The title uses `Main Camera` and must skip the filter. Every subsequent capture uses `ActualCamera` and must report `restored_with_accessory` for the player body and wedding ring. The report counts these gameplay pairs in `bodyFilterRestorations`. The full observed-menu route checks the same records in `test.log`. Earlier smoke logs without these lines cannot establish renderer restoration after the staged game is removed.

This check observes the filter's reported shadow mode restoration. It cannot establish visual quality, visibility of other objects held by the player or the absence of clipping between captures.

Each checkpoint must report six inactive canvas validations. The injector checks before borrowing, after each scene and UI render, and after desktop restoration. Each protected canvas must have a unique instance ID, remain present and inactive, and retain its settings. The pinned Outer Wilds route requires at least one such canvas per checkpoint. Firewatch can have none. The injector queries descendants on every pass and clears the renderer list after each query.

The two pinned routes require each selected root's recorded scaler and raycaster properties to match before borrowing and after restoration. During both eye renders the raycaster's event camera must change from null to the overlay camera. The verifier checks the applied and post-render samples against the desktop snapshot, including component order and root names. It permits roots without raycasters but requires at least one handoff over the route. `raycasterHandoffs` counts one per component per checkpoint across both eyes. This checks captured settings, not actual pointer dispatch or physical readability.

### Compositor scheduling

`metrics.timing.scheduling` describes SteamVR history independently of Unity samples. It is null for legacy records without compositor event offsets. Check `samples` and `incomplete` before comparing runs. Zero client intervals and second submissions that do not follow both preceding events are incomplete. Existing timing verdicts are unchanged.

- `callToSecondSubmit` measures from the call to `WaitGetPoses` to the second call to `Submit` on the same SteamVR record.
- `afterCallAndReady` starts at the later of the call and pose readiness. Poses can be ready before the call. Neither timestamp identifies when the runtime returned control to Unity.
- `submitMedianMs` and `submitMaxMs` summarize SteamVR's reported time inside `Submit`. They do not measure the delay before the render thread processes a queued plugin event.

### Firewatch desktop resolution experiment

Add `-ResizeForTiming` to a Firewatch smoke run with both `-PauseComparison` and `-MeasureTiming`. Use only the disposable test profile. The launch arguments alone do not guarantee the requested desktop size. Read `worker.metrics.desktopSize` for the actual window dimensions during the pause comparison.

The runner compiles `diagnostics/DesktopTimingProbe.cs` into the staged game with the Windows .NET Framework compiler. The probe requests a 1280 × 720 window through Unity after walking. The walk stereo capture predates the resize. Pause, resume and stationary timing follow it. The runner checks client dimensions at walk, pause, resume and after measurement. It requests the original dimensions and fullscreen state before stopping the controller, even after a scenario failure. Inspect `desktopOriginal`, `desktopReady` and `desktopRestored` on the worker. Each transition has a ten-second timeout. The probe also requests restoration after 90 seconds if Unity is still updating. A crash can prevent restoration.

The probe is absent from the distribution. Keep the archive, save, headset simulation and eye scale fixed when comparing runs. Window mode and resolution may both change, so this comparison cannot isolate pixel cost.

### GPU intervals around eye rendering

With `-MeasureTiming`, builds from `ebe0890` also report `gpuSpan` using eight ordered D3D11 timestamps for one submitted pair. The original four eye intervals keep their definitions. Three additional intervals cover the rest of the span.

| Field | Start marker | End marker |
| --- | --- | --- |
| `beforeEyesMedianMs` | After the pose callback | Before the left scene |
| `betweenEyesMedianMs` | After the left UI | Before the right scene |
| `afterEyesMedianMs` | After the right UI | Before the submit callback |

The analyzer sums all seven intervals per pair before calculating `medianMs`, `p95Ms` and `overBudget`. This supplementary span has its own budget count. It includes any GPU idle time between markers and excludes the pose wait and the submit calls themselves. An interval cannot identify which draw or CPU wait caused a delay. Older eye-only logs yield a null span. A window mixing old and new sample formats fails verification.

## Release or significant shared runtime changes

Use the [six-launch regression](simulated-openvr-regression.md) for three independent launches per game from one package. Keep stereo, UI, timing data quality, performance budget and hardware verdicts separate. The short routes omit the full axis sweeps, pause menu, elevator and timing windows.

## Measurements on 2026-12-17

Three paired runs on this workstation used Release builds without restore. The full 3,622-check suite took 13.22, 7.62 and 7.16 seconds. The replay with the negative timing control took 1.84, 1.81 and 1.78 seconds including the managed invocation. Median feedback fell by 76% for this subset. All 26 subsequent observations of the six invalid fields were still zero. [Issue 59](https://github.com/JakeGreen2145/UGEVR/issues/59) records the investigation.

The short routes used the clean `f8433d1` package (SHA-256 `be021bd316889e4c3e511c4590c0d92e9b227d7e56e49f401ee78a3ad819bcb1`). Compare one successful smoke per game against the median of three matrix129 launches on `e2b45d4`. The timings below measure process start through stop receipt. These are different test scopes and builds. They measure developer wait time, not rendering speed.

| Game | Full route | Smoke | Reduction | Smoke with staging and shutdown |
| --- | ---: | ---: | ---: | ---: |
| Firewatch | 180.76 s | 72.48 s | 60% | 175.67 s |
| Outer Wilds | 324.19 s | 127.45 s | 61% | 285.67 s |

Firewatch turned 9.27 degrees and moved 0.97 world units. Outer Wilds showed an 8-pixel disparity change on the reference grid. Each route retained 20 raw files on X:. Deployment hashes and nine original save hashes matched. The first Firewatch attempt failed before gameplay on probe command formatting and exercised cleanup. A regression test covers that error. The additional focused camera check was verified offline against all eight recorded title pairs.
