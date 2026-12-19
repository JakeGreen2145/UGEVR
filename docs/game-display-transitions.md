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
stacked cameras, after-effects HUD passes, nondefault HUD presentation
(`OverlayFollow` other than `HeadFollow` or `OverlayOpacity` other than 1),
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

The new virtual surface and actual Unity HUD behavior still need a separate
authorized D3D11 player check. Compare stereo, flat, HUD-hidden, and returned
stereo frames while moving the authored head. Retain the two eye images,
camera pose and original UI state around the transition and cleanup.
