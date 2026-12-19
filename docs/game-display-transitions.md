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

## Retained controlled D3D11 result

`panel-navigation-a26eb80-r3` passed at `a26eb80` in the private Unity
2019.4.31f1 Built-in Mono player with XR disabled. Stage, editor, player, and
independent replay all exited zero. Replay verified 73 RGB24 images (60 panel
and 13 display-transition images), the authored traces, and teardown.

During the first unborrowed render, the inactive display-1 HUD root's
`position` changed from `(2560, 720, 0)` to `(1920, 1080, 0)` and its
`sizeDelta` from `(5120, 1440)` to `(3840, 2160)`. The original camera
snapshot held, a second unborrowed render preserved the settled canvas
baseline, and an injected `sortingOrder` write was detected and restored
before capture. The original failed attempt did not identify a changed field.

The fixture confirmed that hiding the captured HUD preserved the world-space
marker and pixels outside the authored HUD footprint. It also checked camera
and canvas restoration, refusal after a foreign camera move, and returned
stereo pixels. Display 1 remained inactive. The run does not establish
rendering on a second display, in-game HUD compatibility, native compositor
submission, or compositor timing. See the
[fixture validation notes](../diagnostics/UnityPanelNavigation/Validation.md#hud-and-flat-display-case).
