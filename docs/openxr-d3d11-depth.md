# Matched OpenXR depth on D3D11

The packaged Mono injector accepts `-ugevrDepth` with the
[standalone OpenXR option](openxr-d3d11-host.md). Use the injector and
native host from the same distribution built with `-IncludeOpenXRHost`.
The host negotiates the extension on the existing instance. An absent
extension or missing D24 format leaves the session on color only.
Once negotiated, a depth creation or transfer failure stops that generation.

## Discover and preview the check

Use the controller from an extracted distribution or a Release build.
These commands only print a description or preview. They do not open
a loader, inspect a device, start a session or change a profile.

```powershell
.\scripts\UGEVR.ps1 depth-controls
.\scripts\UGEVR.ps1 depth-controls --route openvr
.\scripts\UGEVR.ps1 depth-controls --route standalone-openxr-d3d11 --near-meters 0.05 --far-meters 10 --direction reversed
```

The first command lists the supported route, units, direction choices,
default and application phase. The second explains why the OpenVR session
cannot apply the check. The third prints `depth_argument` and
`check_argument` for the standalone player. Both values are individual
arguments. The loader option is still required. A preview always reports
`runtime_verified: "false"`. Only the player can verify D24 negotiation
and actual correspondence.

Supply all three values and an explicit route for a preview. The controller
rejects nonpositive distances, exponents, distances that become equal at
single precision, and any direction except `forward` or `reversed`.
The routes `openvr`, `openxr-v5` and `hosted-il2cpp` describe the check
as unavailable. Requests for settings on those routes exit with code 2
and emit no player arguments.

## Require a metric match

For a camera with known clip distances, add a startup check to the
standalone Built-in D3D11 Mono route. For example, these arguments require
a 5 cm near plane, a 10 m far plane and reversed Z.

```text
-ugevrDepth -ugevrDepthCheck=0.05,10,reversed
```

Use these alongside the existing `-ugevrOpenXR` loader option. Specify
positive decimal metres with a dot, near first and far second even on
reversed Z. The last field is `forward` or `reversed`. Supply each flag
once. Change the expectation by restarting the player. Omit the check
to restore ordinary `-ugevrDepth` negotiation and color fallback.

Before drawing either eye of each prediction, the check compares the
camera planes converted to metres with the supplied single-precision
values and checks Unity's Z direction. For example, at two units per
metre a camera with planes 0.5 and 24 needs `0.25,12`. Changing the
expectation never changes tracking scale, IPD, camera properties or
compositor metadata. A camera with dynamic clip planes may fail this check.

The first `D24 bound` log records the prediction generation, clip distances
and Z convention. It confirms binding only. The same owner must keep that
generation and both color and depth resource identities. Each frame still
uses its own prediction and display time. A mismatch stops and drains the
owner without submitting the mismatched pair. A new owner after verified
retirement binds fresh resources. The check cannot detect an in-place
rewrite that leaves all observed identities and camera properties intact.

With the check enabled, an unavailable extension or D24 format stops the
route on the first prediction instead of falling back. OpenVR controller
sessions and the V5 Mono route reject this option. The hosted IL2CPP
fixtures do not provide this control. In the #453 scripted player run,
changing the near plane from 0.05 m to 0.1 m after eight pairs stopped
the owner before another eye draw. The earlier #258 pilot used no metric check.

## Adjust the depth distance convention

Leave the multiplier at **1** unless a known-distance reference shows a
consistent metric scale error. The optional multiplier changes how the
compositor interprets distance. An incorrect value can introduce depth
and color disagreement during reprojection.

Preview a 1.25 multiplier for a reversed-Z camera with unadjusted source
clips at 0.25 and 12 metres.

```powershell
.\scripts\UGEVR.ps1 depth-controls --route standalone-openxr-d3d11 --near-meters 0.25 --far-meters 12 --direction reversed --depth-scale 1.25
```

The preview gives submitted physical distances of 0.3125 and 15 metres.
Use all three arguments alongside the standalone loader option.

```text
-ugevrDepth -ugevrDepthCheck=0.25,12,reversed -ugevrDepthScale=1.25
```

Supply one decimal multiplier from 0.5 through 2 at startup. The check must
still describe the **original** camera planes. The scheduler first verifies
the source calibration, then scales both depth endpoints together. It leaves
the D24 samples, color, eye transforms, IPD, tracking units and camera
projection unchanged. A surface originally decoded at 2 metres now decodes
at 2.5 metres. For reversed Z the native layer still orders the endpoints
by device value, with the farther distance at zero.

Invalid or unrepresentable ranges are refused. A change in the bound
tracking scale, clip calibration, direction, generation or attachments
requires drain. Restart without `-ugevrDepthScale` to restore identity and
keep the check. Remove both check and multiplier to restore ordinary depth
negotiation.

The [controlled 1.25× result](openxr-scaled-depth-probe.md#controlled-result-for-453)
used different clips from the command example above. The camera retained
0.05 m and 10 m while the submitted range became 0.0625 m to 12.5 m.
The same reversed D24 sample placed the 0.395 m marker at 0.49375 m
when decoded from the layer. This verifies the private scripted loader
on WARP for that setting. Other multipliers and external compositor
behavior remain outside this player result.

## Ownership and units

Both color targets request their own single-sample 24-bit depth attachments.
The native host checks both D3D11 descriptors. It copies D24/S8 directly.
For matching D32 float inputs with or without stencil, typed or typeless,
it copies each eye into private shader-readable storage and writes raw
device Z through a D24 depth view. The conversion uses the system
`d3dcompiler_47.dll`, reads each texel without filtering and restores
the immediate context after executing a deferred command list. The host
rejects mixed formats. Stencil values are outside the projection contract.
The scheduler captures the attachment identities before either draw and
checks both after each draw and at queue time. The handoff retains all four
textures on a single ticket tagged with generation, frame and display time.
The camera frusta and unadjusted depth calibration use the same clip planes.
Divide game-space distances by units per meter. The standalone route uses
one unit per meter. The offline chart exercises two.

Each swapchain has two array slices and an independent acquisition index.
Both waits must succeed on their first attempt to permit a projection.
A timed-out image gets one bounded cleanup wait. Release waited images
in reverse order when the session remains usable. A failed write or release
suppresses the entire projection. The scripted loader accepts the empty
end after both releases for teardown and marks the observation failed.
With depth enabled, missing or unsuccessful destruction of either swapchain,
space, session or instance leaves the host in `CleanupFailed`. This blocks
native release, managed retirement and replacement.

The host links one depth record to each located projection view with the
same rect and slice. Device depth spans zero to one. On reversed Z, the
distance at zero is the far clip and the distance at one is the near clip.
The float path quantizes once to D24. This assumes an ordinary perspective draw
whose depth attachment still describes the final color. Transparent objects,
depth-discarding passes and spatial postprocessing need separate validation.

## Offline checks

The depth contract exercises 0.5 with forward Z and 2 with reversed Z.
For each eye it compares the color and original D24 geometry with an
independent ray/plane intersection, then decodes each retained depth sample
using the endpoints observed at frame submission. The fixture also checks
resource replacement, changed source calibration and reset with a fresh owner.

Run from the repository root in Windows PowerShell.

```powershell
./scripts/Test-OpenXRDepth.ps1
./scripts/Test-OpenXRProbeLoader.ps1
./scripts/Test-UnityOpenXRProbe.ps1
./scripts/Test-UnityOpenXRProbeReport.ps1
```

The first test substitutes the Unity surface and drives the production
owner, scheduler, host and handoff through a private scripted loader on
CPU WARP. It intersects rays from asymmetric views with a known plane
and checks both waited arrays at release. It also covers capability fallback,
stale resources, skipped frames, timeouts, loss, failed release and drain.

The near-cutoff case combines the [profile near limit](session-controller.md#eye-projection-and-near-clipping)
and its temporary camera scope with the D24 owner inside the test.
Standalone OpenXR still reads the source camera clips and does not load
OpenVR profiles. At two game units per meter, a 0.25 m profile limit
shortens the original 0.5 m near plane. WARP clips a sloping quad against
each asymmetric frustum. The original view should be clear. With the limit
applied, each eye should show only the portion beyond 0.25 m.

For both Z directions, the loader compares each released color pixel and
cleared depth against independent ray intersections. It decodes visible
D24 samples with the submitted layer endpoints. An injected right-eye
exception must discard the pair and restore the source clips, active
target and render callback before drain. This is an offline contract
for the two components. The controlled player results below cover
different geometry.

The recalibration cases retain the same textures at 0.5 game units per meter.
They start with a plane at 2 meters on axis and clips at 0.25 and 12 meters.
The next prediction changes the clips to 0.5 and 8 meters. A private eye
callback changes a scalar clip plane while leaving its explicit matrix intact.
The owner checks the private camera against the source distances before each
draw, at pre-render and on return. The mismatch skips the entire prediction.
An edit that occurs and disappears between observations cannot be detected.

The rejected draw uses a 2.5-meter plane. The next valid prediction uses a
1.5-meter plane, so neither earlier image can satisfy the loader's independent
metric and color checks. Both forward and reversed Z runs check the released
D24 samples and compositor metadata. With an explicit metric check pinned,
a source clip change instead refuses the new pair before drawing. These are
offline stand-in results. They do not extend the controlled player evidence.

The second test exercises the controlled player's loader with a moving
marker and rejects swapped depth, stale depth, mixed formats and wrong reversal.
The remaining commands compile the player sources and check receipt handling.

## Retained failure at 4d57148

The tick 2 write was refused before the empty `xrEndFrame`. The scripted
loader rejected that end after both releases and then refused destruction
of depth, color and session. The old `Drained` phase only recorded completion
of the stop callback. The failed result and original package remain separate.
The original log lacks source descriptors. An R32G8X24 typeless pair reproduced
the same failure sequence on WARP, but the original player's backing format
remains unknown. The host now reports source DXGI formats and a local write
refusal independently of the XR call result.

## Retained observations at b86dd8f

The first player verified eight pairs with DXGI 19 on both inputs and D24
output. The wrapper lost the numeric runner exit, so the attempt failed.
The separate v2 attempt captured wrapper, runner and player exits of 1.
The probe exceeded 360 desktop passes with no host snapshot available
before drain. Cleanup reported tick 8 Submitted. Neither attempt passed
all criteria.

Only the matched-depth probe now synchronizes the render thread with a
one-pixel readback after each injector pass, including startup. This prevents
pending render work from consuming the desktop pass budget. Each submitted
pair must complete at its scheduled frame and display time, with the next
prediction issued, before the marker advances. The final empty prediction
still drains on disable. This synchronization is for observation only and
does not measure gameplay throughput.

## Scoped result and replay for #258

The 19 December 2026 standalone pilot used probe `71b7ee1` against
`e645fd6` with the frozen `b86dd8f` package. The private scripted loader
on D3D11 WARP 1414:008c verified eight ordered float-to-D24 stereo pairs
on passes 3 through 10, from DXGI 19 on both eyes. The host reported no
write refusal. Tick 10 drained as Skipped with zero destroy results.
Wrapper, runner and player exited zero. Cleanup found no owned processes.

The retained replay reproduced the same result. The integration review
checked all 17 probe inputs, both native libraries and differences in
the managed injector. This establishes the exercised D24 path only.
It does not establish identical managed binaries, other source formats,
external compositor behavior, hardware performance or game compatibility.
The three failures above remain separate. [OpenVR controller sessions](session-controller.md#eye-projection-and-near-clipping)
cannot select this standalone path or change its near plane.

## Exclusive controlled player procedure

Only the assigned validator may run the following command after review and
separate queue admission for the exact commit and package. Use a clean
disposable checkout, Unity 2019.4.31f1 (bd5abf232a62) with Windows Mono build
support, the reviewed development ZIP and its recorded SHA-256. Allow 360
seconds. Obtain explicit queue authorization for both the graphical D3D11
editor build on its approved adapter and the standalone D3D11 WARP player
with the private scripted loader. A null graphics device can strip the
white marker's shader passes. The editor and player each check that
`Unlit/Color` is supported and has at least one pass. The runner verifies
the editor's device and pass record before it launches the player.

```powershell
./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -MatchedDepth -InjectorArchive $archive -ArchiveSha256 $sha256
```

Require a zero exit and a passing result under `evidence/unity-openxr-*`.
Require one matching DXGI source record with `writeRefusal=none` before
injector cleanup. Retain the eight `OPENXR_PROBE_DEPTH_PAIR` lines with
their frame, display time and pass number. Prior authorizations are consumed.
Any replacement needs independent review and explicit new authorization
for its exact commit and package.
Retain both engine revisions, both renderers and pass counts, the selected
Microsoft WARP player device 1414:008c,
package, binary, source and log hashes, distribution manifest and process
cleanup outcome. The loader must verify eight released color/depth pairs,
the moving cube at 0.395 m, clear background, reversed Z at 0.05 and 10 m,
matching projection metadata and destruction of the depth swapchain before
color. The final prediction drains empty at tick 10. Stop on the first
discrepancy. This checks the scripted OpenXR route only.

The earlier capture-only attempt at `68127f7` remains a receipt failure.
Its corrected offline replay in `9c46eba` covered the capture chart.
External compositor acceptance and physical display behavior remain open.
