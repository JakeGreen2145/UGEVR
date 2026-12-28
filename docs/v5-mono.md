# Standalone Mono v5 D3D12 overlay

This experimental package targets a trusted Windows x64 Unity 2019.4.31f1
Mono player using the Built-in pipeline, linear color and Direct3D 12. It
provides automatic desktop camera selection and stereo head tracking at one
world unit per metre. Controller input is disabled by default. The package
omits depth composition, external pose services and the runtime loader.

To opt into controller sampling, set `UGEVR_NATIVE_INPUT_ROUTING` to
`gamepad`, `kbm` or `hybrid` before startup. V5 uses the shared OpenXR
Touch and Index action set and forwards sticks, triggers, squeezes and
primary buttons to the native input coordinator. Both hands must be tracked.
Loss of focus or a stale prediction releases input. This requires a runtime
that accepts the action set. An attachment failure stops the session.
The shared input host can apply controller profiles and comfort settings.
V5 supplies no haptic output or hand pose feed to that host. Game consumption
of the sampled actions remains unverified.

The normal build does not enable the V5 injector hooks. In this standalone
build the injector stays idle without the explicit option. BepInEx still
starts when the overlay is present.

## Build and placement

From a checkout with the pinned BepInEx 5.4.23.5 x64 archive and its prepared
vendor files, the pinned Unity editor references, .NET SDK and MSVC tools,
run the following in PowerShell. Substitute the exact player data folder name
and a fresh output location.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Package-V5Mono.ps1 -DataFolder Example_Data -Destination C:\Builds\ExampleV5
```

The output directory and sibling zip contain an overlay. Use a private copy of
a compatible player you control. Check for path collisions before copying any
files beside the player executable. Keep its original data folder intact.
The native plugin belongs at `Example_Data/Plugins/x86_64/UgevrV5Transport.dll`
and the managed plugin at `BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll`.
Do not combine with other injector installations, preloaders or runtime owners.
To reverse installation, close the player and discard the private copy. The
package script never edits a player, driver or runtime selection.

## Explicit startup

For a separately authorized host, the standalone option is
`-ugevrOpenXRV5 "C:\Trusted\openxr_loader.dll"`. Supply an absolute path to
a trusted x64 OpenXR loader. The path selects executable code. Verify it
before use. The player must already be running D3D12. There is no automatic
loader search, runtime switching or scripted fallback.

The default route uses single-sample eyes. An experimental alternative for
a separately authorized host is `-ugevrOpenXRV5MSAA4x "C:\Trusted\openxr_loader.dll"`.
Choose exactly one startup option. The 4× choice belongs to the loader
instance and survives session replacement. It requires a forward camera
and two linear RGBA8 eyes with four samples, quality zero and direct
multisample binding. Only the hidden camera enables MSAA. The desktop
camera and global quality settings are left alone. Unsupported descriptors,
sample downgrades and missing resolve support refuse the binding. There
is no single-sample fallback.

### Optional eye resolution

Add `-ugevrV5EyeScale=0.75` or `-ugevrV5EyeScale=1.25` to either loader
option to change the linear pixel dimensions of both eyes. Use one decimal
factor from 0.25 through 2 with a leading digit, a period for any fractional
part and at most three fractional digits. Omitting the option or using
`1` keeps the original common recommended size, capped by D3D12.

For other factors the host takes the smaller recommended width and the
smaller recommended height across the two views. It scales each dimension
once and rounds to the nearest pixel, with ties upward. It refuses a zero
dimension or a size above either view's maximum or the device limit. A new
recommendation uses the same factor after the old targets retire. The
runtime's per-eye field of view and the tracking scale stay unchanged.
Rounding can change the target aspect ratio slightly on odd dimensions.

Look for `UGEVR_V5_MONO extent` at each binding. For example, at a common
128×64 recommendation and a factor of 0.75 the log includes
`recommended=128x64 allocated=96x48 scaleMilli=750`. Remove the scale
argument on the next launch to restore default sizing.

### Startup checks

Any other UGEVR option, a controller session, another Unity domain owner,
active Unity XR, an already loaded OpenVR or OpenXR loader, or an unsupported
graphics configuration refuses startup. Unity must register the native
plugin and offer v5 on its GL render callback. A player which only exposes
a raw native DLL without UnityPluginLoad cannot use this route.

The owner waits for a live desktop camera and follows the injector's normal
main-camera and fallback selection. It requires a perspective camera clearing
color or skybox. The session requests LOCAL space, opaque primary stereo and
two RGBA8 UNORM array slices. The binding uses a private direct queue from
the camera texture device. The runtime's adapter LUID, feature level, format
and image requirements must agree. The transport never requests a Unity
queue pointer.

A disabled hidden camera renders the two predicted views. Only one pair can
be outstanding. A completed Unity frame fence gates consumption, then a
separate private fence gates retirement. The desktop target and current
camera are restored. Explicit session loss can use the existing resize
drain and rebind once per activation. It consumes one of the replacement
slots below. The lost pair does not count as submitted. Scene or camera
replacement and other runtime failures stop this binding. A 30-second startup or pair deadline is checked between
updates. Blocking runtime calls cannot be interrupted by that deadline.

Once both fences clear, the same LateUpdate can predict and stage the next
pair. A pending fence still blocks reuse. In the BepInEx `[Rendering]` section,
`RuntimePacing` defaults to `true`. Once a completed pair is followed by a
new submission, V5 releases desktop VSync and the frame cap. It restores
owned settings on suspension or shutdown and yields to game edits.
`SuppressRedundantDesktopRender` defaults to `true`. A retired pair can skip
one primary desktop scene draw while stereo continues. A pending fence
cannot repeat the skip. The camera is restored before the next eye render.
The desktop image may be stale. Set `SuppressRedundantDesktopRender = false`
under `[Rendering]` and restart for normal desktop draws.

Inspect the BepInEx log for `UGEVR_V5_MONO` startup, refusal, submitted-pair
and drain messages. Disable or quit cancels outstanding work, orders the GL
cleanup marker and releases the instance and loader only after retirement.
If cleanup cannot be confirmed, the lease stays rooted until process exit.
Restart the player for another binding.

## Eye resize and graphics reset

The packaged owner checks the recommended stereo size every 60 retired
pairs. A desktop window resize alone does not set the XR eye size. At each
update boundary the owner also checks for lost or replaced eye textures,
device removal and Unity graphics generation changes.

The Mono owner reads Unity's fullscreen mode without changing it. A mode
change between updates retires the current binding even when the eye
addresses and sizes still match. Changes during the same drain use the
latest mode at allocation. A transition inside an eye render cancels the
pair and stops stereo. Recovery uses the runtime recommendation and the
original eye scale, independent of desktop dimensions.

The producer also checks its captured device and frame fence before
reporting a generation. A failed removal check or the all-ones completion
sentinel invalidates that generation without waiting for Unity notification.
An unrecorded callback must still return. If submission already occurred,
an ambiguous completion keeps the original ticket pinned.

The desktop remains active while recovery suspends prediction. An
unsubmitted pair is canceled and its original callback and fence must
retire. A submitted private copy must complete before session teardown.
After device loss, Unity must provide a new valid v5 generation. A fresh
GL event confirms the render thread before a new binding. The owner
rebuilds the private queue, session, swapchain and both eyes on the same
loader and instance. The next valid pose establishes a new tracking origin.
Look for `UGEVR_V5_MONO rebound` with a higher texture revision.

Each recovery allows 120 pending updates within the existing pair deadline.
Three replacements are allowed per activation. A fourth request, invalid
extent, failed binding, ownership change or fault during rendering stops
stereo. An uncertain fence never licenses a replacement. If Unity cannot
provide a healthy generation or teardown stalls, inspect the drain messages
and restart the player. Do not induce physical device loss.

For offline controls, run `python -B -m unittest diagnostics.UnityV5Mono.test_observe.Package`.
The harness changes a simulated fullscreen mode before producer retirement,
while the private queue is held and inside the first eye render. It also
signals the sentinel on an idle stand-in WARP fence before callback delivery,
then requires a replacement generation and fresh render-thread confirmation.
These cases do not change the system display or remove a device.

## Runtime limits

Single-sample eyes remain the default. Verify multisampling, resolution
changes, compositor acceptance and headset presentation separately for
each player and runtime.
