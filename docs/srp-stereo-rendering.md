# URP 7 and HDRP 7 stereo rendering

On the Unity 2019.4.31f1 Mono camera routes, enabling
`Rendering.SuppressRedundantDesktopRender` gives each completed pair one
desktop camera borrow. LateUpdate checks the current asset, selected camera
and route again. It sets the base culling mask to zero and clear flags to
Nothing. The automatic camera still runs. Sky, post-processing, renderer
features and shared URP overlays can still cost time. Use Spectator.Eye Left
or Right to show a submitted eye. HDRP eye cameras remain private and disabled.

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
