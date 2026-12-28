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

Enable `Rendering.EnableSrpCoordinator` together with
`Rendering.EnableSrpStereoReuse` (or set `UGEVR_SRP_STEREO_REUSE=1`) to
automatically install the built-in URP/HDRP Harmony stereo reuse hooks before
`SrpCoordinatorRuntimeHost.CreateForInjector(...)`. Check `cullBridgeReady` and
`shadowBridgeReady` at startup:
* Both remain `false` when only stock camera events are active (Built-in,
  Custom SRP, stacked URP, or when `EnableSrpStereoReuse` /
  `UGEVR_SRP_STEREO_REUSE` is off).
* On compatible Mono URP and HDRP players, `SrpStereoReuseInstaller` installs
  one `Ugevr.SrpRendererHooks` bound to the exact active pipeline asset so
  `cullBridgeReady` and `shadowBridgeReady` report `true`.

External renderer integrations can still construct one `Ugevr.SrpRendererHooks`
on the Unity main thread before Injector initialization; `SrpStereoReuseInstaller`
defers when external hooks are already installed. Pass the exact active pipeline
asset, an optional `ISrpCullResultsBridge`, and an optional pair of
`ISrpShadowGlobalBridge` and `ISrpShadowPassSuppressor`. Keep the registration
alive for the host lifetime, then dispose it. Reinitialize the host to adopt
new hooks. A different asset or a disposed registration disables reuse and
triggers automatic unpatching on pipeline swap. Configured URP stacks always
use per-eye rendering because the final camera can be the overlay.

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
Offline fixtures check dispatch, Harmony transpilation/interception, rollback,
and zero steady-state allocations. They do not measure GPU savings.

## REA-verified URP & HDRP Harmony hook contracts

All hook targets and field/method invariants below were verified directly via
REA (`inspect-managed-artifact` / `inspect-managed-members`) and IL inspection
against real Unity SRP assemblies on disk:

| Assembly | Unity / SRP Target | SHA-256 | REA Artifact Evidence ID | REA Members Evidence ID |
| --- | --- | --- | --- | --- |
| `Unity.RenderPipelines.Universal.Runtime.dll` | Unity 2019.4 / URP 7 | `bd25c2e081155361e847c6c1bbc8b22bc84c43756862362b5845c3003005eee9` | `ev_5dc9828f60bb33da4dc5d60f455b1f0edb4a837f5764f3e1663dd818f6dd7e62` | `ev_23248ba98c79711c12906257ef49d833415c797b4aab6f8a805be01de16df7f9` |
| `Unity.RenderPipelines.Core.Runtime.dll` | Unity 2019.4 / SRP Core 7 | `eb9c9c6941a05b16fb544f8500ed8fa5625b6177d88b7e91702bd976b02e0f01` | `ev_1a9f53ab41cec32977f2e0b2c728bc0f7a3f0285d725866840710e01aeb84359` | `ev_53989479810c162b9183370a853533d3af4102e821bc43e8f2ea8bb8276fcc7a` |
| `Unity.RenderPipelines.HighDefinition.Runtime.dll` | Unity 2019.4 / HDRP 7 | `dcb4e55f259fb7e0eac8f5a704914a0bb5dabc5c4cfba0a82b24202179890320` | `ev_859457b356954739a28c0f1f24319cc2c5e5e77435f50d91717fda421d160cec` | `ev_7b61ff91df95aa6793d7804c8103215a85dab2180eefc6c76e479b40b91c9305` |
| `Unity.RenderPipelines.Core.Runtime.dll` | Unity 6 / SRP Core 17 | `b642bb22713202f667ccd0b50e44ed3d359b93a905f714344f6797290dbe87b2` | `ev_41fb6dd8404c64e694bd60baed9c2c397339faeb25183b8ed438642650a39b6e` | `ev_2b411ae735734f8e5cb8e9a68a0f3e3d8f6bd3fc80b56e87a5b8911134b093c6` |

### URP (`src/UrpStereoReuseHooks.cs`)
* **Shadow suppression (`UrpShadowPassSuppressor`):**
  * Patches directional `MainLightShadowCasterPass.RenderMainLightCascadeShadowmap`
    with a Prefix, IL Transpiler, and Finalizer. `AdditionalLightsShadowCasterPass`
    is intentionally left unpatched because `m_AdditionalShadowCastingLightIndices`
    are per-eye visible-light indices without stable light identity across
    independently culled eyes.
  * Verifies at install time that the method body contains both
    `RenderShadowSlice` (`void`) and `SetupMainLightShadowReceiverConstants`
    call sites, all required fields (`m_MainLightShadowmapTexture`,
    `m_CascadeSlices`, `m_CascadeSplitDistances`,
    `m_ShadowCasterCascadesCount`, `m_ShadowmapWidth`, `m_ShadowmapHeight`),
    and `RenderPipelineManager` camera begin/end subscription; otherwise
    unpatches and fails closed (`IsReady == false`).
  * On Eye 0, verifies that `camera.cullingMatrix` still matches the applied
    stereo union matrix, resolves the actual selected directional light's stable
    `VisibleLight.m_InstanceId` from `lightData.visibleLights[lightData.mainLightIndex]`
    (matching the fingerprinted light when `SrpLightFingerprintProvider` is active),
    and verifies all rendered cascade spheres in `m_CascadeSplitDistances`
    geometrically enclose the planned two-eye union cascade spheres before
    snapshotting into preallocated buffers (0 B steady-state).
  * On Right-eye suppression (requiring positive camera stack identification on
    the exact eye `Camera`, frame, pipeline asset, and matching stable
    `VisibleLight.m_InstanceId` of the selected directional light; any nested,
    untracked, or fallback native shadow pass immediately disarms suppression),
    skips only `ShadowUtils.RenderShadowSlice` caster draws while keeping
    `CoreUtils.SetKeyword`, `SetupMainLightShadowReceiverConstants`, and
    `context.ExecuteCommandBuffer` active using Eye 0's retained
    `_MainLightShadowmapTexture` and Eye 0's exact cascade slices/spheres.
  * Finalizer always restores URP's temporary `m_MainLightShadowmapTexture`
    and arrays (even on exception) so `FrameCleanup` never frees Eye 0's
    retained texture. Never disables `UniversalAdditionalCameraData.renderShadows`.
* **Shared culling (`UrpCullResultsBridge`):**
  * Patches `UniversalRenderPipeline.Render` (Prefix + Finalizer) to bound a
    strict single-`ScriptableRenderContext` lifetime generation, and transpiles
    `UniversalRenderPipeline.RenderSingleCamera` at its
    `ScriptableRenderContext.Cull(ref ScriptableCullingParameters)` call site
    into a zero-allocation generic interceptor (`UrpCullCallInterceptor<,,>`).
  * Also probes SRP Core 14+/17+ `UnityEngine.Experimental.Rendering.XRSystem.SetLayoutOverride`
    and `XRPass` (`multipassId`, `cullingPassId`, `AssignCullingParams`) where
    present (`HasModernXrLayoutOverride == true` on SRP Core 14+/17+, `false`
    on SRP Core 7 where `XRSystem` is absent).
  * Strictly refuses cross-`Camera.Render()` stale native `CullingResults`
    reuse: as soon as `UniversalRenderPipeline.Render` exits, any captured
    `CullingResults` is invalidated and `TryCaptureLeftEyeCull` /
    `TryBindRightEyeCull` return `false`.

### HDRP (`src/HdrpStereoReuseHooks.cs`)
* **Shadow suppression (`HdrpShadowPassSuppressor`):**
  * Requires world-space HDRP (`ShaderConfig.s_CameraRelativeRendering == 0`);
    fails closed on default camera-relative HDRP (`s_CameraRelativeRendering != 0`)
    where GPU shadow transforms and `sphereCascades` are eye-origin-relative.
  * Verifies non-RenderGraph `HDRenderPipeline.RenderShadowMaps`,
    `PrepareShadowGlobalParameters`, `PushShadowGlobalParams`,
    `HDShadowManager.RenderShadows(ScriptableRenderContext, CommandBuffer, CullingResults, HDCamera)`,
    `SyncData()`, `BindResources(CommandBuffer)`, `HDCamera.camera`, and
    `HDShadowManager` fields (`m_ShadowRequestCount`, `m_CascadeCount`,
    `m_ShadowRequests`, `m_DirectionalShadowData.sphereCascades`,
    `m_ShadowDataBuffer`, `m_DirectionalShadowDataBuffer`, `m_CascadeAtlas`,
    `m_Atlas`). Fails closed on RenderGraph-only HDRP builds or missing members.
  * On Eye 0, derives active cascade count as `m_CascadeCount + 1` (matching
    `HDShadowManager.BindResources`), requires directional-only cascade requests
    (`m_ShadowRequestCount == activeCascades`, all `CascadedDirectional`),
    resolves the actual selected directional light's stable
    `VisibleLight.m_InstanceId` from `cullResults.visibleLights[lightIndex]`
    (matching the fingerprinted light when `SrpLightFingerprintProvider` is active),
    verifies intact stereo union `camera.cullingMatrix`, and verifies all
    world-space `sphereCascades` enclose the planned two-eye union spheres. Any
    punctual or area shadow request fails closed to independent rendering.
  * On Right-eye suppression (matching active `HDCamera.camera`, frame,
    `HDShadowManager` instance, directional-only request set, cascade count, and
    selected `VisibleLight.m_InstanceId`; any nested foreign camera or fallback
    native shadow pass immediately disarms suppression so overwritten buffers are
    never reused), skips `HDShadowManager.RenderShadows` (preserving
    `m_CascadeAtlas` and `m_Atlas` GPU textures) and skips the immediately
    following `HDShadowManager.SyncData()` (preserving Eye 0's
    `m_ShadowDataBuffer` and `m_DirectionalShadowDataBuffer`), while
    `PrepareShadowGlobalParameters` and `PushShadowGlobalParams` ->
    `BindResources(cmd)` + `_DirectionalShadowIndex` still execute natively.
  * A Finalizer on `HDRenderPipeline.RenderShadowMaps` guarantees `SyncData`
    suppression never leaks across cameras or after exceptions.
* **Shared culling (`HdrpCullResultsBridge`):**
  * Verifies `HDRenderPipeline.Render`, `HDRenderPipeline.TryCull(..., ref HDCullingResults)`,
    `XRSystem.SetCustomLayout` + `SetupFrame` (HDRP 7) or `SetLayoutOverride`
    (HDRP 14+), `XRPass` (`multipassId`, `cullingPassId`, `cullingParams`,
    `singlePassEnabled`), and `HDCamera` (`camera`, `xr`).
  * Patches `HDRenderPipeline.Render` (Prefix + Finalizer + `TryCull` call-site
    transpiler into `HdrpTryCullInterceptor<,,,,,>`) enforcing strict
    single-`ScriptableRenderContext` lifetime.
  * Patches `XRSystem.SetCustomLayout` so HDRP 7's `XRSystem.SetupFrame`
    unconditional `SetCustomLayout(null)` reset (observed at `IL_0049` when
    `testModeEnabled == false`) cannot wipe an actively installed UGEVR
    multi-pass layout callback (`multipassId = 0, 1`, shared `cullingPassId = 0`,
    `singlePassEnabled = false`), while `ClearCustomXrLayout()` and `Dispose()`
    always clear it cleanly.

### Version matrix and honest boundaries
* **Mono (BepInEx + HarmonyX 2.9):** Supported directly via `0Harmony.dll`.
  * **URP 7–12 (`RenderTexture` shadow maps):** Shadow suppression and
    single-context culling hooks bind cleanly; SRP Core 14+ `XRSystem` layout
    override is inactive on URP 7 (`HasModernXrLayoutOverride == false`).
  * **URP 14–17 (SRP Core 14+/17+):** `XRSystem.SetLayoutOverride` / `XRPass`
    surface is detected (`HasModernXrLayoutOverride == true`); shadow passes
    using `RTHandle` / RenderGraph that do not expose compatible
    `RenderMainLightCascadeShadowmap` + `RenderShadowSlice` + `Texture` fields
    fail closed cleanly to normal per-eye shadows.
  * **HDRP 7 (non-RenderGraph `RenderShadowMaps`):** Shadow suppression and
    single-context `TryCull` + `XRSystem.SetCustomLayout` guard bind cleanly.
  * **HDRP 10–17 (RenderGraph-only shadow passes):** Fails closed cleanly
    (`ShadowBridgeReady == false`) rather than returning invalid default
    `ShadowResult` RenderGraph handles.
* **IL2CPP players:** HarmonyX cannot patch AOT-compiled IL2CPP C++ methods;
  managed Harmony hooks fail closed (`CullBridgeReady == false`,
  `ShadowBridgeReady == false`). IL2CPP SRP reuse requires native C++ detours
  outside this managed Harmony layer.
* **Separate `Camera.Render()` eye loops:** In UGEVR's current two-`Camera.Render()`
  eye loop, Left eye's `ScriptableRenderContext` exits before Right eye begins.
  Shadow reuse operates cleanly across both eyes via retained GPU textures and
  matching matrices/buffers, whereas culling reuse strictly refuses stale
  cross-`Camera.Render()` native `CullingResults` and only activates when both
  eyes execute inside a single live `ScriptableRenderContext` (such as a
  multi-pass `XRSystem` layout or single-context multi-camera `Render`).
