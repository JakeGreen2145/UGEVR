# Managed OpenXR D3D11 host (#43)

The x64 development package can include this host with `-IncludeOpenXRHost`.
The optional package places `payload/UGEVR.OpenXR.dll` beside the player
and shares the same managed injector as OpenVR. The build checks the base
host and hidden-area exports without loading the DLL. No OpenXR loader is bundled.
See [pose SDK v1](openxr-d3d11-pose.md) for optional delivery of the
tracking-space head used by each scheduled stereo pair.

## Production native build

From a Windows x64 checkout with Visual Studio C++ tools, a Windows SDK,
.NET 10 and `tar.exe`, run

```powershell
.\scripts\Fetch-Dependencies.ps1
.\scripts\Build-ProductionRuntimes.ps1 -OutputDirectory build\runtimes
.\tests\RuntimeSelection\Test-ProductionRuntimes.ps1 -OutputDirectory build\runtimes
```

The builder downloads and verifies pinned Unity headers and Lua 5.4.8.
It checks PE architecture and ABI exports before copying these six DLLs
into the output directory. Use an empty directory or a previous build.

| DLL | Role |
| --- | --- |
| `UnityVRRenderBridge.dll` | D3D11 OpenVR bridge. Deploy the matching `openvr_api.dll` separately. |
| `UgevrD3D11NvapiVrs.dll` | D3D11 NVAPI variable rate shading |
| `UGEVR.OpenXR.dll` | D3D11 host with pose publishing, actions, gaze and native input |
| `UgevrUnityD3D12.dll` | Unity v7 graphics plugin with OpenVR and OpenXR scheduler exports |
| `UgevrLuaBridge.dll` | Restricted Lua pose and action adapters. The older SDK sample imports the pose adapter as `UGEVRLuaPose.dll`. |


These are native build outputs. Supply the managed injector and loader separately.
The presence of the Lua DLL grants no script approval. Retain the applicable
third-party notices when distributing these files.

## Runtime selection

For Windows x64 Mono D3D11, put `UGEVR.OpenXR.dll` beside the player.
Controller `launch` and `inspect` accept `--runtime auto|openxr|openvr`.
The CLI takes precedence over the controller profile. For direct launches,
the injector reads the same setting from its BepInEx config.

```ini
[Rendering]
Runtime = auto
```

* `auto` is the default. It checks `XR_RUNTIME_JSON` first, then the
  64-bit `HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime` value if the
  variable is unset. A missing override file disables automatic OpenXR
  selection. The manifest must be an existing local JSON file. The OpenXR
  loader validates its contents. Without the manifest, host or loader,
  auto selects OpenVR.
* `openxr` requires the host and a loader. It leaves runtime negotiation
  to the loader. Explicit failures never start OpenVR.
* `openvr` skips discovery. Use it for OpenVR-specific presets, providers,
  custom profile values and live commands. Auto keeps those launches on
  OpenVR. An explicit OpenXR request with incompatible options is refused.

Discovery checks for `openxr_loader.dll` beside the host, then in the system
directory and standard SteamVR, Oculus and Virtual Desktop Streamer install
directories. It never searches PATH or follows a manifest's runtime-library
field as a loader. Use trusted installations only. The loader executes inside
the player. The player flag `-ugevrOpenXR` selects OpenXR with discovery.
For a deterministic override use `-ugevrOpenXR "C:\trusted\openxr_loader.dll"`.
Malformed paths or incompatible graphics refuse startup.

Controller OpenXR launches use the standalone reporting identity. Status and
stop are available. Readiness requires a confirmed stereo submission.

### Unity payload selection

Inspection reports `runtime_selection` separately from compatibility. For monolithic
Unity 5.2 through 5.6 or 2017.1 Mono players, [build the optional injector](contributor-build.md#optional-monolithic-mono-injector)
against the selected player's managed assemblies. The Windows release uses
modular Unity stubs and omits the legacy assembly. For controller-only use,
copy the matching Mono payload directory to a private location outside the
package. In that copy, place `UnityVRInjector.V5.dll` next to `UnityVRInjector.dll`
under `BepInEx/plugins/UnityVRInjector`. Pass the copy as `--distribution-root`.
The Windows desktop verifies every file against `distribution.yaml`. Desktop use
requires a custom package whose generated manifest includes both variants
and their hashes. Leave the original package and its manifest intact.

The controller compares the injector's recorded
`UnityEngine.dll` SHA-256 with the inspected build. Transient deployment and
Frame preparation stage only the selected assembly as `UnityVRInjector.dll`.
Prepared installations should already contain only the selected assembly.

The monolithic injector requires D3D11. OpenXR also requires both
[scheduler declarations](installed-player-inspection.md#engine-adapter-preflight)
in the engine assembly. When these are missing, automatic selection uses
OpenVR. An explicit unsupported selection reports `runtime_selection.refusal`.
Proton x86 Mono uses OpenVR and D3D11. On Unity 5.2 and 5.3, Frame and the
SteamOS desktop leave the default preset empty because the texture-copy
operation is unavailable. The separate [V5 transport](v5-mono.md)
targets Unity 2019.4.31f1's graphics interface.

`--game-arg -force-d3d12` previews D3D12 selection. Installed files alone
cannot establish the live graphics API. Transient Mono deployment places the
D3D12 plugin under `<game>_Data/Plugins/x86_64` for Unity initialization.
The injector checks the running graphics API and plugin generation before
any D3D11 submission. **Live D3D12 stereo is unavailable in the stock Mono
camera loop.** The [D3D12 scheduler](unity-d3d12-plugin.md) needs an owner
that verifies queue access, eye resource states and callback retirement.
The OpenVR route also needs compositor retirement evidence. WARP checks
exercise these contracts with controlled owners.

## Standalone injector startup

The standalone route defaults to one game unit per metre and retained game tilt.
Set `Tracking.UnitsPerMeter` and `Tracking.RetainGamePitchAndRoll` in BepInEx
to change the initial values.
Each LateUpdate selects a valid desktop main camera or the highest-depth
eligible fallback. It uses the owner and sequential stereo scheduler below.
OpenVR controller commands, presets and camera stacks are outside this route.
The optional [Steam Frame launch](steam-frame.md) uses a separate reporting identity. Disable, destruction and application quit are terminal, including
during recovery. A one-pixel readback flushes the queued drain on the Unity
thread. If acknowledgement fails, retain resources and restart the player.
If instance destruction fails, the Unity domain remains reserved until process exit. This refusal was checked offline after the controlled run.
Inspect the BepInEx log for startup refusal, host failure and independent
cleanup results. A drain by itself does not prove successful projection.

### Quick Settings and screen-camera HUD

Enable `Input.EnableQuickSettings` and press F10 to toggle the stereo panel.
Use the arrow keys and Enter to navigate, or Escape to close it. With an
action-enabled package (`-IncludeOpenXRHost -IncludeOpenXRActions`), release
both primary buttons, then press them together. Use the right stick and
trigger to navigate and select. Scripted paired-action sessions keep the
keyboard route. Scale and tilt apply to the next eye pair. Choose **Save
tracking settings** to persist those two values in BepInEx. A pinned metric
depth check still rejects a tracking scale change.

For Built-in cameras, set `UI.CaptureScreenCameraCanvases=true`. The isolated
HUD pass borrows screen-camera and overlay roots on the selected display,
copies only visible projected root rectangles and restores desktop layout
and layers. Set `UI.OverlayFollow` to `Fixed` or `HeadFollow`. Quick Settings
can change placement, distance and width for the current run.

### Eye rendering

With `Rendering.HiddenAreaMesh` enabled (the default), the injector uses
`XR_KHR_visibility_mask` when available. It tries the bundled shader first.
If Unity rejects it, the host stages the mask for a D3D11 depth-only draw
on Unity's render thread. Look for `HIDDEN_AREA` with `mode=managed` or
`mode=nativeD3D11`. Missing masks or fallback exports leave the eye unmasked.

[Dynamic resolution](injector-session-protocol.md#vr-quality-and-dynamic-resolution)
is opt-in. Built-in, URP and HDRP can draw into a scaled pair and blit each
eye once into the leased linear ARGB32 textures before submission. Matched
depth stays at base resolution because the color blit leaves D24 untouched.
Only confirmed submissions feed the timing controller. A replacement session
starts with a fresh clock and pool.

### Experimental SRP cameras

Unity 2019.4.31f1 players can select one URP 7 or HDRP 7 scene camera.
Set `Rendering.CameraViewport` to the exact display and normalized rectangle
(for example `0,0,0,1,1`) and enable the matching `UseUniversalCameraPass`
or `UseHighDefinitionCameraPass`. URP requires a base camera without
post-processing or overlays. HDRP uses separate persistent cameras for
the two TAA histories. Both paths validate the pipeline asset, clip
distances, matrices and camera callbacks for each draw.

To request shared culling and shadow generation, enable both
`SrpUnifiedCoordinator` and `SrpStereoReuse`. Missing or incompatible
hooks leave per-eye rendering in place. With matched depth enabled,
the host verifies the resolved depth of each eye before projection.
With depth alone, a color-only resolve or unverified attachment stops
that generation. When Application SpaceWarp is active, the host can
keep color and omit the unverified depth and motion layers for that pair.

### Optional matched depth

Add `-ugevrDepth` alongside `-ugevrOpenXR` to request matched depth in
the packaged Mono D3D11 route. The default sends color only.
The host uses `XR_KHR_composition_layer_depth` when the runtime advertises
it and offers D24 UNORM with S8. The first prediction logs whether the host
enabled depth or continued with color only. See the
[depth contract and validation procedure](openxr-d3d11-depth.md).

### Experimental Application SpaceWarp

Set `OpenXrSpaceWarp = true` in the BepInEx `[Rendering]` section and
restart the standalone Mono D3D11 player. It defaults to false. Built-in
and the [supported URP and HDRP camera passes](#experimental-srp-cameras)
can request it. SRP also needs a motion pass that publishes compatible
vectors for each eye. The camera flags alone cannot create that pass.
`UGEVR_OPENXR_SPACE_WARP=1` or `true` enables it for the process.
`0`, `false` or any other nonempty value disables it. The managed injector
and host DLL must come from the same build.

Search the player log for `OPENXR_SPACE_WARP`. The first prediction
reports availability. A ready session still needs a continuous pair of
verified captures. The first successful stereo submission reports acceptance
by `xrEndFrame`. Only runtime telemetry can establish whether extrapolation
actually ran. No frame rate or pacing change is requested.

Quest Link, Virtual Desktop and Steam Link have **no live verification**
here. The active OpenXR runtime must advertise `XR_FB_space_warp` and
supply usable D3D11 formats and dimensions. If unavailable, ordinary
stereo and independently requested KHR depth remain available.
See [capture, calibration and offline coverage](openxr-d3d11-depth.md#application-spacewarp).

### Checking a runtime's color formats

Deploy the managed injector and native DLL from the same build. The Built-in
owner requests linear ARGB32 eye views. Inspect the active Unity color
space, the ordered `xrEnumerateSwapchainFormats` list and the actual
`xrCreateSwapchain` format in a trusted runtime trace.

* If DXGI 28 is available, expect 28 and byte copies, even if 29 comes first.
* Without 28, a Linear project can use the first advertised 29 (RGBA sRGB)
  or 91 (BGRA sRGB). The scheduler opts in through `UgevrXr11CreateLinearScene`.
  Keep camera output linear. Custom effects that already apply a display
  transfer function are outside this contract. The host cannot detect them.
* Gamma projects opt in through `UgevrXr11CreateGammaScene`. When 28 is
  absent, prefer 29 over 91 even if 91 comes first. The non-sRGB eye views already
  contain display codes. Copy them for 29 or pack BGRA through a private
  UNORM array for 91. Neither path applies a second transfer curve.
* Unknown projects and producers without opt-in still require 28. An unsupported
  list produces stage 15 (Formats), failure -26, before space or swapchain
  creation. Stage 11 (Images) with -26 means incompatible runtime storage.
  At that stage -8 means conversion setup was unavailable. Check feature
  level 10+, deferred context support and the system D3DCompiler_47 DLL.
* Check for `Submitted` after the callback. For paths requiring a draw,
  an eye without shader-resource binding uses a private sampling texture. Capture the first
  failure and all four cleanup results. Do not infer color accuracy from
  successful projection.

The scheduler fixture covers scripted negotiation and
CPU WARP [readback](openxr-d3d11-transfer.md). For a controlled player
check, use a Linear scene with distinct RGB midtones in each eye and a
loader offering only 29, then only 91. Compare the waited slices before
release with the expected channel order and sRGB values. A linear byte of
128 should become about 188. Repeat both offers with Gamma. The byte must stay
128 and the alpha codes must be exact. A lone 87 must still be refused.
The stock black/white probe offers 28 and cannot establish this conversion.
External runtime and physical presentation remain unverified.

### One standalone session replacement

The injector permits one replacement per activation. It can recover a
verified session loss or a prediction with a new valid eye size. Resize
skips the prediction, drains the old owner and requires clean destruction
before allocating a new pair. A changed texture pointer alone is fatal.
Losing focus or timing out while waiting for a render tick releases desktop
pacing and suppression. A healthy focused pair can reacquire them.

For session loss, the following checks apply.
The failed host must request `Session`, have invalidated its generation and
report either a `LOSS_PENDING` state event without an error or a frame result
of `XR_SESSION_LOSS_PENDING` or `XR_ERROR_SESSION_LOST`. A session restart
request alone can also mean lost events or a protocol error. Those cases,
device or instance loss, exit, other pump failures and a second loss stop
the route without OpenVR fallback. Restart the player to try again.

The old host must acknowledge drain and release its slot. Color, space,
session and instance destruction must each report success. Missing or failed
cleanup results during replacement keep the domain reserved. The final
snapshot must still identify the same loss. The injector checks for Unity XR
activity and continued ownership again before creating a new owner with the
same loader and uninterrupted domain reservation. The next pass selects the
desktop camera again. The new owner starts uncalibrated with a new bootstrap
and allocates a fresh eye pair on demand.

Run `scripts/Test-OpenXRInjectorRecovery.ps1` for the offline injector,
owner and scheduler contract with a scripted host and Unity surface. It
checks fresh stereo after loss, exclusion, cancellation, repeat loss and
cleanup refusals. This does not exercise a real render thread, player,
graphics device or external runtime.

## Host API

Build OpenXRD3D11Host.cpp with the [handoff](openxr-d3d11-handoff.md) and
its dependencies in UGEVR.OpenXR.dll. Compile OpenXRD3D11Host.cs and
OpenXRD3D11Handoff.cs into the same managed assembly as the caller. Use only
the host methods for this route. The older handoff exports expect raw pointers
and cannot accept host tokens.

## Unity caller

Use one managed producer and a D3D11 render stream with a stable immediate
context owner. Supply a trusted absolute path to openxr_loader.dll, a live
Unity Texture2D or RenderTexture native pointer from that device, and an
explicit matching DXGI format (28, 29, 87 or 91). Preserve the texture through
initialization. Creation copies the path and retains the texture. The first
executed tick binds the owner, gets the device, opens the instance and creates
the session. One host may exist per loaded module.

Example scheduling pattern, with a fresh one-shot command buffer for each
pass and caller-provided camera and texture management:

```csharp
// Once
var host = new OpenXRD3D11Host(path, bootstrap.GetNativeTexturePtr(), 28);

// Every pass, including the first and passes without camera work
OpenXRD3D11Host.Issue issue = commands.IssuePluginEventAndData;
OpenXRD3D11Handoff.Prediction prediction;
try
{
    if (host.Take(out prediction))
    {
        if (RecordBothEyes(commands, prediction))
            host.Submit(issue, prediction.Id, left.GetNativeTexturePtr(), right.GetNativeTexturePtr());
        else
            host.Skip(issue, prediction.Id);
    }
}
finally
{
    if (!host.Tick(issue)) RequestShutdown();
    Graphics.ExecuteCommandBuffer(commands);
}
```

Record both writes before submission. Use the [prediction layout and
coordinate conventions](openxr-d3d11-handoff.md) and keep both targets alive
and unchanged through completion. A successful schedule means the delegate
returned, without proving execution or image provenance. A refused submission
or a missing completion is covered by the next tick. Keep pumping independently
of camera success. Each newer executed tick abandons the outstanding frame
once with zero layers, polls one runtime event and predicts at most once for
a running generation. This bounds outstanding work to one frame. A stalled
render stream or blocking runtime call has no wall-clock guarantee.

Negative event IDs are increasing tick numbers encoded with a minus sign.
Positive IDs are single-use completion tickets. Zero drains after a stop
request. Replayed ticks, stale tickets and callbacks on another thread after
binding are ignored. Replace the host at tick exhaustion (INT_MAX). Each
callback carries a non-recycled module-local identity. No callback retains a
host address. Session generation also persists across replacement.

## Stop and diagnostics

1. Stop producing frames. Call `host.Stop(commands.IssuePluginEventAndData)`
   and execute that command buffer on the owner stream. Admission closes
   synchronously. Work already executing can finish. The drain abandons any
   pending prediction, releases eye references, stops the instance and
   destroys the handoff on the owner. Retry Stop if the event was dropped.
2. Poll `host.Read(out status)` on subsequent passes. False means busy or
   retired. Never spin on the render thread. In Failed or Waiting inspect
   SessionState, Stage (native session Stage), RequiredRestart, LoaderError,
   Failure and FailedCall (nullable ANSI literal). Failed requires explicit
   stop. Finished and LastOutcome describe the latest resolved frame,
   Abandoned counts deadline and shutdown skips. The snapshot is a summary,
   not a per-call frame trace. For frame retirement, FailedCall and Failure
   retain the first non-success OpenXR result, including an image timeout.
   XR_FRAME_DISCARDED at begin is an accepted qualification. A later
   instance loss still escalates RequiredRestart. A transfer refusal can
   have no failing OpenXR call. Inspect LastOutcome independently.
3. At Drained, record DestroyColor, DestroySpace, DestroySession and
   DestroyInstance independently. Result fields use Int32.MinValue for
   absent and zero for XR_SUCCESS. Call `host.Release()` to retire the token.
   Release refuses before drain. Delayed events become harmless while the
   plugin remains loaded. Fence all queued callbacks before unloading the DLL.
   If the owner disappears, keep the host and module resident.

## Offline evidence

The C# caller runs the production host DLL against CPU WARP. A temporary
`openxr_loader.dll` exposes the two loader entry points and delegates to
a scripted fixture. The host loads it by absolute path. A missing path
must fail even when the test executable has a loader beside it. The test
observes normal module release and deliberate retention after a failed
instance destruction. The fixture and loader stay outside the distribution.
Checks cover readback, skipped and missed frames, wrong-thread events,
replacement, late callbacks, setup failure and independent teardown results.

The host contract also creates two distinct WARP devices on the same
adapter. A replacement bootstrap with the old swapchain must report
XR_ERROR_GRAPHICS_DEVICE_INVALID at image initialization and request
a device restart before issuing a prediction. With replacement images,
a retired callback cannot consume the current ticket. An old right eye
causes an empty end and leaves both destination slices untouched. A fresh
pair then passes stereo readback. This is explicit device replacement
under scripted dispatch. It does not simulate GPU removal, Unity graphics
device recreation or automatic runtime recovery.
