# OpenXR Built-in eye producer (#43)

The net35 injector selects OpenXRBuiltInOwner through [explicit standalone startup](openxr-d3d11-host.md#standalone-injector-startup). The supported source
is one perspective desktop camera with a full color or skybox clear.

The standalone injector defaults to `SuppressRedundantDesktopRender = true`
under `[Rendering]`. A submitted stereo pair can skip one automatic desktop
scene draw. Pending or skipped pairs leave the desktop camera available.
The window can show a stale image. Set the option to `false` and restart
to keep normal desktop rendering.

## Controlled player contract

1. On the Unity main thread, reserve OpenXR exclusively before constructing
   the owner. Keep OpenVR disabled until drain completes. Pass a live,
   side-effect-free reservation check that returns false if OpenVR is selected,
   starting or active. The owner also reserves the existing UGEVR startup
   marker across plugin copies in this Unity domain before allocating anything.
   Another owner or the OpenVR injector cannot start until this owner has
   released the scheduler and retired its targets. Failed construction returns
   the reservation after cleanup. OpenVR startup keeps its marker even after
   disable or destruction because queued work may survive. The external check
   still covers other domains and third-party runtime owners. This class
   does not probe or start OpenVR. Supply a canonical absolute drive
   path to a trusted openxr_loader.dll. The coordinator establishes trust in
   the directory and file. No loader discovery or fallback runs.
2. Construct once with
   `new OpenXRBuiltInOwner(trustedLoader, ownsExclusiveRoute, unitsPerMeter, retainGameTilt)`.
   Use positive finite scale. Construction requires Built-in D3D11 and creates
   a 1x1 bootstrap before reserving the [scheduler](openxr-d3d11-scheduler.md).
   A constructor exception leaves no owner to pump.
3. Call `owner.Pump(selectedDesktopCamera)` once per main-thread pass outside
   camera callbacks. Pass null during camera gaps. Never pump the producer or
   scheduler separately. The first valid stereo prediction per generation captures position
   and yaw even during a camera gap. Camera switches preserve calibration
   within a generation. Session restart and a [timed LOCAL change](openxr-d3d11-session.md#timed-local-space-changes) start a new one.
   The first selected valid pair allocates two dedicated depth-backed,
   linear ARGB32 targets at the predicted dimensions. The requested DXGI
   format is 28. Linear and Gamma projects allow a [negotiated sRGB fallback](openxr-d3d11-host.md)
   if 28 is absent. Native validation checks the actual resource storage.
4. Inspect LastPass, Submitted, Skipped, Calibrated, Stopping, Failure and
   Drained. Counts describe returned scheduling results. Use
   `owner.Read(out status)` for the [native snapshot](openxr-d3d11-host.md),
   including actual outcomes and teardown results. False means unavailable.
   Capture failure details before stop and the cached final snapshot after
   drain. A failed host, refused completion, lost reservation, changed lease
   or render exception stops pumping and throws. Log the exception.
5. For normal stop or a Pump failure, call `owner.TryDrain()` on successive
   main-thread passes until true. Do this while the render stream still runs.
   False or an exception requires keeping the owner, reservation and module
   alive and retrying on a later pass. Never resume Pump. Only verified native
   drain and token release allow texture retirement, including partial
   allocations. If the stream disappears, retain ownership. Fence outstanding
   callbacks before unloading the module. Construct a fresh owner for resize
   or recovery only after successful drain.

## Ordering and lifetime

The owner passes the CameraLifetime token and decoded stereo pair directly
to the producer inside the scheduler callback. A tick without
a prediction performs no camera work. The RecordEyes delegate prepares both
[views](openxr-stereo.md) from one prediction and one desktop anchor before
the first render. Each uses its own reflected rotation, translation and
asymmetric near-plane bounds. The rig uses the source transform as its anchor.
Custom game view matrices and lens effects are outside this route.

Unlike buffered drawing, Camera.Render issues immediate Unity work. Both
renders happen before the scheduler executes its completion and tick buffer.
The delegate never retains or executes the buffer. This requires Unity to
order the camera writes and plugin event on the same D3D11 owner stream.
That ordering still needs controlled Unity evidence. A skip discards the
pair for submission but cannot undo writes to the dedicated textures.

A private disabled camera copies camera settings once per pair. It leaves
the original camera and its automatic or custom matrix modes alone. It
does not clone scripts, command buffers, skybox components, image effects,
viewmodels or overlay stacks. The producer observes pre-render state,
rechecks selection, source and both native texture identities after each draw,
detaches its callback and target and
restores RenderTexture.active even after exceptions. Global game callbacks
can still affect a render. The checks cannot detect all transient changes.

The owner keeps both dedicated targets alive through drain. Never externally
write, resize or release them. Verify [transfer compatibility](openxr-d3d11-transfer.md),
including device, DXGI format, orientation and color encoding, in the controlled
player. The producer destroys its private camera after scheduler release.
The owner then retires the targets and bootstrap.

## Desktop evidence

Run `./scripts/Test-OpenXRBuiltInEyes.ps1` with Windows PowerShell.
The controlled surface substitutes Unity, the pipeline flag and native host.
It compiles the production selection, scheduler, handoff, stereo math and
producer. It records render and event order, checks frame identity, cant,
frusta, scale and calibration, exercises stale selection, target and camera
changes, and checks exception cleanup and delayed drain. Owner checks cover
exclusive admission, camera gaps, one take per pass, calibration, partial
allocation, resize, resource replacement, interrupted stop and refused release. Run
`./scripts/Test-OpenXRStereo.ps1` for the independent math fixtures.

Compile the production project separately for each Managed directory with
`dotnet build src/UnityVRInjector.csproj -c Release -t:Rebuild "-p:GameManaged=<directory>"`.
Compilation does not establish runtime availability of the scheduler's
reflected plugin APIs. No game, actual Unity rendering, native runtime,
physical device, headset, recovery or compatibility result is claimed.
