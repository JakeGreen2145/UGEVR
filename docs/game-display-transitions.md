# HUD and virtual flat display transitions

The Built-in OpenVR injector can change display modes while it remains active.
Enable the controls explicitly in the injector settings.

```ini
[UI]
EnableDisplayTransitions = true
```

With the game focused, **F6** toggles the capture of screen-space overlay HUD
roots if `CaptureOverlayCanvases` was enabled at startup. The desktop HUD and
world-space UI are left alone. **F7** switches between ordinary stereo world
rendering and a virtual flat display. Both start in the existing default
state and reset when the injector drains. Returning from flat keeps the HUD
choice until toggled again or drained.

Flat mode draws the original desktop camera once per submitted frame and
displays that mono image on a head-following surface in both eyes. The
surface is 1.8 m wide at 2 m distance and keeps the desktop image's aspect.
Head movement moves the virtual surface without steering the camera used
for its image. The injector leaves tracking calibration alone. Ordinary
stereo resumes using the existing calibration and live head pose. Explicit
recenter and session commands retain their normal meaning.

The flat path requires Built-in OpenVR on D3D11, a single perspective camera
covering the desktop viewport, and the `Unlit/Texture` shader. It refuses
stacked cameras, after-effects HUD passes, live HUD placement overrides,
`OverlayOpacity` other than 1,
and stereo camera overrides
listed in `SupportsFlatDisplay`. It does not consume stereo capture requests
while active. The optional desktop spectator mirror continues using the
submitted pair. The flat borrow refuses a screen-space HUD root that owns
an ancestor of the selected camera. Camera settings and borrowed canvas
state restore before either eye is submitted. Restoration failure prevents
submission.

## Offline checks

Run `dotnet run --project tests/ManagedBoundary -c Release -- --display-transitions`
to check the capture decision, one authored mono render, camera and HUD
restoration after success and render failure, world-space UI preservation,
and unchanged tracking calibration. The stand-ins do not render pixels.

## Inspecting submitted images

For a managed OpenVR session with `Diagnostics.CaptureImages` enabled,
create an empty `capture-request` in the session's `UnityVR-evidence`
directory. Wait for a new `capture-<frame>.json` before reading the
corresponding `eye-0-<frame>.png` and `eye-1-<frame>.png`. Portal captures
include the resolved window and its surround, the tracked head pose, window
transform, configured dimensions, UI root count and session correlation.
For camera and canvas diagnostics, add a `capture-portal-cameras` marker
to the same evidence directory before requesting the pair.

Ordinary stereo captures request compositor mirrors by default. Create
the `capture-eyes-only` marker to read the resolved submission targets
and skip the mirror request when the runtime does not implement it.
Remove the marker to restore mirror capture.

These images cover application output before headset composition, passthrough,
stream compression and display processing. Check those stages on hardware.
