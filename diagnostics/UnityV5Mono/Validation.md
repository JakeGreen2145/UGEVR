# Packaged Unity v5 Mono observation

Use the reviewed SHA on the primary desktop. This fixture tests the standalone
overlay from `scripts/Package-V5Mono.ps1` with the real BepInEx injector and a
separate scripted OpenXR loader. Neither the scene nor the package references
the other's managed assembly. The default scene reads issuer state by
reflection and disables the injector after the 48th retired pair.

## Offline preflight

Require a clean checkout and pinned BepInEx 5.4.23.5 x64 archive and vendor
references. Run from the repository root. Save the console output separately.
Stop at the first failure.

```powershell
$probe = 'diagnostics\UnityV5Mono'
$editor = 'C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe'
$root = Join-Path $env:TEMP ('v5-mono-' + [guid]::NewGuid().ToString('N'))
python -B "$probe\test_observe.py"
powershell -NoProfile -ExecutionPolicy Bypass -File "$probe\Prepare.ps1" -Root $root -Editor $editor
$sha = (Get-FileHash "$root\preflight.json").Hash
python -B "$probe\observe.py" preflight $root --editor $editor --preflight-sha256 $sha
```

Require thirty-one receipt tests, twenty-nine WARP passes, the exact plugin and managed
builds, and a verified v5-mono SHA-256 preflight. Keep the digest outside
the fixture. Use a fresh directory for each approved SHA. The offline checks
load only the temporary scripted DLL. They compare private and engine queue
identities, check missing v5 and missing loader refusal, reject an incorrect
adapter, verify ordered WARP pixels for 48 pairs, and confirm the loader is
still held during cancellation until the final render marker. Two callback
controls activate Unity XR during the first draw or lose D3D12 during the
second. Both require zero staged pairs, a canceled prediction and full drain.

### Offline recovery controls

Run `python -B -m unittest diagnostics.UnityV5Mono.test_observe` from the
repository root for a temporary build with package and receipt assertions.
The offline checks require the same pinned dependencies as preparation.
They use the shipping transport DLL, a scripted loader and CPU WARP.
Never disable a graphics adapter or trigger removal on a running device.

The package test also runs `msaa-lifetime` in its own CPU WARP process.
This additional check requires the D3D12 debug layer from Windows Graphics
Tools. It does not change the 29 preparation modes or add a player profile.

* Check 60 four-sample pairs at 128×64, then 60 at 256×128. The white chart
  tests geometry and retirement here. The separate `msaa-pass` chart below
  tests sample averaging.
* Withhold the producer fence for frame 121. Simulate Unity reset callbacks
  with a replacement render thread and an already-advanced fence. Keep the
  old eyes leased until the original fence completes. Require one canceled
  frame and reject both previous generations' callbacks and identities
  while frame 122 is armed.
* Check another 60 pairs at 256×128, stable replacement epoch, release of
  all six targets, desktop restoration and `close CCLSCLSCLSI`. Inspect the
  debug queue at both replacements and shutdown. Fail on discarded messages,
  warnings, errors or corruption. Only warning 820 about the chart's
  unoptimized render-target clears is exempt.

This simulates registry changes on a healthy software device. It provides
no evidence of physical removal recovery or sustained game performance.

### Eye scale grid

The offline package test runs three independent CPU WARP grid processes with
asymmetric view recommendations. The first view limits the common width
and the second limits the height. The loader doubles its recommendation
after pair 60. Require three more pairs with a new binding and the same
device epoch.

| Scale | Samples | 128×64 recommendation | 256×128 recommendation |
|---|---|---|---|
| 0.75 | 1 | 96×48 | 192×96 |
| 1.25 | 1 or 4 | 160×80 | 320×160 |

The camera harness projects strips at one metre through the predicted
asymmetric frustum. The loader independently maps each readback pixel into
a 128×64 reference grid using known eye centers and head motion. Check all
edge bands, stereo offsets, 2:1 dimensions and horizontal and vertical
frustum tangents. Require old eye release before replacement, rejection
of the old serial and identity, desktop restoration and `close CCLSCLSI`.
Separate controls check half-pixel rounding, zero and oversized results,
a tight maximum on one view and invalid launch arguments.

**Controlled scale profiles.** For a single-sample downscale
observation append `-EyeScale 0.75` to the preparation command above.
Require `v5-mono-scale75` in the pinned preflight. Only with a separate
grant, prepare a fresh `-EyeScale 1.25` comparison (`v5-mono-scale125`).
Never combine profiles or append arguments to an existing observation.
Use the exclusive procedure below once per authorized profile. Keep the
20 s scene deadline and 240 s editor / 60 s player capture limits.
A timeout fails and can terminate the direct child. Retain the lease
until independent cleanup confirms zero owned processes.

The observer binds the editor and player to the same serialized grid
profile and adds the corresponding `-ugevrV5EyeScale=` option to the
player. Require 60 pairs at the first recommendation and three at the
second, 126 draws, the table's exact extents, 2:1 aspect, unchanged
asymmetric frusta and matching retired target ownership. Replay checks
every managed pair against the scripted loader's independent readback.
Each eye must have 2,448 then 9,792 white pixels at 0.75 or 6,800 then
27,200 at 1.25. All remaining pixels must be opaque black. The loader
checks locations as well as counts. Require revision and generation
1→2 at pair 61, stable nonzero epoch, release of the original pair,
stale callback posting and identity refusal, restoration, final target
release and ordered `CCLSCLSI` closure. Only WARP forces late delivery.
### Compare two pinned scale captures offline

Use the original capture roots and independently retained SHA-256 pins
for each `preflight.json` and `run.json`. Do not rebuild the first player
or substitute a WARP receipt. The comparison only reads capture files.

```powershell
python -B diagnostics/UnityV5Mono/observe.py compare-scales `
    --down $root75 $preflight75 $run75 `
    --up $root125 $preflight125 $run125
```

The same editor hash, scene and probe sources, injector, transport,
configuration and grid loader are required. The overlay guide may differ.
The loader comparison ignores only the COFF and debug timestamps after
each original DLL passes its own pinned hash check.

Both replays must independently match every prescribed pose, display
time, recommendation, retired owner and asymmetric projection check.
The two processes can have different device epochs. Each epoch must
remain stable across its own resize. The comparison aligns all 63 rows
by pair and display time, then checks measured dimensions and normalized
white coverage. The original loader checks every white and black pixel
including the edge bands. The captures retain those checks as counts,
without raw images or individual projection coefficients. Exit and
process cleanup evidence remains a separate validator requirement.

The package test compares the omitted scale with explicit `1` through
the same WARP resize. Both must allocate exactly the recommended sizes
and produce identical stereo receipts through shutdown. No default
player run is needed for this software control.

The WARP-only `scale-odd` control uses 0.75 with opposite eyes limiting
width and height. Require 129×65 recommended to allocate 97×49 for 60
pairs, then 134×70 to allocate 101×53 for three pairs. Both half-pixel
extent ties round up. The camera harness projects and clips strips to the
allocated viewport. The loader checks every pixel center and reports white
area and both boundary columns per eye. An independent integer world-space
calculation checks the receipt, including the two session retirements.
This adds no player launch option or Unity evidence.

### Controlled paired result

On 19 December 2026 the [#451](https://github.com/JakeGreen2145/UGEVR/pull/451)
observer at `510729fb161c4d706dadfa7607261ad68485c5b5` used the preserved
1.25 package built at `ab0b866700c2c6352c7bbff05c0d0776e1f0b9d1`.
Attempt 1 of `v5-mono-scale125-510729f` passed. Offline comparison
replayed the retained [#443](https://github.com/JakeGreen2145/UGEVR/pull/443)
0.75 capture without repeating that run. Both used the private scripted
loader and single-sample Mono D3D12 eyes.

| Pairs | Common recommendation | 0.75 allocation | White / black per eye | 1.25 allocation | White / black per eye |
|---|---|---|---|---|---|
| 1–60 | 128×64 | 96×48 | 2,448 / 2,160 | 160×80 | 6,800 / 6,000 |
| 61–63 | 256×128 | 192×96 | 9,792 / 8,640 | 320×160 | 27,200 / 24,000 |

All 63 pairs aligned by frame and display time. Each run recorded 126
draws, 2:1 aspect, the same asymmetric frustum checks and the expected
grid at both sizes. Revision and generation advanced from 1 to 2 at
pair 61 with epoch 1 unchanged. Both recorded the stale post for serial
60, refused its retired identity, restored the desktop, released the eyes
and drained in order (`CCLSCLSI`). Editor, player and observer exited
zero in each run with no owned processes left. This evidence covers
scripted scaling only. The omitted versus explicit unit-scale comparison
remains a WARP control.

| SHA-256 | 0.75 (#443) | 1.25 (#451) |
|---|---|---|
| Preflight | `6bf93b0e9dcc8dca3a11ae3bfee0fc6882bf9a5e6a4d26e33e7f8a1b9095a49c` | `0ed378e92b6b9a14738a23215ad22e08560d7fe1c48525c6f4da126453332b20` |
| Run | `4299dbc24ec58578f57f415d99be31558ee2de6e267c2095bbbe2fd17c5db806` | `88e01d9077c6a31a8ad790c7feb526d11ff62e9ad96f611ffa5d4148753cd06b` |
| Individual record | `0489b8d5af16b1ae4cf9f38f60dc2ff07296ad8a7ad2ce7f7bcede34d0e43330` | `8c98b3bf124fb13c9f84885331f7af35dbaa6f3d0ffa6e219567b1fee69c448f` |

### Offline 4× controls

The managed WARP harness drives the packaged DLL with a scripted registry
and simulated camera callbacks. Only the two explicit 4× profiles below may
request multisampled eyes. All other profiles retain single-sample eyes.

| Control | Required observation |
|---|---|
| `msaa-pass` | Compile the fixture fragment with D3DCompiler, resolve typed RGBA8 eyes for 48 pairs, verify 256 mixed chart pixels and 7,936 black pixels per eye, cancel the late callback and drain. |
| `msaa-reset` | Use explicit linear RGBA8 views of typeless resources. Delay both fences on pair 3, replace the session with the same 4× requirement, reject stale work and verify three more pairs. |
| `default-4x`, `msaa-single`, `msaa-mixed`, `msaa-srgb` | Refuse a default owner with four samples, an opt-in owner with one sample, mixed sample counts or sRGB backing before session creation. Only the instance opens and closes. |
| `msaa-unbound`, `msaa-deferred` | Lose direct multisample binding or forward rendering after draw one. Cancel before staging, restore and drain. |

### Recovery and format controls

| Control | Required observation |
|---|---|
| `resize` | After 60 pairs at 128×64, pairs 61–63 at 256×128 each match all 32,768 pixels per eye. Deliver stale serial 60 while 61 is armed. |
| `reset` | A replacement fence at 1,000 cannot release the old pair. After original completion, confirm the same GL thread, then reset onto a different thread. Only the new owner can copy and unregister. A stale marker must leave cleanup armed. |
| `texture` | Lose one eye before callback delivery. Cancel without copying, then render on new targets in the same device epoch. |
| `target-loss` | Release the right eye after three retirements. Replace both eyes at unchanged size. Serial 3 must submit no command list while 4 is armed. Verify three more pairs. |
| `target-producer` | Lose the right target after copy delivery. Both native references must remain leased until the original producer fence completes. Cancel the old prediction and resume. |
| `format-loss` | Change the right eye's reported graphics format to BGRA after the first draw. Cancel before the second draw or GL scheduling, restore the desktop and drain without projection. |
| `format-producer` | Report sRGB for the right eye with the original copy in flight. Keep both targets until the producer fence completes, cancel the prediction and resume with a new linear pair. |
| `format-private` | Report BGRA for the left eye after submission. Keep both targets through the private fence and verify the submitted image before replacement. |
| `target-private` | Lose the right target after submission behind a blocked private queue. Verify no early release, then unblock and require both slices to pass before teardown. |
| `session-reset` | Request replacement while pair 3 is scheduled. Delay its GL event, producer fence and private fence in turn. Require the old binding through retirement, then exactly one new session. Deliver serial 3 with 4 armed and verify no command list is submitted by 3. |
| `session-timeout` | Withhold producer completion after requesting a reset. At update 120, require a timeout and no new allocation. Stop must retain both leases through completion and the final render marker. |
| `private` | Gate the private queue during reset. Keep both eyes leased until the queue completes and both slices pass readback. |
| `timeout` | Withhold the original completion for 120 updates. Require an explicit timeout, retention and final drain only after that completion. |
| `limit` | Repeated target loss permits three replacements. The fourth request stops without a fifth allocation pair. |
| `invalid` | A zero-width recommendation for the second view during replacement must stop stereo without a new allocation. |

The format controls change managed metadata while keeping the original
WARP texture and pointer. They test the linear RGBA8 lease, including the
typed Unity view of a typeless resource. They exercise neither conversion
nor MSAA resolve. They use single-sample eyes.

Check the per-mode loader receipts in `Tests` when retaining a prepared
root. Replacements must reject stale identities and callbacks and leave
the desktop camera and active target restored. These injected controls
do not establish physical adapter recovery. The separately authorized
48-pair baseline below does not exercise resize or device loss.

### Opt-in scripted 4× resolve

Add only `-MSAA4x` to the offline preparation command. Pin the resulting
`v5-mono-msaa4x` preflight including `Project/Assets/Resolve4x.shader`.
Require a separate grant for one attempt with this exact profile. The
observer passes `-v5FixtureMSAA4x` to the editor and player and selects
`-ugevrOpenXRV5MSAA4x` with the private scripted loader. Never append
switches to an existing baseline. Historical #393 evidence at `9a26b43`
covers the single-sample player only.

Use the baseline poses, centers, timing and shutdown below. Require 48
ordered pairs and 96 draws. The hidden Forward camera must own two distinct,
stable 128×64 linear `R8G8B8A8_UNorm` views with four samples, direct
multisample binding and no mipmaps. Check serial, revision, epoch and
ownership at retirement. A downgrade, fallback shader or changed attachment
fails the observation. Keep desktop MSAA disabled and verify restoration,
both targets released, ownership closed and `close CCLSI`.

The chart writes red 252 to sample zero and blue 252 to each other sample.
All 256 square pixels per eye must read back as RGBA (63, 0, 189, 255).
Neither individual sample color qualifies. Require 7,936 opaque black
pixels elsewhere in each eye. Every native row must end with
`8192 8192 resolved=256,256 rgba=63,0,189,255`. The default profile keeps
the white square, single-sample binding and original receipt format.

### Opt-in 4× resize and session recreation

Add only `-MSAA4xRecovery` to offline preparation. Pin the resulting
`v5-mono-msaa4x-recovery` preflight and shader. The observer uses
`-v5FixtureMSAA4xRecovery` for editor and player and selects the packaged
`-ugevrOpenXRV5MSAA4x` route with the private loader. Require a separate
one-attempt grant under the exclusive limits below. Keep the device healthy.

| Pairs | Generation and revision | Eye dimensions | Mixed and opaque black pixels per eye |
|---|---|---|---|
| 1–60 | 1 | 128×64 | 256 and 7,936 |
| 61–63 | 2 | 256×128 | 1,024 and 31,744 |
| 64–66 | 3 | 256×128 | 1,024 and 31,744 |

Require the same RGBA (63, 0, 189, 255) blend, direct 4× binding and
Forward ownership checks as above. The loader doubles its recommendation
after pair 60. While pair 63 awaits retirement the scene requests one
session recreation and checks duplicate refusal. Both eyes must still be
created at retirement. Require the old targets released before each new
pair of targets, three ordered session lifetimes and one device epoch.
Check 66 contiguous identities and serials, 132 draws, final time
`845679004`, desktop restoration, release and `close CCLSCLSCLSI`.

The scene posts retired GL serials 60 and 63 before staging pairs 61
and 64 and checks stale retirement and reset refusal. It cannot establish
when Unity executes a posted callback or how long either fence was pending.
The offline package test runs `msaa-recovery` on CPU WARP using the same
fragment and loader. It forces delayed delivery with a replacement ticket
armed and separately holds back the pair 63 callback, original producer
fence and private queue. Its managed receipts for replay are synthetic.
The [controlled player result](#controlled-4x-recovery-at-67647b4) covers
the two transitions on a healthy device. Only WARP controls fence timing.

### Opt-in scripted session reset

Add only `-SessionReset` to the offline preparation command. Pin profile
`v5-mono-session-reset` and require a separate one-attempt grant for that
profile using the commands and limits below. The observer supplies
`-v5FixtureSessionReset` to the disposable scene. The normal injector
has no command-line switch for session replacement.

The scene requests a reset while pair 3 awaits retirement, with both eyes
intact. Only the issuer may request one replacement for the exact frame,
session generation, texture revision and Unity graphics epoch. Require
`reset pending=3 duplicate=refused` before pair 3 and
`reset retired=3 both=created` immediately after it. The scene never
releases a texture, invokes a Unity device notification or changes the
device. This checks session recreation on a healthy device and provides
no evidence of physical device removal or driver recovery.

Require six pairs and twelve draws at 128×64 with 8,192 matching pixels
per eye. The loader records `session created=1 retired=0` before pair 1,
then `session retired=3 128x64 CCLS` and `session created=2 retired=3`
between pairs 3 and 4. Both targets must be replaced, generation and
revision must advance from 1 to 2 and the graphics epoch must stay fixed.
Require continuous frame times and serials. The scene reposts serial 3,
checks rejection of the old retirement and reset requests while pair 4
is pending, then requires `oldReset=refused` at shutdown. Only WARP
controls the precise order of callback and fence delivery.

After pair 6 require `session retired=6 128x64 CCLSCLS` followed by
`close CCLSCLSI`, restoration of the desktop, release of the replacement
eyes, closed ownership and zero residual processes.

### Opt-in loss of one target

Use `-TargetLoss` alone on the offline `Prepare.ps1` command. Pin the
`v5-mono-target-loss` preflight and require a separate single-attempt grant
for that profile. The observer adds `-v5FixtureTargetLoss` only to this
player. Use a fresh root and the same limits, commands and cleanup below.

Require six 128×64 pairs, twelve draws and 8,192 matching pixels per eye
per pair. After pair 3 retires through both fences, the scene checks the
owner is idle and both targets match its lease. It releases only the
inactive right eye. Require `loss retired=3 right=lost left=created` before
pair 4. The injector must replace both eyes without help from the scene.
Generation and revision advance together from 1 to 2 at pair 4, with
unchanged device epoch and continuous serials, frame numbers and times.

The scene posts serial 3 again before staging 4 and checks refusal of the
old retirement identity. WARP separately forces stale delivery with the
new copy armed and tests both pending fences. The player never releases
in-flight resources or simulates device removal. Require the private
loader's `session retired=3 128x64 CCLS` and `session retired=6 128x64 CCLSCLS`
immediately after those pairs, followed by `close CCLSCLSI`. Require both
final targets released, desktop restored, and ownership closed.

### Opt-in scripted resize

For a resize request only, add `-Resize` to the offline `Prepare.ps1`
invocation above. Pin the resulting `v5-mono-resize` preflight. The observer
derives the player argument `-v5FixtureResize` from that profile and verifies
it again on replay. Use the same commands and limits below with a fresh
root and a separate grant for this profile. Never run both profiles under
one authorization. No window resize, device reset or removal is requested.

Require exactly 63 pairs and 126 draws. The private loader doubles its
recommended eye size after pair 60. Both Unity targets must be distinct,
stable within each session, released and replaced together. Session
generation and texture revision advance from 1 to 2 at pair 61 while the
device epoch stays fixed. Frame numbers and GL serials continue through 63.
At pair 61 the scene posts the retired GL callback with serial 60 before
the new copy and requires native rejection of the old retirement identity
while 61 is pending. GL delivery timing is asynchronous. Only WARP forces
the stale event to arrive while the replacement ticket is armed.

Require 8,192 matching pixels per eye at 128×64 for pairs 1–60 and 32,768
at 256×128 for pairs 61–63. The final three center pairs are (140,116),
(124,100) and (156,132). Require unchanged pose and projection conventions,
desktop restoration, release of the final targets, closed ownership and
`close CCLSCLSI` for both session teardowns. Stop on the first discrepancy.

## R09 center and edge optics profile

For an independently authorized observation, add only `-Optics` to the
offline preparation command. Use the resulting `v5-mono-optics` preflight
with the ordinary observer and replay commands below. Both the editor and
the player must receive `-v5FixtureOptics`. The serialized chart and the
launch profile must agree. The normal Mono route stays at unit scale with
single-sample linear RGBA8 targets.

The scene uses five fixed white quads on black. The center is 0.5 m in
front of the desktop camera. The four outer markers are at 1 m, offset by
±0.8125 m horizontally or ±0.4375 m vertically. Each side length is its
depth divided by 16. Opposite vertical markers are symmetric so this test
does not distinguish a vertical flip.

The private loader cycles four poses twelve times. In order, the IPDs are
54, 72, 54 and 72 mm. The last two use outward cant of atan(0.04) per eye.
The left frustum has horizontal tangent bounds −1.03125 and 0.96875 and
vertical bounds ±0.5. The right bounds are −0.984375 and 1.015625 with
vertical bounds ±0.484375. The managed probe checks both cameras' axes,
positions and projection coefficients before rendering.

Require 48 ordered pairs, 96 draws, one revision and graphics epoch and
8,192 correct pixels in each 128×64 eye on every pair. The loader casts
rays through pixel centers from the raw OpenXR views, checks the chart
and background, and verifies the submitted poses and frusta. Each native
row records a zero-based pose index and ten `first:area` fields. These are
the first white pixel (row-major) and the white pixel count for center,
negative X, positive X, negative Y and positive Y, left eye then right.
Replay separately projects marker boundaries forward and requires the
exact ordered fields, desktop restoration, eye release and `close CCLSI`.

The offline package test projects corners from simulated camera matrices
and draws rectangles on CPU WARP. Only this harness cancels frame 49.
It cannot establish Unity rasterization or headset presentation. A player
observation remains separately gated by the limits and cleanup below.

### Vertical orientation profile

Use `-Upright` alone at preparation for a new `v5-mono-upright` observation.
Both editor and player must receive `-v5FixtureUpright`. This retains the
four poses and five markers above and moves only the positive-Y marker
0.1875 m to the right. The negative-Y marker stays centered horizontally
in world space. Row zero must face positive Y in each submitted array
slice. A reversed image fails even if both eyes have the same inversion.
The observer does not correct or select an orientation after capture.

The original attempt at `2032260` failed on the first pair. Both eyes
matched 8,128 of 8,192 forward pixels and all 8,192 reflected pixels
(`reverseDiff=0,0`). The loader refused the projection before counting a
pair. The editor exited 0, player and observer exited 1, and the loader
closed with `CCLSI`. There was no timeout or replay.

The single-sample producer, swapchain transfer and readback preserve rows.
The Mono correction reverses the hidden camera's vertical frustum bounds
for Unity's render target and reverses winding only around each render.
The player checks the negative camera Y scale, positive GPU Y scale via
`GL.GetGPUProjectionMatrix` for a texture, and restored culling state.
The submitted OpenXR views and the native pixel oracle remain unchanged.

Each retired managed row adds `chart=upper-right gpuY=positive winding=restored`. Each native row adds
`reverseDiff=L,R`, the number of pixels in each eye that disagree with
the vertically reflected reference. Require all 8,192 direct matches and
the exact nonzero reflected difference per eye. Replay calculates these
counts from the projected white mask and its reflection. The original
`-Optics` profile and its #491 receipts remain symmetric and cannot
establish row orientation.

The offline WARP harness models Unity's render-target Y reversal. Flipping
both eyes must reproduce the original first-pair refusal and close cleanly.
An additional WARP-only FOV bias moves every marker down exactly one row
on the left and up one on the right without changing its area. This checks
the off-axis projection term as well as the vertical scale.
Winding interference and a render exception must cancel before staging and
restore the original culling state. The harness also flips only the right eye's rendered spans
on pair three. Require two accepted pairs, full direct agreement on the
left, full reflected agreement on the right, rejection of pair three,
camera restoration and `close CCLSI`. This negative control is confined
to WARP. A player run requires separate authorization, the usual 48-pair
proof and the cleanup requirements below.

### Retained upright result (#507)

On 19 December 2026, `v5-mono-upright-262cb15` attempt 1 passed on
`262cb1578e7632d74a3578909cde10b581ab5c87` against frozen base
`f6381cc514a7abf0363667ab7c0ef0cdea28cb42`. The private Unity 2019.4.31f1
Win64 Mono D3D12 player completed 48 single-sample `-Upright` pairs
across four poses (96 draws). Every pair reported
`chart=upper-right gpuY=positive winding=restored`. Both 128×64 eyes
matched all 8,192 pixels directly on every pair, with `reverseDiff=64,64`.
Independent replay confirmed `rowZero=positiveY`, restoration, target
release and ordered drain (`CCLSI`).

Editor, player, observer and replay exited zero. Two cleanup snapshots
found no remaining owned processes. The earlier `2032260` attempt remains
failed. This observation covers only the private scripted upright profile.
Default rendering, 4× MSAA and external compositor output were outside it.

| Retained evidence | SHA-256 |
|---|---|
| Preflight | `db6cb40e7f9fa9e694d8cab9f21ac62bdc44bec0e785a78a99592e0eaf4d03a0` |
| Run | `179b60fc5a5441131bd3332f2ce6a05872bba25cd037e11afd8f46f6da0d2cb8` |
| Individual record digest | `cf331d53d6a280a37ee2552b71e7f3fa0596b02fcc989fb81c2e742c65e1323a` |

## Exclusive validator after separate authorization and lease claim

Authorize the BepInEx overlay with its pinned Doorstop winhttp.dll only for
the disposable generated V5Mono player. No external game, compositor, OpenVR
or real runtime connection. The harness selects only the preflighted
`Scripted/openxr_loader.dll`. It copies the pristine project to Work, builds
the empty player with the chart, verifies overlay paths and hashes and runs
the player once. The plugin is placed after build, exactly as in the package.
The editor limit is 240 seconds, the player limit 60 seconds and the in-scene
deadline 20 seconds. Require explicit authorization for the observer's
`subprocess.run` timeout termination of its directly created disposable
child only. A timeout fails the attempt. Stop at the first discrepancy.
No manual, outer or descendant kill and no retries. Keep the lease until
all owned processes are reconciled. Require numeric zero exits from
editor, player and observer, independent replay and zero residuals.
Do not touch shared settings, saves, games or SteamVR or inject faults.

```powershell
python -B "$probe\observe.py" observe $root --editor $editor --preflight-sha256 $sha
```

Replay is offline at the same root.

```powershell
python -B "$probe\observe.py" replay $root --preflight-sha256 $sha
```

Require Win64 Unity 2019.4.31f1 Mono Built-in linear D3D12 and both process
exits zero. For the default baseline require exactly 48 increasing managed
identities with one revision and device epoch, 96 observed eye draws,
and matching scripted projections and
8192 correct pixels per eye per pair. Native times start at 123456789 and
advance by 11111111. The white square moves through horizontal center pairs
(70,58), (62,50) and (78,66). The scene verifies the tagged desktop camera
over a higher-depth fallback, independent eye transforms and projection,
desktop restoration and closed managed ownership after disable.
The loader receipt must end with `close CCLSI` for instance creation followed
by swapchain, LOCAL space, session and instance destruction in order.

Keep the entire directory, pinned digest, preflight output, both logs and
exits, build and run receipts, scripted loader receipt, BepInEx log, replay
and zero-residual process cleanup evidence. Preserve all available files on
refusal and report the first divergence. Do not substitute a runtime, force
plugin registration or weaken the checks. No external compositor claim.

## Controlled single-sample baseline at 139e298

On 19 December 2026, [#466](https://github.com/JakeGreen2145/UGEVR/pull/466)
tested the shared producer at `139e298` on plan base `722365d4`.
Despite the job name `v5-mono-bgra-139e298`, attempt 1 used the default
single-sample linear RGBA8 Mono player. The [standalone BGRA8 copy and
4× resolve checks](../UnityV5OpenXR/Resolve.md) ran only on CPU WARP.

The private scripted loader verified 8,192 pixels per eye on each of 48
ordered pairs at 128×64. Replay confirmed 96 draws and stable revision
and epoch `[1, 1]`. Pair 48 ended at display time `645679006`. The desktop
camera was restored, the targets released and the loader closed in order
(`CCLSI`). Observer, editor and player exited zero. Cleanup found no owned
processes remaining. This observation used no external compositor.

| Retained record | SHA-256 |
|---|---|
| Plan | `60745a43980f1062f8a8dd1f06338c3f94f424867dc4b545c12943b29b63ab46` |
| Preflight | `d72eb7cf50c1c69c01df157bb59ab63b6f67e844c64cdbe5933e427a4685d4f1` |
| Run | `a1a55e9bd08838d9407ca4af0a1cf973000878dee7d33550ae693cad99e56539` |

## Controlled 4x recovery at 67647b4

On 19 December 2026, attempt 1 of `v5-mono-msaa4x-recovery-67647b4`
passed on [#433](https://github.com/JakeGreen2145/UGEVR/pull/433) at
`67647b4` with frozen base `d4195a90`. The packaged Unity 2019.4.31f1
Win64 Mono D3D12 player used the private scripted loader. Replay matched
66 ordered pairs and 132 draws across three sessions.

* Pairs 1–60 matched all 8,192 pixels per eye at 128×64. The loader
  doubled the recommended dimensions for pair 61. All six remaining
  pairs matched 32,768 pixels per eye at 256×128. The count of resolved
  RGBA (63, 0, 189, 255) pixels rose from 256 to 1,024 per eye.
* The scene requested session recreation while pair 63 awaited retirement.
  The duplicate request was refused and both targets remained created
  through retirement. Pair 64 started the third session at the same size.
  Generation and revision advanced together from 1 to 2 to 3. The device
  epoch stayed at 1.
* The scene posted retired serials 60 and 63 and verified that the old
  retirement identities and reset requests were refused. The player
  restored the desktop, released the targets and closed in `CCLSCLSCLSI`
  order. The observer, editor and player exited zero. No owned processes
  remained.

This run did not measure callback or fence delays, induce device loss or
connect to an external compositor.

| Artifact | SHA-256 |
|---|---|
| Preflight | `b103ca48f91b6cb93790cf0b15e516cb55302105f52c38d01e17fc9dc6f717a5` |
| Run | `a10dacd65918827db0a2273f20b361b0dbb4e72763cdf07daa7bafd2f8beda2c` |
| Validator record | `8506e76f6abe34f956a0a0360831840138ce3e6226667886a5b3649fdd65775a` |

## Controlled resolve at 66cb621

On 19 December 2026, attempt 1 of `v5-mono-msaa4x-66cb621` passed on
[#409](https://github.com/JakeGreen2145/UGEVR/pull/409) at `66cb621`
with frozen base `08d86ab1`. The disposable Unity 2019.4.31f1 Win64 Mono
D3D12 player used the packaged injector and private scripted loader.

Replay confirmed 48 ordered pairs and 96 draws with stable revision and
epoch (1, 1). Both 128×64 eyes retained directly bound four-sample linear
RGBA8 views. On every pair, each eye had 256 chart pixels at RGBA
(63, 0, 189, 255) and 7,936 opaque black pixels. Selecting a single red
or blue sample would have failed the chart check.

The desktop was restored, both targets released and the loader closed in
`CCLSI` order. The observer, editor and player each exited zero. No owned
processes remained. This result covers opt-in 4× rendering with scripted
poses. The default remains single-sample. External presentation and
sustained game rendering remain unverified.

| Artifact | SHA-256 |
|---|---|
| Preflight | `12fc82079f32c2ebba3efb000affc73ac6d50eb44a487a72ac9ec9e53d677cf1` |
| Run | `610063f1cecaf522563965d9ed1c4fdeef7a991e6511259d0c70254d035115f0` |
| Validator record | `42268a15f902f49cdc503b4bfc954393a0844a036463019a1098b7f505a6fc34` |

## Controlled result at 9395c68

On 19 December 2026, [#292](https://github.com/JakeGreen2145/UGEVR/pull/292)
merged at `1f3b14c` with base `c4a0fc34` and tested head `9395c68`.
This was the first merge to combine repository checks and an exclusive
GPU result. Seven worker suites and one D3D12 observation passed under
the same plan. UGEVR-Reviewer
(App `6294629`) reported success on that head for
[readiness 155708629804](https://github.com/JakeGreen2145/UGEVR/runs/155708629804)
and [independent review 155708662120](https://github.com/JakeGreen2145/UGEVR/runs/155708662120).

Attempt 1 of `v5-mono-9395c68` used the packaged injector and private
scripted loader. Replay confirmed 48 ordered pairs, 96 draws and 8,192
matching pixels per eye on every pair. The final display time was
`645679006`. The desktop camera was restored and the loader recorded
`close CCLSI`. The observer, editor and player exited zero in a clean
checkout. The observer took 31.255 seconds. No owned processes remained.
This covers a disposable Unity player only. Game and external compositor
validation remain open.

Earlier packaged passes at `49ab8a9` (fork `4779325`) and `8bc9b03` on
`1bafe836` each recorded 48 pairs and 96 draws. Main advanced before the
latter could publish. The final attempt reused its verified 33 input files
after fresh extraction and recorded a separate result for the new plan.

| Retained record | SHA-256 |
|---|---|
| Plan | `a390424953b812e2e1b28aad4abac3d420ef0d854b886f768d13e8ef733b861a` |
| Preflight | `61fe3b589386d8827a5d469e3e0e15a078e39cf244c0bf76eccff24d5c11a362` |
| Queue receipt | `be0d8914eec2c89ce5c5716c73f05db36273183c298ec0b20e58ebffd018d88c` |
| Run | `e9fed832300741301bb2b84091737a4ab9952edf762963618b6f233fd615b638` |
