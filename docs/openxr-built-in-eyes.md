# OpenXR Built-in eye producer (#43)

OpenXRBuiltInEyes is compiled into the net35 injector and has no live call site.
It covers a single perspective desktop camera with a full color or skybox
clear in the Built-in pipeline. The owner supplies a CameraLifetime selection,
an initialized TrackingOrigin, positive game units per meter, game tilt policy,
a [scheduler](openxr-d3d11-scheduler.md) and two dedicated RenderTextures.
Use the token from CameraLifetime.Select. The owner handles calibration,
recenter and selection changes. No fallback camera is chosen.

## Ordering and lifetime

Call producer.Pump(token) once per Unity main-thread pass outside camera
render callbacks. Use only this producer for that scheduler. A tick without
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

Supply distinct created 2D ARGB32 or BGRA32 targets with depth, no MSAA
or mipmaps, matching sRGB and predicted size. The owner must ensure exact
[transfer compatibility](openxr-d3d11-transfer.md), including device,
DXGI format, orientation and color encoding. Keep the producer, scheduler,
bootstrap, module and textures alive. Never externally write, resize or
release the pair during the lease. On resize, stop or Pump exception, call
producer.TryDrain on successive passes until true before retiring resources
or constructing a replacement. Only the private camera object is destroyed
by the producer. Preserve the scheduler's final status and fence callbacks
before unloading. A submitted pass reports scheduling only.

## Desktop evidence

Run `./scripts/Test-OpenXRBuiltInEyes.ps1` with Windows PowerShell.
The controlled surface substitutes Unity, the pipeline flag and native host.
It compiles the production selection, scheduler, handoff, stereo math and
producer. It records render and event order, checks frame identity, cant,
frusta, scale and calibration, exercises stale selection, target and camera
changes, and checks exception cleanup and delayed drain. Run
`./scripts/Test-OpenXRStereo.ps1` for the independent math fixtures.

Compile the production project separately for each Managed directory with
`dotnet build src/UnityVRInjector.csproj -c Release -t:Rebuild "-p:GameManaged=<directory>"`.
Compilation does not establish runtime availability of the scheduler's
reflected plugin APIs. No game, actual Unity rendering, native runtime,
physical device, headset, recovery or compatibility result is claimed.
