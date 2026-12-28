# URP 7 and HDRP 7 stereo rendering

## Desktop scene rendering

`Rendering.SuppressRedundantDesktopRender` defaults to `true` on the Mono
OpenVR Built-in, URP 7 and HDRP 7 paths and on standalone Built-in OpenXR
D3D11 and V5 Mono. Existing explicit values are preserved. To keep normal
desktop scene draws, set this in the injector configuration and restart.

```ini
[Rendering]
SuppressRedundantDesktopRender = false
```

Each completed stereo pair can skip at most one automatic desktop scene draw.
OpenVR checks both submit results before the next desktop pass. OpenXR D3D11
requires a submitted pair and V5 requires retirement with stereo continuing.
Missing pairs, pause, flat display, camera changes and shutdown leave the
desktop available. A scene-sized offscreen `Camera.main` can supply the eyes
while continuing to render the texture a downstream HUD or compositor needs.

`LateUpdate` rechecks the selected camera and pipeline before setting the
base camera's `cullingMask` to zero and `clearFlags` to `Nothing`. It leaves
the camera enabled and its target unchanged. The injector restores both
fields before the next eye render or update. A game edit wins for that field
and stops suppression for the current camera selection and VR generation.
Sky, post-processing, renderer features and shared URP overlays can still
cost time. HDRP eye cameras remain private and disabled.

The desktop may show a stale image during continuous stereo. For a live OpenVR
[spectator mirror](spectator.md), select `Left` or `Right` and set the source
orientation. A refused or failed copy leaves the next scene draw enabled.
The [profile override](profiles.md#saved-spectator-output) takes effect at launch.

## Renderer integration

Enable `Rendering.EnableSrpCoordinator` and set `UGEVR_SRP_STEREO_REUSE=1`
to request both optimizations. Check `cullBridgeReady` and `shadowBridgeReady`
at startup. Both are false with stock camera events.

A renderer integration can construct one `Ugevr.SrpRendererHooks` on the Unity
main thread before Injector initialization. Pass the exact active pipeline
asset, an optional `ISrpCullResultsBridge`, and an optional pair of
`ISrpShadowGlobalBridge` and `ISrpShadowPassSuppressor`. Keep the registration
alive for the host lifetime, then dispose it. Reinitialize the host to adopt
new hooks. A different asset or a disposed registration disables reuse.
Configured URP stacks always use per-eye rendering because the final camera
can be the overlay.

* `beginCameraRendering` and `endCameraRendering` receive a context and camera.
  Neither exposes the pipeline's local `CullingResults` nor replaces its
  `ScriptableRenderContext.Cull(ref ScriptableCullingParameters)` call.
  The renderer must capture the actual union result inside the left render
  and consume it in place of the right cull. A token cannot extend the
  lifetime of native results across separate `Camera.Render()` calls.
  Reject capture unless the renderer owns a representation valid through
  the right draw, including light and visibility data.
* The shadow integration must ensure both eyes are covered, retain valid
  atlas contents and matching sampling data, and skip only generation in
  the right renderer. URP's `renderShadows=false` also disables sampling.
  Shader globals alone cannot prevent a later caster pass from overwriting
  the atlas. HDRP integrations must also preserve the renderer's shadow
  indices and buffers. Reject unsupported layouts or changed light state.
  Restore the renderer overrides after the right draw.

Never report a successful bind for a normal per-eye cull or shadow redraw.
Offline fixtures check dispatch and rollback. They do not measure GPU savings.
