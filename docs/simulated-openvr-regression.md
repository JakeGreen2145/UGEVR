# Simulated OpenVR regression

Session names refer to local captures. Set `UGEVR_EVIDENCE_ROOT` to the external evidence directory for commands that reference archived sessions. The repository excludes captures, runtime settings and development archives.

## Firewatch renderer restoration and pause, 2026-12-17

Firewatch run `smoke-d533ab33c99f4628890c7364026ee587` passed seven stereo checkpoints with `-PauseComparison`. Its live file check matched the same 26 payload files as the Outer Wilds run below. Both workers recorded the same manifest and archive hashes for `UGEVR-disable163.zip`. The Firewatch worker took 106.80 seconds and the full run took 206.93 seconds. Three save hashes matched, input was released, deployment was restored, SteamVR stopped and the staged copy was removed.

The title camera skipped the body filter. All six gameplay pairs, including pause and resume, reported restored body and wedding ring shadow modes and restored game camera state. The same check passed offline on the three Matrix129 Firewatch logs with 20 gameplay pairs and one title pair each. The filter records do not establish that all first-person clipping is resolved.

The 3840 × 2160 desktop comparison measured a maximum dimming coverage difference of 0.75 percentage points across the sampled regions. Both eyes showed the selected menu highlight only during pause. Physical readability remains unverified.

## Shared distribution and tracking recovery, 2026-12-17

Both runs below used `UGEVR-disable163.zip` from clean revision `da61514`, SHA-256 `9cffa54abed1a72ad4c320e4d4a8c08c0459a14575ade033c85c843fa103d9ac`. The extracted files matched the manifest and ZIP. Each restored deployment receipt identified the same payload directory and matched all 26 archived payload hashes. The [new live file check](simulator-feedback.md#affected-game-integration) also verified all 26 files in the running Outer Wilds fixture. The earlier Firewatch run predates that check and relies on its deployment receipt.

| Game and Unity version | Local smoke run | Scale | Recovery evidence |
| --- | --- | ---: | --- |
| Firewatch 2017.4.40f1 | `smoke-fd4df07fa4b54737b07bbafd1736f9cf` | 1.25 | Disable superseded a pending recenter during a 6.5-second dropout. Explicit enable restored stereo, turning and walking. |
| Outer Wilds 2019.4.39f1 | `smoke-f1406a45815d496cb369f1038fb1e1b1` | 0.625 | After a short dropout, input stayed stopped until restart. The campfire pressure change produced 8 pixels of disparity. |

Offline verification passed all ten stereo checkpoints and both input lifecycles. The two runs preserved nine original save hashes and routed 40 raw BMPs to X:. SteamVR stopped and each staged copy was removed. Outer Wilds took 142.05 seconds in the worker and 295.62 seconds overall. Each game ran once under simulation with this archive. Physical acceptance remains open.

The previous `UGEVR-reuse160.zip` Outer Wilds run had the same managed injector hash but a different native bridge hash. The payload check rejected that archive against the Firewatch receipt.

## Firewatch concurrent disable during pose loss, 2026-12-17

The [controller interruption route](simulator-feedback.md#controller-disable-during-tracking-loss) passed in `smoke-fd4df07fa4b54737b07bbafd1736f9cf` with clean `da61514` package `UGEVR-disable163.zip` (SHA-256 `9cffa54abed1a72ad4c320e4d4a8c08c0459a14575ade033c85c843fa103d9ac`). Unity logged the position recenter before the second client requested disable. Revision 1 returned superseded and revision 2 acknowledged the drain. The input timeline showed 0.703 seconds from tracking stop to disable. The count stayed at 3,695 submitted pairs through confirmed pose recovery. Revision 3 enabled VR with yaw recenter and showed progress at 3,745 pairs. Gameplay input was active at the separate 3,845-pair checkpoint.

All five stereo checkpoints passed. After restart the player turned 9.30 degrees and moved 0.95 game units. Cleanup verified three neutral readbacks, input release, three save hashes, deployment restoration, runtime shutdown and staged copy removal. All 20 BMPs went to X:. The worker took 91.97 seconds, 141.04 seconds overall. Offline replay distinguished this controller disable from both the F8 and automatic timeout recordings, rejecting all six mismatched modes.

## Firewatch re-enable and submission progress, 2026-12-17

Run `smoke-fc6bdcb39d7f4d36a74dd7839b537e19` used clean `3388483` archive `UGEVR-resume161.zip` (SHA-256 `fdf58dee33917eda2c63c9450b7899dcadf4a2c15a25eed8b997aa2b28f40197`). F8 cancelled revision 1 during tracking loss. The [controller](session-controller.md) observed revision 2 acknowledged at 3,740 submitted pairs, the same count recorded at disable. With `configure --enabled true --recenter yaw --wait-for-render true` the successful receipt showed 3,794 pairs. The injector timeline recorded active gameplay input later at 3,858 pairs. The separate resumed checkpoint showed 3,899 pairs.

All five stereo checkpoints passed. After restart the player turned 9.17 degrees and moved 0.95 game units. Input release, three neutral readbacks, three original save hashes, deployment restoration, SteamVR shutdown and staged copy removal passed. The worker took 91.98 seconds, 192.87 seconds overall. This verifies host submission progress. Physical display and gameplay input readiness require their own observations.

## Outer Wilds inactive canvas queries, 2026-12-17

The [protected canvas checks](simulator-feedback.md#canvas-borrowing-in-smoke-captures) query the hierarchy at admission and six more times per pair. Build `959b7ba` reuses the renderer result list and the set of protected instance IDs within the existing snapshot lease. The managed fixture with 14 protected canvases measured these calling-thread allocations after warmup.

| Synthetic renderer count per canvas | Before, bytes | After, bytes |
| --- | ---: | ---: |
| 0 | 5,912 | 2,904 |
| 32 disabled | 31,000 | 2,904 |

The fixture includes admission and six validation passes. Renderer counts are synthetic. The live game supplied the canvas count only. The fixture also replaced a renderer after validation and exceeded the query limit to verify refusal and storage cleanup.

Run `smoke-40d0860da2b44fe588929f9b878cb2be` used clean `UGEVR-reuse160.zip` (SHA-256 `a46f144669e24eb280cd9f14ca0d307dcd8756e28740b346e91b3565b2d85ca2`). All five stereo checkpoints passed with a 9-pixel disparity change. Protected names and original modes matched the preceding run by checkpoint, with 14 canvases at expedition and 11 at each gameplay checkpoint. The updated verifier also passed offline on the preceding run and the Firewatch F8 run. The worker took 142.41 seconds, 295.40 seconds overall. Input release, deployment restoration, six save hashes, runtime shutdown and copy removal passed. All 20 BMPs went to X:.

All 228 client intervals missed 11.11 ms. The median client interval was 31.20 ms versus 30.78 ms previously. Across 15 sampled pairs the median pose observation to submit interval was 20.79 ms versus 21.21 ms previously. The two single runs establish no cadence improvement.

## Outer Wilds canvas rebuild timings, 2026-12-17

Run `smoke-5c5b2b88d64d470c99dadfc99468b56d` used the clean `4ca5019` archive `UGEVR-canvas159.zip` (SHA-256 `4fdf095afb3cff06a93f2914607b800910506845373657f7be38fe19d59464fb`). Five stereo checkpoints passed, including an 8-pixel disparity change with trigger pressure. The worker took 142.95 seconds and the full run took 294.95 seconds. Deployment restoration, six save hashes, input release, SteamVR shutdown and copy removal passed. All 20 raw BMPs went to X:.

The [stationary campfire measurement](simulator-feedback.md#stationary-timing) matched 15 pairs with no skipped slots. Each row gives a separate median over the same pairs.

| Main-thread interval | Median ms |
| --- | ---: |
| Panel preparation, including rebuild | 2.21 |
| Panel rebuild alone | 2.11 |
| Entire restoration | 6.10 |
| First restoration rebuild | 0.82 |
| Final desktop rebuild | 0.44 |
| Rectangle restoration | 1.13 |
| Rectangle verification | 0.93 |
| Remaining restoration work | 2.74 |

The two restoration rebuilds together took 1.26 ms and accounted for 20.9% of restoration by median per-pair share. All three rebuilds together took 3.42 ms. These calls include game callbacks. No rebuild was removed. The remaining restoration work includes canvas and camera property changes and other cleanup.

All 231 client intervals exceeded 11.11 ms, with median 30.78 ms and p95 36.37 ms. All 15 main-thread pose observation to submit intervals exceeded budget (median 21.21 ms), as did eight paired eye GPU intervals (median 11.49 ms). SteamVR total render GPU time had a median of 24.55 ms. This run separates costs and establishes no performance gain.

## Firewatch F8 cancellation with a pending recenter, 2026-12-17

The [F8 route](simulator-feedback.md#manual-disable-during-tracking-loss) passed in `smoke-b89c4f7ae3fc443780d78bc01761fe6e` on the same clean `38d03d9` package as the automatic pause below. Unity handled a window-targeted F8 press while a position recenter was pending. Input became disabled 1.3879218 seconds after tracking stopped. The injector reported revision 1 cancelled, revision 0 acknowledged and 3,735 submitted pairs both before and after the simulated headset recovered. A new enable with yaw recenter acknowledged revision 2 and resumed gameplay. Offline replay accepted each recording only under its own pause mode.

The player turned 9.87 degrees and moved 0.94 game units. Five stereo checkpoints, four neutral readbacks, input release, deployment restoration and three save hashes passed. All 20 raw BMPs went to X:. The worker took 92.39 seconds and the full run took 141.30 seconds including staging, SteamVR shutdown and copy removal.

## Firewatch tracking pause with a pending recenter, 2026-12-17

The [tracking pause route](simulator-feedback.md#tracking-timeout-and-manual-restart) passed on clean build `38d03d9` with archive SHA-256 `cf3196f964ba13906e81c02c4f5e6a9bcd0672473d4ea0fd4e39faf62690bbae`. In `smoke-28fac826cfac43e7a8d49e809663a23f`, the injector logged one position recenter during the 6.5-second dropout. Revision 1 remained pending. Input became disabled 5.00347 seconds after stopping. The submitted count stayed at 3,770 and the acknowledged revision stayed at zero through confirmed pose recovery. The injector reported no cancellation. A new enable with yaw recenter advanced the acknowledged revision to 2.

After restart, the player turned 9.43 degrees and moved 0.93 game units. Five stereo checkpoints, three neutral readbacks, input release, deployment restoration and three save hashes passed. All 20 raw BMPs went to X:. The worker took 92.66 seconds and the full run took 142.05 seconds including staging, SteamVR shutdown and staged copy removal. This route exercises automatic pause and controller restart. It does not send F8 or verify physical headset behavior.

## Firewatch automatic tracking pause, 2026-12-17

Run `69db1a69f3c04f2cb9a7edb28ab30259` used the same clean `635e710` archive as the short dropout tests and the rebuilt diagnostic driver with [a 6.5-second interruption](simulator-feedback.md#tracking-timeout-and-manual-restart). With neutral hands, the input timeline advanced from stopped to disabled in 5.0003492 seconds. At loss, automatic pause and after a separate OpenVR probe confirmed a connected, valid headset, the submitted pair count stayed at 3,640 and the command revision stayed at zero.

The first command enabled VR with yaw recenter. After fresh neutral admission the player turned 9.16° and moved 0.95 game units. All five stereo checkpoints, three final neutral readbacks, device release, three original save hashes and deployment restoration passed. All 20 raw captures went to X:. SteamVR stopped and the runner removed the staged copy in 189.92 seconds overall. Both short dropout sessions also passed offline replay. This test exercised simulated pose invalidation with the runtime still connected. It does not establish physical headset or wireless reconnection behavior.

## Outer Wilds tracking loss and input restart, 2026-12-17

Run `a7ec1ad4a7a24ff6b17146e387a4d285` used the same clean `635e710` archive and diagnostic driver as the Firewatch run below. The [brief tracking loss route](simulator-feedback.md#brief-headset-tracking-loss) interrupted the headset for 1.2 seconds after PlayerCamera appeared and before Wake. Rendering stopped at 4,005 pairs and had resumed at 4,025 pairs with gameplay input still stopped. The initial gamepad reported neutral state and one successful device and layout removal for tracking loss.

Disable and enable were acknowledged as revisions 1 and 2. The replacement gamepad became active after three neutral reads. Wake, walking, entering roasting and 40% and 100% trigger samples passed. The roasting tip disparity changed by 8 pixels on the reference grid. Five submitted stereo checkpoints passed, with the expedition capture in generation 1 and all four gameplay captures in generation 3. Shutdown confirmed neutral release and one successful removal of the replacement device and layout. All six original save hashes matched, the deployment was restored, SteamVR stopped and the staged copy was removed. All 20 raw images went to X:.

The first attempt (`ca38d8f1`) reached roasting, then the pressure helper rejected the unexpected restart stage. Its cleanup passed. The new `BeforeWake` case checks the tracking return and the focused roasting capture. The successful run took 294.62 seconds including staging and shutdown. Offline input and submission replay took 0.39 seconds for Outer Wilds and 1.30 seconds for Firewatch. Replay excludes game launch and cannot exercise live recovery. Both dropouts used neutral hands and simulated tracking.

## Firewatch tracking loss and input restart, 2026-12-17

The [brief tracking loss route](simulator-feedback.md#brief-headset-tracking-loss) passed in `5ebf3cb3721a4ce7ac76d46ab2513373` with clean revision `635e710`, archive `UGEVR-tracking152.zip` (SHA-256 `343d09cba86010a9a330c67cf844c62d60cf80e4e9c52a5fd91b0156af0b5479`) and the rebuilt isolated driver. After Continue the driver invalidated the headset pose for 1.2 seconds with both hand devices still connected. At 3,743 submitted pairs rendering was inactive and input stopped. At 3,785 pairs rendering was active, the pose error had cleared and input was still stopped. Neither snapshot had acknowledged a command.

Rewired reported one clean removal for tracking loss. An explicit disable and enable with yaw recenter admitted a replacement after three neutral reads. Firewatch turned 9.14° and moved forward 0.95 game units. All five stereo checkpoints, final neutral readbacks, release, deployment restoration and three original save hashes passed. All 20 raw images went to X:. SteamVR stopped and the staged copy was removed. Total elapsed time was 184.95 seconds including staging and shutdown.

Both game reference builds passed, along with 3,771 managed checks and 56 focused Python tests. Input lifecycle replay matched six Firewatch reports and one Outer Wilds report. The managed adapters exercised held input, changed identity and cleanup failure. The live dropout was Firewatch only, with neutral hands. Physical tracking and reconnect behavior remain unverified.

## Recenter command lifecycle, 2026-12-17

Run `694bb3f299164fae95ffea741e19368c` used clean revision `72edd37`, archive `UGEVR-recenter151.zip` (SHA-256 `31f3a6e7ff3fcc10c9b90823a07e112ccf4517af3202e20b60be3a8cd1cc70fa`) and the short simulated Firewatch route. Revision 1 disabled rendering and input. Revision 2 enabled VR with yaw recenter. Input initially reported waiting and then active with rendering resumed on that revision. Five submitted stereo checkpoints passed, including a 9.76° turn and 0.95 game units of forward movement. The runner observed three neutral readbacks, controller release, deployment restoration, three unchanged save hashes, runtime shutdown and staged copy removal.

The live route verifies the command sequence. The separate managed checks use a known 60° heading to verify the yaw change and preservation of height. They also reject disabled recenter commands from the external producer, preserve an enabled session edit through local shortcut cancellation and discard expired or ineligible F9 requests. Both game reference builds passed and the managed suite passed 3,684 checks. The 181 CLI checks used the preceding `context150` controller with the updated test producer. No physical keyboard or headset claim follows from these checks.

## Firewatch canvas context verification, 2026-12-17

Run `ebfdf85a1ece4d2dba5618c27d765147` used clean revision `08856bf`, archive `UGEVR-context150.zip` (SHA-256 `636d38fb0df6de0d3a9a60a6d0010a2892ec043f0146ed47bd55326739ac782b`), canted simulated eyes, scale 1.25 and a 3840 × 2160 client. The timed pause route passed seven stereo checkpoints and ten neutral input samples. The runner verified three save hashes and deployment restoration, stopped SteamVR and removed the staged copy in 194.67 seconds overall. All 28 raw captures were on X:.

The [canvas borrowing check](simulator-feedback.md#canvas-borrowing-in-smoke-captures) was added during this run and replayed after shutdown. It verified 29 root observations and three raycaster handoffs in the new session. Across 15 successful Firewatch and Outer Wilds runs, 87 checkpoints passed with 499 root observations and 272 handoffs. The original live worker report predates this additional counter.

Against the 4K `179105b8` baseline, combined eye GPU p95 went from 6.21 to 5.70 ms, total render GPU p95 from 23.24 to 23.54 ms and client p95 from 22.80 to 24.89 ms. All 357 client records exceeded 11.11 ms, including the interval after both the pose call and pose readiness through second submission. All 24 eye-only samples fit the budget. This single comparison shows no end-to-end speedup. Physical UI and gameplay acceptance remain open under #32 and #30.

## Canvas context sampling, 2026-12-17

The Release managed `--overlay-pair` fixture with one scaler and raycaster allocated 19,296 bytes through the second eye before scratch buffer reuse and 14,920 bytes afterwards. The scope adds eight bytes to the fixture without those components. Each sample still reads current component membership and property values into a separate immutable string. The fixture exercised scaler changes, raycaster removal, a throwing getter and escaped camera names. Both game reference builds and all 3,651 managed checks passed. The captures below predate this change.

## Submission timing replay, 2026-12-17

Replaying five Firewatch and five Outer Wilds stationary windows took 0.11 seconds inside Python. All previously recorded metric values matched. All 2,922 revisited records had ordered [compositor events](simulator-feedback.md#compositor-scheduling). Poses were ready before the call in 2,875. Every interval from the later of the call and pose readiness to second submission exceeded 11.11 ms. The maximum reported time inside Submit was 0.105 ms.

| Game | Records | Range of per-window p95 from WaitGetPoses call to second Submit |
| --- | ---: | ---: |
| Firewatch | 1,782 | 19.11–20.25 ms |
| Outer Wilds | 1,140 | 31.10–35.79 ms |

The recorded delays occur largely before the second submission. These offsets cannot distinguish time in the pose callback from Unity scheduling, rendering or GPU stalls.

## Firewatch desktop mode comparison, 2026-12-17

Run `b8258942991047968126b2e927c127c6` repeated the Firewatch route below with the same archive, simulated headset, 1.25 scale and 1565 × 1565 eyes. The [staged probe](simulator-feedback.md#firewatch-desktop-resolution-experiment) changed 3840 × 2160 fullscreen to a 1280 × 720 window after walking. Four client captures confirmed the smaller size. Positions after resume differed by less than 0.01 game units. All seven stereo checkpoints passed. The runner verified 11 neutral readbacks, restored fullscreen and deployment, checked three save hashes, stopped SteamVR and removed the staged copy in 164.41 seconds overall.

| Stationary interval in ms | 4K fullscreen median | 720p window median | 4K p95 | 720p p95 |
| --- | ---: | ---: | ---: | ---: |
| Before first eye | 11.81 | 5.12 | 13.19 | 7.30 |
| Both eyes | 5.39 | 8.17 | 6.21 | 9.48 |
| Full timestamp span | 16.87 | 13.44 | 18.54 | 15.26 |
| SteamVR total render GPU | 17.25 | 15.42 | 23.24 | 19.49 |
| SteamVR client interval | 18.93 | 19.82 | 22.80 | 24.73 |

All 23 full spans and 348 client intervals missed 11.11 ms. The smaller window reduced the observed pre-eye interval but did not improve client cadence. Resolution and presentation mode changed together, with one observation window each. Keep shipping defaults unchanged.

Two earlier attempts stopped before timing. Windows resizing left the game at 4K (`d567151c`). Unity resizing succeeded but changed lower-menu highlight counts (`ad69f76b`). The 720p route now checks the upper and lower regions separately and verifies Resume selection. The fresh run counted 5,997 and 5,731 highlighted pixels while paused and zero before and after. The original route retains its existing thresholds.

## Firewatch GPU intervals, 2026-12-17

The simulated Firewatch smoke run `179105b86d7645ce8ee565f0a1af05b2` used clean commit `ebe0890` and `UGEVR-span145.zip` (SHA-256 `96731ff4dce81d155e149b65757eb7424672d3537f60be681d341c9f655e061b`). With canted views and scale 1.25, seven submitted stereo checkpoints passed, including pause and resume. The runner observed ten neutral input samples, verified three save hashes, stopped the runtime and removed the staged copy in 212.28 seconds overall.

After resume, all 25 sampled pairs fit the 11.11 ms budget for eye rendering alone. All 25 exceeded it across the [full timestamp span](simulator-feedback.md#gpu-intervals-around-eye-rendering). The interval before the left scene had a median of 11.81 ms and accounted for a median 69.8% of each pair's span. The gap between eyes was zero at timestamp resolution and the final gap never exceeded 0.0021 ms. These intervals include possible idle time. They cannot identify how much time the desktop camera consumed.

| Stationary measurement | Samples | Median ms | p95 ms |
| --- | ---: | ---: | ---: |
| Both eyes | 25 | 5.39 | 6.21 |
| After pose callback to before submission | 25 | 16.87 | 18.54 |
| SteamVR client interval | 366 | 18.93 | 22.80 |
| SteamVR total render GPU | 366 | 17.25 | 23.24 |

Every SteamVR record exceeded budget on both measures. The run passed timing data validation and failed the 90 Hz comparison.

## Stationary timing replay, 2026-12-17

All eight recorded smoke windows passed compositor data checks and failed the [sampled 90 Hz comparison](simulator-feedback.md#stationary-timing). Across three Firewatch and five Outer Wilds windows, all 2,208 revisited SteamVR records exceeded 11.11 ms for both client interval and total render GPU time. The table gives 95th percentiles in milliseconds for the two latest sessions on the same `UGEVR-views141.zip` build.

| Game and last capture | SteamVR records | Unity pairs | Client | Total render GPU | Pose observation to submit | Eye GPU |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Firewatch unpause 5201 | 357 | 24 | 25.90 | 23.92 | 12.84 | 6.23 |
| Outer Wilds fullBefore 5156 | 228 | 15 | 39.09 | 30.51 | 26.84 | 18.31 |

Firewatch met the sampled eye GPU budget while missing the wider SteamVR GPU budget. The counters in these two histories included 195 records with drops and 390 with zero presentations. They cannot establish physical missed deadlines. This offline replay preserved the original timing fields and gameplay results. It did not measure physical CPU, streaming or headset presentation.

## Firewatch controller release after unpause, 2026-12-17

Run `smoke-7a87a224b93744ecace980b775219ff2` used the same clean `UGEVR-views141.zip` distribution as the Outer Wilds controller run below with simulated canted eyes, personal scale 1.25, pause comparison and timing. All seven submitted stereo pairs and 12 OpenVR probes passed. The player turned 9.66 degrees and moved 0.943 world units. Pause highlights appeared in both eyes and cleared on unpause. The maximum difference in dimming coverage was 0.77 percentage points.

The 25-event timeline and controller diagnostics confirmed three admissions, the menu handoff before loading, release and readmission across restart, and final resource removal. After unpause frame 5201 the [release audit](simulator-feedback.md#input-release) used sample 33 as a baseline. Samples 34–43 showed zero on all nine owned axes and nine public Rewired actions while the map and controller remained enabled. Four repeated reports of sample 43 during shutdown were excluded. These readings cannot establish uninterrupted neutrality between samples or prove what the game consumed.

All 357 client intervals exceeded 11.11 ms (median 19.40 ms, p95 25.90 ms). All 24 eye GPU samples were within budget (median 5.43 ms). Pose observation to submit exceeded budget in 14 of 24 samples (median 11.51 ms). Worker time was 113.61 seconds and total time was 212.80 seconds. Deployment restored, all three save hashes matched, SteamVR stopped gracefully and the staged copy was removed. All 28 raw BMPs were on X:.

## Outer Wilds controller release and stereo placement, 2026-12-17

Run `smoke-28510071f67a42c59396280cc2e2f6a4` used the same clean `UGEVR-views141.zip` distribution as the Firewatch run below with the new [input release audit](simulator-feedback.md#input-release). The canted simulator used the right-hand confirm preset and personal scale 0.625. Ten OpenVR probes agreed. All five submitted pairs passed, with 7 pixels of pressure disparity change. The largest applied transform and pre-render view axis errors were below 0.008 and 0.0034 mm respectively. The largest final UI residual was 4.131 micrometers.

The 12-event timeline showed one admission, release and final disable with no dropped events, write failures or recorded exceptions. The controller reported 20 queues and 2,060 applied state samples. It observed neutral input before removing its owned device and layout once each, with no add or removal failures. Timing after frame 5156 had 228 valid client intervals, all above 11.11 ms (median 30.63 ms, p95 39.09 ms). Ten of 15 GPU samples and all 15 pose observation to submit samples exceeded budget. The worker took 146.88 seconds and total time was 298.52 seconds. Deployment restored, six save hashes matched, SteamVR exited gracefully and the staged copy was removed. All 20 BMPs went to X:.

The Firewatch side of the new input audit passed offline on all three matrix129 Firewatch sessions, including the menu handoff and restart. The single-admission gamepad check passed on the initial controller lifetime of each matrix129 Outer Wilds log. Ten earlier smoke timelines ended disabled, but those runs did not retain the log lines needed to independently verify removal. Negative controls cover missing neutral observation, invalid ownership counts, reactivation after cleanup, wrong process and a nonterminal timeline.

## Firewatch placement, pause and unpause, 2026-12-17

Run `smoke-8f619ef6f405406987dccb024e3c71b4` used clean revision `a2104e7`, archive `UGEVR-views141.zip` (SHA-256 `893b39665d2015271f3d72413ceaf84e14d11b9c29942234b12788141a78dd06`), simulated canted eyes and hands, personal scale 1.25, pause comparison and timing. The live runner saved 12 matching OpenVR probes. All seven submitted stereo pairs passed through Continue, restart, turning 9.78 degrees, walking 0.946 world units, pausing and resuming. The maximum errors on any axis were 0.000677 mm for applied transforms and 0.001272 mm for pre-render views, rounded up. The maximum final UI residual was 1.462 micrometers.

The pause highlight appeared in both eyes and disappeared on unpause. Dimming coverage differed from the window by at most 0.72 percentage points. No solid black overlay strips leaked into the final images. All 29 captured canvas root observations matched the saved settings and skipped nine setters each. No destruction, restoration conflict or unexpected geometry change was reported.

The stationary window followed unpause frame 5026. All 24 eye GPU samples were within 11.11 ms (median 5.43 ms). Pose observation to submit exceeded that budget in 11 of 24 samples (median 10.92 ms). All 360 client intervals were valid and above budget (median 19.20 ms, p95 24.62 ms). Median restoration took 0.53 ms. The earlier Firewatch run stopped after walking, so these results cannot isolate the effect of the setter changes.

Worker time was 116.67 seconds and total time was 216.37 seconds. The deployment restored, all three save hashes matched, SteamVR exited gracefully and the staged copy was removed. All 28 raw BMPs were on X:. Offline replay subsequently verified the new timing report fields against walk, unpause and campfire records.

## Smoke placement replay, 2026-12-17

The short runner now checks applied transforms, pre-render camera views and the UI slice alongside the submitted pixels at each checkpoint. Offline replay used nine successful smoke sessions. The original workers had logged OpenVR probes without saving separate files, so temporary replay directories used the valid probe records whose renderer and focus matched the session receipt. Source evidence remained unchanged.

| Game | Runs | Submitted pairs | Maximum transform axis error (mm) | Maximum view axis error (mm) | Maximum final UI residual (µm) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Firewatch | 3 | 17 | 0.000676 | 0.001271 | 1.462 |
| Outer Wilds | 6 | 30 | 0.014335 | 0.005322 | 5.672 |

All 47 pairs passed, including the Firewatch pause and unpause checkpoints. Complete submission audits took 0.37–0.54 seconds per Outer Wilds session and 1.28–2.49 seconds per Firewatch session, excluding setup. Negative controls independently displaced an eye transform, a pre-render view and a UI view by 1 mm. The audit rejected each change. Additional controls rejected a foreign renderer and inconsistent probe transforms. This replay did not launch a game, measure frame pacing or test physical tracking.

## Canvas restoration coverage in Outer Wilds, 2026-12-17

Run `smoke-55bd8bf9b2e94e038d840104dc27f064` used clean revision `473861d`, archive `UGEVR-canvas139.zip` (SHA-256 `0e43edd87c06c14cbbb97271f0ae8065b39c3c51cb5f0e2884e785a00eda2e59`), simulated canted eyes, right-hand confirm and 0.625 scale. All five submitted pairs passed with a 9-pixel pressure disparity change. Both projection records matched the previous stationary overlay run at every checkpoint. No selected objects were reported destroyed and no restoration conflicts or unexpected geometry changes were recorded.

The diagnostic field `matchingCanvasSettings` counts roots where all nine settings matched after restoring the borrowed fields. It was 0/9 on the expedition menu and 1/8 on each of walk, roast, partialBefore and fullBefore. Only four of 41 root observations skipped those setters. These capture counts do not establish how often the stationary frames took the same path.

| Camp measurement | Before (e114db7) | With settings comparison (473861d) |
| --- | ---: | ---: |
| Restoration median (ms) | 5.87 | 6.28 |
| Restoration excluding both rectangle loops, per-frame median (ms) | 3.82 | 4.08 |
| Pose observation to submit median (ms) | 20.31 | 21.01 |
| Client median / p95 (ms) | 29.98 / 33.98 | 31.69 / 39.32 |
| Client intervals within 11.11 ms | 0/237 | 0/222 |
| Combined eye GPU samples above 11.11 ms | 14/16 | 11/14 |

All 222 intervals were valid and no sampling slots were skipped. The comparison shows no live speedup. A single window per build cannot attribute the difference to the settings check. Worker time was 144.49 seconds, 299.85 seconds including staging and shutdown. All six save hashes matched, deployment restored, the runtime stopped and the copy was removed. All 20 raw BMPs went to X:.

### Follow-up managed check

Because 37 of 41 root observations used full restoration, a subsequent edit reused setter delegates and deferred diagnostic label construction until an exception. The same warm single-root fixture with a changed reference pixel density allocated 2,528 bytes through restoration and rebuild on `473861d` and 880 bytes after the edit. The unchanged fixture went from 1,304 to 880 bytes. An injected sorting setter failure retained its diagnostic label and the later scale setter restored the saved value. All 3,651 managed checks passed and both reference builds compiled cleanly. The game run above predates this edit.

## Depth-slice canvas restoration, 2026-12-17

The managed `--overlay-pair` fixture compared the same unchanged canvas before and after skipping redundant settings writes. Render mode, world camera and plane distance are always restored first. For a depth slice, the other nine settings are compared as a group after those writes. An exact match avoids nine setters per unchanged root. Any difference triggers the full ordered restore. A failed read also triggers the full restore and records a conflict. The standard overlay path still writes every setting.

With the same fixture on Release builds, the unchanged root went from nine settings writes on `628427f` to zero. Warm restoration and rebuild allocations fell from 2,496 to 1,304 bytes with either one or 2,711 rectangles on that root. Checks covered a render-mode callback changing the last setting, a failed comparison with a pending scale change, and a rebuild modifying a previously matching setting. Both rectangle checks and both desktop rebuilds remain in place.

All 89 focused checks and 3,645 full managed checks passed. Firewatch and Outer Wilds reference builds compiled cleanly. The placement replay passed 14 checks and the negative timing control reproduced the earlier rejection. The measurements cover managed stand-ins. The stationary game timings below predate this change.

## Outer Wilds stationary overlay timings, 2026-12-17

Run `smoke-02848e09aee446a58d43835594d3e914` used clean revision `e114db7`, archive `UGEVR-stages137.zip` (SHA-256 `3485778adcf7f71c39d67d101a279aa0de267ab88e4a50be1f9254ec1a66c026`), canted simulated eyes, right-hand confirm and 0.625 scale. All five submitted pairs passed. The pressure change produced 7 pixels of disparity. Both projection records at all five checkpoints matched the earlier focused run on `24d637c`. The worker took 144.81 seconds, 297.01 seconds with staging and shutdown. Deployment restored, all six save hashes matched, SteamVR stopped gracefully and the test copy was removed. All 20 BMPs went to X:.

The [stationary timing report](simulator-feedback.md#stationary-timing) matched 16 campfire samples by generation and frame with no skipped slots. Times below are elapsed milliseconds. For each frame, subtract the two named subintervals from the enclosing stage to obtain the remainder. Each column reports its own median.

| Stage | Total | First subinterval | Second subinterval | Remainder |
| --- | ---: | --- | --- | ---: |
| Preparation | 5.49 | Inventory 2.75 | Panel preparation 2.25 | 0.51 |
| Eye rendering | 8.97 | Scene cameras 5.54 | UI cameras 1.80 | 1.64 |
| Restoration | 5.87 | Rectangle restoration 1.06 | Final rectangle verification 0.99 | 3.82 |

The two rectangle loops together took a median 2.08 ms. The larger 3.82 ms remainder includes canvas property restoration, layout rebuilds, camera restoration and other cleanup. This run cannot attribute that time to one operation. Preserve both geometry checks when investigating that remainder.

All 237 client intervals were valid and above 11.11 ms, with median 29.98 ms and p95 33.98 ms. All 16 pose observation to submit intervals exceeded budget (median 20.31 ms), as did 14 of 16 combined eye GPU samples (median 12.31 ms). Scene and UI GPU medians were 7.96 and 3.90 ms. GPU work can overlap main-thread intervals. This instrumented run establishes a breakdown only.

## Per-pair eye calibration, 2026-12-17

Revision `bbe3d08` reads projection tangents and eye-to-head transforms once per eye before panel preparation. A pair with full-view coverage and both depth slices now requests two projections and two transforms instead of six and four. Scene and UI frusta still use their own near and far planes. The independent capture diagnostic still reads the live runtime. The managed OpenVR fixture checked asymmetric frusta, canted rotations, calibration changes between pairs, invalid inputs and zero warm allocations for the two-eye snapshot. All 3,639 managed checks passed, both reference builds compiled and the 14 placement replay checks passed. The matrix129b timing replay retained its expected rejection.

Run `smoke-55b406d39e394548bf69972083a1465c` used `UGEVR-optics136.zip` (SHA-256 `3fb0fc61b2942f41f808e71e5a8d734d8cea1de710e04e4843a64c9b225aecad`) with simulated canted eyes, right-hand confirm and Outer Wilds scale 0.625. All five submitted pairs passed, including the 8-pixel pressure disparity change. Both eyes' recorded raw tangents and pre-render projection matrices matched the earlier focused run on `24d637c` exactly at expedition, walk, roast, partialBefore and fullBefore.

| Camp observation | Earlier focused run | Per-pair calibration |
| --- | ---: | ---: |
| Client median / p95 (ms) | 31.15 / 35.32 | 31.32 / 38.69 |
| Client within 11.11 ms | 0/228 | 0/225 |
| Pose observation to submit median (ms) | 21.65 | 20.69 |
| Eye GPU median (ms) | 12.20 | 12.08 |
| Eye GPU above 11.11 ms | 12/15 | 11/14 |

All 225 intervals were valid and no GPU sampling slots were skipped. All 14 main-thread observation-to-submit samples exceeded 11.11 ms. The two builds also differ in overlay context sampling. This comparison shows no end-to-end speedup. The worker took 144.03 seconds, 296.19 seconds including staging and shutdown. Deployment restored, SteamVR exited gracefully, all six save hashes matched and the staged copy was removed. All 20 raw BMPs went to X:.

## Firewatch focused timing, 2026-12-17

Run `smoke-b75020ef36fb4c2cb81dd93ae5aabfcd` used clean revision `036ddde`, archive `UGEVR-context135.zip` (SHA-256 `db105a4113d67c6e72e96c9992a8e3100acc05b80702aba3b2f09884f7ec4f28`), simulated canted eyes and hands, and personal scale 1.25. All five submitted pairs passed through Continue, restart, turn and walk. The view turned 9.50 degrees and advanced 0.95 world units. Overlay counts ranged from 225 to 637 rectangles. The worker took 91.52 seconds including timing, 192.14 seconds with staging and shutdown. Deployment restored, SteamVR exited gracefully, all three save hashes matched and the staged game was removed. All 20 raw BMPs went to X:.

| Walk measurement | Three matrix129 runs on e2b45d4 | Focused run on 036ddde |
| --- | ---: | ---: |
| Client median (ms) | 19.41–19.93 | 19.78 |
| Client p95 (ms) | 23.38–25.39 | 24.49 |
| Client intervals within 11.11 ms | 0/1,056 | 0/351 |
| Combined eye GPU median (ms) | 5.25–5.48 | 4.95 |
| GPU samples above 11.11 ms | 0/71 | 0/23 |
| Pose observation to submit event median (ms) | 11.41–12.08 | 11.66 |
| Observation to submit samples above 11.11 ms | 48/71 | 16/23 |

All 351 client intervals were valid. The 23 GPU records matched main-thread rows with zero skipped slots and no Unity frame boundary between pose request and rendering. Median request to acknowledgement was 20.45 ms. Stage medians were 5.50 ms from pose queue to observation, 2.21 ms preparation, 8.81 ms eye rendering, 0.63 ms restoration and 3.03 ms from submit event to observed acknowledgement. The client median remained inside the earlier range. These runs do not establish a frame-rate gain from reducing allocations.

Offline replay computed the observation-to-submit interval per frame for both games. The Outer Wilds focused run below measured 21.65 ms median, with 15 of 15 above budget. Even excluding the time before pose observation and after submission, the main-thread path exceeded the budget in most samples in both games. This includes engine waits and can overlap GPU work. The samples do not attribute the delay to a specific callback.

## Overlay context sampling, 2026-12-17

The Outer Wilds capture at frame 4799 in the focused run below contained eight original canvas contexts. The injector samples the initial scaler and raycaster properties and checks them again before and after each eye render. The managed `--overlay-pair` fixture models one root with both components, from construction through the second post-render observation, excluding disposal. With the same fixture on Release builds, warm allocations fell from 50,448 bytes on `f6c2c77` to 19,288 bytes (62%) by writing escaped fields directly to a single builder per observation and reusing the field names.

The fixture detects a scaler value change during the first eye and raycaster removal during the second. It also checks escaping and a failing property getter. All 3,631 managed checks passed and both game reference builds compiled cleanly. The fixture uses managed stand-ins for Unity components. It does not measure game frame time or predict savings across the eight live roots.

## Outer Wilds focused timing, 2026-12-17

Run `smoke-62aefa2e587e4220a6d6e3eee6a3c56d` used the overlay build below with simulated canted controllers, right-hand confirmation and 0.625 personal scale. All five submitted stereo checkpoints passed, including an 8-pixel disparity change. The overlay contained 2,711–2,825 rectangles.

| Camp measurement | Three matrix129 runs on e2b45d4 | Focused run on 24d637c |
| --- | ---: | ---: |
| Client median (ms) | 31.35–32.68 | 31.15 |
| Client p95 (ms) | 38.19–42.71 | 35.32 |
| Client intervals within 11.11 ms | 0/651 | 0/228 |
| Combined eye GPU median (ms) | 12.59–13.37 | 12.20 |
| GPU samples above 11.11 ms | 38/41 | 12/15 |
| Pair preparation median (ms) | 5.69–6.05 | 5.60 |
| Pair restoration median (ms) | 6.15–6.63 | 5.81 |

All 228 client intervals were valid. All 15 GPU samples matched Unity frames. Scene and UI GPU medians were 7.73 and 4.90 ms. Median request to acknowledgement took 31.04 ms, pose to tick 6.96 ms, eye rendering on the main thread 9.47 ms and submit acknowledgement 3.36 ms. Preparation and restoration include work beyond UI. Medians cannot be summed and CPU and GPU work can overlap. The GPU passes alone exceeded the 90 Hz budget in most samples. The focused checkpoint preceded the controller restart and the matrix samples followed it at different viewpoints. These measurements cannot isolate the effect of reducing allocations.

Two earlier attempts produced no comparable timing. The right roasting tip reached x=554 in `smoke-ad86cba360f64039b3c7436d5740620c`. Moving the sample boundary from 560 to 520 recovered 9 pixels of disparity with areas 785 and 774. All 40 archived pressure pairs passed replay. In `smoke-c102e14be3404e5baecca967b2f1e1fb`, title confirmation stopped on 194 bright pixels against 184 ± 8. Checking the 15 arrow and lettering groups with proportional pixel tolerance accepted 18 recorded eyes and rejected 54 shifted controls. All three attempts stopped gracefully, preserved the six original save hashes and removed the temporary save copy.

## Overlay child query storage, 2026-12-17

The [focused managed overlay fixture](simulator-feedback.md) measured a warm pair with 2,711 rectangles and 2,710 renderers. Fresh child query arrays cost 44,552 managed bytes for the inventory, versus 1,104 bytes with the reusable lists in `24d637c`. With one rectangle and no renderers the corresponding figures were 1,192 and 1,104 bytes. The fixture models returned storage on .NET 10. These figures do not measure Unity heap traffic, GPU time or frame rate. Each root still gets three fresh searches including inactive children. Temporary references are cleared after every root and on failure.

The injector built against both test games. The Firewatch-reference distribution `UGEVR-overlay132.zip` had SHA-256 `c98c079473a598d8111562bafcb097006b064d69c92fc269a15e819305f14af2`. An initial Outer Wilds launch stopped at the title before confirmation because the right-eye highlight crossed a broad pixel-count threshold. Both eyes showed New Expedition. The runner now checks each arrow and three text regions separately. Offline selection checks accepted twelve captured eyes and refused 36 shifted images.

The same archive then passed the Outer Wilds smoke route in `smoke-c7845685799a47c39340d4adf2d74d3e` at 0.625 scale. Both the earlier `f8433d1` smoke and this run found 9 roots, 2,825 rectangles and 14 protected inactive canvases at the title, then 8 roots, 2,711 rectangles and 11 protected inactive canvases at camp. All five stereo pairs matched the submitted textures with visible UI in both eyes, restored camera state and no geometry conflicts. Trigger extension changed disparity by eight reference pixels. Both attempts restored deployment and the six original save hashes matched. A Firewatch live run and a cadence comparison were outside this focused check.

## Matrix129 full regression, 2026-12-17

**Gameplay passed. Timing failed.** The corrected archive below ran three processes per game (`fw-matrix129{a,b,c}` and `ow-matrix129{a,b,c}`). All 222 pairs passed placement, view and stereo submission checks. No Unity exceptions, timeline drops or capture write failures were recorded. All nine save hashes matched after each exit. All 888 raw files went to X:. Disposable copies were removed after restoration.

Eleven of twelve stationary windows passed timing validation. Outer Wilds b at the platform had zero client intervals at frames 10920, 10922 and 10986–10988 and zero total render GPU time at 10985. Keep this as a failed timing window. Median client intervals were 19.41–20.04 ms for Firewatch and 31.04–41.53 ms for Outer Wilds. 77 of 80 Outer Wilds eye GPU samples exceeded 11.11 ms.

From process start to the stop receipt, Firewatch took 186.49, 180.76 and 179.23 seconds and Outer Wilds took 320.85, 333.15 and 324.19 seconds. Total process time was 25.41 minutes excluding staging, runtime setup and audit. Physical validation remains outstanding.

## Outer Wilds eye placement follow-up, 2026-12-17

**One fresh expedition passed** on revision `e2b45d4` in `ow-matrix129a` (PID 60264). The development archive SHA-256 was `928d4b284ec5f1eff4709ed64ef03f6e9d93cd0c2874ee218754947e4beb1cc4`. It passed 181 CLI checks and distribution verification. The same saved 0.625 scale, canted eyes, simulated hands and opt-in cloud guard were used.

All 53 stereo pairs passed, including trigger extension before and after restart. Maximum absolute errors were 0.00001308 on X, 0.00000443 on Y and 0.00001568 on Z. Both tracking sweeps and the return to title passed. All 212 raw images went to X:. Deployment hashes and all nine save hashes matched after exit. This is the first Outer Wilds run included in the six-launch result above.

```powershell
python diagnostics/verify_outer_world.py dist/UGEVR-matrix129.zip evidence/matrix129/ow-matrix129a --analog --canted --render-scale 0.625
```

## Six simulated launches with saved settings, 2026-12-17

**Matrix128 failed strict eye placement in one of six runs.** The archive identified below produced 226 stereo pairs in Firewatch runs `fw-matrix128{a,b,e}` and Outer Wilds runs `ow-matrix128{d,b,c}`. Every pair matched the submitted textures. Render-view checks passed throughout. There were no Unity exceptions, timeline drops or write failures. All deployments restored and all nine save hashes matched.

In `ow-matrix128d` frame 6332 the right eye landed at Z 0.296157837 instead of 0.296179210. The absolute error exceeded the 0.000020 per-axis limit. The managed replay reproduces the captured position. Revision `e2b45d4` retries the undoubled residual when the doubled step fails and the residual exceeds the noise floor. It reduces all three errors below 0.000010 in the replay. The original run remains a failure.

Firewatch median client intervals ranged from 19.28 to 19.63 ms and Outer Wilds from 30.11 to 32.07 ms. All 89 Outer Wilds combined eye GPU samples exceeded the 11.11 ms budget. Timing data passed the completeness checks. Physical play and 90 Hz remain unverified.

Two additional Firewatch attempts were excluded. Run c recorded just one held sample for a 160 ms tap. Run d captured an extra pair when a status read hit a sharing violation before input. The script now checks the underlying Windows error and retries only the read. For menu taps it uses `VRProbe --controller-window --short-pulse` with the expected PID and start ticks. This allows up to 50 Hz for six seconds instead of 20 Hz for fifteen seconds. Both modes cap samples at 300. Run e recorded five samples each for Down and Up and thirteen for Resume, with neutral baseline and release.

## Outer Wilds preset with saved resolution, 2026-12-17

**One complete expedition and one title test passed.** Revision `56ae8ce` produced `UGEVR-matrix128.zip` (SHA-256 `fe9de251c54c67fba60c7aa4b26aa3fc978df653460e9b10b4e952e99b5cec12`). Both launches used simulated hands, canted eyes, `outer-wilds-right-confirm-v1`, the opt-in cloud guard and personal revision 1 with only `Rendering.RenderScale=0.625`. A mismatched Firewatch profile was rejected before session creation.

* `evidence/matrix128/ow-matrix128c` (PID 28368) allocated 783 × 783 per eye with preset tracking at 0.875 units per meter, retained tilt and camera slot 2. All 55 pairs passed placement, render-view and submitted-pixel comparisons. Trigger pressure across VR restart, recentering, both tracking sweeps, desktop checks, elevator prompt and title return passed. The guard intervened once.
* `evidence/matrix128/ow-matrix128a` (PID 17248) used `--render-scale 0.75` to override the saved value. A session file supplied 1 unit per meter, slot 1 and offset (15, 25, −50) mm. The preset supplied tilt and slots 2 and 3. All eight title pairs passed submission checks at 939 × 939. All seven tracking poses passed transform, render-view and camera restoration checks.

At the lower resolution, median client frame intervals were 30.76 ms at camp and 30.11 ms at the elevator. Combined eye GPU medians were 12.27 and 13.18 ms. All 31 samples exceeded 11.11 ms. One run at different viewpoints cannot establish a speedup over the 0.75 runs below.

The world verifier samples the same 939-pixel reference grid of rays at both resolutions. Pixel counts and disparities refer to this grid. The original eye dimensions, render scale and submitted textures are checked separately. To repeat the expedition audit while raw captures are available, run

```powershell
python diagnostics/verify_outer_world.py dist/UGEVR-matrix128.zip evidence/matrix128/ow-matrix128c --analog --canted --render-scale 0.625
```

Both deployments restored, all nine save hashes matched after each exit and the isolated runtimes closed gracefully. The revised verifier also passed the previous 220-pair matrix125 report.

## Firewatch startup render scale, 2026-12-17

**Two Firewatch title launches applied [saved render scale](profiles.md#saved-render-scale).** Revision `6037b0e` produced `UGEVR-profile127.zip` (SHA-256 `c0feac6dcedc0cdc6e4295e39dcfed349abf57bf8bab30c30170e7d909c72870`). Both used a disposable personal profile for `steam:383870`, the `slice-copy-tilt-fov-v1` render preset, simulated canted eyes, retained game tilt and 1.25 tracking units per meter. Neither launch supplied a game preset or command-line render scale.

| Session under `evidence/profile127` | PID | Personal revision | Scale | Recommended per eye | Allocated per eye | Captured pairs |
| --- | ---: | ---: | ---: | --- | --- | ---: |
| fw-profile127a | 33544 | 3 | 0.75 | 1252 × 1252 | 939 × 939 | 9 |
| fw-profile127b | 54092 | 4 | 1.25 | 1252 × 1252 | 1565 × 1565 | 8 |

Saving revision 4 while the first game was active left its status and subsequent captures at revision 3 dimensions. The second launch applied revision 4. Both receipts identified the personal layer. All 26 deployed payload hashes matched the archive in each run. All 17 captures matched the expected eye dimensions and passed panel copy, camera restoration and submitted-pixel checks. Both tracking sweeps restored the camera at all seven checkpoints. Deployment and nine save hashes matched after each exit. The isolated runtime exited gracefully.

The packaged controller passed 180 CLI checks. The live test covers startup resolution and title rendering. The six gameplay runs below used the earlier archive.

## Overlay position reads, 2026-12-17

**All six launches passed simulated gameplay checks on the same archive.** Revision `28d42fe` produced `UGEVR-matrix125.zip` (SHA-256 `be59e1c889f99ced73fea2db34c2b54539918232b70978768c2ff0e97744f7a4`). The verifier checked 26 payload files. Parsed post-test configurations matched matrix124 for each game. Both games used canted eyes and simulated hands.

| Game | PIDs in suffix order a, b, c | Pairs | Median client intervals |
| --- | --- | ---: | ---: |
| Firewatch | 44856, 28096, 56884 | 21 + 21 + 21 | 19.61–19.85 ms |
| Outer Wilds | 50860, 53228, 54368 | 53 + 52 + 52 | 30.49–32.02 ms |

Firewatch used `firewatch-observed-menu-v1` at 1.25 scale. All three runs loaded Continue, turned, walked, navigated the pause menu and resumed gameplay. Outer Wilds used `outer-wilds-right-confirm-v1` at 0.75 scale. Run c was the first expedition. The opt-in cloud guard skipped one destroyed cloud each in b and c and none in a. Trigger pressure across restart, elevator prompts and title return passed in all three.

All 220 pairs passed placement, render-view and submitted-pixel checks. All 63 tracking checkpoints restored the camera. Recenter, desktop and VR restart checks passed. Timelines recorded zero exceptions, drops or write failures. Each deployment restored and all nine save hashes matched after each run. The 880 raw BMPs went to X: with none in local sessions. Isolated runtimes exited gracefully and disposable copies were removed.

In both test games, the Unity CoreModule getter for `anchoredPosition3D` reads anchored XY and local Z. The overlay now shares that local position read within each observation. It still reads fresh values at admission, before restoration and after the desktop rebuild. The managed fixture checks three local reads per unchanged descendant across 2,710 descendants, avoiding 8,130 redundant reads per pair.

| Checkpoint | Baseline preparation (ms) | Revised (ms) | Baseline restoration (ms) | Revised (ms) |
| --- | ---: | ---: | ---: | ---: |
| Firewatch Continue | 1.98–2.17 | 2.02–2.13 | 0.53–0.57 | 0.55–0.58 |
| Firewatch walk | 1.99–2.20 | 2.04–2.06 | 0.55–0.58 | 0.56–0.57 |
| Outer Wilds camp | 5.59–5.97 | 5.34–5.39 | 6.21–6.45 | 5.92–6.42 |
| Outer Wilds elevator | 5.49–5.99 | 4.99–5.64 | 5.95–6.30 | 5.76–6.09 |

Ranges span three run medians per build from `diagnostics.measure_eye_gpu.summarize` using each checkpoint eye timing file and game log. Camp preparation was lower across all three runs. Other ranges overlap and viewpoints vary. All 90 Outer Wilds combined eye GPU samples exceeded 11.11 ms. Timing histories passed validation. Sustained 90 Hz and physical gameplay remain open.

Reproduce `evidence/matrix125-six.json` while the raw captures are retained.

```powershell
$names = 'fw-matrix125a','fw-matrix125b','fw-matrix125c','ow-matrix125a','ow-matrix125b','ow-matrix125c'
$folders = @($names | ForEach-Object { "evidence/matrix125/$_" })
$canted = @($names | ForEach-Object { '--canted-session'; $_ })
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-matrix125.zip @folders --outer-world @canted --check-desktop --check-ui --check-timing --require-firewatch-recenter --require-outer-history --require-firewatch-history
```

## Six simulated launches after position refinement, 2026-12-17

**All six gameplay and timing-data checks passed. Physical gameplay and sustained 90 Hz remain open.** Clean revision `90e9e83` produced `UGEVR-matrix124.zip` (SHA-256 `db8a405bc117e1036a2621c28d9a49d04e1ba17ab81ee7107d77e4a90a85403b`). The same archive supplied all 26 payload files for both games. Tests used an isolated SteamVR runtime with simulated hands and canted eyes.

| Game | Processes in run order | Pairs | Median client frame intervals across checkpoints |
| --- | --- | ---: | ---: |
| Firewatch | 19416, 57540, 14824 | 21 + 21 + 21 | 19.17–20.20 ms |
| Outer Wilds | 57528, 50504, 52140 | 54 + 53 + 52 | 30.47–32.45 ms |

Firewatch used `firewatch-observed-menu-v1` at 1.25 scale for Continue, recentering, turning, walking, pause navigation and Resume. Outer Wilds used `outer-wilds-right-confirm-v1` at 0.75 scale with `OuterWildsDestroyedCloudGuard = true`. Each expedition exercised roasting, partial and full trigger pressure across VR restart, the elevator prompt and return to title. The game-specific guard skipped one destroyed cloud per expedition. The recorded failure below remains the direct replay test for the new position correction.

All 222 pairs passed strict placement, render-view and submitted-pixel comparisons. All 63 tracking checkpoints restored the camera. The desktop checks passed and timelines contained no exceptions, drops or write failures. All six deployments restored, nine save hashes matched after each exit, and both isolated runtimes exited gracefully. All 888 raw BMPs went to X:. The disposable game copies were removed.

The timing verdict checks data integrity. All 87 measured Outer Wilds GPU samples exceeded the 11.11 ms budget for both eyes combined. These diagnostic runs do not establish headset performance, controller ergonomics or compatibility with other games.

Reproduce the local report `evidence/matrix124-six.json` while the raw captures are retained.

```powershell
$names = 'fw-matrix124a','fw-matrix124b','fw-matrix124c','ow-matrix124a','ow-matrix124b','ow-matrix124c'
$folders = @($names | ForEach-Object { "evidence/matrix124/$_" })
$canted = @($names | ForEach-Object { '--canted-session'; $_ })
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-matrix124.zip @folders --outer-world @canted --check-desktop --check-ui --check-timing --require-firewatch-recenter --require-outer-history --require-firewatch-history
```

## Three assisted Outer Wilds launches, 2026-12-17

**Two of three expeditions passed strict gameplay verification.** Clean revision `772e1a4` produced `UGEVR-matrix123.zip` (SHA-256 `0785b5001d2cab1c059131b0864616483e8948c63646fbc1203a0a4b8e7d4c39`). Each fresh process used simulated hands, canted eyes, right-hand confirm, scale 0.75 and the opt-in guard described below. Local reports are `evidence/ow-matrix123{a,b,c}-report.json`.

| Run | PID | Stereo pairs | Destroyed clouds skipped | Median client interval at camp / elevator | Placement |
| --- | ---: | ---: | ---: | --- | --- |
| a | 46032 | 54 | 1 | 32.29 / 31.52 ms | Right eye missed at frame 6279 |
| b | 53656 | 55 | 1 | 32.27 / 30.63 ms | Passed |
| c | 50640 | 51 | 0 | 31.84 / 31.43 ms | Passed |

All 160 pairs passed render-view and submitted-pixel checks. All three runs passed tracking sweeps, trigger pressure before and after VR restart, desktop checks, the elevator interaction and return to title without a logged exception. Timing histories passed validation but exceeded the 11.11 ms budget. Each deployment restored, nine save hashes matched after each run, and 640 raw BMPs went to X: with none in the local sessions. The isolated runtime exited gracefully. Physical gameplay remains unverified.

The right eye at full extension after restart missed by 0.00002326 world units. The managed replay in `OuterEyeReplay.Right6279` reproduces the recorded position. Full and dominant-axis corrections increase the distance in this hierarchy. A final bounded attempt using twice the remaining components reduces the replay error below 0.000012 world units. This change follows the archive tested above and requires a fresh live run.

## Outer Wilds cloud teardown guard, 2026-12-17

**One assisted expedition passed the gameplay and timing data checks.** Development archive `UGEVR-moon122.zip` (SHA-256 `4da601357d04e90038e26bcf2559e7bf96bc190035d119ebe44623e112187762`) added the [opt-in compatibility setting](session-controller.md#test-game-presets) to `fd5bc4b`. Session `evidence/moon122/ow-moon122a` (PID 54868) used the same canted simulator, right-hand confirm and 0.75 scale as matrix119. Local report `evidence/ow-moon122a-report.json` covers the expedition.

The tested Assembly-CSharp.dll has SHA-256 `0ef96f7ff2c37ff95012bb881c760c28e0fa2f60731945c61b7cc6b30deace87` and module ID `995fa289-c662-4f44-9176-33f00ebf2052`. In that build, QuantumMoon.Awake detaches the outer cloud transform at IL_00b7–00bd. OnDisable only retrieves its game object and deactivates it. The failing getter at IL_0006 matches the stack in matrix119 and in the earlier control without UGEVR. The guard checks both assembly identifiers. A destroyed wrapper makes deactivation impossible.

The log recorded installation, one destroyed-cloud skip between reference cleanup and title camera selection, and removal. No exceptions, timeline drops or write failures were recorded. The combined verifier reports assistance separately, rejects mixed assistance across Outer Wilds launches and keeps the original exception gate.

All 54 stereo pairs passed placement, render-view and submitted-pixel comparisons. Both tracking sweeps, pressure checks before and after VR restart, desktop samples, elevator prompt and return to title passed. Median client intervals were 32.33 ms at camp and 31.60 ms at the elevator, above the 11.11 ms budget. The assembly hash was unchanged after exit, deployment restored, nine save hashes matched and all 216 raw BMPs were on X:. This run does not establish repeatability, physical compatibility or a new six-launch result.

## Six-launch matrix119 audit, 2026-12-17

**Gameplay and timing failed separately.** Clean `12f0db5` archive `UGEVR-matrix119.zip` (SHA-256 `0a1a74f72ad9f48755b17e06c1cbb0a4c0d2517e66ddd03d929feac1c67d768e`) ran with canted simulated eyes and two simulated hands. The three passing Firewatch runs below used the observed menu preset at 1.25 scale. Outer Wilds used right-hand confirm, 0.75 scale and 0.875 units per metre. These were separate launches with the same 26 payload files. No physical gameplay was tested.

All 227 stereo pairs passed placement, render-view and submitted-pixel comparisons. Desktop checks and all 63 tracking checkpoints passed. The three Outer Wilds expeditions included partial and full stick extension before and after restarting VR, recenter, cancel, elevator keypad prompt, camera changes, Pause and return to title. Steering adjustments varied by approach and are included in the counts.

| Outer Wilds session | PID | Pairs | Median client ms at camp / elevator | Failure |
| --- | ---: | ---: | ---: | --- |
| ow-matrix119a | 32048 | 57 | 32.86 / 31.38 | Camp history contains zero GPU time at 9222 and zero client intervals at 9223–9226 |
| ow-matrix119b | 54756 | 55 | 32.24 / 30.79 | QuantumMoon.OnDisable after reference cleanup |
| ow-matrix119c | 58180 | 52 | 31.54 / 32.35 | QuantumMoon.OnDisable before reference cleanup |

Both exceptions show UnityEngine.Component.get_gameObject. Run b logged reference cleanup at line 2351, the exception at 2354 and the title camera at 2371. Run c logged the exception at 2130, cleanup at 2139 and the title camera at 2152. The verifier now records the first cleanup after an exception as well as the last one before it, bounded by the surrounding camera selections. This ordering does not establish causation. The earlier control without UGEVR reproduced the stack. Both failures remain in the verdict.

Of 85 matched Outer Wilds eye GPU samples, 83 exceeded 11.11 ms. A valid timing history is a data quality check and does not imply 90 Hz playback. All six timelines had zero drops and write failures. The three Outer Wilds sessions stored 656 raw BMPs on X: and none inside their session directories. Deployments restored, the nine original save hashes matched and the isolated SteamVR runtime exited gracefully.

Reproduce from the local captures with the following PowerShell command. Exit code 1 is expected for these recordings.

```powershell
$names = 'fw-matrix119a','fw-matrix119c','fw-matrix119d','ow-matrix119a','ow-matrix119b','ow-matrix119c'
$folders = @($names | ForEach-Object { "evidence/matrix119/$_" })
$canted = @($names | ForEach-Object { '--canted-session'; $_ })
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-matrix119.zip @folders --outer-world @canted --check-desktop --check-ui --check-timing --require-firewatch-recenter --require-outer-history --require-firewatch-history | Set-Content evidence/matrix119-final.json -Encoding utf8
```

## Firewatch repeat launches on matrix119, 2026-12-17

**Three of four simulated launches passed the Firewatch gameplay checks.** All used the clean archive and settings below. The local sessions are under `evidence/matrix119`. The passing records in `evidence/firewatch119-summary.json` have distinct processes, start times, deployments and run IDs, with matching payload, game executable hash, Unity version, game preset, render preset and scale.

| Session | PID | Tap duration | Held samples Down / Up / Confirm | Median client ms Continue / Walk |
| --- | ---: | ---: | ---: | ---: |
| fw-matrix119a | 7164 | 140 ms | 2 / 2 / 6 | 20.93 / 19.61 |
| fw-matrix119b | 38300 | 140 ms | 2 / **1** / 6 | 19.83 / 19.88 |
| fw-matrix119c | 49020 | 160 ms | 2 / 2 / 6 | 20.09 / 19.74 |
| fw-matrix119d | 360 | 160 ms | 3 / 3 / 6 | 19.71 / 19.72 |

In run b, both eyes showed Resume after Up, but the receiver was neutral at 4 ms, held at 67 ms and neutral at 130 ms relative to the estimated command origin. The verifier rejects this recording. The simulator script now uses 160 ms vertical taps. Both subsequent runs moved one row per tap, with two or more held samples and neutral input before and after. The verifier retains the same criteria for earlier 140 and 220 ms recordings. No injector input binding changed.

Runs a, c and d passed Continue, recentering, restart, turning, walking, Pause, menu navigation and return to gameplay. All 63 pairs passed placement, render-view, panel copy and submitted pixel comparisons. All 21 tracking checkpoints passed. Active, disabled and resumed desktop samples were 3840 × 2160. One of 138 matched GPU eye intervals exceeded 11.11 ms. Full client cadence still missed 90 Hz.

Runs b, c and d each generated 84 external BMPs and 126 session PNGs. All three deployments restored, the nine save hashes matched and SteamVR exited gracefully. These runs cover the Firewatch portion of the simulation only. Use a, c and d for the combined audit with three Outer Wilds launches from the same archive.

## Firewatch depth-slice inventory and timing, 2026-12-17

Clean build `12f0db5`, archive `UGEVR-matrix119.zip` (SHA-256 `0a1a74f72ad9f48755b17e06c1cbb0a4c0d2517e66ddd03d929feac1c67d768e`), ran with the canted simulator, observed controller layout, `firewatch-observed-menu-v1` and 1.25 render scale. Local session `evidence/matrix119/fw-matrix119a` used PID 7164. This is one simulated launch.

* Continue loaded gameplay. Recenter, disable, re-enable, turning and walking passed. The active, disabled and resumed desktop samples and all Unity captures were 3840 × 2160.
* Both eyes showed Resume, Save Game, Resume and then gameplay. OpenVR observed two held samples each for Down and Up and six for Confirm, with neutral baselines and releases. All seven tracking checkpoints passed. All 21 pairs passed placement, render-view, panel copy and submitted pixel comparisons.
* The timeline recorded 25 events without exceptions, drops or write failures. All 84 raw BMPs went to X: and 126 PNGs stayed in the session. Deployment restored, nine save hashes matched and SteamVR exited gracefully.

Enable `MeasureEyeGpuTime` under `[Diagnostics]`. On the second invocation of `Test-SimulatedFirewatchContinue.ps1` after inspecting Continue, use `-MeasureEyeTiming -CheckRecenter -CaptureDesktop`. The timing switch includes both stationary compositor windows. Retain the Unity log and run `python diagnostics/measure_eye_gpu.py "$session/eye-timing-continue.txt" --log "$session/test.log"`, then repeat for `eye-timing-walk.txt`.

| Window | Matched pairs | Median preparation | Median restoration | Median combined eye GPU intervals | Median client interval |
| --- | ---: | ---: | ---: | ---: | ---: |
| Continue | 22 | 2.22 ms | 0.56 ms | 5.29 ms | 20.93 ms |
| After walking | 24 | 2.14 ms | 0.53 ms | 5.37 ms | 19.61 ms |

All 46 matched pairs consumed their pose within the requesting Unity frame. Each combined eye GPU interval was within 11.11 ms. The full client cadence still missed 90 Hz. The GPU markers only span the two eye passes. These measurements cannot establish physical playback or isolate desktop rendering costs.

## Outer Wilds depth-slice inventory, 2026-12-17

Development archive `UGEVR-rect118.zip` (SHA-256 `de436b836ea68f3dd653b4b09e81c2ea4d5a8097f302de6c35fb7a04aa1f9097`) adds a depth-only canvas inventory to `660cf82`. The injector still collects the renderer layer mask and all rectangle transforms. It skips building the object list for layer borrowing. Unless layout diagnostics are enabled, a descendant mismatch uses its name at verification time and the instance ID saved at admission. Root names remain snapshots.

Session `evidence/rect118/ow-rect118a` (PID 57332) repeated the two stationary campfire windows below with the simulated canted headset and right-hand confirm at 0.75 scale. The second window again used the `platform` filename. The table compares medians against the previous launch. Viewpoints differed slightly and one launch per build cannot establish a repeatable improvement.

| Median ms | Previous before VR restart | New before | Previous after VR restart | New after |
| --- | ---: | ---: | ---: | ---: |
| Pair preparation | 6.47 | 5.71 | 7.10 | 5.93 |
| Desktop restoration | 6.19 | 5.96 | 6.31 | 6.62 |
| SteamVR client interval | 32.09 | 30.57 | 33.08 | 31.91 |

Combined GPU eye intervals exceeded the 90 Hz budget on 24 of 29 samples. All 27 stereo pairs passed placement, submission and render-view checks. Every captured pair used the depth slice, with 2,705 to 2,827 rectangles and zero reported restoration conflicts or unexpected geometry changes. All seven tracking checkpoints passed after restarting VR.

The partial and full right triggers read 0.4 and 1, with visibly different stick extensions and a neutral reading after each release. Cancel restored the marshmallow prompt. The pause menu returned to title and the timeline showed no exceptions, drops or write failures. This single return does not resolve the intermittent QuantumMoon failure. All 108 raw BMPs went to X:, the deployment restored, nine save hashes matched and SteamVR exited gracefully.

## Outer Wilds main-thread timing, 2026-12-17

Development archive `UGEVR-phase117.zip` (SHA-256 `bdb6b83887de02ac9d99c65464b5739aff6e50c10c9775ea2e3999c69b124072`) added main-thread observations to `e9f2739`. Session `evidence/phase117/ow-phase117a` used PID 57596, the simulated canted headset, right-hand confirm and 0.75 scale. Both stationary windows used the campfire prompt, with the second recorded under the `platform` filename after restarting VR.

With `MeasureEyeGpuTime` enabled, run the eye timing procedure below and retain the complete Unity log. Use `python diagnostics/measure_eye_gpu.py "$session/eye-timing-camp.txt" --log "$session/test.log"` to match each GPU observation to one acknowledged pair by generation and frame. All 29 matched samples requested and consumed their pose within the same Unity frame.

| Median elapsed ms | Before restart (15 pairs) | After restart (14 pairs) |
| --- | ---: | ---: |
| Acquire and register textures before pose | 0.026 | 0.025 |
| Queue pose through observation at end of frame | 6.79 | 6.94 |
| Read pose, select camera and prepare pair | 6.47 | 7.10 |
| Both eye loops | 9.30 | 9.35 |
| Restore and validate desktop state | 6.19 | 6.31 |
| Acquire and register textures before submission | 0.029 | 0.027 |
| Queue submission through observed acknowledgement | 3.50 | 3.65 |
| Total per pair | 31.65 | 33.19 |
| SteamVR client interval over the window | 32.09 | 33.08 |

The callback intervals include Unity scheduling. They cannot isolate time inside SteamVR. Preparation includes diagnostic logging and restoration includes validation. GPU work overlaps the main thread. Texture retrieval and registration contributed little in these samples, so both texture ownership checks remain in place. Combined GPU eye intervals exceeded the 90 Hz budget on 23 of 29 pairs.

All 17 captured pairs passed stereo placement, render-view and submission checks. Camera restoration passed at all seven tracking checkpoints. There were no timeline exceptions, drops or write failures. This run ended in gameplay. The deployment restored, nine save hashes matched and SteamVR exited gracefully.

## Outer Wilds with deferred canvas reporting, 2026-12-17

Session `evidence/ui116/ow-ui116a` used PID 51640 and development archive `UGEVR-ui116.zip` (SHA-256 `f8830047edf55f31fdf95a4b7970cdba3861b09d0a7d98c4330d25e4311cf496`). The build added deferred canvas geometry serialization to `4b4f56e`. Geometry is compared directly before and after rendering, with numeric JSON formatting deferred until a report is requested. Scaler and raycaster context is still collected and compared during rendering.

The canted simulator at 0.75 scale repeated the campfire experiment below using `-EyeTimingLog` in both windows. Both views showed the marshmallow prompt. The second window again used the `platform` filename at camp. No consistent client timing improvement was observed.

| Window | Median stereo scene | Median stereo UI | Median combined | Over 11.11 ms | Median client interval |
| --- | ---: | ---: | ---: | ---: | ---: |
| Before restart | 8.04 ms | 4.41 ms | 12.65 ms | 13/14 | 32.29 ms |
| After restart | 8.28 ms | 4.26 ms | 12.52 ms | 13/13 | 34.08 ms |

All 17 stereo pairs passed placement, submission and render-view checks. All 286 per-eye canvas observations matched after rendering and retained the previous report fields. The seven tracking checkpoints passed with camera restoration. The timeline recorded zero exceptions, drops or write failures. The run ended in gameplay. All 68 raw BMPs went to X:, the deployment restored, nine save hashes matched and SteamVR exited gracefully.

## Outer Wilds eye timing, 2026-12-17

**The eye intervals exceeded the 90 Hz budget in 26 of 28 samples.** Session `evidence/gpu115/ow-gpu115a` used the simulated canted headset, right-hand confirm and 0.75 render scale. Development archive `UGEVR-gpu115.zip` (SHA-256 `ff7f2163ede595132f11fbbc5efd8388cd8fe1272ed4faff23da45d54dab8b2f`) added the timing probe to `c455ecc`. Both windows used the same stationary campfire view at the marshmallow prompt. The second filename used the available `platform` label after disabling and re-enabling VR.

| Window | Stereo scene | Stereo UI | Combined | Over 11.11 ms | SteamVR pre-submit GPU | Client interval |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Before restart, generation 1 | 7.87 ms | 3.96 ms | 12.07 ms | 12/14 | 23.41 ms | 32.45 ms |
| After restart, generation 3 | 7.86 ms | 5.79 ms | 13.45 ms | 14/14 | 24.79 ms | 33.79 ms |

Times are medians. Combined time sums all four intervals per sample before taking the median. D3D11 timestamps include engine work and possible GPU idle time between markers within each eye. They exclude the gap between eyes. SteamVR samples cover the same window without frame alignment, so subtracting these medians cannot isolate desktop or compositor costs. Neither window missed an internal sampling slot.

All 18 captured pairs passed stereo and submission checks. The camera restored at all seven tracking checkpoints after restart. Deployment restored and all nine save hashes matched. This run stopped in gameplay and did not exercise return to title.

To repeat, set `MeasureEyeGpuTime = true` under `[Diagnostics]` in the injector config before launch. The default is off. While stationary in an active isolated session, point `$root` at the game directory containing the live Unity log. The optional log argument automates the collection steps used here, discarding the first delayed result.

```powershell
./scripts/Measure-SimulatedTiming.ps1 -SessionDirectory $session -Checkpoint camp -EyeTimingLog "$root/test.log"
python diagnostics/measure_eye_gpu.py "$session/eye-timing-camp.txt"
```

## Outer Wilds with background session I/O, 2026-12-17

**Strict gameplay and 90 Hz timing failed.** Clean build `0dfb0cf`, archive `UGEVR-ow114.zip` (SHA-256 `d08b25879c95a83d28da487509e457d28ee13dafee9f25ccf558e55ae533c66c`), was tested with canted simulated hands and headset, right-hand confirm and 0.75 render scale. Local session `evidence/ow114/ow-ow114a` used PID 38292. The report is `evidence/ow-ow114-report.json`.

* All 54 stereo pairs passed placement, render-view, submission and UI checks. Both seven-pose sweeps restored the camera. The campfire interaction showed partial and full trigger extension before and after VR restart. The keypad prompt appeared at the platform and the game returned to title.
* The session recorded a `NullReferenceException` in `QuantumMoon.OnDisable` after references cleared and before the title camera was selected. The timeline recorded it at 9,147 submitted pairs. The earlier baseline reproduction does not exempt this run from the exception check.
* Median client intervals were 36.41 ms at camp and 36.77 ms at the platform. Median pre-submit GPU times were 26.58 and 27.01 ms. Neither stationary history had a client interval within the 11.11 ms budget. The histories contained 192 and 178 revisited frames respectively.
* All 216 raw bitmaps were stored on X:. No raw BMPs were copied into the C: session or either sweep. The controller restored the deployment and the nine save hashes matched after testing.

The Firewatch menu verifier now checks the nine-channel controller handoff, a single left-A Pause hold, three continuous pulse windows and the sequence Resume, Save Game, Resume, gameplay in both eyes. It accepted the `fwmenu113` recording and rejected the two-row downward move from `fwmenu112`. Those recordings use different archives from the Outer Wilds run and cannot count toward a same-build matrix.

## Raw stereo storage

This workstation has a persistent per-user setting in `%LOCALAPPDATA%\UGEVR\raw-bmp-root.txt` containing `X:\UGEVR\RawStereo`. New injector builds put the two submitted bitmaps, two compositor bitmaps and bitmap format sidecars for each frame in a run-ID subdirectory. The original evidence directory retains PNGs, logs, JSON and a `raw-bmp-directory.txt` pointer. Tracking sweeps copy the pointer instead of duplicating the raw images. Unconfigured installations retain the legacy layout. Older binaries ignore this setting.

When the configured destination cannot be created at startup, the injector warns and continues with PNG capture only. Loss of access during capture can fail a capture. Neither case redirects bitmaps to C:. Stereo submission verification requires the original raw data and will fail after pruning.

**To retain raw evidence, create a file named `KEEP_RAW` in the session directory before it ages out.** The isolated simulator start and stop scripts and the tracking sweep invoke background housekeeping at most once per 30 minutes on this configured machine. No scheduled task is required. Run `python diagnostics/prune_bitmaps.py` to preview and add `--apply` to prune immediately. The latest applied report is in `%LOCALAPPDATA%\UGEVR\raw-bmp-prune.json`.

* The two session roots are the repository's `evidence` directory and `X:\Projects\UnityVRInjector\evidence`. Each root keeps at least the newest six eligible completed runs with raw files and all runs from the past three hours. The age check uses the most recent session, stop or raw file modification time.
* Only matching controller session and stop records with confirmed process exit, cleanup and deployment restoration are eligible. Active, unknown, pinned and incomplete sessions remain untouched. Keep markers can also be placed in the batch, image, sweep or raw directory.
* Cleanup checks generated filenames, format sidecars, matching frame receipts and eye PNGs, BMP headers and sizes. It skips links and never takes a deletion path from a pointer. It removes only raw BMPs, including legacy sweep duplicates. The policy limits completed runs by count and age, without a byte cap on active or protected evidence.

## Routed Firewatch session, 2026-12-17

Session `fwmenu113/fw-fwmenu113a` (PID 53044, archive SHA-256 `192192e9fd1849982a2675d24723fc099e5aacaa6f8cc805b8dd43ad824cccb1`) generated 126 PNGs on C: and 84 BMPs on X:. No BMP was present in the C: session or sweep. All 21 submitted stereo pairs matched the PNG eyes. The seven tracking checkpoints passed with camera restoration, depth slice, early pose and render-view checks. The timeline retained 25 events with zero exceptions, drops or write failures. Maximum callback gap was 121.806 ms with zero input expiries.

After Continue, recenter, VR restart, turn and walk, Pause displayed Resume at frame 6009. The 140 ms Down and Up pulses each registered in two continuous OpenVR samples with neutral baseline and release. Both eyes showed Save Game at 7035 and Resume at 8040. Right A registered six samples and returned to gameplay at 9051. These simulator checks do not verify physical headset operation or sustained performance.

## Background session I/O, 2026-12-17

An independent file probe on the evidence drive measured command reads up to 374.77 ms and status replacements up to 305.07 ms. The injector now reads command contents and replaces heartbeat files on background workers. Parsing, revision checks, command application and timeline transitions remain on the Unity thread.

In simulated Firewatch session `fwmenu112/fw-fwmenu112a` (PID 57968, archive SHA-256 `7823b5d686c3ae7aacfdb0ae6f0c3493f1f08ffada0165598a55fe579151927c`), input remained active through Continue, recenter, disable and re-enable, turn, walk, two visits to Pause, the six-axis tracking sweep and reset. All 29 stereo pairs matched the submitted textures and passed the canted-eye audit. There were zero expiries and the largest callback gap was 142.084 ms. The last sampled worker counters showed 1054 reads and 280 writes with maxima of 0.796 and 79.213 ms. This run did not reproduce the worst storage delays.

Both 220 ms vertical pulses registered in three OpenVR samples but moved two rows each way. Three subsequent round trips with 140 ms taps moved one row on all six attempts, verified visually in both eyes without independent held samples for those taps. Right A returned to the elevator after inspecting Resume both times. The run ended with 11649 submitted pairs observed before stop. This is simulator evidence only.

## Firewatch capture stalls, 2026-12-17

Two simulated canted-eye sessions used the menu preset at scale 1.25, with six PNGs and four bitmaps per request. Both were development builds based on `9d74f1a`. The per-frame `CAPTURE_TIMING` log measures the Unity thread through enqueue. It excludes subsequent render events, background encoding and disk writes. The controller expiry remained 500 ms.

* `fwmenu110/fw-fwmenu110a` (PID 51924, archive SHA-256 `627a28f7d6f27dc37e0e7995ceea197fe541bb5db7fad18b75a3e17eac73b22e`) reused one RGB24 staging texture per batch. All 10 stereo pairs matched the submitted bitmaps and passed the canted eye audit. Frame 4608 took 85.50 ms for readback. The left submitted bitmap had a 596 ms interval between file creation and last write while the render event still did synchronous I/O. Controller input expired and recovered.
* `fwmenu111/fw-fwmenu111a` (PID 15192, archive SHA-256 `dfcf8828c360031300e78ed256d547cce9cfc53114859d9fa67ac4abc52e07af`) also deferred bitmap writes to the evidence worker. All 23 stereo pairs matched both submitted eyes pixel for pixel and passed the canted eye and render-view checks. Readback took 85.64 ms median and 128.154 ms maximum. Continue, recenter, disable, enable, turn and walk completed before the first expiry. The input timeline entered recovery at 5451 submitted pairs and expired again at 5816 (768.481 and 848.666 ms callback gaps). Neither was a capture frame. Pause opened, Down was refused before input, and after another VR restart left A did not resume. Both eyes showed Resume before right A returned to gameplay. The six-axis sweep and reset restored the camera. Deployment and save hashes matched after shutdown.

These runs verify the capture path. They do not establish a performance improvement across comparable workloads or uninterrupted input. The second expiry was logged repeatedly for the same controller instance. Count input timeline transitions when diagnosing distinct stalls.

## Experimental Firewatch menu navigation, 2026-12-17

**Continuous receiver verified, gameplay reliability still failed.** In `fwmenu109/fw-fwmenu109a` (PID 51388), the clean `5c8a2ee` archive had SHA-256 `315be02694c57f45eeb0bc3e5b381cd5b0bdff29c2238d8e06d7132f5baba1eb`. The first priming frame (185) was still loading. The first Confirm after the title appeared did not advance. After a second prime and visual selection check, Continue reached the elevator. The first Pause registered on the left controller and in Rewired but left gameplay visible. After restarting VR and turning, Pause opened the menu.

| Action | Held OpenVR samples | Stereo frame | Observed result |
|---|---:|---:|---|
| Pause after turn | Separate manual pulse | 12391 | Resume selected |
| Down | 3 | 13231 | Save Game selected |
| Up | 3 | 15297 | Resume selected |
| Confirm | 4 | 16246 | Elevator visible again |

All three continuous windows passed neutral baseline and release checks on replay. Up initially stopped before sending input because the status file was temporarily missing. The reader now retries missing or locked files for up to five 40 ms delays. After input recovery, VR was restarted and Save Game was visually rechecked before Up. Confirm was sent only after both eyes showed Resume. Three source expiries occurred with maximum callback gaps of 633.126, 516.226 and 656.443 ms. Recenter captures completed but the active desktop checkpoint rejected recovered input. No uninterrupted gameplay pass or full sweep is claimed. Deployment hashes and nine save hashes matched after shutdown.

**Input reliability failed.** One disposable Firewatch run (PID 45788, `fw-fwmenu108a`) used the observed simulated hands and canted headset with `firewatch-observed-menu-v1`. Archive `UGEVR-fwmenu108.zip` had SHA-256 `1e1085be0c78690a6849ddf7fa0602c6d7145ace8bbc66a154ee7080e75043be`. Continue, recenter, VR restart, turn and walk completed. Left A opened Pause. A 220 ms downward pulse moved the selection from Resume to Load Game. Upward inputs did not consistently move one row. After shorter taps, both eyes showed Save Game and then Resume. The Rewired callback gap reached 556.83 ms, exceeding the 500 ms expiry. Input recovered after neutral admission. The ordinary active-state probe refused Confirm in that recovered state. After visually checking Resume again, a separate right A pulse returned to gameplay. No save or load command was selected for confirmation.

Treat this as an exploratory run. The short stick probes showed neutral by sample time, so the images establish selection changes without independent held-axis confirmation. No full tracking sweep or strict gameplay pass is claimed. The controller restored deployment, save hashes matched and the isolated runtime exited gracefully. The earlier six-launch results below used a different archive.

The one-shot down and up observations were approximately 513 ms and 712 ms after the command ticks, both beyond the 220 ms deadline. For new runs, `Test-SimulatedFirewatchPause.ps1` starts a supervised 15-second receiver before each `menuDown`, `menuUp` or `confirmResume` command. Keep the game focused until the script returns. It saves the receiver window, command and estimated UTC origin. The check requires at least two neutral samples before input, two matching samples within the pulse and two neutral samples after release. This checks OpenVR only. Inspect both eyes after each action even if the check fails. Never automatically retry a failed pulse. Only send `confirmResume` when both eyes show Resume selected.

## Firewatch pause and resume, 2026-12-17

One fresh Firewatch process (PID 55096) used `UGEVR-fwpause107.zip`, SHA-256 `bacb5ef0aeffb2cbe0d07a73815224d96cc92da9d56a9c5f8bfd92fb8924e82a`. The opt-in [pause preset](gameplay-input.md#firewatch-confirmation-and-loading) passed Continue, loading, recenter, VR restart, turn, walk, pause, resume and six-axis tracking in the observed simulated layout with canted eyes. All 19 stereo pairs passed strict transform, UI and submission checks. The timeline recorded no exceptions. This archive is separate from the six launches below. Physical button mapping, pause-menu navigation and repeat launches remain unverified.

After walking, two isolated 1.5-second left A pulses separated by neutral input toggled the pause menu. Both probes showed left button mask 128 and right mask 0 while held, then both 0. Rewired reported two transitions of the owned seventh axis and system Pause from 0 to 1 and back. The elevator view was visible at frame 3626, Paused with Resume selected at 4520, and the elevator again at 5319. Orange menu pixels in the checked region were 0 / 4565 / 0 on the left and 0 / 4557 / 0 on the right. This geometry check is specific to this viewpoint and resolution.

To reproduce, enable the existing Continue diagnostics including `Input.CaptureRewiredActionReadback`. After the walk timing window and before the tracking sweep, run `./scripts/Test-SimulatedFirewatchPause.ps1 -SessionDirectory $session -Checkpoint pause`. Request a normal stereo capture and save its frame number in `pause.frame`. Inspect the menu before repeating with `unpause` and `unpause.frame`. The verifier requires both pairs and the held and neutral probes. Local evidence is in `$UGEVR_EVIDENCE_ROOT/fwpause107/fw-fwpause107a` and the sibling sweep. The control report is `evidence/fw107-controls.json`.

The build passed 3,571 managed checks, 167 controller checks, 53 distribution hashes and 120 Python tests. Median Continue and walk intervals were 19.51 and 19.41 ms. Deployment and all nine save hashes were restored. The shutdown script initially reported a remaining process. A follow-up found none and confirmed the server's graceful exit. The script now waits up to five additional seconds for process exit. Delayed and persistent process fixtures passed. This shutdown change has yet to run against live SteamVR.

## Six simulated launches on restore104, 2026-12-17

**The combined gameplay check failed.** All three Firewatch launches passed. Outer Wilds returned to title in every run but logged QuantumMoon.OnDisable exceptions in two, as detailed below. The verifier returned exit code 1. The local report is `evidence/matrix106-six.json`. It verifies three distinct sessions per game against the same `UGEVR-restore104.zip` (SHA-256 `5b5adb61a3d8bc8f26982dc5f8d9166cd8c8dc339465bf8f7b00ff24f9f46ca3`). These tests use the isolated SteamVR driver with simulated hands and canted eyes. Physical Steam Frame gameplay remains unverified.

| Firewatch session | PID | Stereo pairs | Revisited frames | Median client ms at Continue / walk |
| --- | ---: | ---: | ---: | ---: |
| fw-restore104a | 53132 | 17 | 708 | 19.34 / 19.10 |
| fw-restore104b | 54128 | 17 | 702 | 19.60 / 19.62 |
| fw-restore104c | 53116 | 17 | 729 | 18.85 / 18.90 |

The two additional Firewatch processes used `firewatch-observed-v1` at 1.25 scale. Both matched the reference Continue highlight, loaded the elevator save, exercised recenter, restart, turn, walk and six-axis tracking, and restored deployed files. All nine original save hashes matched after each run. The isolated simulator stopped cleanly.

Across both games, all 210 stereo pairs passed placement, UI comparison and submission checks. All 18 desktop samples passed the consistency checks. The 3840 by 2160 window samples showed the same scenes through disable and resume. Unity reported 3840 by 2160 in Firewatch and 1280 by 720 in Outer Wilds. The twelve stationary histories passed data validation. None of the 3,417 revisited client intervals met the 90 Hz budget. No timeline reported drops or write failures.

The new `--check-desktop` option checks each window against the controller receipts and requires Unity screen diagnostics for exactly the captured stereo frames. This checks sample consistency. Review the images separately for visual defects. The Python suite passed 120 tests. To reproduce the combined audit from the repository root with the local archives available, run the following in PowerShell.

```powershell
$base = $env:UGEVR_EVIDENCE_ROOT
$folders = foreach ($suffix in 'a','b','c') { "$base/restore104/fw-restore104$suffix" }
$folders += foreach ($suffix in 'a','b','c') { "$base/restore105/ow-restore105$suffix" }
$canted = foreach ($folder in $folders) { '--canted-session'; Split-Path $folder -Leaf }
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-restore104.zip @folders @canted `
    --outer-world --check-ui --check-desktop --check-timing --require-firewatch-recenter `
    --require-outer-history --require-firewatch-history
```

## Three Outer Wilds launches on restore104, 2026-12-17

**Two of three gameplay checks failed on return to title.** The same archive as Firewatch below ran three fresh processes with distinct run IDs, deployment IDs and start times. The executable hash, Unity version, game and render presets and scale matched across launches. The simulator used the observed hand layout and canted eyes with `outer-wilds-right-confirm-v1` at 0.75 scale. All 159 stereo pairs passed placement, UI comparison and submission checks. Each expedition covered wake, campfire interaction, recenter, partial and full trigger extension on both sides of VR restart, two six-axis sweeps, the launch-code prompt, pause and return to title. Two steering adjustments per run reached the prompt. All nine active, disabled and resumed desktop samples passed consistency checks.

| Session | PID | Revisited frames | Median client ms | 95th percentile ms | Exception |
| --- | ---: | ---: | --- | --- | --- |
| ow-restore105a | 46804 | 432 | 31.71 / 32.45 | 40.05 / 41.20 | None |
| ow-restore105b | 44448 | 426 | 32.08 / 32.66 | 40.28 / 42.98 | QuantumMoon.OnDisable |
| ow-restore105c | 54748 | 420 | 32.32 / 32.31 | 46.75 / 41.90 | QuantumMoon.OnDisable |

Values show camp then platform. All six histories passed data checks. None of 1,278 client intervals met the 90 Hz budget. Median pre-submit GPU time ranged from 23.66 to 24.38 ms. The previous timeline102 launch had median client intervals of 33.36 and 33.90 ms. Viewpoints differed and the comparison cannot isolate the effect of the managed optimization. No physical Frame or streaming performance was measured.

In b and c, the logs recorded NullReferenceException at lines 856 and 864 after locator cleanup. Both stacks show UnityEngine.Component.get_gameObject and QuantumMoon.OnDisable. The matching generation 3 timeline events were at frames 3197 and 3289 respectively, 339.82 and 677.11 ms before selection of the title camera. All three timelines had zero drops and write failures. The control without UGEVR below also showed this stack. The failure remains open.

Local captures and sweeps are under `$UGEVR_EVIDENCE_ROOT/restore105`. Reports in `evidence` use the stems `ow-restore105`, `ow-restore105b` and `ow-restore105c` followed by `-report.json`. Desktop reports use `desktop105.json`, `desktop105b.json` and `desktop105c.json`. Deployment restoration, all nine original save hashes and simulator shutdown passed.

Use `Test-SimulatedTracking.ps1 -BesideSession` with a controller session and an output name such as `ow-restore105a-camp` to place a new sweep next to its session. The script refuses existing destinations in this mode. The gameplay verifier's `history.client_90hz` reports observed positive intervals within and over 1000/90 ms and their linearly interpolated 95th percentile. Missing and zero intervals remain separate timing failures. The Python suite passed 119 tests.

## Firewatch UI restoration allocation check, 2026-12-17

The managed fixture now measures `Dispose` and `RebuildRestoredGeometry` after preparing a depth-slice panel, including the final check of every surviving rectangle. Moving captured setters out of the traversal loops and formatting final verification errors only on exceptions reduced allocations for 2,711 rectangles from 653,128 to 2,496 bytes. The single-root case went from 2,728 to 2,496 bytes. The fixture compares one root with a root and 2,710 unchanged descendants. It excludes native Unity work, initial snapshots and rendering. See `evidence/restore104-before-check.log` and `evidence/restore104-check.log`. The earlier Outer Wilds run below observed 2,703 to 2,825 rectangles per capture. See the three Outer Wilds launches above.

Development archive `UGEVR-restore104.zip` (SHA-256 `5b5adb61a3d8bc8f26982dc5f8d9166cd8c8dc339465bf8f7b00ff24f9f46ca3`) passed 3,534 managed checks, 167 controller checks and 53 file hashes. Firewatch PID 53132 used the observed controller preset and canted simulated eyes. All 17 stereo pairs passed placement, UI comparison and submission checks, including recenter and six-axis tracking after restarting VR. The 25 timeline events included no exceptions or drops. The active, disabled and resumed desktop captures each showed the elevator at 3840 by 2160. Unity reported that resolution in all captures despite the 1280 by 720 launch arguments. The desktop consistency report is `evidence/desktop104.json`. Full session evidence and the sweep are under `$UGEVR_EVIDENCE_ROOT/restore104/fw-restore104a` and its sibling sweep directory. Shutdown, deployment restoration and all nine save hashes passed.

| Firewatch checkpoint | Revisited frames | Median interval (ms) | 95th percentile (ms) | Maximum (ms) |
| --- | ---: | ---: | ---: | ---: |
| timeline102 Continue | 354 | 19.37 | 28.58 | 33.73 |
| restore104 Continue | 354 | 19.34 | 28.40 | 55.86 |
| timeline102 walk | 345 | 19.64 | 29.98 | 45.63 |
| restore104 walk | 354 | 19.10 | 28.96 | 35.95 |

Each run had 225 to 637 UI rectangles. The timing comparison uses one launch per build and different evidence drives. None of the new 708 revisited client intervals met the 90 Hz budget. The fixture demonstrates reduced allocation. A sustained frame-rate improvement remains unproven.

## Outer Wilds timeline check, 2026-12-17

**Gameplay failed on return to title.** The same timeline102 archive as Firewatch below ran Outer Wilds with simulated hands, canted eyes and `outer-wilds-right-confirm-v1`. Local evidence is in `$UGEVR_EVIDENCE_ROOT/timeline103/ow-timeline103a` and its sibling sweep directories. The single-run report is `evidence/ow-timeline103-report.json`. This pair of runs does not meet the three-launch requirement.

PID 31192 recorded 22 events with no drops or write failures. Event 17 was a NullReferenceException in generation 3 at frame 3297, revision 2, after 9,459 submitted pairs. Event 18 selected the title camera 495.1846 ms later at frame 3298. The game log shows locator cleanup at line 905, the exception at 908, UnityEngine.Component.get_gameObject and QuantumMoon.OnDisable at 909?910, and the title camera at 924. This establishes event order. The same stack occurred in the earlier comparison without UGEVR, so injector causation remains unproven.

All 53 stereo pairs passed placement, UI comparison and submission checks. Partial and full trigger extension passed before and after restarting VR. Both six-axis sweeps passed. Two additional movement pulses reached the launch-code prompt. The median client frame intervals were 33.36 ms at camp and 33.90 ms at the platform. Both timing histories passed the data checks. A sharing error interrupted the active desktop sample before disable. Only disabled and resumed desktop samples exist. The snapshot reader now retries Windows sharing and lock violations up to five times at 40 ms intervals. Temporary lock recovery was tested separately, with no live rerun of that change. Deployment restoration and all nine save hashes passed.

The gameplay verifier checks timeline identity, persisted counts and event order when a snapshot or timeline status counters are present. Exceptions from either the game log or the callback fail gameplay. The two sources remain separate because callback coverage varies and an exception can be present in both. Older evidence without timeline support still uses game logs.

## Firewatch timeline check, 2026-12-17

One fresh Firewatch launch used `dist/UGEVR-timeline102.zip` (SHA-256 `422bd8cd0ab7d21758552675f512e20cca4a1cbb521208f726d8a64d8d50c8ff`) with the isolated SteamVR simulator, observed hands, canted eyes and `firewatch-observed-v1`. Local evidence lives in `evidence/fw-timeline102a` and its sibling sweep directory. This run used a separate build from the six launches below.

All 17 stereo captures passed, including the six-axis sweep after disabling and resuming. Median client intervals at Continue and walking were 19.37 and 19.64 ms. The [session timeline](session-controller.md#local-injector-timeline) matched the run ID and PID 21452. All 25 events were ordered, with zero drops and write failures. Five camera selections matched the game log count. Final revision 3 and 4,751 submitted pairs matched injector status. No Unity exception occurred, so live exception capture remains unverified. Deployment restoration and all nine original save hashes passed. This single simulated run gives no physical Frame result. See the separate Outer Wilds run above.

## Six simulated launches on pause100, 2026-12-17

**The combined gameplay and timing checks failed.** Three fresh processes per game used the pause100 archive identified below. Each used the observed simulated controller layout and five degrees of cant per eye. The presets were `firewatch-observed-v1` and `outer-wilds-right-confirm-v1`. All 213 pairs passed placement, UI comparison and stereo submission. The 18 desktop window samples passed consistency checks. No physical headset or streaming result follows from these measurements.

| Session | PID | Pairs | Stationary frames | Median client intervals (ms) | Exceptions | Timing valid |
| --- | ---: | ---: | ---: | --- | ---: | --- |
| fw-matrix101a | 51084 | 17 | 726 | 18.93 / 18.65 | 0 | Yes |
| fw-matrix101b | 37116 | 17 | 726 | 18.98 / 18.81 | 0 | Yes |
| fw-matrix101c | 54488 | 17 | 717 | 19.45 / 18.79 | 0 | Yes |
| ow-pause100b | 51940 | 52 | 390 | 34.84 / 35.41 | 1 | Yes |
| ow-matrix101a | 37788 | 59 | 420 | 32.83 / 32.25 | 0 | Yes |
| ow-matrix101b | 51336 | 51 | 407 | 33.67 / 33.58 | 1 | No |

The intervals are history medians for Continue and walk or camp and platform. All six runs checked recenter, VR restart, motion and tracking. The Firewatch priming frames matched the inspected Continue selection. The three Outer Wilds runs checked trigger extension on both sides of restart, the elevator prompt and the return to title. The approach required steering corrections, including an extra jump and forward movement in `ow-matrix101a`.

In `ow-pause100b` and `ow-matrix101b`, the log recorded a NullReferenceException in QuantumMoon.OnDisable at lines 884 and 849 respectively. Both followed locator cleanup and preceded the title camera selection. The audit records stack method names, log line numbers and surrounding camera selections. It rejects both exceptions. The earlier comparison without UGEVR also produced this stack.

All 180 stationary spot samples were usable. Two of 3,386 revisited frames had zero client intervals. All five observations each of platform frames 46776 and 46778 in `ow-matrix101b` agreed on zero pose request, new-frame-ready and pre-submit GPU times. Frame 46777 recorded 72.50 ms of pre-submit GPU work. Frame 46779 recorded an 88.52 ms client interval. The underlying cause is unresolved. None of the twelve medians met the 11.11 ms frame budget for 90 Hz.

All processes exited with code 0, acknowledged disable and restored their deployments. The nine baseline save hashes matched. The isolated monitor exited gracefully and the two disposable copies were removed. Local reports are `evidence/matrix101-six.json` and `evidence/desktop101.json`. The updated Python suite passed 117 tests. Recheck from the archived sessions below. The gameplay command should exit 1.

```powershell
$base = $env:UGEVR_EVIDENCE_ROOT
$folders = @(
    "$base/matrix101fw/fw-matrix101a", "$base/matrix101fw/fw-matrix101b",
    "$base/matrix101fwc/fw-matrix101c", "$base/pause100b/ow-pause100b",
    "$base/matrix101a/ow-matrix101a", "$base/matrix101b/ow-matrix101b"
)
$canted = foreach ($folder in $folders) { '--canted-session'; Split-Path $folder -Leaf }
python diagnostics/verify_simulated_desktop.py dist/UGEVR-pause100.zip @folders
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-pause100.zip @folders @canted `
    --outer-world --check-ui --check-timing --require-firewatch-recenter `
    --require-outer-history --require-firewatch-history
```

## Outer Wilds Pause and return to title, 2026-12-17

Archive `UGEVR-pause100.zip` (SHA-256 `58573d898b4f72a30b639540b868a423ba8668d30f811ba921da5e7fef51ea3f`) passed 3,396 managed checks, 167 CLI checks and 53 distribution hashes. The right-hand Confirm preset now sends gamepad Start when right B and the left trigger click are held together for one second. Start is also the Yes action on Quit to Main Menu, which discards unsaved expedition progress. Use a disposable test profile.

For the isolated observed layout, use `scripts/Test-SimulatedOuterConfirm.ps1 -SessionDirectory $session -PauseCheckpoint pause` after waking. The script records held and released controller probes. Record a stereo capture separately. Use `resume` for the second hold and `pauseAfterRestart` after disabling and resuming VR. The original invocation without a checkpoint still sends Confirm.

* `ow-pause100a` (PID 43184) verified that a 600 ms press left gameplay active. Two-second holds opened the menu, resumed gameplay and opened it again after restart. Both eyes showed the orange Paused heading and the active selection. Two downward stick taps selected Quit. Right B plus right trigger opened the warning. Holding the Start combination returned to the title camera with New Expedition selected. All 15 stereo pairs passed, with no logged Unity exceptions.
* `ow-pause100b` (PID 51940) repeated the return after the campfire, recenter, partial and full trigger pulls across restart, two six-axis sweeps, elevator prompt, camera changes and retreat. All 52 pairs passed placement, UI comparison and submission. The two histories covered 198 and 192 frames and both passed timing validation. Both eyes matched the orange title artwork from the start of the run. **The strict gameplay check fails.** Unity logged a NullReferenceException in QuantumMoon.OnDisable after clearing scene references and before selecting the title camera. This occurred before the controller stop request. Returning to title cannot be relied on to avoid the scene-unload error.

Both launches used the UGEVRPoC profile, passed desktop evidence consistency, exited with code 0 and restored their deployments. All nine original save hashes matched. The disposable copy was removed and the isolated monitor exited gracefully. Reports are `evidence/pause100.json`, `evidence/pause100b.json` and `evidence/desktop100.json`. The second run and sweeps are archived at `$UGEVR_EVIDENCE_ROOT/pause100b` with 1,038 files verified in `evidence/pause100b-manifest.csv`. The six-launch audit above includes the full second run. Physical verification remains open.

## Outer Wilds focus recovery, 2026-12-17

Archive `UGEVR-focus99.zip` (SHA-256 `faefcb52fec2a9b05c83473111cee59e0c2854e9cb526425adcbc1a4aa489993`) passed 3,388 managed checks, 167 public CLI checks and 53 distribution hashes. This changes the paired Unity Input System gameplay adapter. The [recovery procedure](gameplay-input.md) requires explicit disable and re-enable.

On the previous rect97 archive, `ow-title99a` (PID 55140) reached the elevator after the campfire interaction, VR restart and two pose sweeps. Attempts to open Pause with desktop Escape left gameplay visible. The game lost focus after the route, released the virtual device and kept rendering. The log had no Unity exception, but the strict route audit failed because the final removal was for focus loss instead of session disable. Returning to the title was not verified. The audit still requires the original cleanup reason. The 991 files are archived under `$UGEVR_EVIDENCE_ROOT/title99a` with hashes in `evidence/title99a-manifest.csv`.

On focus99, `ow-focus99b` (PID 36628) used the observed simulated layout and `outer-wilds-right-confirm-v1`. After gameplay began, focus switched between Outer Wilds and the isolated SteamVR Status window twice. On both cycles the log showed one removal with observed neutral input and confirmed layout cleanup. Input remained stopped after refocusing. Explicit disable and re-enable restored active input on the same controllers after three neutral reads. The second cycle compared identical 440 ms right stick pulses at X = 0.7.

| Input state | Capture frames | Camera rotation change |
| --- | --- | ---: |
| Stopped after refocus | 5233 to 5317 | 2.06 degrees |
| Active after restart | 5523 to 5600 | 38.25 degrees |

Rotation is the unsigned quaternion angle between the two recorded game camera orientations, including in-game motion. All 14 pairs passed geometry, submission and UI comparison. The camp timing history passed with 192 revisited frames and a 35.66 ms median client interval. See `evidence/focus99.json` and the session folder. The active desktop checkpoint rejected the stopped feed before restart, so the three-state desktop check is incomplete. The game exited with code 0 and logged the QuantumMoon.OnDisable NullReferenceException. Both runs restored deployment hashes, the nine save hashes matched, the isolated monitor exited gracefully and the disposable copy was removed. This is a targeted recovery test. The six-launch matrix and physical gameplay remain unverified on focus99.

## Firewatch regression with reusable overlay snapshots, 2026-12-17

**Three fresh simulated launches passed on the same rect97 archive as the Outer Wilds comparison below.** The Firewatch executable SHA-256 was `170aa58530cefbd07f24b1a10c95bb8cc1dde8cb36642627d1e4d976fa92d7c0` (Unity 2017.4.40f1). Each run had a distinct process, start time, run ID and deployment ID. All 26 deployed payload hashes matched. The isolated canted headset used the observed controller layout with `--game-preset firewatch-observed-v1 --steam-app-id 383870` at scale 1.25.

| Session | PID | Turn (degrees) | Forward (game units) | Continue frames / median ms | Walk frames / median ms |
| --- | ---: | ---: | ---: | ---: | ---: |
| fw-rect98a | 39184 | 9.10 | 0.94 | 363 / 18.84 | 366 / 18.99 |
| fw-rect98b | 51052 | 9.75 | 0.97 | 360 / 18.87 | 357 / 19.13 |
| fw-rect98c | 51516 | 9.23 | 0.96 | 354 / 19.14 | 354 / 19.23 |

Continue was highlighted before right A. Each run changed from menu through loading to gameplay, checked the recenter hold, disabled and resumed VR, turned, walked and swept six axes plus reset. All 51 pairs passed strict transform, render view, UI panel and submission checks. All six stationary histories passed with 2,154 revisited frames and a peak interval of 43.42 ms. The observed medians exceed the 11.11 ms budget for 90 Hz. No Unity exceptions were detected. Each game process exited with code 0 and acknowledged disable. Deployment and all nine original save hashes matched after testing. The isolated monitor exited gracefully.

For reproduction, use the first invocation of `scripts/Test-SimulatedFirewatchContinue.ps1` to prime the menu and inspect the captured frame. Pass `-HighlightedContinueFrame $frame -HighlightedContinueSha256 $sha256 -CheckRecenter -MeasureTiming -CaptureDesktop` on the second invocation along with the same controller, session directory and game log. The optional flags record timing after Continue and walking, and the owned window while active, disabled and resumed. Run `scripts/Test-SimulatedTracking.ps1` with `-RequireStereoDumps` and a separate sweep directory before stopping.

All nine 3840 by 2160 window captures passed the desktop consistency check. Across disabled and resumed samples, the largest channel mean absolute change from active rounded to 0.04 on a 0 to 255 scale. This check establishes consistency only. Local reports are in `evidence/desktop98.json` and each session's `gameplay98.json`. Full captures and sweeps for a and b are in `$UGEVR_EVIDENCE_ROOT/fw98` with 892 files verified in `evidence/fw98-manifest.csv`. Session c and its sweep were archived under `$UGEVR_EVIDENCE_ROOT/fw98c` with 446 verified files in `evidence/fw98c-manifest.csv`. The three Firewatch runs do not satisfy the Outer Wilds or physical Steam Frame requirements.

## Reusing overlay snapshots in Outer Wilds, 2026-12-17

**Five camp timing windows passed validation. The shutdown exception remains open.** Archive `UGEVR-rect97.zip` (SHA-256 `6dc8263dd6789d57cbbe5a7cec8d3f7cf9813c0b31afacebeb8c406031c0800c`) passed 3,339 managed checks, 167 CLI checks and 53 distribution hashes.

The injector now reuses the rectangle snapshot objects and duplicate-ID set across pairs. It reads all transform values on every pair and clears object and name references after restoration and failure reporting. The managed fixture in `dotnet run --project tests/ManagedBoundary -c Release` measured 515,848 bytes with fresh storage and 1,224 bytes after warmup for 2,711 rectangles. These are constructor allocations in the .NET fixture. They exclude Unity's engine calls and do not measure whole-frame allocation in Mono.

Session `ow-rect97a` (PID 52036) used the same simulated layout, right-hand Confirm preset and diagnostics as `ow-right96a`. The capture labeled world was still on Camera. The next capture, player, showed PlayerCamera. The run reached the campfire, entered roasting mode, disabled and resumed VR, and exited the interaction with left trigger. All 18 stereo pairs passed placement, submission and UI comparison checks across 2,705 to 2,825 rectangles. Partial to full trigger changed the tip disparity from 22 to 14 pixels before restart and 21 to 14 after. Desktop evidence passed the window consistency check.

After the second full pull, five successive runs of `scripts/Measure-SimulatedTiming.ps1 -SessionDirectory $session -Checkpoint camp` were saved as `timing-camp-1.json` through `timing-camp-5.json` before the next measurement. All 75 spot samples were usable. Each history had complete coverage within its own window with no zero intervals or GPU totals.

| Window | Revisited frames | Median interval (ms) | Peak interval (ms) |
| --- | ---: | ---: | ---: |
| 1 | 198 | 34.43 | 74.19 |
| 2 | 198 | 34.58 | 73.12 |
| 3 | 201 | 33.55 | 69.61 |
| 4 | 201 | 33.18 | 70.39 |
| 5 | 201 | 33.28 | 76.52 |

The earlier long stall did not recur in these windows. The data cannot attribute that difference to snapshot reuse or demonstrate sustained 90 Hz. The game exited with code 0 and logged the same NullReferenceException in QuantumMoon.OnDisable. Deployment and all nine baseline save hashes matched after shutdown. The isolated monitor exited gracefully and the disposable copy was removed. Local evidence includes `evidence/rect97.json`, `evidence/rect97-audit.py` and `evidence/desktop97.json`. This focused comparison does not cover the elevator, the full launch matrix or physical gameplay.

## Outer Wilds right-hand Confirm, 2026-12-17

**The new gesture worked in simulation. The run failed the exception and timing checks.** Archive `UGEVR-right96.zip` (SHA-256 `18a289810c9a84294c201f968b8120d76ced7db816a57e243f97c746ecf541f0`) passed 3,334 managed checks, 167 CLI checks and 53 distribution hashes. The updated Python suite passed 115 tests.

Use the isolated observed layout below with `--game-preset outer-wilds-right-confirm-v1 --steam-app-id 753640`. With New Expedition selected on a test profile, run `./scripts/Test-SimulatedOuterConfirm.ps1 -SessionDirectory $session`. In `ow-right96a` (PID 40128), the held probe recorded right B and full trigger with the left hand neutral. The release probe showed neutral input. Loading reached 19% and the game entered the world. The run covered wake, roast, recenter, partial and full pulls before and after VR restart, cancel, movement, camera changes and the elevator prompt.

All 46 stereo pairs passed geometry, restoration, submission and UI checks. The desktop stayed visible across active, disabled and resumed states. All nine save hashes matched after shutdown and the controller confirmed cleanup and deployment restoration. Despite exit code 0, Unity logged a NullReferenceException in QuantumMoon.OnDisable after clearing scene references.

All 14 pre-capture observations and the 201-frame platform history passed. The 221-frame camp history had 35 zero client intervals and one zero GPU total. Frame 10126 took 354.42 ms from pose request to second submission. Frame 10128 recorded a 359.99 ms client interval. The cause is unresolved. See `evidence/right96.json` and `evidence/desktop96.json`. This archive has no physical verification.

### Shutdown comparison without UGEVR

For a control, the disposable copy had its UGEVR plugin removed and SteamVR was stopped. The first two attempts stopped at the title because the test gamepad lacked metadata and then was disabled by the game. Only `evidence/ow-control96c` reached SolarSystem (PID 53164). BepInEx loaded a temporary Control96 plugin that sent Enter to Unity's current keyboard via InputSystem at TitleScreen. The log records the UGEVRPoC test profile and the scene transition. The process received CloseMainWindow after world entry. Its exit code was unavailable.

The control logged three NullReferenceExceptions involving TravelerAudioManager.OnUnpause, ElectroBarrier.OnExitBarrierZone and QuantumMoon.OnDisable. The final stack after the last locator cleanup matched `ow-right96a` exactly, including the game assembly ID. This demonstrates that the shutdown error can occur without UGEVR or SteamVR. The control still used BepInEx and synthetic input and did not repeat the full gameplay route. It cannot establish the cause or relative frequency. Keep the strict exception check. The nine baseline saves still matched and the disposable game copy was removed.

## Firewatch observed controller layout, 2026-12-17

Archive `UGEVR-observed95.zip` (SHA-256 `4b81a69a11489ad0d65d6702ca89b469287ed556a3684f49e7b7170fa85c58b4`) adds an explicit six-channel profile for the controller properties seen inside earlier Firewatch sessions. The default simulator exposes `[2,3,0,0,0]`. The earlier [physical probes](physical-probes.md) recorded `[2,3,3,0,0]`. The original Confirm profile rejects the second signature and the new profile rejects the first. Both retain role, identity, metadata and neutral admission checks.

For an isolated reproduction, rebuild the diagnostic driver and opt in to the alternate layout in the dedicated test shell.

```powershell
./diagnostics/test-hmd-driver/build.ps1
. ./scripts/Use-IsolatedTestHeadset.ps1 -SimulateHands -ObservedLayout -CantedEyes -StartMonitorWithSlowShutdown
```

Use [the controller procedure](session-controller.md#test-game-presets) with `--game-preset firewatch-observed-v1 --steam-app-id 383870`. The diagnostic driver changes the reported models and axis 2 metadata. It retains simulated serials, synthetic inputs and the isolated driver identity. It does not simulate a physical grip or verify a Steam Frame button binding. The original five-channel observed profile still omits Confirm.

Local run `fw-observed95a` (PID 5776) recorded both expected model strings, valid poses and all five axis types on each hand in `hands95.json`. Right A selected Continue, the paired device released during loading and the gameplay camera took over. Input transitioned through disabled, waiting and active across a VR restart. The camera turned 9.49 degrees and moved 0.95 game units forward. The 17 stereo pairs passed placement, restoration, UI and submission checks. The desktop elevator view stayed aligned. Median intervals were 19.93 ms over 345 frames after Continue and 20.08 ms over 339 frames after walking. All replaced files and nine baseline save hashes matched after cleanup.

The build passed 3,320 managed checks, 115 Python tests, 167 CLI checks and 53 distribution hashes. This archive has one simulated Firewatch run. The six-launch report below applies to the previous archive. Neither report certifies physical gameplay.

## Six preset launches on launch90, 2026-12-17

**Gameplay failed on recheck. Timing data passed validation. Physical gameplay and sustained refresh remain unverified.** All six sessions used `UGEVR-launch90.zip` (SHA-256 `c4e1f6a5385449ed2dacefd0fb4916518145af26ac7b02d08483120343b1f219`), two simulated hands and five degrees of outward rotation per eye. The corrected report is `evidence/preset93-corrected96.json` (exit 1). The original `evidence/preset93-six.json` and earlier reports used a parser that missed exception names on lines without a colon. Both `ow-cadence91b` and `ow-preset93b` logged a NullReferenceException in QuantumMoon.OnDisable during shutdown. Neither `ow-preset93a` nor the three Firewatch logs showed that exception. The 26 payload hashes matched across all six deployments. The verifier checked separate process starts, run and deployment IDs, compositor focus and renderer, tracking settings, input across disable and resume, restoration and clean exit.

| Game | Runs | Captured pairs | Stationary frames | Median interval range | Peak interval |
| --- | ---: | ---: | ---: | ---: | ---: |
| Firewatch | 3 | 51 | 2,151 | 18.75?19.40 ms | 40.93 ms |
| Outer Wilds | 3 | 141 | 1,224 | 32.87?33.49 ms | 77.62 ms |

All 192 pairs passed placement, pre-render view, stereo submission and UI checks. The 63 pre-capture observations, 180 stationary spot samples and 12 timing histories passed with no gaps or zero intervals. This checks measurement validity. Both games exceeded the 11.11 ms frame budget for 90 Hz. The debug display reported drops in 1,125 records and no presentations in the remaining 2,250. No physical display or streaming conclusions follow from those counters.

The two additional Outer Wilds expeditions (`ow-preset93a`, PID 45220 and `ow-preset93b`, PID 50820) covered 46 pairs each using the same preset and diagnostics as `ow-cadence91b`. Steering was adjusted to reach the prompts. Each run reached the elevator keypad, changed camera slots, returned to the original slot and moved away. All nine baseline save files matched their initial hashes after both runs. The disposable copy was removed and the isolated SteamVR monitor exited gracefully.

### Desktop observation

In a shell configured for the isolated simulator, run `scripts/Save-SimulatedDesktop.ps1 -SessionDirectory $session -Checkpoint active` before disabling, then use `disabled` and `resumed` after the respective acknowledgements. This Windows-only helper verifies the owned test game, process creation time, session identity, rendering and paired input states. It reads the Unity window client area with PrintWindow. Compare each PNG with its adjacent status file and inspect the game scene manually.

The initial fixed-size capture rejected the first run's window. With per-monitor DPI awareness the actual client size was 3840 ? 2160 despite 1280 ? 720 launch arguments. Only resumed evidence was collected in that first run. The second run captured all three states. The campfire scene, stick and prompts stayed aligned, with visible changes in the flames. Rendering was active, inactive and active at revisions 0, 1 and 2. Submitted pair counts were 5,658, 5,694 and 5,894. These are window observations at one location. The Firewatch follow-up below completes the same simulated window check.

### Firewatch desktop follow-up and resolution comparison

Firewatch session `fw-desktop94a` (PID 51344) used the same launch90 distribution and diagnostic configuration as the three Firewatch runs below. This extra launch is separate from the six-run totals. The elevator doors, reticle and controls stayed aligned in all three Windows captures. The desktop remained a single game view. Rendering and gameplay input were active, disabled and active at revisions 0, 1 and 2, with 3,912, 3,954 and 4,349 submitted pairs respectively. The largest mean absolute per-channel difference from the initial image was below 0.05 on the 0?255 scale. These are spot observations of a mostly stationary scene.

All 17 stereo pairs passed placement, camera restoration, UI and submission checks. The 348-frame Continue history had a median client interval of 19.41 ms and the 360-frame post-walk history had a median of 18.91 ms. Both histories were complete with positive timings. The stop acknowledged disable, restored replaced files by hash and exited cleanly. The original save hashes matched and the simulator shut down gracefully.

| Session | Requested size | Unity Screen.width ? Screen.height at stereo captures | Windows client area at all three checkpoints |
| --- | --- | --- | --- |
| fw-desktop94a | 1280 ? 720 | 3840 ? 2160 (17) | 3840 ? 2160 |
| ow-preset93b | 1280 ? 720 | 1280 ? 720 (46) | 3840 ? 2160 |

The same per-game Unity sizes appeared in the other five sessions in the combined audit. The Windows client area alone cannot establish the game's internal rendering cost. Unity Screen dimensions describe the game screen at a capture, independently of the per-eye targets.

Run the following from the repository root. The local result is `evidence/desktop94.json`. The verifier compares process, session, revision, input state, rendering and submission counts with the lifecycle receipts. It checks for uniform images and size changes, records SHA-256 hashes and reports differences from the active image. Visual inspection remains necessary for scene and UI correctness.

```powershell
python diagnostics/verify_simulated_desktop.py dist/UGEVR-launch90.zip "$env:UGEVR_EVIDENCE_ROOT/fw94-95/fw-desktop94a" "$env:UGEVR_EVIDENCE_ROOT/preset93/ow-preset93b"
```

### Recheck from local archives

The latest two Outer Wilds sessions and their sweeps were archived with 1,882 verified files under the local test drive. The file manifest is `evidence/preset93-manifest.csv`. The earlier expedition is still in the workspace.

```powershell
$base = $env:UGEVR_EVIDENCE_ROOT
$folders = @(
    "$base/preset92/fw-preset92a", "$base/preset92/fw-preset92b", "$base/preset92/fw-preset92c",
    'evidence/ow-cadence91b', "$base/preset93/ow-preset93a", "$base/preset93/ow-preset93b"
)
$canted = foreach ($folder in $folders) { '--canted-session'; Split-Path $folder -Leaf }
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-launch90.zip @folders @canted `
    --outer-world --check-ui --check-timing --require-firewatch-recenter `
    --require-firewatch-history --require-outer-history
```

## Three Firewatch preset runs on launch90, 2026-12-17

The same launch90 archive identified below completed three independent Firewatch Continue sessions using `--game-preset firewatch-v1`. The disposable copy started with diagnostics for image capture, pre-UI comparison, hierarchy, uncropped UI, guarded camera failures and Rewired readback. The preset supplied the input, tracking and rendering settings. All three sessions used canted simulated eyes and paired hands.

| Session | PID | Continue frames | Continue median (ms) | Walk frames | Walk median (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| fw-preset92a | 54068 | 366 | 18.75 | 360 | 19.13 |
| fw-preset92b | 19652 | 360 | 19.00 | 354 | 19.40 |
| fw-preset92c | 47264 | 351 | 19.20 | 360 | 18.97 |

The 51 stereo pairs passed the Continue interaction, camera placement, pre-render view, UI panel and stereo submission checks. Each run covered recentering, disable and resume, turning, walking and a seven-pose sweep. Paired input went from disabled through waiting to active. All 21 sweep samples and six stationary histories passed timing validity with no gaps or zero intervals. Peak client interval was 40.93 ms. All replaced files were restored by hash after each stop. The nine original save hashes remained unchanged. SteamVR exited gracefully.

The median pre-submit GPU time ranged from 16.36 to 17.48 ms. Median WaitGetPoses to second submission was 16.87 to 17.46 ms, compared with about 30 ms on Outer Wilds. Median Submit call duration was under 0.03 ms in both games. GPU and CPU timings overlap. In Firewatch, 1,434 of 2,151 records showed no presents and 717 reported drops. Outer Wilds showed the same two-to-one ratio. This pattern under the simulated driver warrants checking the display simulation before interpreting counters as physical playback. Neither game established a sustained 90 Hz cadence.

Use `scripts/Measure-SimulatedTiming.ps1` with checkpoints `continue` and `walk` for Firewatch. The aggregate verifier accepts `--check-timing --require-firewatch-history --require-outer-history --outer-world` alongside the existing stereo and recenter options. It still requires three runs per configuration across both games. At this stage one Outer Wilds expedition had been recorded. The combined report above adds the other two.

Local reports are in `evidence/fw-preset92{a,b,c}/gameplay92.json`. Full session and sweep folders including the images are archived on the local test drive under `$UGEVR_EVIDENCE_ROOT/preset92`. Use those folders for pixel rechecks. The SHA-256 manifest is `evidence/preset92-manifest.csv`.

## Outer Wilds gameplay and frame timing on launch90, 2026-12-17

One expedition with `--game-preset outer-wilds-v1` reached the elevator on the launch90 archive identified below. The only initial injector config entries enabled images, pre-UI capture and eye hierarchy diagnostics. Local evidence is in `evidence/ow-cadence91b` and `evidence/cadence91.json`. The earlier attempt `ow-cadence91a` missed a post-restart trigger capture deadline and remains incomplete. The pressure script now targets 1,500 ms after pulse start including probe startup, retaining the 1,800 ms rejection deadline.

All 49 captured pairs passed placement, camera restoration, view, UI comparison and stereo submission checks. The run included wake-up, roasting, recenter, a VR restart, partial and full pulls on both sides of restart, movement, camera shortcuts and the elevator prompt. An initial modifier-only attempt left roasting active. The left trigger exited the interaction. Both extra captures were retained. Bright scene pixels below the keypad label affected the final-image bounds. Subtracting the paired pre-UI scene left 222 and 229 new bright pixels inside the existing geometry limits. The corrected parser detected a NullReferenceException during shutdown.

| Stationary checkpoint | Revisited frames | Median client interval | Maximum interval | Median pre-submit GPU | Median WaitGetPoses to second Submit | Median Submit call |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Campfire | 204 | 32.87 ms | 77.62 ms | 24.51 ms | 29.95 ms | 0.027 ms |
| Elevator | 201 | 33.34 ms | 75.77 ms | 25.61 ms | 30.03 ms | 0.028 ms |

All 14 pre-capture samples, 30 stationary spot readings and both continuous histories passed timing validity. The probe now uses one background connection per stationary window, so avoid attributing differences from older windows solely to rendering. Poses were ready before the client call in 399 of 405 records. The dominant measured span was between requesting poses and submitting the second eye. GPU and CPU spans overlap. The compositor reported dropped presentations on 135 records and zero presents on 270. Simulated presentation counters do not establish physical refresh behavior. Smooth playback remains unproven.

Rechecking the old `ow-root89a` elevator history still fails on index 12004. It has zero client interval and zero pre/post-submit GPU times. Total GPU time equals compositor GPU time (0.075776 ms) with one drop. This suggests a compositor-only record. The original observations lack event timestamps, so the cause remains uncertain.

Both sessions stopped with acknowledged disable and restored file hashes. All nine baseline save files across both games retained their hashes. The isolated SteamVR monitor exited gracefully.

## Session preset checks on launch90, 2026-12-17

Archive `UGEVR-launch90.zip` SHA-256 `c4e1f6a5385449ed2dacefd0fb4916518145af26ac7b02d08483120343b1f219` passed 167 public CLI checks and 53 distribution hash checks. The managed and Python suites passed 3,300 and 110 checks respectively.

Used [session presets](session-controller.md#test-game-presets) with no saved tracking profile, isolated OpenVR canted eyes and simulated hands. Excluded the injector config from both disposable copies. Used the default file generated by Firewatch for its repeat launch. Each process had compositor focus and was the last renderer. The final gesture status for each showed the requested preset, active paired input and active rendering.

| Local evidence | Launch result | Submitted pairs by fourth gesture |
| --- | --- | ---: |
| `fw-launch90a` | 120 s readiness timeout during concurrent disk copy, later active in the same process | 4,020 |
| `fw-launch90b` | Active within deadline | 3,382 |
| `ow-launch90a` | Active within deadline | 1,876 |

After input became active, ran `scripts/Test-SimulatedInputResume.ps1` with `-RequireGameplayInputState -WithoutCaptures`. All three sessions selected slots 1, 3, 2, 1 across three disable/enable cycles each. Stop acknowledged disable, confirmed process exit, restored all three replaced files by hash and completed cleanup in each case. Generated files kept gameplay input set to none, conflict policy at refuse and capture off. The repeat Firewatch config matched its prior hash.

This checks startup and input through status. It does not revalidate the image, gameplay or frame timing evidence below on the new archive. Physical Steam Frame checks remain open.

## Six launches on root88, 2026-12-17

**Simulated gameplay passed. Timing failed. Physical gameplay remains unverified.** The same `UGEVR-root88.zip` (SHA-256 `9ae6bdbcb9976dff90cf3d5166c01954fb34051bd2500a83c070a48bd26251f1`) ran three times per game with two simulated controllers and five degrees of outward rotation per eye. All 189 captured stereo pairs passed strict Transform placement, pre-render view, stereo submission and UI checks. The aggregate verifier returns exit code 1 and retains the failed timing window. The local report is `evidence/root89-six.json`.

Firewatch used the configuration and route described below (51 pairs). Outer Wilds used `slice-flush-tilt-v1` at 0.75 render scale and 0.875 units per metre. Both eye refinements were enabled. The root camera selector was empty, the shadow cap was zero and the lightweight UI camera was off. Each expedition passed 46 pairs through the title-to-player transition, wake-up, campfire, recenter, restart, trigger extension, movement, elevator prompt and camera slot changes. Steering was adjusted to reach the prompts. These are comparable checkpoints with different viewpoints.

| Outer Wilds run | PID | Camp frames | Camp median interval (ms) | Elevator frames | Elevator median interval (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| ow-root89a | 51852 | 243 | 36.73 | 253 | 35.59 |
| ow-root89b | 51192 | 249 | 36.21 | 246 | 36.58 |
| ow-root89c | 24560 | 246 | 35.90 | 249 | 36.00 |

The 63 pre-capture probes across both games and all 90 stationary Outer Wilds spot samples had positive timing readings. The six stationary histories covered 1,486 frames without gaps. Three overlapping records for index 12004 at the first elevator showed a zero client interval. Index 12005 had 70.44 ms pre-submit GPU time and 12006 had an 83.72 ms client interval. The longest interval across all windows was 87.83 ms. Timing checks measure data validity and coverage. A passing window alone does not establish comfortable playback. The simulator exited gracefully and all three Outer Wilds deployments, loader logs and nine baseline saves matched after cleanup.

Reproduce the combined verdict in PowerShell with the local evidence present.

```powershell
$names = 'fw-root88a','fw-root88b','fw-root88c','ow-root89a','ow-root89b','ow-root89c'
$folders = foreach ($name in $names) { "evidence/$name" }
$canted = foreach ($name in $names) { '--canted-session'; $name }
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-root88.zip @folders @canted --outer-world --check-ui --check-timing --require-firewatch-recenter --require-outer-history
```

## Firewatch guarded root eyes, 2026-12-17

**Three simulated launches passed the Firewatch Continue route.** Archive `UGEVR-root88.zip` SHA-256 `9ae6bdbcb9976dff90cf3d5166c01954fb34051bd2500a83c070a48bd26251f1` used the canted simulator and two controllers with the previous axis76 Firewatch profile, render scale 1.25, 1.25 units per metre and `slice-copy-tilt-fov-v1`. The new opt-in setting is `RootEyeCamera = ActualCamera/PlayerCamera` under `[Rendering]`. Keep the existing mesh selector unchanged. The second name in the root setting is the camera's immediate parent. The mesh's immediate parent is henry.

| Session | PID | Turn (degrees) | Forward (game units) | Strict pairs | Median sweep interval (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| fw-root88a | 34492 | 8.83 | 0.925 | 17/17 | 21.03 |
| fw-root88b | 49948 | 9.22 | 0.954 | 17/17 | 21.00 |
| fw-root88c | 17512 | 8.91 | 0.953 | 17/17 | 21.32 |

All 51 pairs passed strict Transform, pre-render view, submission and UI panel checks. Each menu pair retained the parent hierarchy. The other 48 pairs recorded one transform per eye during placement and 96 ordered restoration messages. All three runs exercised Continue, gameplay input handoff, short and held recenter checks, restart, turning, walking and seven tracking poses. Each launch restored the deployed files and loader log. Nine baseline save files matched after the runs. The isolated simulator exited gracefully.

Reproduce the verdict in `evidence/root88-three.json` with

```powershell
python diagnostics/verify_root_eyes.py dist/UGEVR-root88.zip evidence/fw-root88a evidence/fw-root88b evidence/fw-root88c
```

The camera keeps its game components. The injector temporarily unparents the matched camera with world pose preservation, assigns the intended float world position without the cancelling translations, then restores its parent, sibling index and exact local eye pose before guarded desktop restoration. Root rendering is off by default and requires guarded-local restoration. It can trigger hierarchy callbacks, move child objects and alter the hierarchy visible to game scripts. The first selector trials skipped a parent mismatch. In `fw-root87b` Unity normalized a local quaternion on restoration during walking. The guard refused the changed pose and disabled VR. Root88 repeats the original world rotation assignment under the restored parent when necessary and still requires exact equality.

These timings are seven pre-capture readings per launch. They do not establish sustained cadence. Only the menu and elevator route were exercised with this setting. Physical headset behavior and callback side effects in other scenes remain unverified. The six-launch report above covers Outer Wilds with this archive.

## Outer Wilds shadow distance, 2026-12-17

**The baseline passed this simulator route. The capped run failed placement and timing.** Both used `UGEVR-shadow83.zip` (SHA-256 `f514b6dfc9f4ca09888f832237f6e9fcd5b925cba9641363f320652343b91576`), two virtual controllers, canted eyes, 0.875 units per metre and 0.75 render scale. The capped run changed only `[Rendering] EyeShadowDistanceMeters` from 0 to 12. Zero leaves game settings alone. A positive value limits global shadow distance during synchronous scene eye rendering, including any nested cameras. The injector restores its own setting before UI rendering and relinquishes control if a game callback changes it. This option can remove distant shadows. Keep it off by default.

| Run and location | Frames revisited | Median pre-submit GPU ms | Median client ms | Peak client ms |
| --- | ---: | ---: | ---: | ---: |
| Default campfire | 249 | 26.47 | 36.25 | 81.88 |
| Capped campfire | 251 | 25.91 | 35.56 | 96.31 |
| Default elevator | 252 | 26.56 | 35.74 | 80.54 |
| Capped elevator | 237 | 27.77 | 38.79 | 82.53 |

All histories covered their windows. Capped campfire indices 21243 and 21245 had zero client intervals. There was no consistent improvement. Each setting had one run and the exact viewpoints differed. The 46 default pairs reported 200 world units after each eye. All 45 capped pairs reported 10.5 units applied and 200 after each eye. Both runs passed pre-render view, submission, UI, trigger extension, restart and recenter checks. Deployment, BepInEx log and nine save hashes matched after both exits. The simulator shut down gracefully.

Run `python diagnostics/compare_overlay_cost.py dist/UGEVR-shadow83.zip evidence/ow-shadow83b evidence/ow-shadow83c --shadow-meters 12` to reproduce the nonzero verdict. Local results are in `evidence/shadow83-results.json`.

Capped frame 6391 missed left-eye Transform X by an absolute error of 0.00002586. The data do not establish a link to shadows. `OuterEyeReplay` reproduces that measured position and the unsuccessful isolated-axis search from its captured parent chain. A single additional midpoint probe between 1 and 1.5 times the dominant-axis correction brought all three coordinates inside the original tolerance. This change is in `UGEVR-midpoint84.zip` (SHA-256 `77d13d8f0fe4ce99f455015c9d7916575c764a4bdded6c5bd2197ae469931d50`). Only the managed replay has tested this correction so far. Neither run validates physical gameplay or Firewatch.

## Outer Wilds frame history, 2026-12-17

**Timing failed despite 30 positive spot readings.** The same residual81 distribution ran another expedition with canted eyes in `ow-history82b`. All 46 stereo pairs passed placement, pre-render view, submission and UI checks. Recenter, analog extension, restart and elevator prompt checks passed. Three final corrections were observed. Two improved the measured position and one restored it. All three already met tolerance. Both pose sweeps had seven positive timing samples. Deployment and save hashes matched after exit.

Build `diagnostics/VRProbe` in Release before using `scripts/Measure-SimulatedTiming.ps1`. The script now requests `--timing-history`. Each of 15 probes retains the independent latest sample and up to 64 records from OpenVR GetFrameTimings. For each frame index from the first spot sample up to but excluding the last, use the last available observation by a subsequent probe. The stationary verdict still requires the original samples to pass. When histories are present it also requires complete coverage and positive GPU and client timings throughout. Legacy samples lack history and cannot pass the dedicated audit.

| Location | Revisited frames | Missing | Zero intervals | Median pre-submit GPU ms | Median post-submit GPU ms | Median client ms | Peak client ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Campfire | 249 | 0 | 0 | 26.25 | 3.27 | 36.20 | 79.82 |
| Elevator | 255 | 0 | 3 | 26.34 | 3.04 | 35.84 | 114.51 |

History medians include the zero records. All four reads of indices 12306?12308 showed zero client intervals. Index 12309 had 101.39 ms of pre-submit GPU work and 12310 had a 114.51 ms client interval. The stall was visible between probes. This does not establish why earlier runs had occasional zeros. The pinned OpenVR header notes GPU timings may include work from other processes. The figures do not isolate individual render passes or predict headset performance.

Reproduce the failed timing verdict (exit 1) with `python diagnostics/verify_timing_history.py dist/UGEVR-residual81.zip evidence/ow-history82b`. Local reports are `evidence/history82-timing.json` and `evidence/history82-world.json`. The simulator exited gracefully. Firewatch and physical gameplay were outside this run.

## Outer Wilds live residual correction, 2026-12-17

**Placement passed. The combined run failed timing.** `UGEVR-residual81.zip` (SHA-256 `1b71e50515ff6172fce9dd6e0cabc17d9deae49ef8af7d469c3eb12047649d6e`) added a `beforeFinish` readback to hierarchy captures for the residual80 correction. The isolated simulator used the baseline camera mode, canted eyes, 0.75 render scale and 0.875 units per metre. In `ow-residual81b` all 46 stereo pairs passed placement, pre-render view, submission and UI checks. Recenter, seven poses at each location, restart, trigger extension and elevator prompt checks passed. Partial and full trigger disparity was 22 and 14 pixels both before and after restart.

The final half step reduced right-eye Euclidean error from 14.75 to 6.45 millionths of a game unit in frame 5596 and retained the original 15.84 in frame 6478. Both already passed before the retry. No other captured eye attempted it. This confirms live execution and one improvement, but does not reproduce the original failing case in game. Running the updated checks against the prior baseline still fails on frame 7078. To review the eye results run `python diagnostics/measure_simulated_eyes.py evidence/ow-residual81b --canted`. The full local report is `evidence/residual81-world.json`.

All 14 sweep timing probes and 29 of 30 stationary samples had positive intervals. Stationary median GPU time and client interval were 31.82 and 36.77 ms at camp, 30.76 and 38.91 ms at the platform. Camp compositor index 10337 reported zero client interval, 0.071552 ms GPU time, four presents, four drops and four mispresents. These are one sample's counters. The other 29 stationary samples all reported zero presents, so the latest-frame counters cannot establish a session drop rate. The invalid sample remains in the failed verdict and outside the medians.

Deployment hashes, the BepInEx log and nine save files matched their baselines. SteamVR exited gracefully. This run did not test Firewatch or physical gameplay.

## Outer Wilds rounding replay, 2026-12-17

`tests/ManagedBoundary/OuterEyeReplay.cs` replays the six non-identity parents of the left eye in `ow-ui79b` frame 7078. The binary32 calculation reproduces the recorded world position exactly. The initial local position before correction was never captured. Two synthetic starting positions reach the same measured miss after different paths through the old search (a successful half step and three full steps). Disabling the final retry reproduced the miss in both cases.

With `RefineEyePosition` enabled, the injector now tries one additional half step after either path if the remaining error exceeds 15 micrometres and stays within the 2 mm guard. A failed attempt restores the previous local position. Both cases reach the recorded miss before that step and finish within the original per-axis tolerance. This replay only establishes that a closer pose is reachable in the model. It does not change the failed live verdict below or address the Firewatch translation limit.

The development build is `UGEVR-residual80.zip` (SHA-256 `37c85ded79e3d1569add4e82813346ddf3b28828cd2846d319f535720bf19007`). Run `dotnet run --project tests/ManagedBoundary -c Release` for the fixture.

## Outer Wilds UI camera comparison, 2026-12-17

**Combined verdict failed.** Both launches used `UGEVR-ui79.zip` (SHA-256 `c65f7475a3982c55ee513a888c9f51a44492beb4aeb21a3057268a6f7de3276c`), the canted simulator, two controllers, 0.875 units per metre and 0.75 render scale. The optional `[UI] LightweightOverlayCamera` disables depth texture requests, HDR and MSAA on the private UI camera after copying scene settings. The initial readback showed only HDR changed. The scene retained HDR. Keep this option off by default because custom UI shaders may rely on these features and this run showed no consistent speedup.

| Location | Default GPU / interval (ms) | Lightweight GPU / interval (ms) |
| --- | ---: | ---: |
| Campfire | 31.29 / 37.14 | 31.28 / 38.10 |
| Elevator | 30.75 / 38.90 | 31.05 / 37.21 |

Each cell gives median GPU render time and client frame interval from 15 stationary probes without image capture. The lightweight campfire window failed because probe 20752 reported a zero client interval. The report retains that sample and excludes it from medians. One run per setting and slightly different viewpoints limit comparisons.

All 93 stereo pairs passed submission, pre-render view and UI checks. Both runs passed analog extension before and after restarting VR, recentering and elevator prompt checks. In `ow-ui79b`, frame 7078 (moveStick) missed the left eye Transform X tolerance by about 0.00000035 game units. The absolute error was 0.00002144. The other 45 pairs and all 47 in `ow-ui79c` passed placement. Both deployments restored and the isolated simulator exited gracefully. Physical gameplay remains unverified.

Reproduce the nonzero verdict with `python diagnostics/compare_overlay_cost.py dist/UGEVR-ui79.zip evidence/ow-ui79b evidence/ow-ui79c`. The local report is `evidence/ui79-result.json`.

## Six launches and compositor timing on axis76, 2026-12-17

**Combined verdict failed.** The same `UGEVR-axis76.zip` archive ran three times per game with simulated controllers and five degrees of outward eye rotation. All 221 pairs passed pre-render view, submission and UI comparisons. Firewatch failed strict placement on 47 of 51 pairs as detailed below. Outer Wilds passed strict placement on all 170 pairs, including 79 in the extended first run, 46 in `ow-axis76b` (PID 6288) and 45 in `ow-axis76c` (PID 51616). All Outer Wilds sessions passed the pressure, recenter, restart, movement and elevator prompt checks. Across 29 isolated-axis probes in Outer Wilds, nine reduced measured error and 20 retained the original position. None started outside tolerance.

The tracking sweeps supplied 84 pre-capture compositor samples. Two pitch samples reported a valid timing structure with zero client frame interval, at the platform in run b and camp in run c. The report marks these timing checks failed and retains the samples. Medians use only positive timings. Firewatch sweep median client intervals ranged from 19.27 to 21.92 ms. Outer Wilds sweep medians ranged from 34.14 to 40.04 ms.

Separate stationary windows used 15 probes each without stereo captures or pose changes. Each sample matched the game's focus and renderer. The same simulated head transform was observed throughout each window.

| Outer Wilds session | Location | Median GPU render (ms) | Median client interval (ms) |
| --- | --- | ---: | ---: |
| ow-axis76b | Campfire | 28.97 | 36.86 |
| ow-axis76b | Elevator | 29.67 | 37.10 |
| ow-axis76c | Campfire | 29.94 | 37.38 |
| ow-axis76c | Elevator | 29.66 | 38.04 |

These are sparse simulator measurements with VRProbe active. They do not establish headset latency, sustained frame rate or comfort. The long client intervals persisted outside capture sweeps. Physical gameplay remains unverified.

To repeat the stationary samples, run `scripts/Measure-SimulatedTiming.ps1 -SessionDirectory $session -Checkpoint camp` after the post-restart trigger check and use `-Checkpoint platform` at the keypad before the tracking sweep. Reproduce `evidence/axis78-six.json` with the following command. It returns exit code 1.

```powershell
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-axis76.zip evidence/fw-axis76a evidence/fw-axis76b evidence/fw-axis76c evidence/ow-axis76 evidence/ow-axis76b evidence/ow-axis76c --outer-world --canted-session fw-axis76a --canted-session fw-axis76c --canted-session ow-axis76 --canted-session ow-axis76b --canted-session ow-axis76c --canted-session fw-axis76b --check-ui --check-timing --require-firewatch-recenter
```

All 103 offline tests passed. The controller restored the deployments, separate loader logs and nine backed-up saves matched their baselines, and the isolated SteamVR server exited gracefully.

## Firewatch in-game recentering on axis76, 2026-12-17

Three fresh launches used the axis76 archive below, simulated hands and five degrees outward per eye. Firewatch ran at 1.25 units per meter with render scale 1.25, `slice-copy-tilt-fov-v1` and the declared Rewired dual-stick profile. The simulator entered Continue and waited for the gameplay camera and controller handoff. A short gesture kept the old origin. A held gesture adopted the displaced head position and yaw. Returning the head to neutral preserved that origin until the second held gesture reset it. The verifier checked the five poses, controller counters, game camera, generation, submission and both shortcut log records. Both recenters survived in the shortcut counter across VR restart.

| Session | PID | Turn in degrees | Forward game units | Strict placement misses | Missed coordinates |
| --- | ---: | ---: | ---: | ---: | ---: |
| fw-axis76a | 51164 | 9.82 | 0.962 | 16/17 | 33 |
| fw-axis76b | 36276 | 9.69 | 0.957 | 16/17 | 34 |
| fw-axis76c | 44952 | 9.33 | 0.938 | 15/17 | 29 |

All 51 stereo pairs passed the pre-render view and submission checks, including seven post-restart tracking poses per launch. The maximum pre-render coordinate error was 9.90 micrometers. Both eyes matched the UI scratch panel inside the copy region and the pre-UI scene outside it. All 96 missed coordinates were at the nearest binary32 value possible under the recorded translations. None of the 23 isolated-axis attempts changed a position. The strict placement verdict remains failed. This does not establish physical gameplay or headset comfort.

For a fresh run, pass `-CheckRecenter` on the second invocation of `scripts/Test-SimulatedFirewatchContinue.ps1` with the inspected Continue frame number and its printed SHA-256. To inspect recorded evidence, use the commands below for each session. The Continue command reports placement failures separately. The strict sweep command returns exit code 1 for these runs.

```powershell
$session = 'evidence/fw-axis76a'
python diagnostics/verify_firewatch_continue.py dist/UGEVR-axis76.zip $session --canted --require-recenter
python diagnostics/compare_ui_pass.py "$session/UnityVR-evidence" --all --require-panel
python diagnostics/verify_captures.py (Resolve-Path "$session-sweep") --session-dir $session --tracking-profile 1.25 true --render-scale 1.25 --camera-offset-mm 40 0 -80 --require-application-focus --check-stereo-submission --check-depth-slice --check-early-pose --check-render-view --output "$session/sweep-review.json"
```

All 101 offline tests passed. Each deployment and loader log matched its baseline, all nine backed-up save hashes matched and the isolated SteamVR server exited gracefully.

## Outer Wilds isolated-axis correction, 2026-12-17

`dist/UGEVR-axis76.zip` has SHA256 `21c760aa8988ee7a18d0586842c7e00c17fbac8de769a0982d8a2ac93c1ff35d`. The build passed 53 hashes, 162 public CLI checks, 3,265 managed checks and 100 offline tests. With `RefineEyePosition` enabled, a failed multi-axis correction can now try the largest residual world axis alone. The parent inverse maps the isolated step to local space. The fallback retains only measured improvements and leaves parent objects untouched. The existing translation limit and two-millimeter correction bound remain in force.

The canted simulator run `ow-axis76` (PID 17176) used the grid73 Outer Wilds settings. All 79 pairs passed strict camera placement, pre-render views, submission and restoration. The run included 12 extra steady captures and three additional seven-pose sweeps after restart, for five sweeps total. Trigger disparity decreased from 22 to 14 pixels before restart and from 24 to 13 after restart. Both eyes showed the keypad label during the UI pass and cleared it on exit.

With `CaptureEyeHierarchy` enabled, `beforeAxis` records the measured world position immediately before the isolated probe. The independent report in `evidence/ow-axis76-result.json` shows 20 attempts, six improvements and 14 unchanged positions. The largest reduction was 19.27 to 10.17 micrometers at frame 6595. All 20 positions already met per-coordinate tolerance before the fallback. The run therefore does not establish recovery from the earlier frame 6233 miss. The six-launch report above covers the subsequent Outer Wilds and Firewatch runs.

```powershell
python diagnostics/verify_outer_world.py dist/UGEVR-axis76.zip evidence/ow-axis76 --analog --canted
python diagnostics/compare_ui_pass.py evidence/ow-axis76/UnityVR-evidence --all
python diagnostics/measure_slice_views.py evidence/ow-axis76 --canted
```

The deployment and loader log hashes matched, nine save hashes matched, and SteamVR exited gracefully.

## Three fresh launches per game on grid73, 2026-12-17

**Combined verdict failed.** All 175 simulated stereo pairs passed the pre-render and submission checks. Strict Unity Transform placement failed on 34 pairs. One of the post-restart pressure comparisons also failed. All six runs used five degrees outward per eye and the same archive, SHA256 `be31ef05559bb141d118dbfe3aafc4b61eead189dd8b84599b2132d0a1264930`. Render presets and input profiles match the individual grid73 runs below.

| Session | PID | Pairs | Placement misses by pair | Pressure failures |
| --- | ---: | ---: | ---: | --- |
| fw-grid73a | 28344 | 12 | 11 | N/A |
| fw-grid73b | 41860 | 12 | 11 | N/A |
| fw-grid73c | 7972 | 12 | 11 | N/A |
| ow-grid74 | 50976 | 46 | 0 | None |
| ow-grid74b | 48420 | 48 | 1 | First post-restart sample |
| ow-grid74c | 47176 | 45 | 0 | None |

Firewatch passed Continue, restart, turn, walk and seven poses on all launches. All 65 failing coordinates reached their nearest binary32 value under the recorded translation hierarchy. Outer Wilds frame 6233 in the second launch missed the right eye X target by 0.0000207495 game units during lateral movement at the campfire. The rotated and scaled hierarchy does not provide the same bound. The third launch passed that pose.

All Outer Wilds launches reached the elevator after roasting and restarting VR. The second launch measured tip disparity of 18 and 15 pixels at partial and full pressure after restart. The required reduction is at least four pixels. A separate `-Restart After -RepeatAfter` sample in the same scene measured 23 and 15. The repeat contributes two additional pairs and cannot override the original failure.

The `--check-ui` option compares pre-UI, final and submitted images for both eyes. It verifies exact panel copying from scratch textures in Firewatch and checks that the restored Outer Wilds keypad label contains new bright pixels absent from the underlying scene. This establishes the sampled pixel changes. Physical readability, comfort and sensor tracking remain unverified. All 99 offline tests passed, deployment and loader log hashes matched, the nine backed-up saves matched, and isolated SteamVR exited gracefully.

Reproduce `evidence/grid75-six.json` with the following command. Exit code 1 preserves the failed verdict.

```powershell
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-grid73.zip evidence/fw-grid73a evidence/fw-grid73b evidence/fw-grid73c evidence/ow-grid74 evidence/ow-grid74b evidence/ow-grid74c --outer-world --canted-session fw-grid73a --canted-session fw-grid73c --canted-session ow-grid74 --canted-session ow-grid74b --canted-session ow-grid74c --canted-session fw-grid73b --check-ui
```

## Outer Wilds on grid73, 2026-12-17

The same grid73 archive as the Firewatch test below passed a canted Outer Wilds run (`ow-grid74`, PID 50976). The oblique72 settings were retained with `CaptureEyeHierarchy = true`. All 46 stereo pairs passed strict Transform placement and pre-render view checks. Maximum coordinate errors were 14.58 and 3.79 micrometers respectively at 0.875 units per meter. All 92 hierarchy records were complete. The translation-only lower bound used in Firewatch did not apply. This run did not reproduce the earlier Outer Wilds reset miss.

The simulated player entered New Expedition, woke up, recentered, roasted a marshmallow, restarted VR, walked to the elevator and backed away. Both seven-pose sweeps passed. At 40% and 100% trigger pressure, horizontal disparity of the roasting stick tip fell from 22 to 14 pixels before restart and from 20 to 16 pixels after restart. The original search window clipped the animated tip. The verifier now scans rows 180 through 509 and rejects components touching the window boundary. Shape, size and stereo depth limits are unchanged.

The restored viewpoint showed ?Requires Launch Codes? in the inspected capture. The automated check measures the label's geometry and disappearance in both eyes without reading the words. It counted 206 and 218 bright pixels at the keypad. All 99 offline tests passed. Replaying the 175 prior pairs retained the four failed sessions. The game deployment and separate log matched their baselines, all nine backed-up saves matched, and isolated SteamVR exited gracefully.

```powershell
python diagnostics/verify_outer_world.py dist/UGEVR-grid73.zip evidence/ow-grid74 --analog --canted
python diagnostics/measure_slice_views.py evidence/ow-grid74 --canted
```

## Firewatch translation rounding, 2026-12-17

`dist/UGEVR-grid73.zip` has SHA256 `be31ef05559bb141d118dbfe3aafc4b61eead189dd8b84599b2132d0a1264930`. It passed 53 hashes and 162 CLI checks. The managed suite passed 3,261 checks, including a replay of the translation tail from frame 2247 below. Rounding the requested coordinate to float before subtracting the parent shift turned two candidate positions into a tie. Refinement now uses the double-precision target to choose a reachable point and score the measured result. It only moves the eye and keeps the two-millimeter correction bound.

The canted Firewatch run `fw-grid73a` (PID 28344) used the oblique71a settings. Continue, restart, turning, walking, seven tracking poses, UI copy comparisons and all 12 pre-render stereo pairs passed. The largest pre-render coordinate error was 9.21 micrometers at 1.25 units per meter. The strict Transform verdict still failed on 11 pairs. All 24 failing coordinates reached the independent binary32 lower bound in the recorded hierarchy. The run sampled different frames from the prior build. The managed replay isolates the midpoint fix. Deployment, loader log and nine save hashes matched after shutdown. See the six-launch report above for the subsequent simulator runs.

```powershell
python diagnostics/verify_firewatch_continue.py dist/UGEVR-grid73.zip evidence/fw-grid73a --canted
python diagnostics/compare_ui_pass.py evidence/fw-grid73a/UnityVR-evidence --all --require-panel
python diagnostics/measure_slice_views.py evidence/fw-grid73a --canted
```

## Six launches on the oblique71 archive, 2026-12-17

The simulator submitted stereo views and passed the pre-render eye checks on all 175 recorded pairs. The combined verdict in `evidence/oblique72-six.json` is **failed** because 34 pairs missed strict Unity Transform placement. The command below returns exit code 1. It checks three launches per game on the same archive, including deployment, input, camera restoration, rendering and shutdown. Only `fw-oblique71b` used parallel eyes. The others had five degrees of outward rotation per eye.

```powershell
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-oblique71.zip evidence/fw-oblique71a evidence/fw-oblique71b evidence/fw-oblique71c evidence/ow-oblique72 evidence/ow-oblique72b evidence/ow-oblique72c --outer-world --canted-session fw-oblique71a --canted-session fw-oblique71c --canted-session ow-oblique72 --canted-session ow-oblique72b --canted-session ow-oblique72c
```

| Session | PID | Pairs | Pairs failing Transform placement |
| --- | ---: | ---: | ---: |
| fw-oblique71a | 51972 | 12 | 11 |
| fw-oblique71b | 45780 | 12 | 11 |
| fw-oblique71c | 38120 | 12 | 11 |
| ow-oblique72 | 51352 | 46 | 1 |
| ow-oblique72b | 47372 | 46 | 0 |
| ow-oblique72c | 21140 | 47 | 0 |

All three Firewatch sessions passed Continue, VR restart, turn, walk, tracking and UI panel copy comparisons. In the recorded translation hierarchies all 75 failing coordinates had a binary32 minimum error above tolerance. Of these, 74 reached the closest representable value. The exception was the right eye X coordinate on frame 2247 of the third run, with error 0.0000310932 game units and a minimum of 0.0000299420. This bound assumes the recorded hierarchy stays in place.

Outer Wilds used `slice-flush-tilt-v1` at scale 0.75 and 0.875 units per meter. Each run entered New Expedition, woke up, approached the fire, recentered, roasted a marshmallow and reached the elevator launch-code prompt. The 40% and 100% trigger samples showed distinct stick extension in both eyes before and after VR restart. Each run included seven poses at the campfire and seven at the platform. On the first campfire reset, frame 6227, the right eye X Transform error was 0.0000231329 game units. No translation bound was established for that case. Both repeats passed strict placement.

The simulator exited gracefully, deployment hashes and separate loader logs matched, and nine backed-up save files matched. All 97 offline tests passed. Physical tracking, controller ergonomics, UI readability and comfort still require a headset.

## Firewatch canted panel copying, 2026-12-17

`dist/UGEVR-oblique71.zip` has SHA256 `356ae8b451d6968e27cc555357d712b6c00859e5e8afeb9a276d1f8f8cc174fb`. It passed 53 hashes, 162 public CLI checks, 3,259 managed checks and 95 offline tests. Both Firewatch launches used `slice-copy-tilt-fov-v1`, scale 1.25, 1.25 units per meter, the feed68 gameplay settings and both before-UI and uncropped captures. SteamVR reported 64 mm IPD with five degrees outward per eye in `fw-oblique71a` (PID 51972) and parallel eyes in `fw-oblique71b` (PID 45780).

The first experiment `fw-panel71a` passed the pixel comparisons but failed the oblique clip centering check. The refined canted path now uses the tracked axial eye offset for plane depth so the rounded Transform does not displace the clip center. The final runs passed the slice checks, Continue handoff, VR restart, turning, walking, camera restoration, render views and submission. Each includes seven tracking poses. Strict Transform placement still failed on 11 of 12 pairs per run.

Across all 48 eye images the final RGB values matched the UI scratch target inside the panel and the original scene outside it. The canted path used 61 to 121 copy regions per eye and excluded up to 137,958 solid black pixels per eye. Parallel views used one rectangle per eye. This verifies the sampled copy boundaries, not the source of the black pixels or headset comfort. Both deployments and loader logs matched their baselines and all nine backed-up saves matched.

```powershell
python diagnostics/compare_ui_pass.py evidence/fw-oblique71a/UnityVR-evidence --all --require-panel
python diagnostics/measure_slice_views.py evidence/fw-oblique71a --canted
python diagnostics/verify_firewatch_continue.py dist/UGEVR-oblique71.zip evidence/fw-oblique71a --canted
```

For parallel eyes use `fw-oblique71b` and omit `--canted`.

## Canted headset and parallel regression, 2026-12-17

`dist/UGEVR-cant70.zip` has SHA256 `1300fe9380e0daa09c755f4acd62f3655cea08494ea1be27aa96435801e9ecf4`. The distribution passed 53 hashes and 162 CLI checks. The managed suite passed 3,251 checks and the offline suite passed 94 tests. Build the diagnostic driver with `diagnostics/test-hmd-driver/build.ps1`. Pass `-CantedEyes` to `scripts/Use-IsolatedTestHeadset.ps1` for five degrees of outward yaw per eye. The default remains parallel. Both use 64 mm eye separation.

Outer Wilds 2019.4.39f1 ran with `slice-flush-tilt-v1`, scale 0.75, 0.875 units per meter, slot 2, simulated hands, the world64 analog configuration and CaptureBeforeUi enabled. SteamVR probes confirmed the eye rotations. Canted session `ow-cant70` (PID 47260) passed 27 stereo pairs from the menu through Wake Up, campfire interaction, recenter, tracking, VR restart and walking away. Before/after images showed prompts in each eye. The version text at the left edge was partly cropped in the right title eye. The menu selections remained visible. Parallel session `ow-parallel70` (PID 46712) passed nine pairs at the menu including restart. Each run passed all seven tracking cases with exact submitted RGB agreement. Both deployments restored, loader logs were unchanged, all nine save hashes matched and both isolated servers exited gracefully.

```powershell
python diagnostics/measure_simulated_eyes.py evidence/ow-cant70 --canted
python diagnostics/measure_slice_views.py evidence/ow-cant70 --canted
python diagnostics/verify_captures.py ow-cant70-camp --render-scale .75 --tracking-profile .875 true --camera-offset-mm 40 0 -80 --require-application-focus --check-stereo-submission --check-depth-slice --check-early-pose --session-dir evidence/ow-cant70 --check-render-view --output evidence/ow-cant70-sweep.json
```

The slice check intersects each eye's four frustum corners with the panel independently and verifies that samples 1.1% in front and behind are clipped. Omit `--canted` for parallel eyes and use `ow-parallel70-menu` for the parallel tracking sweep. Canted rectangular copying remains unsupported. This archive has no Firewatch or physical verification. The earlier Firewatch hierarchy limits still apply.

## Same-archive in-world gameplay, 2026-12-17

The feed68 archive below ran three fresh Outer Wilds expeditions using the UGEVRPoC test profile. All three transitioned from the title camera to PlayerCamera, woke, approached the campfire, recentered, roasted a marshmallow, restarted VR, put the stick away and walked to the launch controls. The Requires Launch Codes prompt was visible. Each run includes seven simulated tracking poses at the fire and seven at the platform, then a change to slot 3 and back to 2. The runs used analog triggers and the same scale and preset as world64. Timing includes inspection and capture delays.

| Session | PID | Wake to last pulse | Stereo pairs | Tip disparity before restart (partial ? full) | After restart |
| --- | ---: | ---: | ---: | ---: | ---: |
| ow-world69 | 28240 | 188 s | 45 | 22 ? 14.5 px | 24 ? 14 px |
| ow-world69b | 38112 | 171 s | 48 | 22 ? 14 px | 21 ? 15 px |
| ow-world69c | 20728 | 149 s | 45 | 21 ? 15 px | 21 ? 14.5 px |

Use `scripts/Test-SimulatedOuterPressure.ps1 -SessionDirectory $session -Restart Before` after confirming the roasting controls and saving the roast checkpoint. Repeat with `-Restart After` following the camp sweep, disable, re-enable and resumed checkpoint. The first attempt in ow-world69 stopped because the script read headset fields from a controller probe. The original pulse log is in `pulses-before-retry.txt` and the incomplete sample is labeled `abortedPartialBefore`. The corrected script checks both controller focus readings. The repeated pulls passed. The verifier measures the shaded tip in both 939 ? 939 eye images at this specific viewpoint. It requires a unique sizable connected region, consistent stereo heights, reduced area and reduced disparity at full pressure on both sides of restart. This supplements the independent held and neutral controller reads.

```powershell
python diagnostics/verify_simulated_gameplay.py --outer-world dist/UGEVR-feed68.zip evidence/fw-feed68a evidence/fw-feed68c evidence/fw-feed68d evidence/ow-world69 evidence/ow-world69b evidence/ow-world69c
```

The combined audit returned exit code 1. All 174 pairs passed render-view and submission checks. Strict Transform placement passed for all 138 Outer Wilds pairs but failed on 28 of 36 Firewatch pairs. The audit now flags Unity exception headers even without an explicit unhandled-exception prefix. The first Outer Wilds log shows a NullReferenceException in InteractZone.OnExit during OWTriggerVolume.OnDisable after owned device removal and clearing game references. The two later runs walked away from the controls before stopping and did not report this error. Cause remains unproven. The separate failed Firewatch handoff is recorded below.

All three Outer Wilds deployments restored file hashes and preserved the loader log. The nine original saves matched, the disposable copy was removed and the isolated server exited gracefully. These are simulator results only.

## Firewatch callback freshness, 2026-12-17

`dist/UGEVR-feed68.zip` has SHA256 `7dbe80c70d6f605b41e92bc75d0b619e044f65210b58a77d59b26c947096f85f`. The 53 file hashes and 162 public CLI checks passed. The opt-in managed benchmark passed 3,242 checks including late callbacks. To run it in PowerShell, set `$env:UGEVR_BENCH_REWIRED='1'` and `$env:DOTNET_TieredCompilation='0'` in a fresh shell and run `dotnet run --project tests/ManagedBoundary -c Release`. The five-channel fixture allocated about 86,301 bytes per warm callback versus 98,224 previously. This is a managed fixture measurement. Firewatch uses six channels under Unity Mono.

The adapter caches reflection metadata within its lifetime and still reads live values on every ownership check. The callback rechecks the clock immediately before writing channels. Commands expiring during validation cause a neutral write and a fault without increasing the applied update count. The deadline remains 500 ms. The log reports the largest gap between callbacks, maximum time from callback entry through validation, and overrun on expiry for each device.

| Firewatch session | PID | Peak gap (ms) | Peak validation (ms) | Transform failures per 12 pairs |
| --- | ---: | ---: | ---: | ---: |
| fw-feed68a | 48764 | 317.275 | 19.346 | 11 |
| fw-feed68c | 50708 | 77.906 | 15.857 | 11 |
| fw-feed68d | 49328 | 97.567 | 19.297 | 6 |

Session `fw-feed68b` (PID 47800) reached ActualCamera through LoadingCamera but the fixed-delay test stopped while waiting for controller admission. It failed before the walk and is excluded from the completed-pair counts. The test now waits up to 25 seconds for the logged transition, successful owned removal and three neutral reads before requesting a capture. Sessions c and d used this revised script.

All three completed sessions passed Continue, VR restart, turn, walk, seven tracking poses, rendered views and stereo submission. UI alignment improved on 71 eyes and stayed unchanged on one. No expiry occurred in those three sessions. The earlier intermittent timeout remains unexplained. All four deployments restored their baseline hashes. The isolated server exited gracefully and the nine original save files matched. See the in-world session results above for Outer Wilds. Physical gameplay remains unverified.

```powershell
python diagnostics/verify_firewatch_continue.py dist/UGEVR-feed68.zip evidence/fw-feed68c
python diagnostics/measure_slice_views.py evidence/fw-feed68c
```

## Depth-slice alignment, 2026-12-17

The opt-in `RefineEyeView` path now uses the scene view center when refining the depth-slice camera translation. It leaves both Transform readbacks intact. The comparison uses the original UI camera view immediately after reset and the same eye's actual pre-render view. The verifier independently solves the scene matrix, reconstructs the scaled UI target and reports before and after camera-space residuals in micrometers. This measures alignment only. It does not establish visual comfort or explain the black strips.

`dist/UGEVR-slice67.zip` has SHA256 `0b606d9073d3630aa3b8f38d3ea318888df0730309de51c8f877c0a4009dcd32`. It passed 53 distribution hashes and 162 CLI checks. The managed suite passed 3,227 checks and the offline suite passed 89 tests.

```powershell
python diagnostics/measure_slice_views.py evidence/fw-slice67a
python diagnostics/measure_simulated_eyes.py evidence/fw-slice67a
python diagnostics/verify_firewatch_continue.py dist/UGEVR-slice67.zip evidence/fw-slice67a
```

Firewatch sessions `fw-slice67a/b/c` used PIDs 42856, 47704 and 50084. All 72 UI eye residuals improved. The medians went from 3.98, 4.26 and 3.13 to 0.57, 0.59 and 0.54 micrometers respectively. All 36 scene pairs passed render-view and submission checks. Strict Transform placement still failed on 11, 11 and 10 pairs. The first two sessions passed the Continue verifier. The third failed with `source_refresh_expired` between turn frame 2362 and walk frame 2505. The injector released its device and admitted a replacement. Both neighboring logged readbacks were neutral. This does not identify the reason for the delay. All three sessions restored deployment hashes.

Outer Wilds sessions `ow-slice67a/b/c` used PIDs 45252, 48884 and 32052. Nine controller replacements, six Options cycles, held input and cancel checks, 21 tracking poses and all 57 stereo pairs passed. Of 114 UI eye residuals, 93 improved and 21 stayed unchanged. The medians went from 6.36, 6.11 and 5.80 to 3.56, 3.37 and 3.54 micrometers. These sessions covered menus, not in-world Outer Wilds gameplay.

The combined verifier rejects the run set on the Firewatch timeout. Separate audits of all six sessions found no unhandled exceptions or regressions in the UI residuals. All nine backed-up save files matched. Both disposable copies were removed and the isolated server exited gracefully.

```powershell
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-slice67.zip evidence/fw-slice67a evidence/fw-slice67b evidence/fw-slice67c evidence/ow-slice67a evidence/ow-slice67b evidence/ow-slice67c
```

## Same-archive gameplay and controller status, 2026-12-17

The logger65 archive with BepInEx disk logging disabled ran three fresh Firewatch Continue sessions and three fresh Outer Wilds Options sessions. The Outer Wilds runs used PIDs 49988, 5732 and 44024. All nine gamepad replacements resumed after neutral admission. Held input, cancel, both Options cycles, 21 tracking poses and 57 stereo pairs passed. All three deployments restored their baseline hashes. The preexisting BepInEx log kept the same hash. Unity recorded the input and cleanup diagnostics.

Run this combined check against the local captures. It returns exit code 1 when strict placement fails, even if the rendered views pass.

```powershell
python diagnostics/verify_simulated_gameplay.py dist/UGEVR-logger65.zip evidence/fw-logger65a evidence/fw-logger65b evidence/fw-logger65c evidence/ow-logger66a evidence/ow-logger66b evidence/ow-logger66c
```

The six sessions matched the archive payload and restored their deployments. All 93 submitted pairs matched their eye images and passed pre-render checks. The combined result is **failed** because 32 Firewatch pairs exceeded the per-axis transform tolerance. Neither game logged an unhandled exception in these six sessions. This report covers simulated input and tracking. Physical presentation remains unverified.

### Heartbeat replacement test

A local stress fixture alternated fresh and stale timestamps while publishing 4,000 replacements. The old path-based reader recorded 960 age mismatches in 145,264 completed reads, plus 4,147 I/O errors and 14,528 missing-file errors. Reading through one handle with four bounded retries produced 37,726 completed reads without errors or age mismatches in the repeat. Throughput depends on contention. This reproduces a failure mechanism but does not identify the cause of the earlier intermittent camera assertion.

The heartbeat66 controller observed 40 status samples from each of the three logger65 Outer Wilds runs. All 120 matched the session identity, reported a fresh camera offset and had nondecreasing submission counts. The original logger65 controller retained launch and command ownership.

The revised package `UGEVR-heartbeat66.zip` has SHA256 `d21299cfad1a4ecdf248573bd9ad719890d7932c612b19907bd300db0bd0bdcc`. Its controller owned three additional Outer Wilds sessions, `ow-heartbeat66a/b/c` (PIDs 47676, 30656 and 18328). All nine restarts, six Options cycles, 21 tracking poses and 57 stereo pairs passed. The last two sessions recorded 80 extra status samples each. All 160 had fresh identity, nondecreasing submission and command counters and the correct viewpoint for the shortcut count. All deployments restored automatically, the loader log hash stayed unchanged and the nine original save files matched their backups.

The heartbeat66 package passed 53 file hashes and 162 CLI checks. The offline suite passed 86 tests. Firewatch sessions `fw-heartbeat67a/b/d` passed the Continue verifier. Together with the three Outer Wilds sessions they passed 93 stereo render-view and submission checks but failed 32 Firewatch Transform checks. An additional run `fw-heartbeat67c` failed with a controller timeout between pitch and roll. Physical gameplay remains unverified.

## Firewatch cross-game check and loader shutdown, 2026-12-17

The feed64 ZIP from the Outer Wilds runs below also launched Firewatch three times. `verify_simulated_launches.py` matched all 26 payload files in `fw-precision65a/b/c` (PIDs 50104, 32332, 49416) and `ow-feed64a/b/c`. Both games ran with isolated SteamVR and simulated hands. This establishes the same-build simulated lifecycle only. Physical gameplay is still open.

The Firewatch runs used the six-channel Continue profile, slot 2, 1.25 scale, tilt and FOV matching, both eye refinements, hierarchy recording and one optional expiry recovery. Each reached the elevator, restarted VR, turned and walked, then captured seven poses. The controller states were disabled, waiting and active. All 36 pairs matched the submitted textures and passed the pre-render view checks. Of these, 27 failed strict transform checks. For each failing axis the recorded hierarchy placed at least one eye beyond tolerance under the binary32 translation model. The strict check still fails. Runs b and c logged an unhandled null reference from the BepInEx disk logger finalizer despite exit code zero and successful restoration.

### Optional disk logging workaround

The initial short-config experiment `fw-quiet65a` encountered a restoration conflict. The loader expanded the configuration to its full default layout with disk logging off. The original configuration was restored from the verified backup in the disposable game copy, then the deployment restore command confirmed restoration. Do not use that experimental archive. The corrected package pins the expanded layout and leaves the conflict guard unchanged.

The [optional package setting](development-distribution.md#build-once-and-package) produced `UGEVR-logger65.zip` with SHA256 `d4208a2a5de0fc410b8a840c6f775a90fb8c83a87d8e9b314b4279733423e9d6`. Runs `fw-logger65a/b/c` (PIDs 51148, 45972, 22644) repeated the same gameplay sequence. The Unity logs contained injector diagnostics and no unhandled exceptions. The existing BepInEx log hash stayed unchanged. All three deployments restored automatically. All 36 submitted pairs and pre-render views passed. Strict transform failures were 10, 11 and 11 pairs respectively. Run `python diagnostics/verify_firewatch_continue.py dist/UGEVR-logger65.zip evidence/fw-logger65a` for the first recording. This package still needs Outer Wilds testing.

Both logger65 and the default-logging standard65 build passed 53 package hashes and 161 CLI checks. The first standard65 attempt overlapped another test using the same child directory and hit its lease. A second attempt failed the camera preservation assertion. The isolated rerun passed. The cause of the intermittent camera assertion remains unresolved. Nine original save files retained their hashes. The isolated runtime exited gracefully.

## Outer Wilds gamepad replacement and analog gameplay, 2026-12-17

`UGEVR-feed64.zip` SHA256 `a590adc433d91338e3fc2c714cdf5b2249e6117e48e8858cbae4cb571fe470b5` passed 53 distribution hashes, 161 CLI checks, 3,223 managed checks and 85 offline tests. The runs used the simulated HMD and hands, Unity 2019.4.39f1, the flush preset with tilt retained, 0.75 render scale and 0.875 units per meter.

The previous feed63 build reported `stopped` at the enable acknowledgment in `ow-before64b` (PID 44636), then `active` at the next sample five seconds later. The binding had queued a replacement but had not run its next update. An earlier baseline attempt stopped before disable due to a PowerShell argument error. Both deployments were restored.

The revised build keeps `releasing` visible until cleanup finishes and reports `waiting` while the replacement is pending. In `ow-feed64a/b/c` (PIDs 42724, 43124 and 15372) all nine enable acknowledgments reported `waiting` and all nine resumed samples were `active`. Each session passed all 17 feed checkpoints, two Options cycles, held input and cancel verification, and seven poses. All 57 pairs passed placement, pre-render view and submission checks. Use `-RequireGameplayInputState -LockCaptureRequest` with `scripts/Test-SimulatedInputResume.ps1` to require this status coverage.

The analog run `ow-world64` (PID 48268) used the UGEVRPoC profile. Left A selected New Expedition and the camera changed to PlayerCamera. Right A woke the player. The campfire prompt persisted through recenter tests. Right A entered roasting mode. Trigger probes recorded 0.4 and 1.0 before and after VR restart, with a click only at full pressure and neutral releases. The stick extended farther at full pressure in frames 6230 and 6339. The modified left trigger retained the tool and the plain left trigger put it away. The Requires Launch Codes prompt appeared at frame 7706. The player switched to slot 3 and back to 2. Wake to the last shortcut took 158 seconds, including observation and capture delays.

Run `python diagnostics/verify_outer_world.py dist/UGEVR-feed64.zip evidence/ow-world64 --analog` to check the 48 pairs including the two seven-pose sweeps. All passed. The gamepad reported `releasing`, `waiting`, then `active` across the restart. The four feed64 deployments restored their baseline hashes. All nine original save files matched their backups. The simulator shut down gracefully. Firewatch on this archive and physical gameplay remain unverified.

## Firewatch gameplay input status under stalls, 2026-12-17

`UGEVR-feed63.zip` SHA256 `d7a34e622433bcddafacdb72c778e0326aa3ff9898802e66712e5cba4a2ae56f` passed 53 distribution file hashes and 161 extracted CLI checks. The managed suite passed 3,214 checks. The disposable Firewatch copy used the separate SimulatedStall fixture and the [six-channel settings](gameplay-input.md#firewatch-confirmation-and-loading) including one opt-in automatic recovery. The fixture was absent from the archive.

In `fw-feed63a` (PID 19524), simulated hands selected Continue, entered the elevator, resumed VR and walked. Two 750 ms stalls followed. Each comparison used a 450 ms right-stick X pulse of 0.65 with the simulated head stationary.

| Condition | Fresh controller state | Frames | Camera yaw change |
| --- | --- | --- | --- |
| After first stall | `recovered` | 3854 to 4012 | +8.756 degrees |
| After second stall | `expired` | 4012 to 4499 | Less than 0.001 degree |
| After explicit disable and yaw re-enable | `active` | 5239 to 5389 | +9.318 degrees |

During expiry, submitted pairs advanced from 4341 to 4514 while the stick had no measurable effect. The ten submitted pairs matched the eye images and passed the render-view test. Nine failed the separate transform check. The game exited with restored deployment hashes and no logged unhandled exception. The isolated server shut down gracefully. This run does not validate physical controls or Outer Wilds on this archive.

## Same-build Continue and menu runs, 2026-12-17

The six sessions below used the menu60 archive identified in the next section. The launch verifier matched all 26 deployed payload files, distinct runs and deployments, simulator focus and renderer probes, disable and resume, exit code zero and restored deployment receipts. Baseline file hashes matched after each stop. All nine original save files matched their pre-test hashes. These checks cover an isolated simulated HMD and hands. Physical gameplay remains open.

| Local sessions | PIDs | Controls and scenes | Stereo results |
| --- | --- | --- | --- |
| `fw-trial62a/b/c` | 40784, 50244, 47932 | Continue, LoadingCamera, elevator, disable and yaw re-enable, right turn and forward walk, seven poses | 36/36 submitted pairs matched and passed render-view checks. 31 failed strict transform placement (10, 11, 10). |
| `ow-trial62a/b/c` | 47432, 37984, 50284 | Three restarts each, camera shortcuts, two Options cycles, held input and cancel, seven poses | 57/57 pairs passed submission, render-view and strict transform checks. |

Firewatch released the owned Rewired controller before loading in all three runs. Runs a and b passed uninterrupted input checks. Run c expired after the final reset capture with `source_refresh_expired` and confirmed removal. Automatic expiry recovery was off. Runs a and c logged an unhandled null reference in `DiskLogListener.Finalize` during exit. The successful restoration check does not clear those exceptions.

Outer Wilds run a recovered on admission 2 (zero-based) after a failed public device add. Check this specific recording with `python diagnostics/verify_outer_menu.py dist/UGEVR-menu60.zip evidence/ow-trial62a --expect-retry 2`. The default and locked matrix checks still reject any retry. Runs b and c passed without retries.

### Repeat the Firewatch input check

An additional run with the reusable script, `fw-trial62d` (PID 43032), used the same profile and archive. Frame 811 showed Continue highlighted. Frames 2381, 2816, 2956 and 3118 recorded the elevator, resume, 9.47 degree turn and 0.962 unit walk. All seven subsequent poses restored the camera. The input check passed without an unhandled exception. All 12 render views passed and 11 strict transform checks failed. The earlier timeout remains in the results.

Use a fresh profiled session, the six-channel settings below, a neutral simulated pose, slot 2 and the elevator save. Supply the controller executable, session folder and current Unity log to `scripts/Test-SimulatedFirewatchContinue.ps1` via `-Controller`, `-SessionDirectory` and `-GameLog`. Inspect the indicated left-eye image. Only if Continue is still highlighted, repeat the command with the printed `-HighlightedContinueFrame` and `-HighlightedContinueSha256` arguments. The second invocation refuses to confirm if the left-eye image bytes changed. This sends A, checks the loading handoff, restarts VR and moves the player. The caller owns the optional tracking sweep, stop and log retention.

Keep the launch receipt, two renderer probes, Unity log as `test.log`, stop output and deployment receipt with the captures. Run `python diagnostics/verify_firewatch_continue.py dist/UGEVR-menu60.zip evidence/fw-trial62a` with the appropriate session directory. This checks input continuity and render views. Read the separate strict transform failure count and shutdown exception flag even when the input check passes.

## Firewatch controller-only Continue and story progression, 2026-12-17

`UGEVR-menu60.zip` has SHA256 `97817cbb54a0d9f3dac2b710bc7fdb31a07624b6fc9509946f7bcd6557dda8b5`. The local session `fw-menu60b` (PID 51124) used [the six-channel settings](gameplay-input.md#firewatch-confirmation-and-loading), 1.25? copy with tilt and FOV matching, both eye refinements, slot 2, isolated SteamVR and simulated hands. This run used no desktop menu interaction. It did not test a physical headset or Outer Wilds.

* Right stick X 0.7 for 690 ms (765) preceded right A for 520 ms. Continue was highlighted. The injector removed its device after the first Confirm update while the menu manager was still live. The camera changed from Main Camera through LoadingCamera to ActualCamera. The same neutral pair resumed input in the elevator (1807).
* Simulated look and movement reached the backpack prompt (3108). Modified trigger preserved it (3274). Trigger alone removed it (3558). Walking reached the garage (4873), then the active truck bed prompt (7390). Trigger loaded the truck, followed by a dark transition (8263) and Intro Text Camera (8901).
* Right A changed the story page (9657). Disable and yaw re-enable retained the page (10753). The next A press registered but did not change the image content of the text (11921). A separate press advanced to the next page (12754). The first and final simulated commands were about 201 seconds apart, including pauses for inspection.
* The three input admissions each had three neutral reads. Each ended with one confirmed removal. All 21 pairs matched the submitted images and passed the pre-render view checks. Ten pairs failed the separate transform test. The overall placement audit remains failed. The backpack, truck and story regions had 25 px horizontal disparity and zero vertical offset. Use `verify_panel_disparity.py` with 3108 and 3274 at (716,846,160,82), 7390 at (700,838,189,99), 8901 and 9657 and 10753 at (458,567,685,377).

### Controls and limitations

In `fw-guard57` (PID 40244), desktop Continue and the five-channel profile supported the pickup, tracking sweep and truck load without reproducing the earlier camera guard failure. With `CaptureGuardedCameraFailures` enabled independently, all 38 captures completed. The pre-render views passed and 31 transform checks failed. The trigger registered but did not advance the story at 14752 or 17743. Desktop Return left the page unchanged (18986). A desktop click advanced it (19859).

Static inspection identified the pinned Assembly-CSharp artifact (REA evidence `ev_67da93dbacce7d48ef0587406247d9caebdc7637a759c6f323aea48da4fe32f2`). The full member inventory exceeded the transport limit. A focused Mono.Cecil read of `vgUIInputModule` showed separate submit and click callbacks. Local serialized names in level1 and sharedassets2 suggested action 23 for confirmation. The adapter verifies action names via public Rewired calls before adding the device. Static inspection cannot establish which callback consumed an individual input.

In `fw-confirm58` and `fw-load59`, waiting until loading lost the original manager before removal. In `fw-menu61`, waiting for two updates also lost the context after stick activation and confirmation. These runs stopped with **unconfirmed input cleanup**. The first menu60 run used A without prior stick input and remained on the title. The successful menu60b sequence above used the one-update version with prior stick activity. It establishes one working route, without guaranteeing frame ordering across launches.

All tested deployment files were restored and the nine baseline save hashes matched. Both guard57 and menu60b logged a BepInEx disk logger exception at teardown. The isolated servers exited gracefully. The original intermittent pickup guard failure remains unresolved.

## Camera position limits in Firewatch, 2026-12-17

`UGEVR-limit56.zip` has SHA256 `3b38e55714b3ae95eaa898c081dcaa60d7082db35ad93854ba34cb4139297b6a`. Two disposable Firewatch runs used desktop Continue, the simulated headset and hands, 1.25? copy with tilt and FOV matching, slot 2, both eye refinements and `CaptureEyeHierarchy`. The deployment verifier matched both sessions to this archive. Outer Wilds was not run on this build.

### Why the position check remains red

The elevator camera sits below a parent translated by about ?1208 units on Z and a grandparent translated by +1202. The next two ancestors have no Z translation. Binary32 spacing at the intermediate Z is 0.0001220703125 game units, or about 98 micrometers at 1.25 units per meter. That precision is lost before the translations cancel. The rendered view uses a separate matrix. Its translation can be more precise than the position read from the hierarchy.

`diagnostics/measure_simulated_eyes.py` now includes `hierarchy_bounds` for these captures. For pure translations starting at the grandparent it searches ordered finite binary32 bit patterns by bisection, applying each translation with single-precision rounding. This brackets each ideal coordinate even when the camera could not produce every possible intermediate point. The lower bound depends on that translation model. It does not assume access to Unity's internal implementation. The audit rejects a recorded early stop if the observed position could be closer to the float setter target. It separately reports misses against the original double target. The normal transform tolerance and overall pass criteria are unchanged.

| Local session | PID | Early stops verified / eye samples | Strict transform failures / pairs | Pre-render pairs passed |
| --- | ---: | ---: | ---: | ---: |
| fw-limit56 | 41372 | 27 / 30 | 14 / 15 | 15 |
| fw-limit56b | 32072 | 16 / 16 | 7 / 8 | 8 |

All 21 failed pairs had at least one component whose lower bound exceeded tolerance. Both submitted textures matched the eye PNGs throughout. The earlier grid54 run recorded the hierarchy. On limit55 a float cast alone produced no early stops in 14 pairs. Forcing an array store on limit56 exercised the new branch. There is no frame-time claim.

### Interaction and teardown

The first run completed disable and yaw re-enable, seven simulated tracking cases and a modified trigger. During pickup, `saved_local_pose_not_retained` stopped rendering before a receipt was written. The failed run had no detailed guarded record. On retry, `CaptureCameraRestorationPoseDetails = true` was enabled and the tracking sweep was omitted to stay within eight detailed captures. The backpack prompt matched at 25 px horizontal and zero vertical disparity on frames 2263, 2683 and 2841 (region 716 846 160 82). A trigger alone was followed by frame 3107 and a walk from base X 15.275 to 10.569 at frame 4486. The guard failure did not repeat. Its cause remains unknown.

Both controller stops acknowledged disable, returned exit code zero and restored baseline deployment hashes. Both logs also ended with a null reference in the BepInEx disk logger finalizer. The isolated server exited gracefully. All nine original save hashes matched. No physical gameplay is claimed.

## Same-frame Firewatch UI isolation on panel53, 2026-12-17

`UGEVR-panel53.zip` has SHA256 `ba443d632042af7d571715b7f93d64c6297ae8c77caff0c4cebeed2b727b7b44`. Local session `fw-panel53` (PID 48108) used simulated hands, 1.25? copy with tilt and FOV matching, a 2 m panel, both eye refinements, the world48 input settings and desktop Continue. This diagnostic build ran in Firewatch only. The six-launch batch52 result below belongs to a different archive.

For this comparison enable `CaptureImages`, `CaptureBeforeUi` and `CaptureUncroppedUi` under `[Diagnostics]` in a controller session using `slice-copy-tilt-fov-v1`. The last option is off by default. It needs the pre-UI capture and panel copy path, adds two full-size color textures and two extra readbacks per requested pair. Queue a normal capture request. The receipt records each copied rectangle in Unity bottom-left coordinates. The checker converts to top-left PNG coordinates, verifies the final panel against the full UI scratch image, checks every pixel outside it against the pre-UI image and compares both final eyes with the native submissions.

```powershell
$images = 'evidence/fw-panel53/UnityVR-evidence'
foreach ($frame in 968,4964,5456,5658,5869,6073,6819,7665,7987) {
    python diagnostics/compare_ui_pass.py $images $frame --require-panel
}
python diagnostics/verify_panel_disparity.py $images 6073 6819 7665 --region 716 846 160 82
```

All nine pairs passed the RGB checks. Title frame 968 had no excluded black bands. All eight gameplay pairs had two solid black bands in the full isolated UI pass, absent in the same-frame scene and final submissions. In the 1565-square PNGs they occupied rows 335?384 and 1179?1229 inclusive across 1408 columns starting at x=91 left or x=66 right. The panel occupied rows 387?1177. All 142,208 excluded pixels per eye were accounted for by those bands. This establishes the rendering pass, without identifying a specific child draw or confirming physical headset output.

After simulated turning, walking and aiming, the prompt appeared at 6073. It persisted after disable and yaw re-enable (6819) and B plus trigger (7665). The trigger alone left just 128 changed pixels per eye at the reticle (7987). The prompt text region measured 25 px horizontal disparity against 25.04 predicted, zero vertical and correlation above 0.97 on all three samples. A broader lower region (680,980,235,180) gave 0.780 correlation at 6819, below the 0.8 cutoff. The narrower region above was selected from the two changed text rows at y=853?873 and 893?918.

All nine pre-render view checks passed. All eight gameplay transform checks failed, with a maximum component error of 0.00006050 game units. The overall placement audit remains failed. No source expiry occurred. Deployment hashes were restored, all nine save hashes matched and the isolated server exited gracefully.

## Render-thread BMP writes on batch52, 2026-12-17

`UGEVR-batch52.zip` has SHA256 `145844b2cb7458ff904b9f0f3651434d38f2af24697bcff87aa47814b08cb4b9`. The native bridge packs complete rows into up to 512 KiB per write when dumping submitted textures or compositor mirrors. GPU readback and BMP writes still run on the render thread. Normal rendering without a capture request skips this path.

`scripts/Test-NativeFrameBridge.ps1` now checks top-down BMP headers, file size and every pixel of 513?527 RGBA and BGRA textures on D3D11 WARP. The odd width exercises staging pitch and the last batch is partial. Set `$env:UGEVR_BENCH_BITMAP='1'` in a test shell to repeat seven times per format at 2504?2504 instead. The median elapsed time per texture including staging and file close changed from 51.95 to 26.12 ms for RGBA and 52.19 to 19.93 ms for BGRA. These are host measurements with no timing assertion.

### Firewatch capture timing

Each capture saved both submitted textures and both mirrors. For each frame subtract the last-write timestamp of `compositor-left-<frame>.bmp-submitted.bmp.txt` from that of `compositor-right-<frame>.bmp`. This interval approximates the four sequential native saves. It excludes the preceding managed readback and is not a measurement of total frame latency.

| 2? runs | Captures | Median ms | Maximum ms | Launches with input expiry |
| --- | ---: | ---: | ---: | ---: |
| fw-recover51c, d, e, f | 44 | 135.10 | 496.74 | 1 of 4 |
| fw-batch52a, b, c | 33 | 59.65 | 90.00 | 0 of 3 |

The longest earlier interval occurred in f, while the expiry occurred in e. The faster writes reduce time spent in the render lock. These samples do not establish why input expired or rule out another timeout.

### Same-archive regression

The extracted distribution passed 53 file hashes, 160 public CLI checks, deployment and restoration, and tamper rejection. All six consecutive launches passed with simulated hands and head tracking. These used the same settings as the recover51 matrix. No stall fixture was present. All 26 payload files matched the archive. The audit checked three disable and re-enable cycles per launch, the Outer Wilds menu and receiver, all 90 stereo captures including submitted textures and 42 pose cases. All six deployments restored their baseline hashes. Nine original save files matched. The isolated server exited gracefully with the slow shutdown option. This exercise covered menus and tracking, without verifying in-world interaction or physical gameplay.

| Sessions | PIDs | Scale | Pairs | Submissions per locked request |
| --- | --- | ---: | ---: | ---: |
| fw-batch52a, b, c | 48028, 48940, 38656 | 2 | 33 | 67 to 81 |
| ow-batch52a, b, c | 40408, 12208, 47936 | 0.75 | 57 | 43 to 54 |

The local report is `evidence/batch52-audit.json`. To verify the saved sessions again, run

```powershell
python diagnostics/verify_outer_menu.py --locked-matrix --tracking-sweeps dist/UGEVR-batch52.zip evidence/fw-batch52a evidence/fw-batch52b evidence/fw-batch52c evidence/ow-batch52a evidence/ow-batch52b evidence/ow-batch52c
```

## Paired input recovery on recover51, 2026-12-17

`UGEVR-recover51.zip` has SHA256 `66ddb047346973c272786511a6d7c88148098eb64c8573c9fbaab622ee2fd858`. The archive passed 160 public CLI checks and 53 file hashes. The managed suite passed 3,173 checks and the offline suite passed 74 tests.

Two Firewatch launches used the isolated simulated HMD with hands, 2? copy rendering with tilt, `RefineEyeView`, a blank Rewired start camera, paired gameplay, camera shortcuts, `ResumeGameplayInput` and `RecoverRewiredExpiryOnce`.

* fw-recover51a (PID 49080) ran without a stall fixture. The four locked requests saw 84, 85, 82 and 84 submissions. Slots 1, 3, 2 and 1 worked across three disable and re-enable cycles without an expiry.
* fw-recover51b (PID 47848) began in slot 1 at frame 1365. The first 750 ms pause produced `source_refresh_expired`, confirmed removal, one automatic replacement and three neutral reads. Slot 3 worked at frame 2876. The second pause produced the same expiry and cleanup. A slot 2 request left slot 3 selected at frame 3886. Explicit disable and yaw re-enable restored input with `resumeCount=1` and `expiryRecovery=False`. The same request selected slot 2 at frame 5078.

Both deployments restored their baseline hashes. All nine captures passed stereo placement checks. This tests recovery from known delays. It does not identify the cause of intermittent delays in earlier runs or establish game consumption of movement.

### Fresh launches without the stall fixture

The strict audit passed three of four Firewatch launches and all three Outer Wilds launches. Firewatch used 2?, Outer Wilds used 0.75? and both used view refinement. The input restart, menu and tracking scripts followed the view48 sequence below. Local report `evidence/recover51-audit.json` covers the six passing runs.

| Sessions | PIDs | Stereo pairs | Submissions per locked request |
| --- | --- | ---: | ---: |
| fw-recover51c, d, f | 13936, 18640, 43712 | 33 | 77 to 84 |
| ow-recover51c, d, e | 8084, 37520, 44552 | 57 | 44 to 54 |

The six passing launches covered 18 disable and re-enable cycles, 24 locked requests and 42 pose cases. All 90 stereo pairs passed the placement and submission checks. The Outer Wilds menu probes agreed with the receiver. Run `python diagnostics/verify_outer_menu.py --locked-matrix --tracking-sweeps dist/UGEVR-recover51.zip evidence/fw-recover51c evidence/fw-recover51d evidence/fw-recover51f evidence/ow-recover51c evidence/ow-recover51d evidence/ow-recover51e` to repeat the audit with the local captures.

**Failed run** fw-recover51e (PID 26920) selected all four expected slots but expired during the final sweep. Cleanup removed the owned controller. Automatic recovery was waiting for stable rendering when shutdown changed the runtime generation. The strict audit rejected the missing final session-disable cleanup record. The separate placement check passed all 11 pairs. The additional launch f used the same build and settings with a fresh simulated server. Intermittent expiry remains open.

All seven deployments restored baseline hashes. All nine save files matched their original hashes. Both isolated servers exited gracefully with the slow shutdown option. No physical headset was connected. These tests do not clear the gameplay or UI issues below.

### Reproduce the two pauses

Only use a disposable copy in `evidence/Firewatch`. With the isolated simulator active, build `dotnet build tests/SimulatedStall -c Release "-p:GameManaged=$PWD/evidence/Firewatch/Firewatch_Data/Managed"`. Copy only `tests/SimulatedStall/bin/Release/net35/SimulatedStall.dll` into the disposable BepInEx plugins directory. Set `$env:UGEVR_TEST_STALL='1'` in the controller launch shell. Check for `STALL armed` in the game log. The fixture requires an existing registry under the sibling `openvr-*` directory.

After the initial shortcut, release both hands and create an empty `evidence/Firewatch/stall-request` file. Wait for `status=active` with `expiryRecovery=True` before requesting slot 3. Repeat the file creation once after releasing the controls. Check for a second removal and no further automatic admission before trying slot 2. The fixture stops after two requests. Remove its DLL after shutdown and discard the launch shell. Neither the fixture nor the launch flag is required for ordinary runs.

## Isolated SteamVR shutdown

On this host SteamVR 2.19.7 repeatedly aborted in `server_main quitall` after roughly 10 to 12 seconds. An idle run with only the diagnostic server driver loaded reproduced it without a game. The server log usually stopped just after the monitor's quit request. One earlier graceful exit had no active Steam stats session when quitting. The logs do not identify the blocking operation.

The [optional launch mode](manual-prototype.md#repeat-the-simulated-tracking-test) passes `STEAMVR_DISABLE_THREAD_WATCHDOGS=1` to the isolated monitor process tree and sets no persistent environment variable. The monitor and server still perform the normal quit sequence. Use the stop script with `-ServerTimeoutSeconds 90` to bound its wait. The startup banner still said "watchdogs enabled" on this build. The evidence for this workaround is the timing and the actual server exit, not the status of every internal watchdog. Leave the override off for ordinary use because a hung runtime can go undetected.

| Test | Monitor PID | Seconds to stop | Result |
| --- | ---: | ---: | --- |
| Idle control with extra tracker driver excluded | 27980 | 20.55 | Watchdog abort and monitor recovery |
| Idle with temporary process environment override | 23000 | 41.19 | Graceful |
| Idle with child-only override and normal driver set | 41648 | 41.37 | Graceful |
| After Firewatch at 2x, fw-quit50a | 45196 | 41.23 | Graceful |
| After Firewatch at 1.25x, fw-quit50ba | 17148 | 41.32 | Graceful |

In the two game runs the scripts launched a dedicated monitor, verified simulator focus and process ownership, and checked the server log for the matching quit request and graceful exit. Both runs used view48 and restored baseline deployment hashes. No monitor recovery or forced process termination was needed. The 40-second delay before quit events persists. All nine save hashes matched and no game or VR process remained. The offline suite passed 74 tests.

At 2x (PID 30872), the second re-enable admitted input, then Rewired expired after 292 updates and removed the owned device. The slot 2 command was missed before its screenshot request. The two earlier captures matched both submitted textures. This reproduces the input failure from fw-capture47c independently of the shutdown outcome. At 1.25x (PID 38368), all three restarts and the seven-pose sweep passed. All 11 pairs passed transform, pre-render and submission checks. These runs do not determine the cause of input expiry or establish physical compatibility.

## Cross-game verification and Outer Wilds gameplay on view48

All seven sessions below used `UGEVR-view48.zip` (SHA256 `a0c626fa00bb8e4624364b8ce85266d93583766bddc50596ab60f06d25713bd8`) and `RefineEyeView = true`. The simulator ran with both hands and neutral head position between sweeps. The six fresh launches verified all 26 payload files, distinct deployments, focus, submission, restoration and three disable and re-enable cycles each. The test ran `Test-SimulatedInputResume.ps1 -LockCaptureRequest`, then `Test-SimulatedOuterMenu.ps1` for Outer Wilds, then `Test-SimulatedTracking.ps1 -RequireStereoDumps` with the session directory and a sibling output named `<session>-sweep`. Slot 1 was active for the sweep.

| Local sessions | PIDs | Render scale | Units/m | Pairs | Submissions during each locked request |
| --- | --- | ---: | ---: | ---: | ---: |
| fw-cross49a, b, c | 47652, 38704, 46984 | 1.25 | 1.25 | 33 | 79 to 106 |
| ow-cross49a, b, c | 24120, 36216, 13088 | 0.75 | 0.875 | 57 | 32 to 45 |

Both games retained tilt. Firewatch used Unity 2017.4.40f1 with the copy preset, transform refinement off and a blank Rewired start camera. Outer Wilds used Unity 2019.4.39f1 with the flush preset, transform refinement on and the digital trigger profile. The 24 locked requests completed after release. The six independent menu snapshots agreed with the continuous receiver. All 90 pairs passed both transform and pre-render placement checks and matched both submissions. The 42 independent sweep cases also passed projection, focus, early pose and UI depth slice checks. This menu result does not clear the separate Firewatch gameplay transform failures below.

### Analog controller session

In `ow-world49` (PID 38620), the same Outer Wilds settings with the analog profile `outer-1.4.1-dual-hand-left-a-south-right-trigger-analog-v1` and prefer-owned policy ran the UGEVRPoC profile. Left A selected New Expedition. The selected camera changed from Camera to PlayerCamera. Right A woke the player. The interval from Wake to the last camera shortcut was 202.16 seconds, including observation and capture delays. This is simulated gameplay.

- The campfire prompt appeared at 2761 and remained after short and long recenter tests through 3296. A entered roasting mode at 3347.
- VRProbe observed 0.4 and 1.0 pressure, with a click only at full pressure and neutral release after each pulse, before and after the VR restart. Submitted pairs advanced from 4022 to 4158 on restart. The stick visibly extended farther at full pressure (4343) than at partial pressure (4249).
- The modified left trigger left the tool visible (4870). Left trigger alone put it away (4932). The first approach missed the panel. Additional simulated steering brought the Requires Launch Codes prompt into view at 6067. A second sweep ran there, then shortcuts selected slot 3 and restored slot 2.
- All 48 pairs passed both eye placement checks, stereo submission and camera restoration, including 14 independently probed poses. Maximum component errors were 0.00001431 game units on the transform and 0.00000372 at pre-render. Both gamepad admissions logged neutral release and device and layout removal.

```powershell
python diagnostics/verify_outer_menu.py --locked-matrix --tracking-sweeps dist/UGEVR-view48.zip evidence/fw-cross49a evidence/fw-cross49b evidence/fw-cross49c evidence/ow-cross49a evidence/ow-cross49b evidence/ow-cross49c
python diagnostics/verify_outer_world.py dist/UGEVR-view48.zip evidence/ow-world49 --analog
```

The offline suite passed 73 tests. No source timeout or capture write failure appeared in these seven runs. The deployment hashes were restored and all nine backed-up save files matched. The isolated quit watchdog fired again. The helper closed the orphaned monitor and no game or SteamVR process remained. Physical presentation, comfort and Steam Frame controls still require hardware.

## Firewatch render-time eye placement on view48

The opt-in `RefineEyeView` experiment used [the camera settings from world47](#background-stereo-capture-on-capture47) plus `RefineEyeView = true`. Archive `UGEVR-view48.zip` has SHA256 `a0c626fa00bb8e4624364b8ce85266d93583766bddc50596ab60f06d25713bd8`. Checks passed for 53 archive hashes, 160 CLI cases, 3,118 managed assertions and 71 offline tests.

In `fw-world48` (PID 1896), desktop Continue loaded the elevator. The simulator swept translations, rotations and reset at entry, while aiming at the backpack, after a VR restart, and after walking out. The modified trigger left the prompt visible (6502). It remained after restart (6902). A standalone trigger followed at 8128. The next walk moved the base x coordinate from 15.42 to 10.72 (8440 to 8628). No source expiry was logged.

All 40 stereo pairs matched both submitted images and reported camera restoration. Unity's pre-render callback supplied exactly one matrix per eye. The checker reconstructs the view center by solving the affine view equation and independently checks its orientation with Unity's Z convention. It retains the separate transform check. Both checks use the existing component tolerances.

| Measurement | Pairs within tolerance | Max x error | Max y error | Max z error |
| --- | ---: | ---: | ---: | ---: |
| Pre-render center, game units | 40/40 | 0.00001048 | 0.00001593 | 0.00001236 |
| Camera transform, game units | 2/40 | 0.00002885 | 0.00001354 | 0.00006050 |

The independent OpenVR sweeps passed the render-view checks for 28 poses with separation between 63.995 and 64.002 mm. There were 49 individual transform failures across 56 eyes. Both commands return failure because transform errors remain.

```powershell
python diagnostics/measure_simulated_eyes.py evidence/fw-world48
python diagnostics/verify_captures.py fw-view48-entry fw-view48-aim fw-view48-resumed fw-view48-garage --check-render-view --camera-offset-mm 40 0 -80 --tracking-profile 1.25 true --check-stereo-submission --require-application-focus --check-early-pose --render-scale 1.25 --output evidence/view48-report.json
```

This measures the view at the Unity callback. It does not verify subsequent shader changes, headset optics or comfort. Deployment hashes and nine save files matched after shutdown. SteamVR's quit watchdog fired and the helper recovered the remaining monitor. The later cross-game verification above covers this archive.

## Background stereo capture on capture47

The test archive was `UGEVR-capture47.zip` (SHA256 `89bfc490d18ae54554b2ffb7ed861b07739e698edb9199d630fec9cf9dde7737`). The native bridge checks, 3,100 managed checks, 70 offline tests, 53 package hashes and 160 CLI checks passed.

Unity reads the pixels on its main thread. A single worker encodes the RGB24 snapshots with Windows Imaging Component and publishes the numeric capture receipt last. An earlier build, capture46, encountered `RPC_E_CHANGED_MODE` on the Mono worker and correctly withheld the receipt. The corrected writer can use the thread's existing COM apartment. The native test exercises both a fresh thread and an existing STA. The whole-session measurement rejects orphaned diagnostics, eye PNGs and submitted dumps.

Firewatch ran at 2x with a blank `RewiredStartCamera` and `ResumeGameplayInput = true`. In `fw-stress47` the initial title capture, four locked requests and four back-to-back requests all passed. To repeat the burst after the slot sequence, create the empty request with `FileMode.CreateNew` four times, polling every 15 ms for the preceding marker to disappear. Wait for all numeric receipts and both submitted dumps per frame. The nine pairs matched and the input adapter stayed active. On expiry45 each of four captures preceded a timeout.

One additional attempt, `fw-capture47c` (PID 36120), failed after the second re-enable. The new adapter completed its neutral admission and delivered 313 updates before source expiry. It removed the device and missed the slot 2 gesture. The last receipt predates this admission. Both captured pairs passed and the deployment was restored. The cause of this separate stall remains unresolved.

The six completed launches below passed the locked matrix on the same 26 payload files. Across 18 disable and re-enable cycles and 24 locked requests, the games kept submitting stereo pairs while the request was locked (79 to 88 pairs for Firewatch and 29 to 51 for Outer Wilds). The 48 scheduled pairs and five additional Firewatch pairs passed the full-session pose and submission checks. No capture write failure or source expiry appeared in these six logs. Outer Wilds ran at 0.75x. Both Options sequences passed in each run and all six snapshots matched the continuous receiver (26 to 27 held samples each).

```powershell
python diagnostics/verify_outer_menu.py --locked-matrix dist/UGEVR-capture47.zip evidence/fw-stress47 evidence/fw-capture47b evidence/fw-capture47d evidence/ow-capture47a evidence/ow-capture47b evidence/ow-capture47c
python diagnostics/measure_simulated_eyes.py evidence/fw-stress47
python diagnostics/measure_simulated_eyes.py evidence/fw-world47
```

The last command intentionally reports a failure. In `fw-world47` (PID 6296), desktop Continue loaded the elevator at 1.25x with the world44 body filter, refinement and ActualCamera gate. Simulated sticks moved the player and aimed at the backpack (4764). The pickup prompt remained after B plus trigger (5253) and a VR restart (5647). A standalone trigger cleared the prompt (5877). The next walk changed the camera's x coordinate from 15.35 to 10.21 (7155 to 7335). No source expiry occurred. All 13 stereo pairs including the title matched the submitted textures. Nine of 12 gameplay poses exceeded the existing per-axis tolerance. Maximum absolute errors in game units were 0.00002975 on x, 0.00001249 on y and 0.00004979 on z.

Deployment hashes were restored and all nine backed-up saves matched. SteamVR's quit watchdog fired and the helper recovered the orphaned monitor. The simulator does not establish physical tracking, controller bindings or comfort on Steam Frame.

## Explicit input recovery on expiry45

The Firewatch stress run used `UGEVR-expiry45.zip` (SHA256 `221738b6fada3ccae3ae012f31634cab732c817ed273f4f5b3bfc1208fa4c21c`). The build passed 3,094 managed checks, 53 archive hashes and 160 CLI checks. The offline suite passed 69 tests. This candidate changes the paired Rewired adapter and still needs the full cross-game run below.

In `fw-stress45` (PID 45664), the simulator ran the Firewatch title at 2? scale with `RewiredStartCamera` blank and `ResumeGameplayInput = true`. Four stereo captures at frames 1136, 3567, 4836 and 5822 each preceded a 500 ms source expiry. Each device had one removal and confirmed cleanup. After each explicit disable and enable, the injector observed three neutral samples and a fresh camera shortcut selected slots 1, 3, 2 and 1 at command revisions 2, 4, 6 and 8. All four captured pairs passed the slot-specific pose and submission checks. The last device stopped normally without another screenshot. Capture stalls still occur. This test verifies operator recovery and does not establish automatic recovery or physical controller behavior.

## Cross-game run on precision42

The six fresh launches used the same 26 payload files from the precision42 archive identified below. The locked matrix audit passed for all 48 stereo captures and all 18 disable and re-enable cycles. Each of the 24 deliberate screenshot locks produced a warning and the pending capture completed after release. All six one-shot controller snapshots agreed with their continuous receiver. The first three runs used Firewatch on Unity 2017.4.40f1 at 1.25? and the last three used Outer Wilds on Unity 2019.4.39f1 at 0.75?.

| Session | Game PID | Pairs submitted during the four locks |
| --- | ---: | --- |
| fw-matrix43a | 7900 | 84, 96, 93, 97 |
| fw-matrix43b | 14560 | 93, 73, 76, 85 |
| fw-matrix43c | 24208 | 69, 83, 91, 97 |
| ow-matrix43a | 36580 | 43, 44, 43, 42 |
| ow-matrix43b | 42796 | 44, 48, 44, 40 |
| ow-matrix43c | 46244 | 48, 34, 31, 29 |

Use the locked capture fixture below. For Outer Wilds use the paired digital trigger mapping, then run `./scripts/Test-SimulatedOuterMenu.ps1 -SessionDirectory $session` after the fourth gesture, before stopping. This automates both Options visits, checks stereo and selection before confirming, and runs the continuous Back receiver. Run the audit after collecting the stop receipts and player logs.

```powershell
python diagnostics/verify_outer_menu.py --locked-matrix dist/UGEVR-precision42.zip evidence/fw-matrix43a evidence/fw-matrix43b evidence/fw-matrix43c evidence/ow-matrix43a evidence/ow-matrix43b evidence/ow-matrix43c
python diagnostics/measure_simulated_eyes.py evidence/ow-precision42
python diagnostics/measure_simulated_eyes.py evidence/fw-world43
python diagnostics/measure_simulated_eyes.py evidence/fw-world44
```

### Firewatch in-game findings

Desktop Continue loaded the elevator save in two separate runs with `RewiredStartCamera = ActualCamera`. In `fw-world43`, simulated stick input turned and moved the player. The backpack prompt remained visible through a modified trigger and a VR restart (11935, 12640, 13054). A standalone trigger removed the prompt (13319). The player walked out into the parking garage (15803). The unfiltered sleeves visibly clipped (7724). In `fw-world44`, enabling the body and ring selector documented below removed the clipped sleeves (3997) and logged restoration with the accessory on all 21 gameplay captures. Input expired after the aim capture (5729). Restarting VR left the input adapter inactive and the pickup failed (7587). This motivated expiry45.

The original sweep check scaled its absolute bound using the largest coordinate. The roughly 502-unit altitude hid lateral errors. The verifier now also checks each component independently using the existing live tracking tolerances. All three earlier Firewatch sweeps in fw-world43 fail this stronger check. The full-session report compares both submitted textures and computes position errors using the recorded head pose. Use the sweep verifier separately for independent runtime pose comparisons.

| Session | Refinement | Stereo pairs matching submission | Pairs outside per-axis tolerance | Largest component error in game units |
| --- | --- | ---: | ---: | ---: |
| ow-precision42 | on | 95/95 | 0 | 0.00001648 |
| fw-world43 | off | 47/47 | 44 | 0.00006121 |
| fw-world44 | on | 22/22 | 21 | 0.00005041 |

The first stationary eye positions were identical between both Firewatch runs. Refinement did not resolve the lateral errors. The two Firewatch measurement commands above intentionally return failure on these recordings. Both games restored their deployment hashes and all nine backed-up save files matched after testing. The isolated SteamVR quit watchdog fired again and the helper recovered the remaining monitor. No game or VR process remained. None of these simulations count toward the physical Steam Frame gate.

## Outer Wilds camera precision on precision42

`UGEVR-precision42.zip` has SHA256 `dc44f29f48018657c50c20e376150ab78a8b49c1e509f4a8af42b835a1e582b1`. It passed 53 archive hashes and 160 CLI checks. The managed suite passed 3,045 checks. The [optional correction](session-controller.md) now tries a shorter or longer step when a full correction stalls. Managed tests use the two earlier residual magnitudes on a synthetic rounding grid. The old captures lack the exact parent transformation history required to reproduce those frames.

In a fresh disposable copy of Outer Wilds with `RefineEyePosition = true`, the simulated headset ran ten sweeps with the same scale, offsets, tilt and verifier thresholds as analog41. Each sweep included three translations, yaw, pitch, roll and reset. The maxima below are the largest component errors after conversion to meters.

| Local evidence under ow-precision42 | Poses passed | Maximum error |
| --- | ---: | ---: |
| camp1 through camp4 before disable | 28/28 | 17.993 ?m |
| camp5 through camp8 after re-enable | 28/28 | 18.824 ?m |
| tower1 and tower2 at the launch codes panel | 14/14 | 0.411 ?m |

All 70 cases passed the combined focus, stereo submission, pose, projection and camera restoration checks. The 25 additional checkpoints passed the live tracking pair and recenter checks. Re-enable advanced submissions from 4,033 to 4,186. VRProbe recorded 0.4 and 1.0 right trigger pressure and neutral releases around frames 4277 and 4384. Frame 6383 showed the Requires Launch Codes prompt. The earlier misses did not recur in these samples. This run cannot isolate the effect of the change from variation in the planet transform.

```powershell
python diagnostics/verify_captures.py ow-precision42-camp1 ow-precision42-camp2 ow-precision42-camp3 ow-precision42-camp4 ow-precision42-camp5 ow-precision42-camp6 ow-precision42-camp7 ow-precision42-camp8 ow-precision42-tower1 ow-precision42-tower2 --render-scale 0.75 --require-application-focus --check-stereo-submission --check-depth-slice --check-early-pose --camera-offset-mm 40 0 -80 --tracking-profile 0.875 true --output evidence/ow-precision42/combined.json
```

The owned gamepad and layout were removed after neutral readback. Deployment hashes and the six backed-up SteamSaves files matched after stop. The isolated SteamVR quit watchdog fired again and the helper recovered the orphaned monitor. This run tested one game under simulation and contributes no physical headset time.

## Outer Wilds analog input on analog41

The isolated SteamVR driver ran with two simulated controllers and the disposable Outer Wilds copy using the UGEVRPoC test profile. The archive `dist/UGEVR-analog41.zip` has SHA256 `e90cb1d82a994296875c6cb56db6399ffa8703a757997a9bdb633ae4ab14439b`. This run covers one game on that archive. The earlier six launches below used a different archive.

Select the analog profile in [gameplay input](gameplay-input.md) with resume and shortcuts enabled. Use `Send-SimulatedHands.ps1` with the active session directory. At New Expedition try `-Trigger 1`, release, then use `-LeftA`. Wake with `-A`, approach the fire with the sticks, recenter and enter roasting with `-A`. For each pull below use `-Milliseconds 2000`, sample VRProbe while held, request a stereo capture before expiry and sample VRProbe again after release. Repeat after disable and re-enable.

| Local evidence in ow-analog41 | Frames | Observation |
| --- | --- | --- |
| Menu | 1568, 1704 | Full pressure left New Expedition selected. Left A started loading. |
| Approach and recenter | 2560, 2770?3005 | Roast prompt, short and held recenter checks, then reset. |
| Roasting stick | 3292, 3392, 3452 | Partial extension at 0.4, farther extension at 1, retracted at 0. |
| Resume | 4117, 4476, 5483, 5718 | Rendering resumed, full and partial input registered again and left trigger returned to the Roast prompt. |

Seven held and released sample pairs had the expected axis, click bits and scene focus. The 0.4 samples had no trigger click. Capture 4386 finished writing just after expiry, so 5483 repeated that partial pull. Both submitted textures matched both eye images after vertical inversion for all 49 captured frames. The first sweep failed the yaw position check at frame 3724 (0.00002061 game units), and frame 4386 also missed the position check (0.00002144). Both subsequent seven-pose sweeps passed at the original tolerance. The position discrepancies remain open.

The injector observed neutral input before removing its device and layout. Deployment hashes and six backed-up SteamSaves files matched after stop. SteamVR hit the quit watchdog and the isolated shutdown helper recovered the orphaned monitor. No physical headset time is credited.

## Outer Wilds in-game transition on lock39

The same `UGEVR-lock39.zip` used for the six launches below ran the UGEVRPoC profile in `ow-world40`. The trigger selected New Expedition (2017), the camera changed from Camera to PlayerCamera and the Wake Up prompt appeared (2830). Simulated right A woke the player (3029). The interval between that input and the final viewpoint command was 194.89 seconds including observation, capture and recovery time. This contributes no physical gameplay time.

| Checkpoint | Frames | Observation |
| --- | --- | --- |
| Aim and walk | 3229–3855 | Right stick lowered and turned the view. Approaching the fire exposed Roast Marshmallow. |
| Controller recenter | 4032–4296 | A short hold had no effect. Two longer holds moved and then restored the origin without entering the interaction. |
| Roasting | 4483, 4667–4797 | A entered roasting mode. All six axes and the neutral reset passed while the tool was visible. |
| Disable and resume | 5293 | Acknowledged disable at 5,103 submitted pairs. Rendering advanced to 5,264 on resume. The side prompts remained visible. |
| Replacement device | 5474–5772 | Right stick moved the roasting stick. Modified left trigger kept the tool visible. Left trigger alone put it away and restored the central prompt. |
| Platform | 6046–7216 | The player walked up the ramp, looked at the controls and passed the second seven-pose sweep. |
| Camera shortcuts | 7577, 7637 | The modified right stick selected slot 3 and returned to slot 2. |

Both gamepads logged 14 queued events each, neutral release and successful device and layout removal. The audit covered 28 labeled pairs and 14 tracking pairs. Both submitted images matched at every checkpoint. The two sweeps checked projection, early pose, the UI depth slice, focus and camera restoration. The scope excludes comfort, headset presentation, continuous frame pacing, and controls beyond the observed interactions. In particular, the displayed Extend Stick action requires a gamepad trigger axis that the current confirm mapping does not deliver.

Run the audit from the repository root with the original session and sibling `ow-world40-camp` and `ow-world40-platform` capture directories. It compares sweep files to the corresponding session captures and checks prompt contrast in fixed left-eye regions for this view. Game actions above also use visual inspection of the recorded frames.

```powershell
python diagnostics/verify_outer_world.py dist/UGEVR-lock39.zip evidence/ow-world40
```

Firewatch's `fw-world40` run passed the seven title poses, disable and resume. An unrelated Windows security prompt prevented desktop selection of Continue. This run supplies no in-world Firewatch evidence. Both sessions restored their deployment hashes. All nine checked files in the games' save directories matched their pre-test hashes. The isolated runtime hit its quit watchdog and the recovery helper closed the remaining monitor.

## Capture contention and controller startup

The `back38` follow-up reproduced two failures. In `ow-back38d` the injector had submitted 7,073 stereo pairs when a producer still held the optional `capture-request` file open. Deletion raised an IOException in `CaptureRequestAdmission.TryConsume`, disabled VR and ended input with `vr_failure`. This interrupted session is excluded from the corrected matrix.

The new build defers a capture when an I/O or access error prevents the marker from being consumed. The warning `CAPTURE_REQUEST_DEFERRED` appears once until a successful consumption. A later eligible eye pair tries again. A permanently inaccessible file can still prevent screenshots. This handling is limited to request consumption.

In `ow-back38c` and `ow-back38d`, the continuously connected receiver saw 26 or 27 pressed samples per 1,650 ms left trigger pulse. All four one-shot clients returned zero during those holds. A separate receiver opened mid-hold in `ow-back38d/late.jsonl` read zero at 733 ms and the trigger at 831 ms, then observed release. The revised one-shot command discards its first poll and waits 120 ms before reading again. Five additional held probes returned the expected axis value 1 and pressed mask 8589934592. This is a simulator observation. It does not establish an initialization bound for physical devices.

### Reproduction

Use the menu and recovery fixtures below. Build VRProbe separately. For each new launch run `Test-SimulatedInputResume.ps1` with `-LockCaptureRequest`. This holds the marker exclusively for at least 1.2 seconds for each of the four gestures. Save the full player log and session receipts. For Outer Wilds continue with the Options sequence below before stopping. After `confirm`, run `./scripts/Test-SimulatedBack.ps1 -SessionDirectory $session` in the isolated simulator shell. It replaces the first `modified` and `cancel` rows with two 1,650 ms pulses and records both frames, their one-shot snapshots and the continuous receiver window. Continue from `released` and verify Options is highlighted before the second confirm.

```powershell
python diagnostics/verify_outer_menu.py --locked-matrix dist/UGEVR-lock39.zip $fw1 $fw2 $fw3 $ow1 $ow2 $ow3
```

### Corrected build results

The archive SHA-256 was `6703d40016ed42b768ac9621551f36ffc5658acebad4fd0c7de03cfc31c89309`. The six sessions in `evidence/lock39-audit.json` used the same 26 payload files, game builds and per-game settings as the repeated input fixture. All 18 replacement devices accepted their camera gestures. Each lock produced one warning and each marker was consumed after release.

| Session | Game PID | Pair count increases during four locks | Stereo captures |
| --- | ---: | --- | ---: |
| fw-lock39a | 44384 | 98, 86, 99, 100 | 4 |
| fw-lock39b | 39784 | 100, 88, 100, 90 | 4 |
| fw-lock39c | 35256 | 81, 85, 92, 60 | 4 |
| ow-lock39a | 42932 | 37, 43, 43, 43 | 12 |
| ow-lock39b | 15476 | 40, 41, 48, 44 | 12 |
| ow-lock39c | 1180 | 47, 46, 46, 48 | 12 |

An ordinary menu capture in `ow-lock39b` also hit the race after navigation began. It recovered, and all 48 stereo pairs matched the submitted images. The verifier counts these later warnings separately. Removing or duplicating the first deliberate warning in a test copy of the log failed the audit.

All six isolated one-shot snapshots agreed with the continuous receiver on the trigger and modifier states. Each Outer Wilds process opened Options twice, suppressed Back with the modifier and closed Options with left trigger alone. Firewatch recorded 121 neutral Rewired samples during the shortcuts. All six sessions stopped and restored the original deployment hashes. The SteamVR shutdown watchdog fired once when ending the isolated runtime. The helper closed the orphaned monitor and no test process remained.

The build passed 3,026 managed assertions, 109 VRProbe checks, 67 offline tests, 160 public CLI checks and the 53-file distribution hash audit. These are menu and simulator checks. They provide zero physical gameplay minutes toward [issue 30](https://github.com/JakeGreen2145/UGEVR/issues/30).

## Outer Wilds confirm and cancel

The paired [trigger profile](gameplay-input.md#outer-wilds) in `dist/UGEVR-back38.zip` (SHA-256 `ec4f8795ab6fe0dfa983310653fc14535af9ba390d72e81b4d49e3b516b9a594`) passed the following menu check on Unity 2019.4.39f1. The first attempt, `ow-back38a`, failed to leave Options because the simulator legacy bindings omitted the left trigger. After adding the left axis 1 pull and click bindings, the same ZIP passed in `ow-back38b`. The simulator is built separately from the injector.

Use the repeated input setup below with `CurrentGamepadConflictPolicy = prefer-owned`, `GameplayInputProfile = outer-1.4.1-dual-hand-a-west-triggers-south-east-sticks-v1` and the 1.75 m UI plane. After the third replacement and before stopping, send the following isolated pulses via `scripts/Send-SimulatedHands.ps1`. Let controls return to neutral between pulses. Request one capture per row and save its numeric frame ID as ASCII in `<label>.frame` in the session folder. Confirm Options is highlighted before applying either right trigger pulse.

| Label | Input | Observed left eye | Frame |
| --- | --- | --- | ---: |
| down | LeftY −1 for 190 ms | Options highlighted | 1707 |
| confirm | Trigger 1 for 280 ms | Gameplay tab open | 2307 |
| modified | B and LeftTrigger 1 for 950 ms | Tab stayed open | 2401 |
| cancel | LeftTrigger 1 for 1800 ms | Options highlighted | 3096 |
| released | Neutral | Options still highlighted | 3402 |
| confirm2 | Trigger 1 for 280 ms | Gameplay tab open | 3751 |
| modified2 | B and LeftTrigger 1 for 280 ms | Tab stayed open | 3819 |
| cancel2 | LeftTrigger 1 for 280 ms | Options highlighted | 3904 |

After stop, run `python diagnostics/verify_outer_menu.py dist/UGEVR-back38.zip evidence/ow-back38b`. The audit checked fixed highlight regions, all 12 stereo pairs including the four camera gestures, the packaged payload, queue totals and cleanup. Both eyes matched the submitted textures throughout. The final device logged ten state changes and neutral removal. A negative check substituting the exit capture for the modified gesture failed as expected.

The separate VRProbe snapshot reported zero on left axis 1 during a requested pulse even in the successful session. The game reads state with pose in its own process. The probe reads controller state in a separate process. The disagreement remains unexplained. Evidence of delivery here comes from game behavior and injector logs. No gameplay save was started.

Firewatch used the same ZIP and updated simulator bindings in `fw-back38a`. The repeated input check below passed with four Rewired admissions, 35 neutral samples and four matching stereo pairs at frames 1064, 1683, 2249 and 2870. All three launches restored baseline hashes. The SteamVR shutdown watchdog fired each time and the isolated helper closed the orphaned monitors. This ZIP passed 3,026 managed assertions, 160 public CLI checks and 53 distribution hashes. All 66 offline tests passed. The latest ZIP still needs the full three-launch matrix and physical gameplay checks.

## Repeated input recovery

Use the [paired gameplay profiles](gameplay-input.md) and the menu setup below. Set `ResumeGameplayInput = true`, turn both single resume options off and enable `CameraShortcuts`. Leave Firewatch's start camera blank. Set the three camera presets to (0, 50, 0), (40, 0, -80) and (-30, 25, 50) mm respectively. Keep the simulator at its neutral pose.

For each fresh launch, collect the receipt and two focus probes. Run the following in the isolated shell and save the complete player log as `test.log` in the session folder after exit.

```powershell
try {
    ./scripts/Test-SimulatedInputResume.ps1 -Controller $controller -SessionDirectory $session
} finally {
    & $controller stop --session-dir $session --timeout-seconds 80 | Set-Content "$session/stop.txt" -Encoding utf8
}
```

Run `python diagnostics/verify_live_tracking.py --repeat $archive $fw1 $fw2 $fw3 $ow1 $ow2 $ow3` with the six session directories. The initial device and three replacements select slots 1, 3, 2 and 1. The audit checks each acknowledged revision, stereo recovery, neutral admission, shortcut count, eye transforms, submitted images and device removal. It also checks that the simulated gestures leave gamepad queues empty and sampled Rewired axes neutral. Keep any ordinary stick tests in separate launches.

`dist/UGEVR-repeat37.zip` (SHA-256 `29ce384565b82757ab7f516d7f3c71f954610321f0c0ba2932b7c579b98ad715`) passed 3,017 managed assertions, 160 public CLI checks and the distribution audit. All 65 offline tests passed. The six menu launches in `evidence/repeat37-audit.json` used the same 26 payload files.

| Game | Unity | Render preset | Render scale | Units per meter | Sessions |
| --- | --- | --- | ---: | ---: | --- |
| Firewatch | 2017.4.40f1 | slice-copy-tilt-fov-v1 | 1.25 | 1.25 | fw-repeat37a through c |
| Outer Wilds | 2019.4.39f1 | slice-flush-tilt-v1 | 0.75 | 0.875 | ow-repeat37a through c |

All 18 replacements succeeded. Firewatch recorded 106 neutral Rewired samples. Outer Wilds queued zero gamepad events and required no add retries. All 24 stereo captures matched both submitted RGB textures after row inversion. The largest absolute eye position component error was below 0.0000041 Unity units. Each process exited with code zero, acknowledged disable and restored the deployment. The three original file hashes matched after each exit.

In a separate launch (`ow-navigation37`), after the third replacement, a 190 ms left stick down pulse moved the selection from New Expedition (1668) to Options (1727). It stayed on Options after two more seconds at neutral (1868). A 190 ms upward pulse returned to New Expedition (1943). Both submitted textures matched at all four checkpoints. The last device logged four queued events, neutral release and successful removal. No selection was confirmed.

SteamVR's quit watchdog fired after testing. The isolated shutdown helper recovered the orphaned monitor after the server exited. These menu tests cover simulated controller recovery. They contribute no physical gameplay time to [issue 30](https://github.com/JakeGreen2145/UGEVR/issues/30).

## Controller recenter and stable camera admission

Use the [paired profiles and shortcuts](gameplay-input.md) with `-SimulateHands`, saved slot 2 at (40, 0, -80) mm and the same scale, tilt and preset choices as the live tracking tests. Enable capture and the adapter's single resume option. Leave Firewatch's `RewiredStartCamera` blank for this menu test. The simulator begins at (0, 1.7, 0) with identity rotation.

For each new process save the launch receipt and two advancing focus probes as described below. Wait for paired input admission, then run the following commands in the isolated shell. Use the controller from the tested archive. The recenter script moves the simulator and sends simultaneous right B and A pulses. It restores the pose file after the translated samples. Stop the owned session even if the capture step fails. Save the complete Unity player log from that launch as `test.log` in the session directory. The audit uses the player log because a preliminary run's BepInEx disk log ended mid-sample.

```powershell
./scripts/Test-SimulatedRecenter.ps1 -Controller $controller -SessionDirectory $session
& $controller disable --session-dir $session | Set-Content "$session/disabled.txt" -Encoding utf8
& $controller configure --session-dir $session --enabled true --recenter yaw | Set-Content "$session/enabled.txt" -Encoding utf8
Start-Sleep -Seconds 4
& $controller status --session-dir $session | Set-Content "$session/resumed.txt" -Encoding utf8
& $controller stop --session-dir $session --timeout-seconds 80 | Set-Content "$session/stop.txt" -Encoding utf8
```

The independent geometry check converts the second OpenVR pose (0.2, 1.88, -0.12) m and +30° yaw to Unity coordinates. It applies the inverse calibrated rotation to head translation and eye separation. Each capture must match the expected origin, saved viewpoint, focused camera restoration and both submitted textures. The desktop revision must remain zero through all five samples.

| Sample | Head | Expected center | Gesture count |
| --- | --- | --- | ---: |
| Baseline | Initial | Initial | 0 |
| 360 ms pulse | Moved | Initial | 0 |
| 1,650 ms pulse | Moved | Moved | 1 |
| Return without a pulse | Initial | Moved | 1 |
| 1,400 ms pulse | Initial | Initial | 2 |

In the preliminary center33 run, an unnamed Firewatch camera allowed Rewired to start while loading and release its device before the menu. A retry waiting for `Main Camera` worked, as did the Outer Wilds gamepad. The stable34 build applies the existing two-second camera stability check to unnamed paired Rewired sessions too. The check applies again on the permitted fresh admission after resume. It cannot guarantee that a stable menu camera will survive a later scene transition.

In stable34, all three Firewatch menu tests passed. Two Outer Wilds sessions passed before a third reported `public_device_creation_failed` at `add_device` and removed its owned device and layout. The long hold had no effect. The run failed and is excluded from later build results. That build did not expose the inner exception. The admit35 build delays paired gamepad registration until stereo rendering has stabilized and reports a bounded failure category if registration throws. The original cause remains uncertain.

In admit35 the third Outer Wilds session passed all five poses, resumed rendering and then failed to create its replacement gamepad. The log showed no release attempt, one successful layout removal and no current gamepad to restore. This disproves the assumption that a startup delay alone prevents the failure. The input audit rejects this session despite the correct images.

The retry36 distribution has SHA-256 `beb79aebf0b430d748b811bf0cc65efa8e05f374afff0de41289496102f35866`. Its first Outer Wilds launch reproduced a pre-device add failure. The first layout was removed, three new neutral inputs were observed and attempt two produced an active gamepad. The injector logged the original failure alongside the replacement. It recorded zero queued events through the recenter sequence. After disable, the resumed device succeeded on its first attempt. The underlying exception category was `other`. This demonstrates a bounded recovery path, not a diagnosis of the underlying game callback.

Run the audit with local evidence present. It checks adapter admission before and after resume and reports recovered adds separately. Firewatch evidence covers the sampled owned axes. Neither adapter establishes what independent game input paths received.

```powershell
python diagnostics/verify_live_tracking.py --recenter dist/UGEVR-retry36.zip evidence/fw-retry36a evidence/fw-retry36b evidence/fw-retry36c evidence/ow-retry36a evidence/ow-retry36b evidence/ow-retry36c
```

All six retry36 processes passed the combined audit. The 26 deployed files matched the ZIP and deployment restoration passed in every session. The 30 focused stereo captures matched both native submissions and the expected eye rotations and positions. The largest absolute position component error was below 0.000004 game units. All six retained slot 2 and a count of two shortcuts after disable and resume.

| Game | Pairs at disable → after resume, runs a / b / c | Input observations |
| --- | --- | --- |
| Firewatch 2017.4.40f1 | 2262 → 2894 / 2321 → 2938 / 2263 → 2905 | 29 / 28 / 29 logged neutral Rewired samples |
| Outer Wilds 2019.4.39f1 | 965 → 1221 / 1083 → 1374 / 1091 → 1368 | Zero gamepad queues, one initial add recovery in run a |

These are menu-scene tests. No physical controller mapping, in-headset presentation or timed gameplay is claimed. The isolated SteamVR quit watchdog fired after the final game exit. The recovery script confirmed server exit and closed the stranded monitor. The package passed 160 public CLI checks and 53 distribution hashes with games closed. The managed suite passed 3,000 checks. Two earlier builds had intermittent fixture failures under concurrent game load, one at wrong-run status and another at nonterminal command warnings. The checks retained their original deadlines and assertions. The cause of those failures is unconfirmed.

## Firewatch controller-only Continue and story progression, 2026-12-17

`UGEVR-menu60.zip` has SHA256 `97817cbb54a0d9f3dac2b710bc7fdb31a07624b6fc9509946f7bcd6557dda8b5`. The local session `fw-menu60b` (PID 51124) used [the six-channel settings](gameplay-input.md#firewatch-confirmation-and-loading), 1.25? copy with tilt and FOV matching, both eye refinements, slot 2, isolated SteamVR and simulated hands. This run used no desktop menu interaction. It did not test a physical headset or Outer Wilds.

* Right stick X 0.7 for 690 ms (765) preceded right A for 520 ms. Continue was highlighted. The injector removed its device after the first Confirm update while the menu manager was still live. The camera changed from Main Camera through LoadingCamera to ActualCamera. The same neutral pair resumed input in the elevator (1807).
* Simulated look and movement reached the backpack prompt (3108). Modified trigger preserved it (3274). Trigger alone removed it (3558). Walking reached the garage (4873), then the active truck bed prompt (7390). Trigger loaded the truck, followed by a dark transition (8263) and Intro Text Camera (8901).
* Right A changed the story page (9657). Disable and yaw re-enable retained the page (10753). The next A press registered but did not change the image content of the text (11921). A separate press advanced to the next page (12754). The first and final simulated commands were about 201 seconds apart, including pauses for inspection.
* The three input admissions each had three neutral reads. Each ended with one confirmed removal. All 21 pairs matched the submitted images and passed the pre-render view checks. Ten pairs failed the separate transform test. The overall placement audit remains failed. The backpack, truck and story regions had 25 px horizontal disparity and zero vertical offset. Use `verify_panel_disparity.py` with 3108 and 3274 at (716,846,160,82), 7390 at (700,838,189,99), 8901 and 9657 and 10753 at (458,567,685,377).

### Controls and limitations

In `fw-guard57` (PID 40244), desktop Continue and the five-channel profile supported the pickup, tracking sweep and truck load without reproducing the earlier camera guard failure. With `CaptureGuardedCameraFailures` enabled independently, all 38 captures completed. The pre-render views passed and 31 transform checks failed. The trigger registered but did not advance the story at 14752 or 17743. Desktop Return left the page unchanged (18986). A desktop click advanced it (19859).

Static inspection identified the pinned Assembly-CSharp artifact (REA evidence `ev_67da93dbacce7d48ef0587406247d9caebdc7637a759c6f323aea48da4fe32f2`). The full member inventory exceeded the transport limit. A focused Mono.Cecil read of `vgUIInputModule` showed separate submit and click callbacks. Local serialized names in level1 and sharedassets2 suggested action 23 for confirmation. The adapter verifies action names via public Rewired calls before adding the device. Static inspection cannot establish which callback consumed an individual input.

In `fw-confirm58` and `fw-load59`, waiting until loading lost the original manager before removal. In `fw-menu61`, waiting for two updates also lost the context after stick activation and confirmation. These runs stopped with **unconfirmed input cleanup**. The first menu60 run used A without prior stick input and remained on the title. The successful menu60b sequence above used the one-update version with prior stick activity. It establishes one working route, without guaranteeing frame ordering across launches.

All tested deployment files were restored and the nine baseline save hashes matched. Both guard57 and menu60b logged a BepInEx disk logger exception at teardown. The isolated servers exited gracefully. The original intermittent pickup guard failure remains unresolved.

## Camera position limits in Firewatch, 2026-12-17

`UGEVR-limit56.zip` has SHA256 `3b38e55714b3ae95eaa898c081dcaa60d7082db35ad93854ba34cb4139297b6a`. Two disposable Firewatch runs used desktop Continue, the simulated headset and hands, 1.25? copy with tilt and FOV matching, slot 2, both eye refinements and `CaptureEyeHierarchy`. The deployment verifier matched both sessions to this archive. Outer Wilds was not run on this build.

### Why the position check remains red

The elevator camera sits below a parent translated by about ?1208 units on Z and a grandparent translated by +1202. The next two ancestors have no Z translation. Binary32 spacing at the intermediate Z is 0.0001220703125 game units, or about 98 micrometers at 1.25 units per meter. That precision is lost before the translations cancel. The rendered view uses a separate matrix. Its translation can be more precise than the position read from the hierarchy.

`diagnostics/measure_simulated_eyes.py` now includes `hierarchy_bounds` for these captures. For pure translations starting at the grandparent it searches ordered finite binary32 bit patterns by bisection, applying each translation with single-precision rounding. This brackets each ideal coordinate even when the camera could not produce every possible intermediate point. The lower bound depends on that translation model. It does not assume access to Unity's internal implementation. The audit rejects a recorded early stop if the observed position could be closer to the float setter target. It separately reports misses against the original double target. The normal transform tolerance and overall pass criteria are unchanged.

| Local session | PID | Early stops verified / eye samples | Strict transform failures / pairs | Pre-render pairs passed |
| --- | ---: | ---: | ---: | ---: |
| fw-limit56 | 41372 | 27 / 30 | 14 / 15 | 15 |
| fw-limit56b | 32072 | 16 / 16 | 7 / 8 | 8 |

All 21 failed pairs had at least one component whose lower bound exceeded tolerance. Both submitted textures matched the eye PNGs throughout. The earlier grid54 run recorded the hierarchy. On limit55 a float cast alone produced no early stops in 14 pairs. Forcing an array store on limit56 exercised the new branch. There is no frame-time claim.

### Interaction and teardown

The first run completed disable and yaw re-enable, seven simulated tracking cases and a modified trigger. During pickup, `saved_local_pose_not_retained` stopped rendering before a receipt was written. The failed run had no detailed guarded record. On retry, `CaptureCameraRestorationPoseDetails = true` was enabled and the tracking sweep was omitted to stay within eight detailed captures. The backpack prompt matched at 25 px horizontal and zero vertical disparity on frames 2263, 2683 and 2841 (region 716 846 160 82). A trigger alone was followed by frame 3107 and a walk from base X 15.275 to 10.569 at frame 4486. The guard failure did not repeat. Its cause remains unknown.

Both controller stops acknowledged disable, returned exit code zero and restored baseline deployment hashes. Both logs also ended with a null reference in the BepInEx disk logger finalizer. The isolated server exited gracefully. All nine original save hashes matched. No physical gameplay is claimed.

## Same-frame Firewatch UI isolation on panel53, 2026-12-17

`UGEVR-panel53.zip` has SHA256 `ba443d632042af7d571715b7f93d64c6297ae8c77caff0c4cebeed2b727b7b44`. Local session `fw-panel53` (PID 48108) used simulated hands, 1.25? copy with tilt and FOV matching, a 2 m panel, both eye refinements, the world48 input settings and desktop Continue. This diagnostic build ran in Firewatch only. The six-launch batch52 result below belongs to a different archive.

For this comparison enable `CaptureImages`, `CaptureBeforeUi` and `CaptureUncroppedUi` under `[Diagnostics]` in a controller session using `slice-copy-tilt-fov-v1`. The last option is off by default. It needs the pre-UI capture and panel copy path, adds two full-size color textures and two extra readbacks per requested pair. Queue a normal capture request. The receipt records each copied rectangle in Unity bottom-left coordinates. The checker converts to top-left PNG coordinates, verifies the final panel against the full UI scratch image, checks every pixel outside it against the pre-UI image and compares both final eyes with the native submissions.

```powershell
$images = 'evidence/fw-panel53/UnityVR-evidence'
foreach ($frame in 968,4964,5456,5658,5869,6073,6819,7665,7987) {
    python diagnostics/compare_ui_pass.py $images $frame --require-panel
}
python diagnostics/verify_panel_disparity.py $images 6073 6819 7665 --region 716 846 160 82
```

All nine pairs passed the RGB checks. Title frame 968 had no excluded black bands. All eight gameplay pairs had two solid black bands in the full isolated UI pass, absent in the same-frame scene and final submissions. In the 1565-square PNGs they occupied rows 335?384 and 1179?1229 inclusive across 1408 columns starting at x=91 left or x=66 right. The panel occupied rows 387?1177. All 142,208 excluded pixels per eye were accounted for by those bands. This establishes the rendering pass, without identifying a specific child draw or confirming physical headset output.

After simulated turning, walking and aiming, the prompt appeared at 6073. It persisted after disable and yaw re-enable (6819) and B plus trigger (7665). The trigger alone left just 128 changed pixels per eye at the reticle (7987). The prompt text region measured 25 px horizontal disparity against 25.04 predicted, zero vertical and correlation above 0.97 on all three samples. A broader lower region (680,980,235,180) gave 0.780 correlation at 6819, below the 0.8 cutoff. The narrower region above was selected from the two changed text rows at y=853?873 and 893?918.

All nine pre-render view checks passed. All eight gameplay transform checks failed, with a maximum component error of 0.00006050 game units. The overall placement audit remains failed. No source expiry occurred. Deployment hashes were restored, all nine save hashes matched and the isolated server exited gracefully.

## Render-thread BMP writes on batch52, 2026-12-17

`UGEVR-batch52.zip` has SHA256 `145844b2cb7458ff904b9f0f3651434d38f2af24697bcff87aa47814b08cb4b9`. The native bridge packs complete rows into up to 512 KiB per write when dumping submitted textures or compositor mirrors. GPU readback and BMP writes still run on the render thread. Normal rendering without a capture request skips this path.

`scripts/Test-NativeFrameBridge.ps1` now checks top-down BMP headers, file size and every pixel of 513?527 RGBA and BGRA textures on D3D11 WARP. The odd width exercises staging pitch and the last batch is partial. Set `$env:UGEVR_BENCH_BITMAP='1'` in a test shell to repeat seven times per format at 2504?2504 instead. The median elapsed time per texture including staging and file close changed from 51.95 to 26.12 ms for RGBA and 52.19 to 19.93 ms for BGRA. These are host measurements with no timing assertion.

### Firewatch capture timing

Each capture saved both submitted textures and both mirrors. For each frame subtract the last-write timestamp of `compositor-left-<frame>.bmp-submitted.bmp.txt` from that of `compositor-right-<frame>.bmp`. This interval approximates the four sequential native saves. It excludes the preceding managed readback and is not a measurement of total frame latency.

| 2? runs | Captures | Median ms | Maximum ms | Launches with input expiry |
| --- | ---: | ---: | ---: | ---: |
| fw-recover51c, d, e, f | 44 | 135.10 | 496.74 | 1 of 4 |
| fw-batch52a, b, c | 33 | 59.65 | 90.00 | 0 of 3 |

The longest earlier interval occurred in f, while the expiry occurred in e. The faster writes reduce time spent in the render lock. These samples do not establish why input expired or rule out another timeout.

### Same-archive regression

The extracted distribution passed 53 file hashes, 160 public CLI checks, deployment and restoration, and tamper rejection. All six consecutive launches passed with simulated hands and head tracking. These used the same settings as the recover51 matrix. No stall fixture was present. All 26 payload files matched the archive. The audit checked three disable and re-enable cycles per launch, the Outer Wilds menu and receiver, all 90 stereo captures including submitted textures and 42 pose cases. All six deployments restored their baseline hashes. Nine original save files matched. The isolated server exited gracefully with the slow shutdown option. This exercise covered menus and tracking, without verifying in-world interaction or physical gameplay.

| Sessions | PIDs | Scale | Pairs | Submissions per locked request |
| --- | --- | ---: | ---: | ---: |
| fw-batch52a, b, c | 48028, 48940, 38656 | 2 | 33 | 67 to 81 |
| ow-batch52a, b, c | 40408, 12208, 47936 | 0.75 | 57 | 43 to 54 |

The local report is `evidence/batch52-audit.json`. To verify the saved sessions again, run

```powershell
python diagnostics/verify_outer_menu.py --locked-matrix --tracking-sweeps dist/UGEVR-batch52.zip evidence/fw-batch52a evidence/fw-batch52b evidence/fw-batch52c evidence/ow-batch52a evidence/ow-batch52b evidence/ow-batch52c
```

## Paired input recovery on recover51, 2026-12-17

`UGEVR-recover51.zip` has SHA256 `66ddb047346973c272786511a6d7c88148098eb64c8573c9fbaab622ee2fd858`. The archive passed 160 public CLI checks and 53 file hashes. The managed suite passed 3,173 checks and the offline suite passed 74 tests.

Two Firewatch launches used the isolated simulated HMD with hands, 2? copy rendering with tilt, `RefineEyeView`, a blank Rewired start camera, paired gameplay, camera shortcuts, `ResumeGameplayInput` and `RecoverRewiredExpiryOnce`.

* fw-recover51a (PID 49080) ran without a stall fixture. The four locked requests saw 84, 85, 82 and 84 submissions. Slots 1, 3, 2 and 1 worked across three disable and re-enable cycles without an expiry.
* fw-recover51b (PID 47848) began in slot 1 at frame 1365. The first 750 ms pause produced `source_refresh_expired`, confirmed removal, one automatic replacement and three neutral reads. Slot 3 worked at frame 2876. The second pause produced the same expiry and cleanup. A slot 2 request left slot 3 selected at frame 3886. Explicit disable and yaw re-enable restored input with `resumeCount=1` and `expiryRecovery=False`. The same request selected slot 2 at frame 5078.

Both deployments restored their baseline hashes. All nine captures passed stereo placement checks. This tests recovery from known delays. It does not identify the cause of intermittent delays in earlier runs or establish game consumption of movement.

### Fresh launches without the stall fixture

The strict audit passed three of four Firewatch launches and all three Outer Wilds launches. Firewatch used 2?, Outer Wilds used 0.75? and both used view refinement. The input restart, menu and tracking scripts followed the view48 sequence below. Local report `evidence/recover51-audit.json` covers the six passing runs.

| Sessions | PIDs | Stereo pairs | Submissions per locked request |
| --- | --- | ---: | ---: |
| fw-recover51c, d, f | 13936, 18640, 43712 | 33 | 77 to 84 |
| ow-recover51c, d, e | 8084, 37520, 44552 | 57 | 44 to 54 |

The six passing launches covered 18 disable and re-enable cycles, 24 locked requests and 42 pose cases. All 90 stereo pairs passed the placement and submission checks. The Outer Wilds menu probes agreed with the receiver. Run `python diagnostics/verify_outer_menu.py --locked-matrix --tracking-sweeps dist/UGEVR-recover51.zip evidence/fw-recover51c evidence/fw-recover51d evidence/fw-recover51f evidence/ow-recover51c evidence/ow-recover51d evidence/ow-recover51e` to repeat the audit with the local captures.

**Failed run** fw-recover51e (PID 26920) selected all four expected slots but expired during the final sweep. Cleanup removed the owned controller. Automatic recovery was waiting for stable rendering when shutdown changed the runtime generation. The strict audit rejected the missing final session-disable cleanup record. The separate placement check passed all 11 pairs. The additional launch f used the same build and settings with a fresh simulated server. Intermittent expiry remains open.

All seven deployments restored baseline hashes. All nine save files matched their original hashes. Both isolated servers exited gracefully with the slow shutdown option. No physical headset was connected. These tests do not clear the gameplay or UI issues below.

### Reproduce the two pauses

Only use a disposable copy in `evidence/Firewatch`. With the isolated simulator active, build `dotnet build tests/SimulatedStall -c Release "-p:GameManaged=$PWD/evidence/Firewatch/Firewatch_Data/Managed"`. Copy only `tests/SimulatedStall/bin/Release/net35/SimulatedStall.dll` into the disposable BepInEx plugins directory. Set `$env:UGEVR_TEST_STALL='1'` in the controller launch shell. Check for `STALL armed` in the game log. The fixture requires an existing registry under the sibling `openvr-*` directory.

After the initial shortcut, release both hands and create an empty `evidence/Firewatch/stall-request` file. Wait for `status=active` with `expiryRecovery=True` before requesting slot 3. Repeat the file creation once after releasing the controls. Check for a second removal and no further automatic admission before trying slot 2. The fixture stops after two requests. Remove its DLL after shutdown and discard the launch shell. Neither the fixture nor the launch flag is required for ordinary runs.

## Isolated SteamVR shutdown

SteamVR 2.19.7 reproduced a `server_main quitall` timeout with no game attached. Disabling device power-off on exit still produced an 11.84 second watchdog failure. The isolated simulator now sets `steamvr.neverKillProcesses=true` to leave game termination to the controller. This does **not** reliably prevent the watchdog.

One idle trial requested quit after ten seconds and reached `[vrserver] Graceful exit` after another 19.87 seconds. A 28 second idle trial with the same setting hit the watchdog after 11.79 seconds. The successful trial logged `Steam logging invalid` while the failure logged `Steam logging valid: true`. These messages alone do not identify a cause.

The [shutdown script](../scripts/Stop-IsolatedTestHeadset.ps1) is a repository diagnostic. Use it from the same isolated shell after the owned process exits and deployment restoration is confirmed. The [README](../README.md) covers the optional recovery switch. No server or compositor is killed. Count recovery separately from graceful shutdown.

Two independent simulator sessions used the live31 archive below. Both passed the six-capture sequence, submitted-pixel comparison, payload audit and deployment restoration before runtime shutdown. These additional runs are separate from the six-run test below.

| Local run | Watchdog time | Shutdown result |
| --- | ---: | --- |
| Firewatch `quit32fw` | 11.80 s | Strict stop reported failure and left the monitor running. The test operator closed it after checking server exit. |
| Outer Wilds `quit32ow` | 11.08 s | Opt-in recovery closed the verified orphan and reported `GracefulExit=False`, `RecoveredMonitor=True` after 20.6 s. |

## Live tracking changes

The live tracking test used `UGEVR-live31.zip` with SHA-256 `715fdfee07104ff4dbf484f73f844d0793f49caa01102c11f85b16f7849821ab`. The packaged controller passed 160 CLI checks and the distribution passed 53 hash checks. The managed suite passed 2,963 checks and the offline suite passed 61 tests.

Use the isolated simulated HMD at (0, 1.7, 0) with identity rotation and 64 mm eye separation. Set up the same saved camera slots and rendering presets as the shortcut run below. Enable image capture. Use a fresh profiled session for each run. Save launch output as `receipt.yaml` in its session directory. Record two focused VRProbe JSON samples as `probe-<submitted_pairs>.json` with increasing counts before edits. Run the following from a shell with the same simulator overrides.

```powershell
$controller = 'dist/UGEVR-live31/controller/UGEVR.Controller.exe'
./scripts/Test-LiveTracking.ps1 -Controller $controller -SessionDirectory $session
& $controller stop --session-dir $session --timeout-seconds 80 | Set-Content "$session/stop.txt" -Encoding utf8
```

The script changes settings and disables and resumes rendering. Use a disposable session and stop it even if a check fails. The last Outer Wilds run used this script. The preceding runs used its local prototype. The six captures in each session follow this sequence.

| Capture | Scale in game units per meter | Retain tilt | Slot | Command revision | Tracking revision |
| --- | --- | --- | --- | --- | --- |
| Baseline | 1.25 Firewatch, 0.875 Outer Wilds | yes | 2 | 0 | none |
| Combined edit with yaw recenter | 1.5 | no | 1 | 1 | 1 |
| Scale alone | 0.625 | no | 1 | 2 | 2 |
| Tilt alone | 0.625 | yes | 1 | 3 | 3 |
| Resume after disable | 0.625 | yes | 1 | 5 | 3 |
| Restore launch settings | launch scale | yes | 2 | 6 | 6 |

Between tilt and disable, a combined NaN scale and tilt request had to fail without changing the command file. Two preliminary runs sampled status too soon after resume. Their captures showed resumed rendering while the heartbeat still reported the disabled count. They are excluded from the six-run audit. The repeated runs waited for an active heartbeat with more submitted pairs before restoring settings.

| Game | Run a | Run b | Run c |
| --- | --- | --- | --- |
| Firewatch | 704 → 733 | 951 → 1016 | 841 → 858 |
| Outer Wilds | 350 → 392 | 354 → 391 | 444 → 481 |

Run the combined audit from the repository root with local evidence present.

```powershell
python diagnostics/verify_live_tracking.py dist/UGEVR-live31.zip evidence/fw-verify31a evidence/fw-verify31b evidence/fw-verify31c evidence/ow-verify31a evidence/ow-verify31b evidence/ow-verify31c
```

All six processes passed the lifecycle and payload checks for 26 files. All 36 focused pairs matched the expected camera settings, eye transforms and both native submitted textures, with game-camera restoration reported. The largest absolute eye-position component error was 0.00000378 game units or less. Both temporary installations were removed after restoration. The isolated SteamVR server hit its quit watchdog after 10.41 seconds and exited. The remaining monitor was closed.

These fixed-pose checks cover live profile application at startup scenes. They do not establish physical comfort, motion performance or timed gameplay.

## Consumed controller shortcuts

The [shortcut](gameplay-input.md#camera-shortcuts) runs used `UGEVR-chord30.zip` with SHA-256 `6659c1c02f88dd5ddc35d012d0279ba382dcfa5d46de5e87738953e644404c0e`. Both titles loaded the three cam29 offsets and selected slot 2 at startup, using the paired gameplay profiles, the same rendering settings and `CameraShortcuts = true`. Both used simulated OpenVR controllers with right B bound to ApplicationMenu. Firewatch used desktop Continue and waited for ActualCamera.

Each row used the modifier and a 660 ms stick hold followed by release. Counts increased once per gesture and the desktop revision remained zero. Each game left its original tracking center unchanged.

| Stick direction | Offset in millimeters | Firewatch frame | Outer Wilds frame |
| --- | --- | ---: | ---: |
| Right stick up | 0, 50, 0 | 4253 | 528 |
| Right stick right | 40, 0, -80 | 4352 | 606 |
| Right stick down | -30, 25, 50 | 4453 | 686 |
| Left stick right | -20, 25, 50 | 4550 | 766 |
| Left stick down | -20, 15, 50 | 4651 | 845 |
| Right stick left | 0, 0, 0 | 4753 | 928 |

In Outer Wilds, the menu stayed on New Expedition (1711 to 2082) during a 1.4 second modifier, right stick down and trigger hold. The gamepad adapter still reported zero queues. A subsequent trigger alone started loading (2501). At Wake Up (3006), the modifier, right stick up and A selected slot 1 without waking the player (3151). A alone woke the player (3379).

In Firewatch the right stick alone aimed at the backpack. With the prompt visible (7588), the same 1.4 second slot 3 and trigger gesture left the bag in place (8110). The next standalone trigger picked it up (8597). Disable and re-enable retained slot 3 and shortcut count 7. After fresh Rewired admission, the modifier and right stick left returned to the original viewpoint (10059), increasing the count to 8 while the command revision stayed at 2.

The 19 Firewatch and 15 Outer Wilds pairs were focused, matched both submitted textures and reported restoration. Calculated eye positions and rotations passed against the expected offset sequence. These are behavioral checks on the injector-owned feeds. Other game input paths, simultaneous physical controls and headset comfort remain unverified.

The same archive passed the lifecycle audit across six separate processes. Each session disabled and resumed rendering, stopped and restored the deployment. The counts below are submitted stereo pairs at disable and after resume.

| Game | Gameplay run | Relaunch b | Relaunch c |
| --- | ---: | ---: | ---: |
| Firewatch | 9222 → 9427 | 397 → 798 | 584 → 981 |
| Outer Wilds | 3575 → 3676 | 256 → 386 | 303 → 482 |

All four relaunches loaded personal revision 7, slot 2 at (40, 0, -80) mm on frame one with zero shortcuts at resume. The calculated eye positions, camera restoration and both submitted textures passed on each first frame, bringing the total to 38 checked pairs. The relaunches covered startup and recovery only.

The build passed 2,935 managed checks, 146 packaged CLI checks and 53 distribution hashes. All 58 offline tests passed after correcting a Windows fixture that took its permission snapshot before NTFS first reapplied inherited rules. The fixture still requires exact restoration after denying file creation.

Both disposable game copies were removed. SteamVR logged a quit watchdog timeout after 10.73 seconds. The server exited and the remaining isolated monitor was closed. No game or SteamVR processes remained.

## Saved viewpoints in both games

The [camera preset](profiles.md#saved-camera-viewpoints) run used `UGEVR-cam29.zip`, SHA-256 `374816fcab4d0401f2a253ccc6fb866d97fa1f8bd3144fbe1ca6e12d9b6897f6`. The archive passed 146 public controller checks and 53 distribution hashes. The managed suite passed 2,926 checks. Both personal profiles saved the three example offsets and selected slot 1, with game tilt retained. Firewatch used 1.25 game units per meter at 1.25 render scale and the FOV preset. Outer Wilds used 0.875 units per meter at 0.75 render scale with the flush preset, LoadManagerFadeCanvas and eye position refinement.

| Viewpoint | Millimeters right, up, forward | Firewatch frame | Outer Wilds frame |
| --- | --- | ---: | ---: |
| Startup slot 1 | 0, 50, 0 | 1 | 1 |
| Slot 2 | 40, 0, -80 | 1427 | 509 |
| Custom | 0, 75, -50 | 1509 | 547 |
| Original | 0, 0, 0 | 1589 | 586 |
| Slot 1 | 0, 50, 0 | 1671 | 627 |
| Slot 3 | -30, 25, 50 | 1753 | 666 |

The five live commands used revisions 1 through 5. Both sessions then passed seven focused tracking poses with `--camera-offset-mm -30 25 50` and the corresponding explicit tracking profile. The Outer Wilds trigger started New Expedition and simulated A woke the player. Slot 3 remained selected after the change to PlayerCamera. Firewatch exercised startup and menu cameras. All 13 Firewatch and 19 Outer Wilds pairs reported restoration and matched both submitted textures. A separate calculation from the camera basis, expected slot vectors and tracked head pose measured peak component errors of 1.46 and 4.88 micrometers respectively, after conversion from game units. The original tracking center and rotation remained unchanged.

The six-launch report in `evidence/cam29-lifecycle.json` verifies all 26 deployed payload entries against the ZIP, fresh renderer probes, the active viewpoint across disable and resume, and restoration. The b runs reopened the same personal revision after live switching. The c runs used a new personal revision with slot 2 saved. The four restart captures all matched the expected first-frame eye positions and both submitted textures. The offline suite passed 58 tests.

| Session | PID | Personal revision | Startup slot | Resumed slot | Pairs at disable and resume |
| --- | ---: | ---: | ---: | ---: | --- |
| fw-cam29 | 39552 | 6 | 1 | 3 | 3472 to 3956 |
| fw-cam29b | 25328 | 6 | 1 | 1 | 668 to 1152 |
| fw-cam29c | 45336 | 7 | 2 | 2 | 658 to 1145 |
| ow-cam29 | 43620 | 6 | 1 | 3 | 3014 to 3112 |
| ow-cam29b | 44772 | 6 | 1 | 1 | 281 to 434 |
| ow-cam29c | 36056 | 7 | 2 | 2 | 313 to 494 |

The two b and two c runs exercised startup and recovery only. These checks cover simulated head tracking and command-driven viewpoint changes. They do not establish physical comfort or controller shortcuts. Both game copies were removed after restoration. SteamVR hit its quit watchdog after 11.25 seconds. The server exited, the isolated monitor was closed and no test processes remained.

## Independent calibration in Outer Wilds

The development archive `UGEVR-cal28.zip` had SHA-256 `0080ae8e79c6f86a6e13d1212448609d21b79b1973b254316b208c9d5a72f91a`. It passed 116 CLI checks and 53 distribution hashes. The managed suite passed 2,911 checks. The simulator used the [calibration commands](session-controller.md#calibration) with the same Outer Wilds settings as ow-tilt27, including 0.875 game units per meter, retained game tilt and 0.75 render scale.

In `ow-cal28`, Unity 2019.4.39f1, PID 46016, the following command revisions were acknowledged. Pose inputs are simulator X, Y, Z in meters followed by yaw, pitch and roll in degrees. Unity reverses the tracking Z axis.

| Revision | Recenter | Simulated input | Frame |
| ---: | --- | --- | ---: |
| 1 | height | 0.3 1.8 -0.1 15 10 20 | 562 |
| 2 | horizontal | 0.1 1.65 0.07 25 20 10 | 627 |
| 3 | yaw | 0.2 1.7 0 30 0 0 | 692 |
| 4 | horizon | 0 1.7 0 0 20 15 | 756 |
| 5 | rotation | 0 1.7 0 10 5 6 | 818 |
| 6 | reset-horizon | -0.3 1.6 0.09 -20 25 -10 | 2994 |
| 7 | true | 0 1.7 0 0 0 0 | 3040 |

The center remained (0.1, 1.8, -0.07) after revision 2 until revision 7. The horizon adjustment kept the heading from revision 3. After revision 5 the trigger started New Expedition, the game changed from Camera to PlayerCamera and the simulated A button woke the player. The seven-pose sweep at frames 2785 through 2903 retained the calibration. The local `evidence/ow-cal28/verify-calibration.py` compared the origin and both eye transforms with independently constructed rotation matrices and checked the command samples against the OpenVR probes. All 21 pairs matched both submitted textures and reported restoration. Disable and resume advanced from 3285 to 3383 pairs. The game exited with code zero and all three replaced file hashes were restored.

This run covers one simulated game. Headset calibration, camera preset persistence and physical gameplay need separate verification.

## Explicit tracking profiles on the first frame

The [startup profile](profiles.md#apply-at-startup) test used `UGEVR-profile27.zip`, SHA-256 `5a66fe4875eeafddd18bc54d473dd0232041eebab85dfb4adec67716475185d9`. Both Firewatch processes used the same disposable game copy, simulated 64 mm headset, `slice-copy-tilt-fov-v1` and 1.25 render scale. The local configuration held 1 unit per meter and tilt off. The preset defaults to 1 and tilt on. The selected steam:383870 profile had 2 globally and 1.25 with tilt off in the personal layer.

| Local evidence | Process | First VR frame | Eye separation in game units | Retain tilt | Pairs at disable and resume |
| --- | ---: | ---: | ---: | --- | --- |
| fw-profile27 | 45284 | 1 | 0.080000006 | false | 3976 to 4437 |
| fw-baseline27, no profile | 33144 | 1 | 0.064000003 | true | 623 to 1077 |

Both frame-one records reported restoration and matched each submitted texture after vertical inversion. The profiled run also passed seven focused simulated tracking cases including projection, early pose and stereo submission checks in `evidence/fw-profile27/verified.json`. Both stops restored the three replaced file hashes. The tracking entries in the local plugin configuration stayed unchanged. The isolated server hit its quit watchdog after 11.62 seconds.

The extracted distribution passed 110 public CLI checks and 52 file hashes when run separately. An earlier attempt failed at the first profiled launch while another suite was exercising the same leased child directory. The first failure lacked a detailed receipt, so its cause remains unconfirmed. This is a Firewatch startup test. The six-launch gameplay evidence below belongs to play26. Neither archive establishes physical compatibility.

### Profile27 follow-up across both games

The same ZIP passed the six-launch simulator audit in `evidence/profile27-lifecycle.json`. All 26 deployed entries matched the payload and every stop restored the original files. The first two Firewatch launches above and the following four launches used separate processes. Tracking varied deliberately within each game's render preset. These runs check startup, disable, yaw recenter and resume across the settings shown. They do not establish three repetitions of each tracking configuration.

| Session | Process | Units per meter | Retain tilt | Pairs at disable and resume |
| --- | ---: | ---: | --- | --- |
| fw-tilt27 | 41900 | 1.25 personal | true session | 2436 to 2855 |
| ow-profile27 | 37096 | 0.875 session | false personal | 3413 to 3493 |
| ow-baseline27 | 16776 | 1 preset | true preset | 3371 to 3460 |
| ow-tilt27 | 40300 | 0.875 personal | true session | 3554 to 3635 |

Firewatch used a fresh disposable copy for the third startup run. Each Outer Wilds run used the flush preset at 0.75 render scale, LoadManagerFadeCanvas, eye position refinement and the simulated dual-stick gameplay profile with trigger confirmation and prefer-owned. Each showed New Expedition, loading, Wake Up and the change from Camera to PlayerCamera after simulated input. All 60 Outer Wilds pairs reported camera restoration and matched both submitted eye textures after vertical inversion.

**Keep tilt enabled in Outer Wilds.** At 0.875 units per meter, the first run correctly removed tilt but left the view sideways. With the head neutral at frame 3053, the left eye's up axis differed from the game camera's by 100.1 degrees. After the right stick input the difference was 104.3 degrees (3224). With the [tilt override](examples/OuterWilds/tracking.txt) and the same scale, the axes aligned after the corresponding stick input (2888) and the campfire appeared upright (3127). Eye separation was 0.056 game units in both profiled gameplay scenes and 0.064 without the profile. The override example is in the repository and was added after packaging.

The verifier's `--tracking-profile 0.875 true` option compares both requested settings against every pose independently of the geometry calculation. Six seven-pose sweeps passed with their corresponding settings, including both profiled Firewatch launches, the first Outer Wilds title scene and all three Outer Wilds gameplay runs. The launch audit also checks profile values and sources across the runtime receipts. All 55 offline tests passed. The isolated server again hit the quit watchdog after 11.52 seconds. Both disposable copies and the remaining monitor were cleaned up. Physical gameplay remains unverified.

## Session input and camera precision

The following runs used [gameplay input](gameplay-input.md) with the timed input switches off. The Outer Wilds gamepad profile selected trigger confirmation, both sticks and right A. Outer Wilds used the flush preset, 0.75 scale, LoadManagerFadeCanvas and prefer-owned. Each run used a fresh process. The controller, injector and native bridge were packaged together for each build. Results across different ZIPs do not form a single lifecycle gate.

### Earlier observations

* `ow-play24` used archive SHA-256 `db0445b948c02de3c19b920af2955b8daabb90afb1e75fae05e7d4b489431bb0`. Launch initially returned zero pairs, then focus and renderer probes confirmed 103 and 227. All seven poses passed. The A press 305.59 seconds after the first recorded active input observation opened roasting mode (7780 to 7843). The first gamepad returned neutral before removal. Rendering resumed from 8234 to 8315 pairs, but the replacement reported `public_device_creation_failed` and cleaned up. Further stick input had no effect. The underlying failing operation was not logged. All 23 pairs matched the submitted textures and reported camera restoration.
* `ow-play25` used archive SHA-256 `7819810084db7ca2fa718c087d0dc716ceb08205ad562e774950d487873b0e2b`. The new `--wait-for-render true` returned at 22 submitted pairs. Disable during roasting and re-enable advanced from 3184 to 3255 pairs. The new pad moved the marshmallow at 3431 and again at 7700, more than five minutes after the title capture at 873. The original and replacement devices both reported neutral release. All 28 pairs matched the submitted textures and reported camera restoration. The two seven-pose sweeps failed the eye transform assertion. The maximum world-axis residual was about 80 micrometers against a 20 micrometer threshold. The archive differs from play24 in controller code and bridge timestamp bytes. The managed plugin hashes matched.

### Corrected eye placement

`UGEVR-play26.zip` has SHA-256 `a258a9fc7b5cd7409418ad074574f4df0857cafe86d5af369de6dfa320427aa8`. It adds opt-in `RefineEyePosition` and records the stage of a failed public gamepad add through cleanup. The development archive passed 51 distribution hashes and 93 controller checks. The managed suite passed 2,898 checks.

In `ow-play26`, launch waited for rendering and returned at 27 pairs. The gamepad was active by 00:12:45.476 UTC on 17 December. Disable began at 00:18:06.190 UTC after 320.71 seconds in the same controller window. Re-enabling advanced from 7542 to 7594 pairs. Following three new neutral samples, the stick moved the marshmallow from the right side (7599) to the left (7786). This is a successful late recovery. It does not explain the earlier creation failure.

With `RefineEyePosition = true`, the two pre-disable tracking sweeps and one post-recovery sweep passed the unchanged verifier. Maximum component errors were 12.52, 12.70 and 11.78 micrometers respectively. All 35 captures were focused and reported camera restoration. Both submitted textures matched each eye capture. The comparison across separate game processes does not control the planet's transform at every sample.

```powershell
python diagnostics/verify_captures.py ow-play26-track ow-play26-repeat ow-play26-resumed --render-scale 0.75 --require-application-focus --check-stereo-submission --check-depth-slice --check-early-pose --output evidence/ow-play26/combined.json
```

### Firewatch with play26

The same ZIP returned at 60 pairs with the FOV preset and 1.25 scale. The declared Rewired profile waited for ActualCamera after Continue. With one resume enabled, disable and re-enable advanced from 5889 to 6034 pairs. The trigger picked up the backpack (6044 to 6219). All seven garage tracking cases passed without eye position refinement.

At 00:25:08.865 UTC on 17 December, 305.65 seconds after observing active input, a 520 ms trigger press loaded the bag. The truck prompt (16494), bag in the truck (16625) and story screen (16982) show the transition. The profile stayed active on Intro Text Camera and reported owned resources removed on shutdown. All 25 captured pairs were focused, reported camera restoration and matched both submitted textures pixel for pixel after vertical inversion.

The panel disparity check measured 25 pixels horizontally at frames 5532, 6044 and 10569 in Firewatch (25.04 predicted). Outer Wilds measured 15 pixels at the roasting prompt (2874) and in roasting mode (3048, 7599 and 7786), against 15.024 predicted. Vertical offset was zero in all seven regions. This checks placement of the selected prompts. Readability and comfort still need headset testing.

### Reproducing play26

Use the [gameplay input examples](gameplay-input.md) with both simulated hands, three neutral reads and the following overrides in the game copy. The launch command used `--wait-for-render true`, D3D11 and a 1280 by 720 window.

| Setting | Firewatch | Outer Wilds |
| --- | --- | --- |
| Render preset | `slice-copy-tilt-fov-v1` | `slice-flush-tilt-v1` |
| Render scale | 1.25 | 0.75 |
| Input | `ResumeRewiredPairOnce = true` | `ResumeDualGamepadOnce = true` and `CurrentGamepadConflictPolicy = prefer-owned` |
| Rendering | `RefineEyePosition = false` | `RefineEyePosition = true` |
| UI | Empty FullViewCanvasName | `FullViewCanvasName = LoadManagerFadeCanvas` |

Both copies left EyeBodyFilter empty and EyeNearClipLimitMeters at zero. Firewatch used existing menu controls for Continue. The simulated controller mapping and prefer-owned device policy need separate evaluation with physical hardware.

### Six play26 launches

The local report `evidence/play26-lifecycle.json` from `diagnostics/verify_simulated_launches.py` verified distinct launches, compositor focus and renderer probes, acknowledged disable and resume, and restoration records for all 26 payload files against the ZIP above. The three replaced files per copy also matched their baseline hashes after each stop.

| Session | Unity | Process | Pairs at disable | Pairs after resume |
| --- | --- | ---: | ---: | ---: |
| fw-play26 | 2017.4.40f1 | 41880 | 5889 | 6034 |
| fw-play26b | 2017.4.40f1 | 39340 | 574 | 995 |
| fw-play26c | 2017.4.40f1 | 39580 | 598 | 1026 |
| ow-play26 | 2019.4.39f1 | 47064 | 7542 | 7594 |
| ow-play26b | 2019.4.39f1 | 40088 | 273 | 441 |
| ow-play26c | 2019.4.39f1 | 40792 | 297 | 466 |

Only the first process per title exercised gameplay. The b and c runs checked startup and recovery. All used the isolated simulator. [Issue 30](https://github.com/JakeGreen2145/UGEVR/issues/30) still requires physical Steam Frame evidence.

After both games stopped, the simulated headset had no focused game. SteamVR hit its quit watchdog after 10.25 seconds. The server exited and the remaining isolated monitor was closed. A final process check found no running test game or SteamVR process.

## Same-archive gameplay and stereo panel checks

The body22 archive described [below](#optional-first-person-body-filtering) passed the six-session lifecycle and payload audit in `evidence/body22-lifecycle.json`. Firewatch used Unity 2017.4.40f1 with the FOV preset at 1.25 scale. Outer Wilds used Unity 2019.4.39f1 with the flush preset at 0.75 scale and LoadManagerFadeCanvas. The body filter was enabled only for Firewatch. The first launch in each game exercised gameplay, the other launches tested the session lifecycle.

| Local session | Submitted pairs disabled to resumed | Result |
| --- | --- | --- |
| fw-body22 | 5991 to 6185 | Passed |
| fw-body22b | 651 to 1138 | Passed |
| fw-body22c | 662 to 1145 | Passed |
| ow-body22 | 4453 to 4534 | Passed |
| ow-body22b | 300 to 494 | Rejected by the audit. The acknowledged disable still reported waiting_for_injector. |
| ow-body22c | 303 to 465 | Passed |
| ow-body22d | 258 to 415 | Additional launch passed |

All seven stopped and restored the replaced files by hash. The original rejected record remains available. The [controller](session-controller.md) subsequently gained a bounded wait for supervisor state. That change was tested separately and is absent from this ZIP. The isolated server again hit its quit watchdog.

In ow-body22 the trigger started New Expedition (1623 to 2035). Walking reached the lift prompt (3275) and returned to Talk to Slate (4285). After disable and re-enable, a fresh A press opened dialogue (4728). All seven tracking cases passed with Unity focus at 4869?4994. The left stick moved the selection from the first to the second reply (5432 to 5639), A advanced it (5832), and the prompt returned (6311). Reopening and moving up wrapped to the last choice (6434 to 6616). The game displayed that reply at 6846. The replacement gamepad reached its original 300-second deadline after 26 queued events and 2,953 applied samples. It reported neutral and successful removal. All 40 focused pairs matched both submitted RGB textures and reported camera restoration, including loading and fade frames.

### Measured stereo offsets

Use the left-eye pixel rectangle containing a known label. The verifier searches in both horizontal directions and up to three pixels vertically using edge correlation. It accepts a unique match within one pixel horizontally and requires zero vertical offset. For parallel symmetric 90? projections, the predicted offset in pixels equals half the eye width times the full 64 mm separation divided by panel distance in meters. The diagnostic assumes the marked region contains panel content. It does not identify text or establish headset presentation, comfort, or whole-scene depth.

The two-meter Outer Wilds dialogue and response regions measured 15 pixels against 15.024 predicted. The earlier Firewatch backpack label measured 25 against 25.04. All had zero vertical offset. The Firewatch label comparison uses the older recover20 archive.

```powershell
python diagnostics/verify_simulated_launches.py dist/UGEVR-body22.zip evidence/fw-body22 evidence/fw-body22b evidence/fw-body22c evidence/ow-body22 evidence/ow-body22c evidence/ow-body22d
python diagnostics/verify_panel_disparity.py evidence/ow-body22/UnityVR-evidence 5432 5639 6434 6616 --region 195 595 285 88
python diagnostics/verify_panel_disparity.py evidence/ow-body22/UnityVR-evidence 5432 5639 6434 6616 --region 195 542 500 50
python diagnostics/verify_panel_disparity.py evidence/fw-recover20/UnityVR-evidence 14859 --region 690 810 230 90
```

## Controller recovery in Firewatch

Local run `fw-recover20` used `UGEVR-recover20.zip` (SHA-256 `b941f43dec97eb58e0334b819aed0bdb91526885400abf0decbf205cf440bc41`), the five-channel declared-trigger profile, 300 seconds, `ActualCamera`, [one opt-in recovery](rewired-input-diagnostic.md#optional-recovery-after-an-explicit-disable) and `slice-copy-tilt-fov-v1` at 1.25 scale.

After Continue, 239 OpenVR observations retained scene focus and process identity. Right stick Y stayed at −0.5 across the disable and enable acknowledgements. It returned to neutral before the camera gate settled. The first controller was removed after 613 public feeds. Fresh admission reached three neutral reads. The managed tests cover input held through admission itself.

Fresh stick input aimed at the backpack (14859). The trigger removed it (15252), the elevator opened (15530) and the left stick moved the player past the panel (15840) into the garage (16282). A second disable removed the replacement after 6,476 public feeds. Rendering resumed without another input activation. The seven tracking cases passed at frames 16989–17297. All 24 captured pairs reported camera restoration and matched the vertically flipped submitted RGB textures for both eyes. These checks cannot establish physical comfort or headset presentation.

The same ZIP passed 76 public CLI checks and the distribution audit. The six-session audit in `evidence/recover20-lifecycle.json` matched 26 payload files across three launches per game. Each launch resumed submission and restored the three replaced files by hash. All three Outer Wilds runs readmitted and then removed the virtual gamepad. Only the first Firewatch run in this set exercised gameplay. The other five were lifecycle checks.

## Controller recovery in Outer Wilds

The archive `UGEVR-resume19.zip` has SHA-256 `ec86839ea5a0b45f8bb5ce9698c73cfa2ab4bb348c0bf6984c31360fbbce6e93`. Local session `ow-resume19` used the trigger-confirm profile, a 300-second limit, prefer-owned policy, [one opt-in recovery](openvr-gamepad-diagnostic.md#optional-recovery-after-an-explicit-disable), the flush preset at 0.75 scale and the dedicated fade canvas.

The trigger selected New Expedition. At Wake Up, a 240-sample controller recording showed right stick X at 0.65 before, during and after the disable and enable acknowledgements. The old device reported neutral before removal. The next admission logged `pair_not_neutral` with no device creation. Three neutral readings admitted a new gamepad with zero queued inputs. Rendering resumed from 2746 to 2808 pairs.

The Wake Up prompt remained at frame 2812. A fresh A press woke the player at 3215 and right stick Y moved the view toward the campfire at 3285. A second disable released the device after four queued events and 531 applied-state samples. Rendering resumed from 3651 to 3734 pairs without another gamepad. All seven tracking cases at frames 3901–4029 passed. All 15 captured pairs matched both submitted textures and reported camera restoration.

The recovery audit additionally reads the matching `enabled.txt` receipt and a UTC timestamp in `enable-end.txt` recorded after the enable call. It covers the simulated source and device log. The gameplay observations above come from separate eye captures. Physical hardware remains unverified.

```powershell
python diagnostics/verify_held_release.py --resume evidence/ow-resume19
python diagnostics/verify_simulated_launches.py dist/UGEVR-resume19.zip evidence/fw-resume19 evidence/fw-resume19b evidence/fw-resume19c evidence/ow-resume19 evidence/ow-resume19b evidence/ow-resume19c
```

All six launches passed focus and renderer probes, disable and resume, exit and deployment restoration checks. Firewatch passed the seven simulated tracking cases at startup. Its Rewired path does not participate in this input recovery experiment. Both reference builds compiled. The archive passed 76 CLI checks and 51 file hashes.

## Held controller release in Outer Wilds

The development archive `UGEVR-release18.zip` has SHA-256 `68f2f4dbaa0a186357a3a4edb2fa6ad985d035393664d3f580252643aad080cb`. The earlier dual-hand profile queued neutral input and removed the device immediately on explicit disable. It could not observe the processed state. The single and dual gamepad paths now let Unity process the queued release before checking the owned device on a later Update. The normal drain has a two-second deadline. Terminal teardown can still remove immediately. A completed diagnostic window stays closed on re-enable.

Outer Wilds used the flush preset at 0.75 scale with the dedicated fade canvas and the 300-second dual-hand trigger-confirm profile. In `ow-release18`, the trigger selected New Expedition, A woke the player and the sticks turned the camera. Six pairs spanning menu, loading, wake, gameplay and resume matched both submitted textures. The device reported neutral before removal. Isolated point samples missed the held stick, so two more launches recorded 15-second controller windows.

| Session | Source throughout disable | Processed samples before release | Cleanup |
| --- | --- | --- | --- |
| ow-release18b | Right X 0.65, six samples during the command | 41 | Neutral observed, device and layout removed once |
| ow-release18c | Left Y 0.8 and right X 0.65, four samples during the command | 35 | Neutral observed, device and layout removed once |

Both windows recorded 240 samples and returned to neutral. Each test queued one non-neutral state before disabling. The first release log showed zero removals. The next showed neutral state and one removal. Rendering resumed in both runs. These checks establish source and owned-device state. Game consumption of the final release and physical hardware behavior remain unverified.

To repeat the audit with Python 3.11+ and PyYAML, keep the controller's `disabled.txt`, the game's BepInEx log as `game.log`, and the continuous VRProbe controller window as `hold.jsonl`. Record ISO 8601 UTC times immediately before and after the disable CLI call in `disable-start.txt` and `disable-end.txt`. Use a single constant stick input during the command with neutral endpoints.

```powershell
python diagnostics/verify_held_release.py evidence/ow-release18b evidence/ow-release18c
python diagnostics/verify_simulated_launches.py dist/UGEVR-release18.zip evidence/fw-release18 evidence/fw-release18b evidence/fw-release18c evidence/ow-release18 evidence/ow-release18b evidence/ow-release18c
```

The same ZIP passed three fresh starts in each game, including renderer ownership, disable, resume, exit and restoration. The Firewatch checks covered startup and seven poses at frames 722–1352 with stereo submission, depth slice, early pose and restoration verified. This run did not repeat the Firewatch gameplay route. Both reference builds compiled, 2825 managed checks passed, and the extracted distribution passed 76 CLI checks and 51 file hashes.

## Optional first-person body filtering

The Firewatch elevator test used the original 0.30 m near plane, the FOV preset at 1.25 scale and this BepInEx setting.

```ini
[Rendering]
EyeBodyFilter = ActualCamera/henry/body/henryArmLeftRing1/HenryWeddingRing 1
```

An empty value disables filtering by default. Supply exact camera, immediate parent and skinned renderer names separated by slashes. An optional fourth and fifth name select one accessory by immediate parent and mesh name under the body's parent. Initial selection requires one active matching body whose bounds are within one meter of the camera and, if specified, one matching accessory. A missing or ambiguous selection skips filtering. The filter caches the selected objects, rechecks eligibility each pair and throttles searches after a miss. It temporarily selects ShadowsOnly for the pair and reads back the restored modes. This hides the entire mesh including hands and sleeves. Nested renders can see the override. Other accessories and held items may float. Desktop pixels and other scenes still need inspection.

Local comparisons at 0.25 m backward lean used the same elevator checkpoint. Frame 4978 in fw-bounds17 showed cut sleeves. Frame 4073 in fw-body21 hid the body but left the ring floating. Frame 3878 in fw-body22 removed both artifacts. Looking down 55 degrees at 3908 showed the elevator floor. The original body remains visible with the setting disabled.

The fw-body22 ZIP was `UGEVR-body22.zip`, SHA-256 `cc259595d19eab712ece07f0a97b2eba25429bae165ccf92bc75fd05b2e5c2a3`. All 18 pairs matched submitted RGB textures and reported camera and renderer restoration. The first sweep lost focus at 2493. The repeat passed all seven cases at 4674?4959 with confirmed Unity focus. Run the following from the repository root against retained local evidence.

```powershell
python diagnostics/verify_captures.py fw-body22-repeat --require-application-focus --render-scale 1.25 --check-stereo-submission --check-depth-slice --check-early-pose --output evidence/fw-body22/focused.json
```

The optional focus check rejects the original fw-body22-track sweep. Focus alone does not establish gameplay. Rewired input was disabled for this comparison. Disable and re-enable advanced from 5991 to 6185 pairs. Stop restored all three replaced files by hash. The distribution audit and 76 CLI checks passed. SteamVR again hit the shutdown watchdog. Outer Wilds subsequently ran this archive with the filter disabled.

## Firewatch near clipping

The elevator diagnostic compared two experimental builds using the FOV preset at 1.25 scale. Both had identical anchor position, rotation and head translation in the affected frames. The tracking script's `z` case sends OpenVR +0.25 m, which becomes Unity −0.25 m, a **backward** lean. The earlier report had the direction reversed.

| Capture | Observed result |
| --- | --- |
| fw-bounds17, 4978 | The original 0.30 m near plane cut through both sleeves. The renderer inventory found one nearby skinned renderer named body under henry on Default. The elevator, walls and ring also used Default. The bounding boxes alone cannot attribute individual pixels. |
| fw-near17, 4558 | An optional 0.04 m limit kept the sleeves continuous but exposed the character's open collar. Looking down at 5947 showed the opening clearly. The opposite translation at 5909 showed the elevator without the cut sleeves. |

All 12 gameplay pairs with the override and six control pairs matched their submitted eye textures. The CPU eye projections showed the expected near planes, and the desktop camera read back 0.30 m after every pair. The seven standard poses also passed early pose, depth slice and camera restoration checks. Both sessions resumed after disable, stopped and restored all three replaced files by hash. The simulator shutdown watchdog still fired. These two builds were tested only in Firewatch. The setting remains off by default and does not resolve the underlying character geometry.

```powershell
python diagnostics/verify_captures.py fw-near17-track --render-scale 1.25 --check-stereo-submission --check-depth-slice --check-early-pose --check-near-planes .04 .30 --output evidence/fw-near17/verified-clip.json
```

## Full-view fade in Outer Wilds

The follow-up archive `UGEVR-fade16.zip` has SHA-256 `7f921105fb6840eeed75704b1ef073d3108c2209f1854d15387f917bbd42bcee`. The [full-view setting](session-controller.md#experimental-rendering-presets) is opt-in. Both builds used the flush preset at 0.75 scale, 1280 × 720 desktop, 939 × 939 eyes and the isolated simulator. The trigger selected New Expedition.

| Local run | Loading observations |
| --- | --- |
| ow-room16, eyelight control | At frame 2239 the UI changed pixels only within x=54–899 on the left and 39–884 on the right, y=232–706 on both. The upper title and lower background remained visible. Both eyes peaked at 253/255. |
| ow-fade16, full-view fade | At frame 2179 the fade root scale increased from 0.000234375 to 0.0004675926. TitleCanvas stayed at 0.000234375. At frames 2109, 2179, 2253 and 2327 both final eyes peaked at 2/255 while the corresponding pre-UI scenes contained the title. All eight images matched native submissions after vertical inversion. |

The Wake Up prompt appeared at 2469. Simulated A reached the sky view at 2706. All seven tracking cases passed in gameplay at 2914–3050. The two additional startup runs took about 47 and 48 seconds from stop request to final receipt. Both exited with code 0 and restored the three replaced files by hash. The gameplay run took about three seconds to stop.

The same ZIP passed three launches per game, 2810 managed checks, 76 CLI checks and 51 packaged file hashes. Firewatch used the FOV preset at 1.25 scale with the new setting empty. Its seven startup tracking captures at 774–1427 passed the stereo submission, depth slice, early pose and restoration checks. The previous Firewatch gameplay findings below refer to the earlier eyelight archive. The fade16 launch audit can be repeated with local receipts and PyYAML.

```powershell
python diagnostics/verify_simulated_launches.py dist/UGEVR-fade16.zip evidence/fw-fade16 evidence/fw-fade16b evidence/fw-fade16c evidence/ow-fade16 evidence/ow-fade16b evidence/ow-fade16c
```

## Isolated play area and shutdown

`Use-IsolatedTestHeadset.ps1` copies a [two-metre square play area](../diagnostics/test-hmd-driver/chaperone_info.vrchap) into the new temporary configuration. Universe 42 matches the simulated driver. The standing origin is unchanged. Keep this calibration confined to the simulator.

With the play area, SteamVR logged `Found universe 42`, reached Ready and left scene focus free before launch. In local run `fw-room15` the eyelight build of the injector acquired focus and renderer ownership in Firewatch (PID 25312) at 467 and 945 submitted pairs. All seven poses at frames 1941–2557 passed early pose, depth slice, camera restoration and both texture checks at scale 1.25. Rendering resumed from 3389 to 3874 pairs. The game exited and all three replaced files matched their original hashes. This startup test does not establish whether desktop focus stays stable during gameplay.

The isolated server still timed out 11.66 seconds into shutdown after that run. Two independent controls also timed out on this PC.

- A standalone OpenVR scene using the simulated driver with monitor startup disabled hit the watchdog during automatic server shutdown.
- SteamVR's built-in null driver with the custom driver disabled, Room Setup active and no injector running hit the same quit-all watchdog after 10.50 seconds.

These controls reproduce the failure without the game plugin. The cause inside SteamVR remains unknown. Wait for server exit before closing any leftover test monitor. Confirm the simulator has stopped before starting a physical session.

## Simulated hands

Use the [README](../README.md) build and launch procedure in a dedicated PowerShell session. Replace the headset setup command with `./scripts/Use-IsolatedTestHeadset.ps1 -SimulateHands` before launching SteamVR. This enables two stationary controllers with local legacy bindings, suppresses dashboard startup and sets the controller idle timeout to one hour in the temporary configuration. The default five-minute timeout previously dropped controller roles. Keep real devices disconnected. Use disposable games and test profiles because gameplay can change saves.

Enable capture and the chosen input diagnostic explicitly before a controller-managed launch in that shell. Set `$session` to its session directory. Wait for active input and check the current prompt before sending a pulse. Each command replaces both hands for at most two seconds. Focus is checked at the start and can change during the pulse.

```powershell
# Example for the Outer Wilds New Expedition prompt
./scripts/Send-SimulatedHands.ps1 -SessionDirectory $session -Trigger 1 -Milliseconds 1200
# Once Wake Up is visible
./scripts/Send-SimulatedHands.ps1 -SessionDirectory $session -A -Milliseconds 1000
```

Use [VRProbe](../diagnostics/VRProbe) with `--controller-window`, the expected scene PID and process start ticks around each command. A single fresh probe sometimes reported neutral during a pulse. Compare the recording with before and after images. Source samples alone cannot establish game response. See [driver integration](../diagnostics/test-hmd-driver/integration.txt) for the other controls.

### Firewatch lighting and truck transition

Use `--render-preset slice-copy-tilt-fov-v1 --render-scale 1.25` with `UGEVR-eyelight.zip` (SHA-256 `1bc4e1a1c5108ad97189c6ee57440803c6a9aa807106c44717bc61121ac5e60e`). This is an explicit [experimental preset](session-controller.md#experimental-rendering-presets). The simulator requested 90° vertical FOV and 1565-square eyes after scaling. Each capture showed the original desktop FOV after restoration, 32° on menu and narrative cameras and 55° on ActualCamera. The archive passed 76 CLI checks and 51 file hashes. Both Unity reference builds compiled and 2808 managed checks passed.

The old lighting boundary was present in both scene eyes before UI. In local `fw-preui1` frame 8701 the UI pass changed 4805 left and 4804 right pixels near the prompt. In `fw-opaque1` frame 2687 the left eye already showed the circle at BeforeImageEffectsOpaque. Heavy capture coincided with source expiry in both runs. The local comparison build in `fw-scenetrial` kept the headset projection matrix fixed. The boundary appeared with DeferredLighting at 55° (2914), disappeared at 100° (3560), persisted with Forward at 55° (4048), and returned with the original settings (4770). The comparison code is excluded from the final build. The exact shader responsible remains unknown.

Earlier candidates stopped during pickup or loading the truck on a guarded camera readback. The [post-write check](camera-local-restoration-experiment.md) now checks parent/local products with explicit binary32 rounding. These runs used disposable game copies, desktop Continue and isolated SteamVR. Each acquired focus and renderer ownership twice, resumed after disable and yaw recenter and restored three deployment files by hash.

| Local session | Final archive observations |
| --- | --- |
| fw-fov5, PID 42160 | With 300-second declared dual-stick input gated on ActualCamera, simulated aim and trigger picked up the backpack (prompt 2645), walking reached the garage (3871), and loading the truck switched to Intro Text Camera (9213). The controller logged 8895 updates and removed its resources on disable. All eight pairs matched native submissions. Submission resumed from 10595 to 10919 pairs. |
| fw-fov6, PID 41032 | The seven poses at 3262–3497 passed restoration, projection, early pose, depth slice and stereo submission checks. All nine captured pairs including title and gameplay matched native submissions. Backward translation exposes clipped body geometry. |
| fw-fov7, PID 40120 | With controller input off, both diagnostic stages were sampled. The title, pause and resumed captures at 961, 3158 and 4491 matched both native submissions. Desktop Escape resumed the game. The crosshair changed 60 pixels per eye in the resumed scene. No circular boundary was visible in the opaque sample or final eyes. |

### Outer Wilds campfire interaction

The same archive ran on Unity 2019.4.39f1 with `--render-preset slice-flush-tilt-v1 --render-scale 0.75` (939 × 939 per eye, no FOV override). The first two runs tested startup and cleanup. The third used the 300-second `outer-1.4.1-dual-hand-a-west-trigger-south-sticks-v1` input profile.

| Local session | Focus and renderer probes at submitted pairs | Disabled → resumed pairs |
| --- | --- | --- |
| ow-light1, PID 38352 | 98, 184 | 232 → 362 |
| ow-light2, PID 38100 | 99, 218 | 260 → 362 |
| ow-light3, PID 25220 | 121, 255 | 5983 → 6093 |

In ow-light3 the trigger selected New Expedition. A black rectangle briefly covered part of the title at frame 2138. The Wake Up prompt appeared at 2447. A woke the player, then stick input tilted the view toward the campfire and moved the player toward the ramp. All seven poses at 3697–3815 passed. Turning and moving back brought up Roast Marshmallow (4810). A entered roasting mode (5175) and stick input moved the marshmallow (5540). All 19 pairs matched the submitted RGB textures after vertical inversion and reported camera restoration.

The nine controller recordings contained 2159 samples with neutral endpoints. The game reported 4008 applied samples and removed the device and layout on disable. Its final neutral input remains unconfirmed (`neutralObserved=False`).

### Rechecking the six launches

With PyYAML and the local evidence folders, run the following from the repository root.

```powershell
python diagnostics/verify_simulated_launches.py dist/UGEVR-eyelight.zip evidence/fw-fov5 evidence/fw-fov6 evidence/fw-fov7 evidence/ow-light1 evidence/ow-light2 evidence/ow-light3
```

The verifier checks the 26 ZIP payload hashes against deployment receipts, distinct starts, runtime settings, simulator focus and renderer ownership, disable and resume, process exit and recorded restoration. It does not inspect the current game installation, prove yaw recentering or compare images. The isolated SteamVR server hit its shutdown watchdog after game cleanup. The remaining monitor was closed after server exit. Physical stereo, controls and comfort remain unverified.

### Comparing scene and UI pixels

In a controller session with isolated after-effects UI, enable `Diagnostics.CaptureImages` and `Diagnostics.CaptureBeforeUi` before launch. This allocates two additional color textures. Queue a normal capture request before the pair. When both isolated passes run, the injector copies both scene eyes before compositing and writes `before-ui-0-FRAME.png` and `before-ui-1-FRAME.png`. The optional `Diagnostics.CaptureOpaqueLeft` adds a left camera command buffer for the requested render and writes `opaque-0-FRAME.png`. A magenta sample means the event did not replace the clear color. This sample may affect rendering and uses a blit, so compare it visually only. Extra readbacks and PNG encoding can interrupt input. Prefer a separate session without controller diagnostics.

Run `python diagnostics/compare_ui_pass.py SESSION/UnityVR-evidence FRAME` after the native dumps arrive. The script checks both final eyes against their submitted textures and reports RGB changes with top-left origin and exclusive right/bottom bounds. These bounds describe changed pixels, not draw attribution. Keep images local.

### Camera admission follow-up

`UGEVR-settle.zip` SHA-256 `42e11af894d736b26ef87cf68d2600f54f832bb0e3af14d67a0dd54b48d5ae23` uses [stable camera admission](rewired-input-diagnostic.md) for the opt-in Firewatch controller. The package passed 76 public CLI checks and 51 file hashes. The managed suite passed 2793 checks, including a monotonic callback past the source deadline. Earlier logs do not distinguish expiry from a clock error.

Firewatch used `slice-copy-tilt-v1` at 1.25, the declared dual-stick profile and `RewiredStartCamera = ActualCamera`. A desktop click selected Continue each time. Frames 2527, 2025 and 1784 respectively were discarded for skew before admission. All three sessions logged stable submissions before opening input, acquired focus and renderer ownership, resumed stereo after disable and yaw recenter and restored three deployment files by hash. None reproduced the earlier expiry. No skip occurred while the controller was active.

| Local evidence | Result |
| --- | --- |
| fw-settle1, PID 43972 | The right stick aimed at the backpack at frame 3300. The game paused on desktop focus loss and the adapter removed its resources after 1012 updates. SteamVR still reported the game as scene owner on the next probe. |
| fw-settle2, PID 44888 | The backpack was gone at frame 3086 after the trigger pulse. Both sticks moved the player into the garage at frame 3828. A dark circular region remained visible. Input stayed active until manual disable after 2219 updates. |
| fw-settle3, PID 26256 | Desktop focus loss ended input after 546 updates. The pause menu was visible on reset. All seven pose and both-eye submission checks passed at frames 2919–3176. This verifies tracking while paused. |

Outer Wilds used the same package with `slice-flush-tilt-v1` at 0.75 and the dual-hand A/trigger/sticks profile. All three launches acquired scene focus and renderer ownership, disabled and resumed with yaw recenter, and restored three baseline files by hash. Local sessions `ow-settle1` and `ow-settle2` (PIDs 43480 and 43108) exercised startup and session controls. The third, `ow-settle3` (PID 32116), also exercised gameplay.

The trigger started New Expedition. A cleared Wake Up. Right Y lowered the view from the sky to the campfire and left Y moved toward the ramp. All seven poses passed restoration, projection, early pose, depth slice and stereo submission checks at frames 3683–3791. After reset, two left-stick pulses took the player up the ramp and onto the platform, then right Y looked down at the controls. The seven probe recordings contained 1631 observed samples and each began and ended neutral. The adapter logged 3147 applied samples and removed its device and layout on disable. It did not confirm final neutral input in the game. Stereo submission resumed from 5107 to 5209 pairs.

The isolated SteamVR server again reached its shutdown watchdog after both games exited. The orphan monitor was closed after server exit. No physical headset was connected. See the local reports `evidence/fw-settle3/verified.json` and `evidence/ow-settle3/verified.json`.

### Panel retry follow-up in Firewatch

`UGEVR-panelretry.zip` SHA-256 `58165da7721c115e0cb6f5f7965857b12a14832021e090e28b15eafa183ca29a` adds [bounded input continuity during discarded UI pairs](native-frame-contract.md#discarded-ui-pairs-and-controller-input). Earlier runs in local `fw-final` and `fw-pair2` reported `session_disabled` immediately after an active controller encountered panel skew. Managed checks now exercise a release during retry, subsequent submission with the same controller and loss of eligibility. The live runs below encountered skew before admission or did not encounter it. Continuity across a live skip with an active controller still needs verification.

All three launches acquired focus and renderer ownership, resumed after disable and yaw recenter, and restored the deployment by hash. The isolated SteamVR server hit its shutdown watchdog again. Outer Wilds was compile checked only for this revision.

| Local session | Observations |
| --- | --- |
| fw-panelretry, PID 14112 | With no start camera gate, the controller ended during startup with `session_disabled` after 12 feeds. No skew was logged. |
| fw-panelretry2, PID 27372 | With the ActualCamera gate, frame 2833 was discarded before admission. Simulated aim, pickup and walking reached the garage at frame 5119. Input remained active through 4409 feeds before manual disable. Three image requests left room for five pose captures. |
| fw-panelretry3, PID 42360 | Frame 2682 was discarded before admission. Input ended after 31 feeds with `source_expired_or_clock_invalid` and removed the owned resources. All seven tracking and stereo submission checks independently passed at frames 3104–3445 in `evidence/fw-panelretry3/verified.json`. |

When camera restoration pose details are enabled, reserve seven of the eight capture slots for the tracking script. The script now checks existing pose files before changing the simulated pose. Failed writes can still consume slots without leaving a file.

### Dual sticks and camera restoration

`UGEVR-composed.zip` SHA-256 `8fc57bb5f1961fde7fab89e0616a0563dff5d4d4fc4aeb9097f31e4a807373b3` used one Unity 2017 build for both games. The preceding dual-stick build stopped after 2815 pairs in Firewatch during pickup. Local quaternion X and Z and world Z moved one float step on readback under a rotated parent. The [restoration guard](camera-local-restoration-experiment.md) now accounts for that case after writing. Both positions must still match exactly.

Firewatch ran with `slice-copy-tilt-v1` at 1.25 and the [declared dual-stick Rewired profile](rewired-input-diagnostic.md) starting at ActualCamera. In each launch a desktop mouse selected Continue. Simulated look, trigger and movement then carried the player out of the elevator. Local evidence directories `fw-comp1`, `fw-comp2` and `fw-comp3` correspond to PIDs 14908, 37292 and 43728. The first run reached the truck, with 1439 observed controller samples across six recordings that began and ended neutral. The second passed all seven poses and both-eye submission checks at frames 3796–4043. All three removed the owned Rewired resources on disable.

Outer Wilds used `slice-flush-tilt-v1` at 0.75 with the dual-hand A/trigger/sticks profile. The first two launches tested startup and session controls. The third also tested gameplay. Local directories `ow-comp1` through `ow-comp3` correspond to PIDs 30556, 10812 and 16616. Trigger selected New Expedition, A cleared Wake Up, the right stick lowered the view to the campfire and the left stick moved the player toward the ramp. A black rectangle appeared during the menu transition at frame 2097. Its cause is unconfirmed. All four controller recordings began and ended neutral across 959 observed samples. The adapter logged 1691 applied samples and removed its device and layout, but did not confirm final neutral input inside the game.

The reports in `fw-comp2/verified.json` and `ow-comp3/verified.json` under local `evidence/` each passed seven pose, restoration, projection, early pose, depth slice and stereo submission checks. The Outer Wilds captures spanned frames 3394–3504. Each of the six launches acquired scene focus, advanced stereo submission with the expected renderer PID, resumed after disable and yaw recenter, and restored three baseline files by hash. After the games exited, the isolated SteamVR server hit its shutdown watchdog and the orphan monitor required cleanup.

These inputs were opt-in 300-second diagnostics. Physical controller bindings, perceived stereo, UI readability, comfort and sustained gameplay still require headset testing.

### Camera readback follow-up

`UGEVR-rounding.zip` SHA-256 `56276a059a6d2e3ee68d50014cf0b8f41773e06491eff428c763ff1af4f7ff58` includes a [post-write quaternion readback check](camera-local-restoration-experiment.md). The previous package reproduced the Firewatch interruption after 3002 submitted pairs. The guarded failure record showed one float step each in local quaternion X and Z and identical world pose.

Four fresh launches of the new package used the same elevator checkpoint, desktop Continue, simulated right stick and 1600 ms right trigger. Three completed pickup without a restart. PID 40028 responded to further stick movement and showed the open doors at frame 4358. PID 29424 stopped after 2958 pairs with `saved_local_pose_not_retained`. This run lacked the detailed transform recorder, so the remaining discrepancy is unknown. PID 12636 showed the missing backpack at frame 2827. PID 14368 passed all seven tracking and both-eye submission comparisons at frames 3260 through 3528 after pickup, without re-enabling. Its final image showed the open elevator. Keep the intermittent interruption open.

Outer Wilds PID 36792 used the same archive. Trigger started New Expedition, A cleared Wake Up, right Y lowered the view and left Y moved toward the ramp. The four probe recordings contained 959 observed samples and began and ended neutral. The adapter logged 1883 applied samples and removed its device and layout. It did not confirm the final neutral state in the game. Frames 3440 through 3560 passed the seven pose and both-eye submission checks. Both games resumed after disable and yaw recenter and restored the original three files by hash. See local reports `evidence/fw-round4/verified.json` and `evidence/ow-rounding/verified.json`.

For another Firewatch reproduction, keep `CaptureCameraRestorationPoseDetails = true`, use one image request to verify the pickup prompt, then reserve the remaining seven for tracking after pressing the trigger. Inspect `guarded-camera-failure-*.yaml` on any interruption. The diagnostic writes this separately even when a frame cannot be submitted.

### Earlier packaged interaction results

Both runs used `UGEVR-admission.zip` SHA-256 `60ab8aeeaf9fd5b36abafae10a32b12a638a348e2459b36608f1a3bb224c8eb7` and 300-second diagnostic windows. The simulator runs separately from the distribution.

* Outer Wilds PID 29268 used `slice-flush-tilt-v1` at 0.75 with the [dual trigger profile](openvr-gamepad-diagnostic.md#dual-hand-source-adapter) and `prefer-owned`. New Expedition (1715) led to loading after trigger. A cleared Wake Up (2751). Right Y −0.85 for 1100 ms lowered the view from the stars to the campfire (3308). Left Y 0.8 for 900 ms moved toward the ramp (3611). The adapter counted eight queued changes and 1967 applied samples. It removed its device and layout on disable. Final gamepad neutral acknowledgement remained false.
* Firewatch PID 40700 used `slice-copy-tilt-v1` at 1.25 with the [right-hand Rewired profile](rewired-input-diagnostic.md), action readback and `RewiredStartCamera = ActualCamera`. Desktop Continue loaded the elevator. Right stick aimed at the backpack (3570). During the 1600 ms trigger pulse the camera guard stopped submission with `saved_local_pose_not_retained` after 4110 pairs. The probe observed 25 pressed samples. After explicit re-enable with yaw recenter the backpack was gone and the doors were open (4168). Rewired had removed its resources. The interaction interrupted VR and the precise pose discrepancy remains unknown. In a separate run a single skewed panel frame also ended input while rendering recovered. For diagnosis enable camera restoration pose evidence before reproducing.

Each game produced 959 observed controller samples across four windows, with neutral endpoints and confirmed probe shutdown. Both passed seven pose checks including early pose, depth slice and exact RGB comparison of both native submissions per pose. Firewatch ran those checks after recovery. Local reports are `evidence/fw-use/verified.json` and `evidence/ow-final/verified.json`. Both games resumed after disable and yaw recenter and restored the three replaced files by hash. The isolated server aborted on its quit watchdog after ten seconds. The leftover monitor was closed after server exit. No game or VR processes remained.

These results do not establish continuous physical gameplay, actual controller layouts, headset presentation, comfort or streaming performance. The six launch checks below used a different package.

## Three fresh launches per game with process-scoped settings

`UGEVR-preset.zip` SHA-256 `db3465517a0854f14e6fe5a3129575a326f04cf6432ec38a02a474b1d670de69` used the same Firewatch-reference binaries and [explicit preset arguments](session-controller.md#experimental-rendering-presets) across six controller deployments on disposable copies. Both Windows x64 Mono players used D3D11 and the isolated OpenVR test HMD. All six processes acknowledged the requested preset and scale. Two probes per launch confirmed valid tracking and matching game, focus and last renderer PIDs while submitted pairs advanced.

| Game | Unity | Fresh process IDs | Third launch gameplay sample | Per-eye size |
| --- | --- | --- | --- | --- |
| Outer Wilds | 2019.4.39f1 | 41148, 42496, 37220 | 330 pairs in 12.018 s (27.46/s) | 939 × 939 |
| Firewatch | 2017.4.40f1 | 19996, 32348, 11896 | 628 pairs in 12.012 s (52.28/s) | 1565 × 1565 |

The first two launches per game checked startup without capture diagnostics. On the third, Outer Wilds used two explicit diagnostic E requests for New Expedition and Wake Up. Firewatch used desktop Continue on the elevator save. It skipped skewed frame 2287 and continued without intervention. Escape opened the pause menu visible in capture 4138 and restored four UI roots on resume. The third launches passed all 14 pose checks with same-frame pose use and exact RGB agreement on 28 submitted eye textures. Rates are short submission counter samples taken before requesting images.

All six acknowledged disable and yaw recenter, resumed submission and exited with code zero. All 26 deployment entries per receipt matched the package and original file state after restoration. Allow time for cleanup when stopping early during Outer Wilds startup. The first two stop requests took about 46 and 47 seconds to return, versus 3.5 seconds after gameplay. No forced game termination was used.

Local evidence includes `evidence/preset-launches.json` with executable hashes and probe timestamps, plus `verified.json` under `evidence/ow-preset3` and `evidence/fw-preset3`. The archive passed 76 CLI checks and 51 hash checks. These results leave the physical Steam Frame gameplay gate open.

The isolated server again hit its quit watchdog after both games exited. The remaining monitor was stopped and no game or VR processes remained. The pose file returned to neutral and both disposable copies were removed.

## Early pose scheduling and stereo readback

The development package `UGEVR-retry.zip` has SHA-256 `b61b2ab174802bea01b8862ce4226bc0ad120f0eb5ec0091d8b3d2dd51df2e3f`. These runs use the second depth slice settings below with `Rendering.EarlyPose = true`. The option remains off by default. Use the repository verifier with `--check-early-pose --check-depth-slice --check-stereo-submission` and the game's render scale. For new captures add `-RequireStereoDumps` to the tracking script to wait for the right mirror to close.

Firewatch previously disabled rendering when Continue switched from LoadingCamera to ActualCamera. The first stereo run required a controller re-enable at 1,289 submitted pairs. The retry build reproduced the skew on frame 2012, skipped one pair and continued in generation 1. The pause menu appeared in the left eye at capture 4102 and the UI root count changed from four to six and back to four.

An earlier Outer Wilds build with early pose scheduling recorded 1,656 pairs in 60.103 seconds after Wake Up. All 13 samples showed active rendering, advancing submissions and the same game process. This longer sample used left-only readback outside the measurement window.

| Retry build scene | Scale | Pixels per eye | Pairs without capture requests | Pose checks |
| --- | --- | --- | --- | --- |
| Outer Wilds after Wake Up | 0.75 | 939 × 939 | 318 in 12.013 s (26.47/s) | 7/7 |
| Firewatch elevator | 1.25 | 1565 × 1565 | 553 in 12.024 s (45.99/s) | 7/7 |

The 14 samples all used the requested pose in the same Unity frame. Each sample passed the camera restoration, projection and depth slice checks. After row reversal all 28 native D3D11 textures matched Unity's RGB values exactly. All 28 SteamVR mirrors decoded and contained color variation. The mirrors can lag the submitted textures. This check cannot establish binocular alignment, latency or comfort on a physical headset.

Both sessions acknowledged disable and yaw recenter, resumed submission, stopped and restored all three original deployment hashes. Local reports are in `evidence/ow-retry/verified.json` and `evidence/fw-retry/verified.json`. The matching pose folders have the suffix `-poses`. The packaged controller passed 70 CLI checks and the distribution passed 51 hash checks.

The isolated server hit its quit watchdog after 12 seconds. The remaining monitor was stopped after the server exited. No game or SteamVR processes remained. Both disposable game copies were removed.

## Depth slice performance follow-up

The layer-based panel2 captures recorded 11 scene scans per pair. Median combined query and inspection time across the seven poses was 434.54 ms in Outer Wilds and 37.68 ms in Firewatch. The [depth slice](overlay-layer-isolation.md#experimental-depth-slice) avoids borrowing layers. The second build also avoids redundant layout writes and diagnostic array allocations on exact matches.

| Game and scene | Eye size | First slice build | Second slice build |
| --- | --- | --- | --- |
| Outer Wilds after Wake Up | 939 square | 143 pairs / 12.029 s (11.89/s) | 212 pairs / 12.012 s (17.65/s) |
| Firewatch elevator | 1565 square | 274 pairs / 12.032 s (22.77/s) | 445 pairs / 12.019 s (37.02/s) |

These are short controller status counter deltas with no image requests during each window. They include runtime overhead and possible status publication lag. They do not measure display refresh, latency or sustained physical performance. The comparable Outer Wilds panel2 window recorded 22 pairs / 12.012 s (1.83/s).

Both builds used the Firewatch reference assemblies. The second distribution is `UGEVR-slice2.zip`, SHA-256 `9ce5f3e642902b2794b24c9112f5ae58249279592d9f808603001bdd70079bdb`. The earlier slice hash is `5add240da12674bf148ba18e19461cc7c7a2b0793a73cd9045c5eb321ff7a37a`. To reproduce the later runs, add `UI.DepthSlice = true` and `Tracking.RetainGamePitchAndRoll = true` to the example settings. Add `UI.FlushDesktopLayoutBeforeBorrow = true` in Outer Wilds and `UI.CopyPanelOnly = true` in Firewatch. The 150000-object bound and layer 12 in the Outer Wilds test configuration are unused in this mode. The two synthetic E requests used the explicit engine input diagnostic on the disposable Outer Wilds copy. The Firewatch runs used Continue and the existing test save.

All 28 packaged pose captures across the two games and two slice builds passed `--check-depth-slice --check-left-submission` with `--render-scale 0.75` or `--render-scale 1.25` respectively. This includes both UI camera returns, zero recorded layer scans, unchanged game mask, zero restoration conflicts and zero unexpected geometry changes. The second Outer Wilds wake prompt differed from panel2 by at most 7 RGB levels across both eyes. Neither Firewatch sequence had any rows exceeding 85% pure black. The circular shading remains. Firewatch paused and resumed with six then four UI roots on the second build.

All four sessions acknowledged disable and yaw recenter, resumed submission and restored the three deployment hashes. The isolated server again hit a shutdown watchdog after a normal quit request. The orphan monitor was stopped and no VR processes remained. Physical gameplay, controller forwarding, performance and the risk of unrelated geometry in the slice remain open.

## Initial prepared-copy runs

These Windows x64 runs used separate prepared test copies with BepInEx 5.4.23.5, D3D11, SteamVR 2.19.7 and the diagnostic HMD. The desktop was 1280 by 720 and the runtime requested 1252 by 1252 per eye. The Steam Frame connection timed out. No physical gameplay time is credited to [S1](https://github.com/JakeGreen2145/UGEVR/issues/30).

Both games ran the same Firewatch-built managed DLL and native bridge. The controller launched each process in prepared mode. The runs exercised the experimental guarded local camera restoration and the after-effects overlay pass at 3.6 m width and 2 m distance, with image and camera diagnostics enabled. Tracking used one game unit per metre. Game input adapters were off.

| SHA-256 | Artifact |
| --- | --- |
| `dcbc8e618723571fce65eeb051ca1bd75cf4f353f887181cd5ed6ce7e51f4e56` | Managed injector |
| `f118d075b8d97379afd4d0f83d58c1d85bd7694d09b8088b2e029db8abe071c2` | Native bridge |
| `170aa58530cefbd07f24b1a10c95bb8cc1dde8cb36642627d1e4d976fa92d7c0` | Firewatch, Unity 2017.4.40f1 Mono |
| `622d709d1cc428f28526904219e4a9764850f012e9f859c4356f16f5ef9b0265` | Outer Wilds, Unity 2019.4.39f1 Mono |

## Findings

Firewatch selected the UI layer automatically. The captured left eye showed the tower and readable menu text. Black corners at the top and low contrast against clouds remain visible.

Outer Wilds initially rejected automatic isolation because every eligible layer had a name. A complete 3,214-object scan showed zero objects on layer 12, named UNUSED. The follow-up configuration explicitly selected that layer with occupancy guards intact. This is a local test setting, never an automatic selection rule. The next runs exposed [rotation normalization during camera restoration](camera-local-restoration-experiment.md#local-rotation-readback-in-outer-wilds). Some failed exploratory runs required a forced stop of the owned game after the graceful deadline.

With the corrected injector, the first Outer Wilds sequence captured the starfield with game pitch and roll removed. The next two launches retained game pitch and roll. An early capture then showed the publisher logo centered. These are different startup instants.

The longer launch reached the Outer Wilds v1.1.16 main menu. The left-eye reset capture showed the title, five readable options and the campfire scene. The images do not establish headset legibility or comfortable stereo.

## Checks on the corrected binaries

SteamVR focus and last renderer matched the controller-owned game PID on all six launches. Each acknowledged disable and re-enable with yaw recenter, resumed paired submissions and completed a graceful controller stop. The counts below are samples at disable and after resuming. They are cumulative within each launch.

| Game | First launch | Second launch | Third launch |
| --- | --- | --- | --- |
| Firewatch | 1119 to 1375 | 525 to 878 | 568 to 896 |
| Outer Wilds | 591 to 676 | 436 to 551 | 1719 to 1808 |

The first Firewatch launch and the first and third Outer Wilds launches each exercised X, Y, Z, yaw, pitch, roll and reset. All 21 requested poses reached the independent OpenVR probe. Both eye transforms, 64 mm separation and the recorded camera restoration predicate passed. The largest absolute eye position component error was 0.0111 mm or less. Both UI render passes reported zero restoration conflicts and zero unexpected geometry changes in those samples. A stopped-session negative control rejected the renderer mismatch and restored the pose file.

The seven probe samples per sequence had median client frame intervals of 15.70 ms, 58.28 ms and 46.39 ms respectively. Capture work and runtime overhead are included. These sparse samples cannot establish sustained performance. Menu interaction, scene changes, game actions, physical tracking, headset delivery and desktop restoration through gameplay remain open.

## Reproducing the rendering settings

For a fresh prepared test copy, choose the [Firewatch example](examples/Firewatch/dev.codex.unityvrinjector.cfg) or the [Outer Wilds example](examples/OuterWilds/dev.codex.unityvrinjector.cfg) and place the file in the game's BepInEx/config directory before launch. Merge the keys if a config already exists. The examples use the last launch settings and leave image capture off. To reproduce the recorded diagnostics, explicitly enable CaptureImages and CaptureCameraRestorationPoseDetails in the Diagnostics section and use a controller session.

The simulator used process-local OpenVR path, log and config overrides. After the final game exited, the isolated VR monitor failed to close normally and was terminated. The server logged a watchdog abort during shutdown. All owned VR processes exited. This runtime shutdown issue remains unresolved.

## Packaged follow-up with retained game tilt

The later runs used the controller's temporary deployment on disposable game copies, with `Tracking.RetainGamePitchAndRoll = true`. The games overrode the requested desktop dimensions. The fixed test HMD still requested 1252 by 1252. Use `--render-scale` on both controller launch and capture verification. The verifier compares the request, recorded size, both PNG sizes, and the horizontal, vertical and perspective rows of each camera projection against the runtime. It leaves depth conventions and visual fusion unverified.

| Package | SHA-256 |
| --- | --- |
| scale | `cf7ee6ccbc568618e83ba684a05c789b4b109bda724ce3501f27e74cce43f70f` |
| panel2 | `7e289c6065ada025224f1fe615451c45429a10926ea7446375e2fae8d6046b24` |

Both packages passed the seven poses in Firewatch's elevator scene at 1.25 (1565 square) and the Outer Wilds title sequence at 0.75 (939 square). The controller acknowledged disable, re-enable with yaw recenter, and stop. Submitted pairs advanced after re-enable. The three replaced files matched their pre-launch hashes after each stop. Final injector status warns that GPU completion cannot be acknowledged after the final callback. The stop result establishes process exit and deployment cleanup.

In Firewatch, load slot four, wait for ActualCamera, and capture before moving. The scale run also showed a change in camera position after W. Pause and resume switched between six and four UI roots. With the default UI path, each of the 14 eye images had 50 rows above the panel and 51 below with more than 85% of RGB pixels exactly black. With panel2 and `UI.CopyPanelOnly = true`, all 14 had zero such rows. The reset image retained the crosshair. A circular shading boundary remains visible. The first crop build logged three missing D3D11 texture errors. Explicit allocation in panel2 removed those errors in this run.

The crop is experimental and off by default. It needs isolated after-effects UI with matching axis-aligned projected roots, no other panel clipping, and texture copy support. It renders UI over a temporary scene copy and copies back only whole pixels inside the projected panel. This costs additional GPU bandwidth and can hide intentional content outside the root. The test did not cover canted displays or vertically asymmetric frusta. Outer Wilds kept the crop disabled.

## Outer Wilds scene transition on panel2

The initial after-effects setup failed at New Expedition. The menu layout group changed width by 60.75 pixels and the restoration guard disabled rendering. Re-enabling in the world found 101,078 GameObjects against a 100,000 inspection limit. The following two runs used the existing opt-in desktop layout flush before taking snapshots. In both, the session-scoped synthetic E experiment selected New Expedition and then woke the player. Both requests recorded press, release and cleanup. The selected camera changed to PlayerCamera. There was no physical controller forwarding.

| UI settings added to the Outer Wilds example | Result |
| --- | --- |
| `FlushDesktopLayoutBeforeBorrow = true`, `OverlayAfterImageEffects = false`, `IncludeOverlayLayers = true` | Pre-wake captures were black. The second E revealed the world. All seven world poses passed. |
| `FlushDesktopLayoutBeforeBorrow = true`, `OverlaySceneScanLimit = 150000`, after-effects on and layer 12 | The E Wake Up prompt was visible at frame 1474. All seven world poses passed at frames 1506 through 1524. Rendering resumed after disable and yaw recenter. |

The after-effects run advanced from 1537 to 1559 submitted pairs in 12.012 seconds without capture requests, about 1.83 pairs/s. This is too slow for physical gameplay. The isolated pass repeatedly scans loaded objects for exclusive layer use. The sample does not isolate how much time each operation took. Increasing the bound leaves the per-object work in place.

For the four panel2 sequences (Firewatch elevator, Outer Wilds title, both Outer Wilds world configurations), `--check-left-submission` matched all 28 Unity left-eye RGB images exactly to the corresponding native submission dump after reversing BMP rows. This check covers the left submission only. It cannot establish compositor presentation, optical quality, controller response or physical comfort. All raw images remain local.

Both world sessions restored the deployment and the original three file hashes. The isolated runtime received a normal quit request after the probe reported zero focus and renderer IDs. The server's quit watchdog aborted after 11.2 seconds. The remaining test monitor was stopped after the server exited. No game or VR processes remained. SteamVR's path utility confirmed the new setup script points to the local registry, logs, configuration and test driver. The disposable game copies were removed.
