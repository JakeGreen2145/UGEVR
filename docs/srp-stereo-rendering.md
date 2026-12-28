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

## Unified performance preset

`Rendering.PerformancePreset` (overridable via `UGEVR_PERFORMANCE_PRESET`,
failing closed to `Custom` on invalid values) coordinates foveated rendering,
SRP stereo reuse, dynamic resolution, VR quality caps, and Unity 6 HDRP VR
mode in one setting without modifying saved per-feature config keys:

| Profile | Foveated VRS | SRP Coordinator / Reuse / Single-Context (non-Frame SRP) | Dynamic Resolution | `VrQualityPreset` | Desktop Unity 6 `HdrpVrPerformanceMode` |
| --- | --- | --- | --- | --- | --- |
| `Custom` | Per-key config | Per-key config | Per-key config | Per-key config | Per-key config |
| `Auto` (default) | `Balanced` (opaque-only on desktop D3D11; `Off` on D3D12/ARM64 Frame) | Enabled (skipped when Steam Frame `HdrpSinglePassStereo`/`HdrpSharedStereoCull` is active) | Off | `Off` | `Off` (preserves `PerformanceLite` on ARM64 Steam Frame) |
| `Quality` | `Conservative` (opaque-only) | Enabled (skipped when Steam Frame HDRP route is active) | Off | `Off` | `Off` |
| `Balanced` | `Balanced` (opaque-only) | Enabled (skipped when Steam Frame HDRP route is active) | Off (`0.85` min-scale floor if opted in) | `Balanced` | `Balanced` |
| `Performance` | `Performance` (extended alpha/post-FX) | Enabled (skipped when Steam Frame HDRP route is active) | Enabled (`0.70–1.0`) | `Performance` | `Performance` |

Precedence is deterministic:
1. Explicit `UGEVR_*` environment variables (`UGEVR_D3D11_VRS`, `UGEVR_D3D12_VRS`, `UGEVR_VRS_EXTENDED_PASSES`, `UGEVR_SRP_*`, `UGEVR_DYNRES_ENABLED`, `UGEVR_DYNRES_MIN_SCALE`, `UGEVR_HDRP_VR_PERFORMANCE_MODE`, `UGEVR_FRAME_STANDALONE`) always win.
2. Explicit user-modified per-feature config keys always win over the unified preset.
3. The unified preset supplies coordinated defaults for untouched keys and logs one startup summary line: `PERFORMANCE_PRESET profile=... ffr=... ffrExtended=... srpReuse=... singleContext=... dynRes=... hdrpMode=... frameArm64=...`.

## Renderer integration

Under the default `Rendering.PerformancePreset = Auto` (as well as `Quality`,
`Balanced`, and `Performance`), `EnableSrpCoordinator`, `EnableSrpStereoReuse`,
and `SrpSingleContextStereo` are enabled automatically on supported URP and
HDRP pipelines unless Steam Frame's `HdrpSinglePassStereo` or
`HdrpSharedStereoCull` route is active (preventing double Harmony patching on
Unity 6 HDRP). Under `PerformancePreset = Custom`, enable
`Rendering.EnableSrpCoordinator` and `Rendering.EnableSrpStereoReuse`
(or set `UGEVR_SRP_STEREO_REUSE=1` with the coordinator enabled) to request
both reuse paths. `UGEVR_SRP_STEREO_REUSE=0` disables both. With reuse enabled,
set `UGEVR_SRP_SHARED_CULLING=0` or `UGEVR_SRP_SHADOW_REUSE=0` to opt out
of either path. If both are off, the installer skips patching entirely.

When stereo reuse is active, `Rendering.SrpSingleContextStereo` defaults to
`true` (overridable via `UGEVR_SRP_SINGLE_CONTEXT_STEREO=1/0`) to expand Eye
0's `Camera.Render()` into a single-`ScriptableRenderContext` `[eye0, eye1]`
stereo batch on compatible non-stacked URP and HDRP pipelines when a verified
cull bridge is installed.

On compatible Mono URP and HDRP players, check `cullBridgeReady`,
`shadowBridgeReady`, and `singleContextReady` at startup to see which hooks
installed for the active pipeline asset. All three stay `false` with only stock
camera events, including Built-in, Custom SRP and stacked URP.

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
| `Unity.RenderPipelines.HighDefinition.Config.Runtime.dll` | Unity 2019.4 / HDRP 7 | `74f3c8e808602600a683d6f529f4affb8430f77a75a27d95e2cb1dbc17918c0e` | `ildasm` IL inspection | `ShaderConfig.s_CameraRelativeRendering` |
| `Unity.RenderPipelines.HighDefinition.Runtime.dll` | Unity 2022.3.62f2 / HDRP 14.0.12 | `d1985d5a5b73272d0873d85b4a85fe0d76ea1b9c9c4c527bc89f88f4c19f2ae2` | `ildasm` IL inspection | `HDShadowManager`, `HDShadowAtlas`, `HDShadowData`, `HDDirectionalShadowData`, `HDRenderPipeline`, `HDCamera` |
| `Unity.RenderPipelines.HighDefinition.Config.Runtime.dll` | Unity 2022.3.62f2 / HDRP 14.0.12 | `7af24e5053112b2a7bec16afcddde466a3b0c5a656a50febe6193b429cb0faef` | `ildasm` IL inspection | `ShaderConfig.s_CameraRelativeRendering = 1` |
| `Unity.RenderPipelines.Core.Runtime.dll` | Unity 2022.3.62f2 / SRP Core 14.0.12 | `168d2ee3f8a0252790ca1caccc05ed5ffe263fc5f05518817479dc982f2bbfba` | `ildasm` IL inspection | `CoreMatrixUtils`, `XRSystem.SetLayoutOverride`, `XRPass`, `RenderGraphResourceRegistry` |
| `UnityEngine.CoreModule.dll` | Unity 2019.4 | `f1ccb568c98638c4295b71788174d27065a4d401034ddc8d8559fc03d9774418` | `ildasm` IL inspection | `RenderPipelineManager.DoRenderLoop_Internal`, `RenderPipeline.InternalRender(ScriptableRenderContext, Camera[])` |
| `UnityEngine.CoreModule.dll` | Unity 2022.3.62f2 | `80d43e5f8d52964e3ec0ac514076c3e2ee032af8d9c0c3ef511dfdd9067eee8e` | `ildasm` IL inspection | `RenderPipelineManager.DoRenderLoop_Internal` (`List<Camera> s_Cameras`), `RenderPipeline.InternalRender(ScriptableRenderContext, List<Camera>)` |
| `Unity.RenderPipelines.HighDefinition.Runtime.dll` | Unity 2019.4 / HDRP 7.7.1 | `9d5768c28875283919726754f0af3299d06be5bdb70527c30a7d452e2c4d51b7` | `ildasm` IL inspection | `HDRenderPipeline.Render(ScriptableRenderContext, Camera[])` two-phase `TryCull` / `ExecuteRenderRequest` loop |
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

### HDRP

[Shared culling](../src/HdrpCullResultsBridge.cs) and [shadow suppression](../src/HdrpShadowPassSuppressor.cs) install independently. [Shadow bindings](../src/HdrpShadowBindings.cs) select one draw path and roll back incomplete hook installations. The [buffer adapter](../src/HdrpShadowBufferAdapter.cs) handles private shadow data and camera-relative shifts.

The [pair validator](../src/SrpPairValidation.cs) checks eye targets, viewports and projections against the current pair lease. [Frame quality](../src/SrpFrameQuality.cs) keeps delivered pair cadence separate from active GPU work when selecting scale and foveation.

* **Shadow suppression (`HdrpShadowPassSuppressor`):**
  * Supports **both** world-space (`ShaderConfig.s_CameraRelativeRendering == 0`)
    AND default camera-relative HDRP (`ShaderConfig.s_CameraRelativeRendering == 1`,
    used by shipped HDRP 14.0.12 players), across
    both non-RenderGraph HDRP 7 and RenderGraph HDRP 14!
  * **Camera-relative shadow math (verified identical in HDRP 7 & HDRP 14 IL):**
    * Both HDRP 7 and HDRP 14 offset shadow transforms by
      `cameraPos = hdCamera.mainViewConstants.worldSpaceCameraPos` via
      `CoreMatrixUtils.MatrixTimesTranslation(ref view, camPos)` (producing
      light-view-space `HDShadowData.pos`),
      `CoreMatrixUtils.TranslationTimesMatrix(ref invVP, -camPos)` transposed into
      `HDShadowData.shadowToWorld`, and `cullingSphere.xyz - camPos` in
      `HDDirectionalShadowData.sphereCascades`.
    * On Eye 0, `+leftCamPos` is added to `sphereCascades[c].xyz` (for `w > 0`)
      before `StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned`,
      and Eye 0's `m_ShadowDatas[0..N-1]` and `m_DirectionalShadowData` are
      snapshotted into preallocated typed buffers (0 B steady-state).
    * On Eye 1, given `delta = leftCamPos - rightCamPos`, Eye 0's snapshot is
      translation-shifted before GPU buffer upload:
      * `sphereCascades[c].xyz += delta` (for `w > 0`, preserving `w = r^2`)
      * `HDShadowData[i].pos -= (dot(rot0, delta), dot(rot1, delta), dot(rot2, delta))`
      * `HDShadowData[i].shadowToWorld[row, 0..2] += delta.{x,y,z} * shadowToWorld[row, 3]` (`row = 0..3`)
      so Right-eye camera-relative sampling (`P - rightCamPos`) evaluates to the
      exact same light-space XYZ, shadow atlas UV, cascade selection distance, and
      `shadowToWorld` reconstruction as Eye 0 (`P - leftCamPos`) with zero IPD shift.
    * Fails closed at install time if `s_CameraRelativeRendering != 0` and any
      required camera-relative field (`mainViewConstants.worldSpaceCameraPos`,
      `m_ShadowDatas`, `rot0`/`rot1`/`rot2`/`pos`/`shadowToWorld`) is absent.
  * **HDRP 7 non-RenderGraph path:**
    * Verifies `HDRenderPipeline.RenderShadowMaps`,
      `PrepareShadowGlobalParameters`, `PushShadowGlobalParams`,
      `HDShadowManager.RenderShadows(ScriptableRenderContext, CommandBuffer, CullingResults, HDCamera)`,
      `SyncData()`, `BindResources(CommandBuffer)`, `HDCamera.camera`, and
      `HDShadowManager` fields (`m_ShadowRequestCount`, `m_CascadeCount`,
      `m_ShadowRequests`, `m_DirectionalShadowData.sphereCascades`,
      `m_ShadowDataBuffer`, `m_DirectionalShadowDataBuffer`, `m_CascadeAtlas`,
      `m_Atlas`).
    * On Right-eye suppression, skips `HDShadowManager.RenderShadows` (preserving
      `m_CascadeAtlas` and `m_Atlas` GPU textures). On world-space HDRP 7, skips
      `SyncData()` to keep Eye 0's GPU buffers untouched; on camera-relative
      HDRP 7, swaps the shifted Eye 0 data into `m_ShadowDatas` /
      `m_DirectionalShadowData` for `SyncData()` to upload natively and restores
      Eye 1's CPU buffers in `AfterSyncData` + `AfterRenderShadowMaps` Finalizer
      (even on exception).
  * **HDRP 14 RenderGraph path (HDRP 14.0.12 verified):**
    * Verifies `HDRenderPipeline.ExecuteWithRenderGraph`,
      `HDShadowManager.PrepareGPUShadowDatas(CullingResults, HDCamera)`,
      `HDShadowManager.PushGlobalParameters(CommandBuffer)`,
      `HDShadowManager.RenderShadows(RenderGraph, in ShaderVariablesGlobal, HDCamera, CullingResults, ref ShadowResult)`,
      `HDShadowAtlas.RenderShadowMaps(...)` (walked through `HDDynamicShadowAtlas`
      base hierarchy), `HDShadowAtlas` fields (`m_ShadowRequests`,
      `m_UseSharedTexture`, `m_BlurAlgorithm`, `width`, `height`), `HDShadowRequest`
      cached flags (`isInCachedAtlas`, `isMixedCached`,
      `shouldUseCachedShadowData`), and dynamically discovers the unique
      `RenderFunc<RenderShadowMapsPassData>` callback via IL `ldftn` scanning.
    * Requires `m_CascadeAtlas.m_UseSharedTexture == true` (persistent
      explicit-release RenderGraph texture with `clearBuffer = false`),
      `m_BlurAlgorithm == BlurAlgorithm.None`, unchanged atlas dimensions across
      eyes, and directional-only non-cached requests.
    * On Eye 0, verifies `PrepareGPUShadowDatas` + union culling matrix +
      `VisibleLight.m_InstanceId` + world-normalized `sphereCascades` (validating
      `FixedBufferAttribute.Length >= 16` before unsafe access), and only
      promotes capture once Eye 0's matching `RenderShadowMaps` `RenderFunc`
      callback executes cleanly without exception and `ExecuteWithRenderGraph`
      completes without failure.
    * On Eye 1, `AfterPrepareGPUShadowDatas` validates invariants and arms
      deferred upload without mutating Eye 1's GPU buffers prematurely.
      `HDShadowManager.RenderShadows` and `HDShadowAtlas.RenderShadowMaps` still
      execute natively so RenderGraph registers the valid persistent shared
      `TextureHandle` (`m_Output`) and `BindShadowGlobalResources`, while the
      Prefix on the discovered `RenderShadowMaps` pass callback uploads Eye 0's
      (camera-relative shifted) shadow buffers to `m_ShadowDataBuffer` /
      `m_DirectionalShadowDataBuffer` atomically right before skipping the caster
      draw execution when `passData.shadowRequests` matches
      `m_CascadeAtlas.m_ShadowRequests`. If fallback occurs before or during
      RenderGraph execution, Eye 1's native GPU shadow buffers remain untouched
      and match the natively rendered atlas.
    * A Finalizer on `HDRenderPipeline.ExecuteWithRenderGraph` guarantees armed
      RenderGraph suppression state and incomplete Eye 0 captures never leak past
      an exception or early exit.
  * **Shared invariants (both HDRP 7 and HDRP 14):**
    * Active cascade count is `m_CascadeCount + 1`, directional-only cascade
      requests (`m_ShadowRequestCount == activeCascades`, all
      `CascadedDirectional`), stable `VisibleLight.m_InstanceId` verified on both
      eyes, any punctual/area/cached request fails closed, and any nested probe,
      foreign camera, or same-camera fallback immediately disarms suppression.
* **Shared culling (`HdrpCullResultsBridge`):**
  * Verifies `HDRenderPipeline.Render(ScriptableRenderContext, List<Camera>)`
    (preferred on HDRP 14, falling back to `Render(ScriptableRenderContext, Camera[])`
    on HDRP 7), `HDRenderPipeline.TryCull(..., ref HDCullingResults)` (both
    HDRP 7 `struct` and HDRP 14 pooled `class`), `XRSystem.SetCustomLayout` +
    `SetupFrame` (HDRP 7) or `XRSystem.SetLayoutOverride` (SRP Core 14+),
    `XRPass` (`multipassId`, `cullingPassId`, `cullingParams`,
    `singlePassEnabled`), and `HDCamera` (`camera`, `xr`).
  * Scans method bodies via `HdrpMethodBodyScanner` to locate the exact
    `TryCull` call site: `HDRenderPipeline.Render` on HDRP 7, or
    `HDRenderPipeline.PrepareAndCullCamera` on HDRP 14.
  * Patches `HDRenderPipeline.Render` (Prefix + Finalizer) for strict
    single-`ScriptableRenderContext` lifetime, and transpiles the `TryCull` call
    site into zero-allocation `HdrpTryCullInterceptor<,,,,,>`. On pooled
    reference-type `HDCullingResults` layouts, strictly validates every field:
    copies unmanaged/`CullingResults` value fields and deep-copies single-`List<T>`
    probe wrappers (such as `HDProbeCullingResults.m_VisibleProbes`) into Eye 1's
    own pooled container without aliasing, and fails closed (`TryInstall` returns
    `null`) when uncopyable pooled reference fields (such as
    `DecalSystem.CullResult decalCullResults`) are present rather than dropping
    decals or aliasing pooled containers. Invokes
    `SkyManager.UpdateCurrentSkySettings(hdCamera)` when present.
  * Patches `XRSystem.SetCustomLayout` / `XRSystem.SetLayoutOverride` so
    external `null` resets (such as HDRP 7 `SetupFrame` `IL_0049` or SRP Core 14
    `Initialize`) cannot wipe an actively installed UGEVR multi-pass layout
    callback, while `ClearCustomXrLayout()` and `Dispose()` always clear it cleanly.

### Single-Context SRP Stereo (`src/SrpSingleContextStereo.cs`)
* **Batch expansion (`SrpSingleContextStereoBridge`):**
  * Patches the active `UniversalRenderPipeline.Render` or
    `HDRenderPipeline.Render` overload via Harmony Prefix + Finalizer —
    preferring `Render(ScriptableRenderContext, List<Camera>)` on URP 12–17 and
    HDRP 14 (where Unity 2022+ `RenderPipelineManager.DoRenderLoop_Internal`
    dispatches `List<Camera> s_Cameras`) and falling back to
    `Render(ScriptableRenderContext, Camera[])` on URP 7 and HDRP 7.
  * Strictly one-shot per arm: expands `[eye0]` into preallocated `[eye0, eye1]`
    (`Camera[2]` or `List<Camera>(2)`, 0 B steady-state, without mutating
    Unity's static `s_Cameras`) ONLY at outer `renderDepth == 0`, when explicitly
    armed for `(eye0, eye1)` with `cameras.Count == 1`, `cameras[0] == eye0`,
    distinct `eye0 != eye1`, and the exact active pipeline asset.
  * Finalizer always clears preallocated camera references, resets
    `renderDepth`, and disarms even on exception without swallowing it.
* **REA-verified execution phase differences:**
  * **URP (`UniversalRenderPipeline.Render`, sequential per camera):**
    `SortCameras` compares `(int)camera1.depth - (int)camera2.depth`, so
    `SrpSecondaryEyeCamera` sets `eye1.depth = ((int)eye0.depth) + 1f` to
    guarantee `eye0` strictly precedes `eye1` (including negative fractional
    depths). Inside the single `Render` call, `BeginCameraRendering(eye0)` ->
    `RenderSingleCamera(eye0)` -> `EndCameraRendering(eye0)` completes before
    `BeginCameraRendering(eye1)`. At `EndCameraRendering(eye0)` while
    `UrpCullResultsBridge.IsInRenderContext == true`, `SrpSingleContextEyeSession`
    closes Eye 0 VRS/hidden-area, commits Eye 0's live `CullingResults` and
    shadow capture, opens Eye 1 (`TryBindRightEyeCull` succeeds,
    `RightEyeBound = true`), and opens Eye 1 VRS/hidden-area so Eye 1's
    `context.Cull` is skipped (`CullCallsSkipped++`, `cullHits > 0`).
  * **HDRP (`HDRenderPipeline.Render`, two-phase cull then execute):**
    Both HDRP 7 (`Camera[]`) and HDRP 14 (`List<Camera>`) execute ALL cameras'
    `TryCull` calls in Phase 1 (with `BeginCameraRendering` invoked inside
    `TryCull`) BEFORE executing Phase 2 (`ExecuteRenderRequest` +
    `EndCameraRendering` for each camera). Therefore `SrpSingleContextEyeSession`
    hooks `SrpCullContext.OnRecorded` (via `ISrpSingleContextCullNotifier` on
    `HdrpCullResultsBridge`) to commit Eye 0's live `HDCullingResults` and
    pre-bind Eye 1 immediately after `TryCull(eye0)` and BEFORE `TryCull(eye1)`,
    while leaving Eye 0's union `cullingMatrix` and shadow capture intact through
    Phase 2 `ExecuteRenderRequest(eye0)` until `EndCameraRendering(eye0)`
    transitions shadow suppression, hidden-area, and VRS to Eye 1. If Phase 2
    faults before Eye 1 begins, `ReleasePair` reverts the pre-bound
    `SharedCullHits` count cleanly.
* **Fail-closed boundaries:**
  * Disabled when `EnableSrpCoordinator` or `EnableSrpStereoReuse` is off, when
    `SrpSingleContextStereo = false` / `UGEVR_SRP_SINGLE_CONTEXT_STEREO=0`, on
    stacked URP (`cameraStack.Count > 0`), on HDRP cameras with
    `hasCustomRender == true`, on Built-in/Custom SRP, or when incompatible
    per-eye adapters (`overlays`, `rootEye`, `jitter`, `taa`, `eyeShadows`,
    `singleViewScript`, `eyeHdr`, `useEyeCullingMatrix`, `restoreBorrowedCameraCurrent`,
    or `pairCaptureEnabled`) are active in `OpenVrEyes`.
  * On HDRP 14 layouts carrying uncopyable pooled `DecalSystem.CullResult
    decalCullResults`, `HdrpCullResultsBridge` continues to fail closed
    (`cullBridgeReady=false`, never dropping decals or aliasing pooled
    containers), and `SrpSingleContextStereoBridge` likewise declines
    installation when no cull bridge is active so RenderGraph shadow reuse
    runs on the standard two-pass path (`cullHits=0`).
  * If expansion does not occur on a frame, `SrpSingleContextEyeSession` returns
    `LeftEyeOnlyFallback` and falls back seamlessly to rendering Eye 1 via the
    standard per-eye `Camera.Render()` path.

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
  * **HDRP 7 (non-RenderGraph `RenderShadowMaps`):** Shadow suppression (both
    world-space and camera-relative) and single-context `TryCull` +
    `XRSystem.SetCustomLayout` guard bind cleanly.
  * **HDRP 14 (RenderGraph shadow passes, HDRP 14.0.12 verified):**
    RenderGraph shadow caster callback suppression (world-space and
    camera-relative, requiring persistent shared `m_CascadeAtlas` with
    `BlurAlgorithm.None`, non-cached directional cascades, and confirmed Eye 0
    callback execution) binds cleanly. Single-context `PrepareAndCullCamera`
    culling reuse binds cleanly on supported reference-type `HDCullingResults`
    layouts and fails closed cleanly (`CullBridgeReady == false`, leaving
    RenderGraph shadow reuse active) on layouts carrying uncopyable pooled
    `DecalSystem.CullResult`. RenderGraph HDRP versions with incompatible
    signatures, EVSM/IM blurred atlases, non-shared atlases, or cached
    directional shadow requests fail closed cleanly (`ShadowBridgeReady == false`
    or per-frame fallback).
* **IL2CPP players:** HarmonyX cannot patch AOT-compiled IL2CPP C++ methods;
  managed Harmony hooks fail closed (`CullBridgeReady == false`,
  `ShadowBridgeReady == false`). IL2CPP SRP reuse requires native C++ detours
  outside this managed Harmony layer.
* **Single-context vs. separate `Camera.Render()` eye loops:** When
  `SrpSingleContextStereo` is active and all preconditions hold, both eyes
  execute inside ONE live `ScriptableRenderContext` (`UniversalRenderPipeline.Render`
  or `HDRenderPipeline.Render`), allowing `UrpCullResultsBridge` and compatible
  `HdrpCullResultsBridge` builds to capture Eye 0's live `CullingResults` and
  skip Eye 1's cull (`cullHits > 0`). Whenever single-context stereo is disabled
  or fails closed (two-`Camera.Render()` fallback), Left eye's
  `ScriptableRenderContext` exits before Right eye begins: shadow reuse still
  operates cleanly across both eyes via retained GPU textures and matching
  matrices/buffers, whereas culling reuse strictly refuses stale
  cross-`Camera.Render()` native `CullingResults`.
