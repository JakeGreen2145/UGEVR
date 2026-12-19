# Controlled alternating-eye stereo

The Unity 2019.4.31f1 Built-in desktop probe runs synchronized sequential
stereo by default. The explicit player option `-ugevr-alternating-eyes`
adds an alternating-eye sequence after the same baseline. This option
belongs to the controlled player. The production distribution, profile
defaults, and runtime submission routes retain their existing behavior.

The sequential baseline issues two Camera.Render calls with one sampled head
pose in the same Unity frame. Alternating-eye stereo issues one Camera.Render
per Unity frame, starting with the left eye. Separate owned cameras and
textures retain each eye's last image. The desktop mirror always shows the
selected eye, including on a frame that renders the other eye. The mirror
waits for both eyes in the current generation. It accepts at most one frame
of separation and a maximum pose age of 250 ms. These are conservative probe
admission limits, with no timing or comfort qualification.

The mirror record carries the cadence, selected eye and desktop frame.
Each eye carries its own generation, Unity render frame, CPU monotonic pose
sample time, and CPU monotonic time immediately after Camera.Render returns.
The probe samples a synthetic pose at the call site. The image timestamp
marks CPU render return. GPU completion, scanout, display prediction,
hardware pose sampling, and motion-to-photon latency remain unmeasured.
The mirror owns the retained images internally and exposes metadata only.
Synchronous VR submission receives no retained imagery.

The route reuses the production eye projection, tracking composition and
camera selection lifetime. Its output is restricted to the main Built-in
desktop camera, full primary backbuffer and aspect-matched eye targets.
The probe exercises unlit moving geometry. Temporal effects, postprocessing,
pipeline variants, arbitrary camera stacks, optimized stereo parity, native
performance and headset presentation remain open. Render callback counts
establish cadence only.

Mode, eye selection, camera selection, active scene, size, frame continuity,
render failures and disable invalidate the capture generation. Invalid or
incomplete images leave the ordinary desktop render visible. Eye cameras
and textures are recreated on the next admitted configuration. The probe
checks restoration of the active target and color-write state.

## Offline checks

Run from a checkout with .NET 10, Python 3 and local Unity 2019.4.31f1
reference assemblies.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-UnityAlternatingEyes.ps1
```

The default invocation compiles the actual eye route and player/builder
sources against the installed Unity references, then runs capture history
and evidence verifier checks. It starts no Unity process.

## Exclusive controlled-player validation

Only the exclusive validator runs the following command after the queue
authorizes the exact reviewed SHA. Use the primary Windows desktop with
Unity 2019.4.31f1 Windows standalone support and an available interactive
640 by 480 D3D11 backbuffer. Maintain the full SteamVR hold. The D3D11 batch editor
build and the two standalone player runs require the same exclusive slot.
The script has timeouts of 240 seconds for the build and 60 seconds per run.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-UnityAlternatingEyes.ps1 -RunPlayer -ReviewedHead <full-reviewed-sha>
```

The editor records the serialized marker material shader and its pass count.
Each player checks and records that shader support before rendering. The
script builds one temporary player and runs it first without the flag,
then with it. Independent Unity update and fixed-update counters, camera
post-render observations, and the moving cube's expected screen position
distinguish sequential from alternating renders. The probe checks desktop
pixels on retained-eye frames, mode and eye changes, a target resize,
a late render callback mutation, camera and active scene replacement, a
skipped frame, disable, and re-enable. Expected results are 2 baseline
presentations and 13 opt-in presentations. The logs and RGB24 readbacks
support replay.

Preserve the printed evidence directory with the exact SHA, source and
binary hashes, editor and player logs, and desktop and mirror readbacks.
A failing invocation keeps its project and evidence. Record the first
failed phase and any cleanup failure independently. The runner only
terminates processes it starts. Replay a completed receipt without Unity.

```powershell
python -B diagnostics/UnityAlternatingEyes/verify.py <evidence-directory>
```

## Controlled baseline refusal at 70c6a97

The reviewed offline capture history and verifier controls passed. The
disposable player built successfully. During the sequential baseline,
Unity reported that all passes of Unlit/Color were removed. The log
records two eye draw callbacks, followed by a geometry or projection
oracle mismatch in the first checked step and player exit 1. The
alternating case never launched. Offline replay rejected the unsuccessful
baseline. No owned process remained, and the queue recorded failure.

The project and original RGB24 captures are retained in the matched
build and evidence roots named unity-alternating-12fdb9d1fb4144b4a56976bdcf5482f4.
Cleanup and the replay refusal are in X:\alternating-eyes-70c6a97.
The observed shader warning precedes the mismatch. Alternating-eye
cadence and pixels remain unverified.

| Artifact | SHA-256 |
| --- | --- |
| baseline/player.log | df3695a890b1c87e97e673a6b7a873d1cef4dd0b4c966fb85029d280238f9628 |
| hashes.json | be59719dd5154c5e0c93d46296b8cab554fdc8aef486392b93d310c16a42cab7 |
| baseline/0-desktop.rgb | 67ef169731042f29786c6dd2e8a742d3f457cfa07bd49c6df1ebb818d121db2f |
| baseline/0-mirror.rgb | 37d09df8568990472ed9f1db01cf24505811ad82b887ad31494716a77596d25f |

### Shader follow-up

The original editor command used '-nographics' and its log recorded
NullGfxDevice. The D3D11 player reported removed passes for Hidden/BlitCopy
as well as Unlit/Color. The desktop capture contained 1,168 magenta pixels
and zero red marker pixels. The mirror contained 307,200 magenta pixels
and zero red marker pixels. The revised procedure pins D3D11 for the editor
build, serializes the marker material on the scene mesh, and requires
explicit editor and player shader receipts. The [controlled D3D11 follow-up](Result-e8f5f08.md)
passed both the sequential baseline and the opt-in alternating mode. The
original shader failure remains recorded above.
