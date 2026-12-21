# Authored IL2CPP OpenVR stereo fixture

This Win64 Unity 2019.4.31f1 fixture uses Built-in D3D11 and the native
OpenVR render bridge in an authored IL2CPP player. It expects one already
admitted private unityvrtest runtime with the parallel 64 mm stationary
profile and no simulated hands. The full executable path and AppKey
system.generated.il2cppopenvr.exe must match both the reviewed launch and
the original server connection. Admission requires independent live prefix
verification before the player starts. The player's serial and AppKey
checks corroborate that preflight after VR_Init.

Prepare.ps1 creates an X: project, compiles the bridge and compiles against
the editor/player references. It starts no Unity or OpenVR executable.
The validator builds once from the project cwd with -batchmode -force-d3d11
-quit -projectPath <project> -buildTarget Win64 -executeMethod
BuildOpenVrIl2Cpp.Build -logFile <project>/editor.log, with 1800 seconds
to natural root exit and 630 seconds for the private Job to drain.
The canonical player image is <project>/Player/Il2CppOpenVr.exe.

After distinct approval the GPU owner launches from Player with exactly
-force-d3d11 -screen-fullscreen 0 -screen-width 640 -screen-height 480
-logFile <audit>/player.log -ugevr-il2cpp-openvr -ugevr-openvr-nonce <32 lowercase hex>.
The private child environment must include the four VR path overrides and
UGEVR_OPENVR_FIXTURE_SCOPE, UGEVR_OPENVR_FIXTURE_RUNTIME and
UGEVR_OPENVR_FIXTURE_NONCE. Start with an empty <audit>/mirrors directory.
The order is three native pairs, mirror readback, bridge ref drain and
three pairs with new eye resources, mirror readback and final ref drain.
Both generations' textures stay live until the client clears its last
submission and shuts down OpenVR. The desktop camera is checked throughout.

Use python -B -m diagnostics.il2cpp_openvr_stack_evidence package <project>
<audit>/package.json after the editor. Use its compact <audit> <nonce>
command immediately after a player run. It reads the originals, checks
both per-eye frame codes and signed mirror geometry, writes compact metrics
and removes the consumed BMPs. For refusal, preserve small diagnostic
records and hashes and remove the owned raw images under the same budget.
Use replay <audit> <independently approved receipt SHA256> for retained
replay. The verifier consumes exact native phase receipts, raw pre-player
server prefix, independent process/Job identities, complete server log,
and original runtime and process-scope readback. A passing result is
limited to the parallel simulator, pipeline and native bridges it used.

No external OpenXR, physical headset, installed game, or other render
pipeline is qualified by this fixture.

## Compositor readiness

The short first run submitted valid eye textures while SteamVR was still
transitioning the scene. This successor streams a separate colored warmup
before both stereo generations. It requires the fixture PID to own focus
and the last rendered frame, four focused observations, no reported grid
or foreground fade and a minimum warmup time. Warmup output is visually
distinct from either scored eye. Each scored pair keeps the original
frame-specific eye colors.

In the earlier fixed-target fixture, at logical pairs 3 and 6 the fixture asked the render thread for one
WaitGetPoses-only handoff. It submits no intervening frame. Capture waits
for an advancing compositor timing record, a presentation, at least three
engine frames and 180 milliseconds of settling. It rechecks focus after
readback. These checks do not substitute for decoding distinct frame codes
and signed stereo geometry in both original compositor mirrors.

## Binding captures to a fresh compositor frame

An advancing OpenVR timing index did not establish that the requested eye
pair was displayed. A previous run requested frame 3 and captured frame 1
in both mirrors. Frame 6 matched. This fixture allocates distinct eye
textures for every scored pair and keeps the earlier textures alive until
the original OpenVR client shuts down. Both original submitted textures
must remain byte-identical across the mirror copies.

After the wait-only handoff, the native bridge checks each candidate
presentation once. It copies both mirrors under the same OpenVR timing
index and checks the per-eye code against the held source textures. An
intervening presentation or an old code produces no bitmap output. The
fixture allows up to twelve distinct observations and three seconds,
without submitting another frame. Replay binds the accepted observation
and exact timing index to both original mirror pixels, including the
original signed disparity checks.

## GPU copy bracket

The first frame-coded capture had the right pixels but the compositor
timing index advanced around every pair of synchronous mirror readbacks.
Acquire and retain both mirror views and create both staging textures
before reading the opening index. Queue both copies on Unity's original
D3D11 immediate context, end one event query and flush. Only an observed
query completion allows the closing, focused compositor timing readback to
qualify. Map and convert the immutable staging pixels after that readback,
with nonblocking Map. Source texture rechecks and independent per-eye replay
still apply.

A query deadline refuses the capture and retains both views, staging
textures, context and original query. Only the original render thread may
reconcile observed completion. If its bounded reconciliation cannot prove
completion, the fixture holds custody and cannot drain as a successful run.

## Bounded compositor stream

The early fixed-target fixture could hold frame 3 while the compositor
repeated frame 1. The streamed fixture keeps supplying new pairs after a
refused candidate. Each generation starts with two scored decoys, then
tries at most ten fresh candidates. The native render-thread WaitGetPoses
after a submit hands off that real runtime frame. The next measured pair
uses its exact returned pose once, instead of making a second WaitGetPoses
call before submitting. The log distinguishes an originally waited pose,
an adopted handoff pose and the compositor index sampled at each submit.

The candidate encoding is unique across the bounded run. Green selects
the band, the high eye channel selects the lane, and the low eye channel
selects the generation. Only the current requested candidate may be
captured, once, on a fresh completed presentation. A refusal can advance
the stream, but cannot become a positive sample or repeat a timing index.
Both copies still complete inside one focused timing-index bracket. The
filename includes the actual generation and scored frame. Replay requires
both exact source/candidate codes, the actual submitted-pair ledger,
and the same original white-marker and signed-disparity observations.


The paced stream leaves every submitted pair unchanged for at least
22 ms before asking for the next WaitGetPoses. It can hand off when a
fresh focused presentation appears, or use a bounded fallback after
66 ms if a wait is needed to advance the runtime. After acknowledgment,
each scored candidate has a 125 ms bounded opportunity to qualify for a
native probe. Native probe acceptance still requires two completed GPU
copies within one fresh focused timing index and the exact submitted eye
identities.

The player records the raw focus PID, renderer PID, timing validity,
index, presentation count, render availability, grid alpha and fade
alpha at submit observation, handoff request and final acknowledgment
assessment. Replay derives the gate from these original fields. It can
distinguish missing focus, fade, unavailable timing, an unchanged
index, and zero presentations. These are scheduling observations. The
native GPU bracket and independent pixel replay remain the evidence for
what the compositor mirrors contained.

## Version-pinned URP and HDRP successors

Use srp_inputs.py to inspect the X: cache and retain independently reviewed
7.7.1 package-tree hashes. Prepare creates the private project first.
Run srp_inputs.py <cache> URP --project <project> --approved <exact JSON>,
or select HDRP and its own input report. The tool verifies the complete
closure, creates a private copy and replaces only the private project
manifest. It does not start the package manager, editor, runtime or player.
Inspect srp-stage.json and x64 reference receipts before either editor build.
Use BuildOpenVrUniversal.Build or BuildOpenVrHighDefinition.Build in a
separate root, with the authored D3D11 editor flags above. Require the
actual original lock and exact selected local package source before and
after BuildPlayer. Keep the shared X: UPM cache read-only.

The player binds the actual pipeline asset type and exact assembly. The
per-eye camera settings are authored and typed by pipeline; URP uses a
feature-free base camera and HDRP disables temporal AA and dynamic
resolution on each separate private camera. Both eyes must independently
run one ordered begin/end sequence. A foreign callback, missing callback or
camera/target/projection change aborts before native submission. The
pre-existing Built-in replay remains strict. SRP eye-order checks have pure
offline coverage; actual package import, editor build and separate runtime
stereo acceptance remain outstanding for these variants.

Use an explicit `--pipeline URP` or `--pipeline HDRP` for compact and replay.
The separately pinned SRP stage and package lock join the original
pre-build, native-success, managed-success and post-build editor rows.
HDRP requires the direct builtin JSONSerialize module. Both scored eyes
carry the exact native frame and one common Unity frame in their ordered
callback records. These records precede the paced native submit and do
not substitute for either compositor mirror.
