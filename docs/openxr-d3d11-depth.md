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
standalone D3D11 Mono route. For example, these arguments require
a 5 cm near plane, a 10 m far plane and reversed Z.

```text
-ugevrDepth -ugevrDepthCheck=0.05,10,reversed
```

Use these alongside the existing `-ugevrOpenXR` loader option. Specify
positive decimal metres with a dot, near first and far second even on
reversed Z. The last field is `forward` or `reversed`. Supply each flag
once. Change the expectation by restarting the player. Omit the check
to restore ordinary `-ugevrDepth` negotiation and color fallback.

With `Rendering.EyeNearClipLimitMeters` or `-ugevrEyeFarClipMeters=N`,
supply the effective capped eye distances. Both eyes use the same limits
and the desktop camera keeps its own planes. The check rejects a collapsed
range or a far plane that the projection cannot represent.

Before drawing either eye of each prediction, the check compares the
eye planes converted to metres with the supplied single-precision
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

## Verifying an SRP resolve

For the supported URP and HDRP passes the injector clears the eye depth
before each camera draw and checks the rendering camera against the predicted
target, projection and clip planes. After the draw the native render thread
reads back both actual depth textures. Each must contain varying device Z,
including an interior sample. Clear-only buffers, uniform scenes, endpoint-only
masks and invalid float samples fail closed. With depth alone these produce
a depth write diagnostic. With SpaceWarp active, the host can submit color
without either depth or motion for that pair.
This conservative test can reject a legitimate empty view. It adds a synchronous
GPU readback per eye and cannot establish correspondence for arbitrary custom
postprocessing. Run `scripts/Test-OpenXRSrpDepth.ps1` for the scripted WARP test.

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
Divide game-space distances by units per meter. The standalone route defaults to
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

The test substitutes the Unity surface and drives the production
owner, scheduler, host and handoff through a scripted test loader on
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
for the two components.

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
offline stand-in results. Verify real compositor behavior separately.

## Application SpaceWarp

The [standalone opt-in](openxr-d3d11-host.md#experimental-application-spacewarp)
uses the existing render-thread session. It needs neither `-ugevrDepth`
nor `UGEVR_OPENXR_DEPTH_SUBMIT`. The latter belongs to a separate
external-provider ABI that has no session handles in the Mono injector.
A non-unit `-ugevrDepthScale` disables SpaceWarp to keep its clip metadata
consistent with the rendered projection.

Following the [Khronos extension specification](https://github.com/KhronosGroup/OpenXR-Docs/blob/main/specification/sources/chapters/extensions/fb/fb_space_warp.adoc),
the host queries `XrSystemSpaceWarpPropertiesFB` and allocates two sampled
stereo arrays at the recommended motion resolution. The motion array uses
RGBA16F. The dedicated depth array uses D32F, D24S8 or D16 in preference
order. KHR depth, when enabled, retains its own full-size swapchain.
The host releases all acquired and successfully waited images before
submission. Failed runtime calls follow the frame loop's timeout and
session retirement rules. Session shutdown and replacement discard
private history and destroy the auxiliary chains.

Built-in uses a separate persistent camera per eye. Before image effects,
a command buffer binds Unity's motion target and schedules a render-thread
copy tagged with the prediction and eye. Only eye-sized, single-sample
RG16F or RG32F views from this pass qualify. The converter assumes the
[Built-in D3D screen UV convention](https://github.com/TwoTailsGames/Unity-Built-in-Shaders/blob/master/DefaultResourcesExtra/Internal-MotionVectors.shader)
of current minus previous, with positive Y down. It writes twice X and
negative twice Y, plus current depth minus reprojected previous depth.
Out-of-bounds samples and depth jumps above 0.15 use zero Z motion.
The same point sample supplies the dedicated depth image. Both depth
ranges use 0 to 1, with metric clip distances swapped for reversed Z.

The app delta is the current LOCAL-to-world transform relative to its
previous value. It includes calibrated offsets and game locomotion,
excludes tracked head movement and reflects Unity Z into OpenXR coordinates.
A stationary app sends identity. A new camera or generation, recenter,
pause, tracking loss, skipped prediction, changed frustum or clip range,
display gap over 100 ms, or pose jump over 1 m or 45 degrees breaks
continuity. Missing, duplicate or incompatible captures and failed
conversion omit both SpaceWarp nodes. A clean pair primes history before
submission resumes. These thresholds are conservative heuristics. A game
cut with no observable camera or transform change can escape detection.

On SRP, URP uses two persistent predicted cameras and copies the base
camera's rendering settings without copying temporal history. HDRP uses
its existing private history cameras. Each draw must publish a fresh
`_MotionVectorTexture` or `_CameraMotionVectorsTexture` in the same
screen UV convention. The injector restores the previous global bindings
after each draw. An absent pass, an expired temporary, conflicting globals
or an unsupported texture leaves stereo and any verified KHR depth intact.
The render thread checks the motion view and its bound eye depth attachment
against the queued pair. It verifies the [SRP resolve](#verifying-an-srp-resolve)
even if KHR depth was not requested. This adds synchronous GPU readback.

The D3D12 external handoff also
requires `UGEVR_OPENXR_DEPTH_HANDOFF=1` and the SpaceWarp environment
opt-in. It checks supplied RGBA16F vectors, released images, app delta
and continuity. It has no built-in Unity motion converter or automatic
SpaceWarp producer.

Run `scripts/Test-OpenXRSpaceWarp.ps1` for scripted OpenXR negotiation,
D3D11 WARP pixel readback, release ordering, failure and resize checks.
`scripts/Test-OpenXRStereo.ps1` covers calibration math and opt-in precedence.
`scripts/Test-OpenXRBuiltInEyes.ps1` exercises managed motion admission
and steady-state allocations. These offline checks do not verify the
Unity render event, game shaders or a real compositor.
On a supported headset, check stationary scenery during head turns and
smooth game movement, then pause, switch cameras and resume. Confirm
the first frame after each discontinuity omits both nodes and check
runtime extrapolation telemetry before judging motion quality.
