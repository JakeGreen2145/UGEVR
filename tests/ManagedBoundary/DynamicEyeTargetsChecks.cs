using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

static class DynamicEyeTargetsChecks
{
    sealed class NativeRenderTexture : RenderTexture
    {
        readonly IntPtr nativePtr;
        internal NativeRenderTexture(int width, int height, IntPtr ptr, bool srgb = true)
        {
            this.width = width;
            this.height = height;
            this.sRGB = srgb;
            this.created = true;
            nativePtr = ptr;
        }
        public override IntPtr GetNativeTexturePtr() => nativePtr;
    }

    sealed class RecordingAllocator
    {
        internal int Created, Released;
        int nextHandle = 100;

        internal EyeTargetSet Create(EyeTargetSize size)
        {
            ++Created;
            var set = new EyeTargetSet();
            set.Eyes[0] = new NativeRenderTexture(size.Width, size.Height, new IntPtr(nextHandle++), srgb: true);
            set.Eyes[1] = new NativeRenderTexture(size.Width, size.Height, new IntPtr(nextHandle++), srgb: true);
            return set;
        }

        internal void Release(EyeTargetSet set)
        {
            if (!set.Eyes[0].created || !set.Eyes[1].created) throw new InvalidOperationException("Double release");
            set.Eyes[0].created = set.Eyes[1].created = false;
            ++Released;
        }
    }

    sealed class FakeSpatialUpscaler : ISpatialUpscaler
    {
        internal bool Available = true;
        internal bool Succeed = true;
        internal int Calls;
        internal float LastSharpness;
        internal RenderTexture LastLeftSrc, LastRightSrc, LastLeftDst, LastRightDst;

        public bool IsAvailable => Available;

        public bool TryUpscalePair(RenderTexture leftSource, RenderTexture rightSource,
            RenderTexture leftDestination, RenderTexture rightDestination, float sharpness)
        {
            ++Calls;
            LastSharpness = sharpness;
            LastLeftSrc = leftSource;
            LastRightSrc = rightSource;
            LastLeftDst = leftDestination;
            LastRightDst = rightDestination;
            return Available && Succeed;
        }
    }

    static string NoEnv(string key) => null;

    public static void Run(Action<bool, string> check)
    {
        var previousDevice = SystemInfo.graphicsDeviceType;
        try
        {
            CheckConfigAndSelection(check);
            CheckSubRectAdmissionPolicy(check);
            CheckSubRectViewportParityAndRuntimeMutation(check);
            CheckD3D12CasAdmission(check);
            CheckNativeUpscalerAdapter(check);
            CheckCasPoolAndFallback(check);
            CheckAutoHighFloorZeroCostIdleAndPressure(check);
            CheckSubRectMode(check);
        }
        finally
        {
            SystemInfo.graphicsDeviceType = previousDevice;
            Graphics.OnBlit = null;
            Graphics.Source = Graphics.Destination = null;
        }
    }

    static void CheckConfigAndSelection(Action<bool, string> check)
    {
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto, NoEnv) == DynamicResolutionUpscaler.Auto,
            "Default upscaler mode is Auto");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Bilinear, NoEnv) == DynamicResolutionUpscaler.Bilinear,
            "Explicit Bilinear preserved without env override");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "cas" : null) == DynamicResolutionUpscaler.Cas,
            "UGEVR_DYNRES_UPSCALER=cas overrides configured mode");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "SubRect" : null) == DynamicResolutionUpscaler.SubRect,
            "UGEVR_DYNRES_UPSCALER=SubRect overrides configured mode");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "sub-rect" : null) == DynamicResolutionUpscaler.SubRect,
            "UGEVR_DYNRES_UPSCALER=sub-rect alias recognized");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Cas,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "bilinear" : null) == DynamicResolutionUpscaler.Bilinear,
            "UGEVR_DYNRES_UPSCALER=bilinear forces Bilinear");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Cas,
                key => key == DynamicResolutionUpscalerConfig.CanonicalEnvUpscaler ? "bilinear" :
                       key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "cas" : null) == DynamicResolutionUpscaler.Bilinear,
            "Canonical UGEVR_DYNAMIC_RESOLUTION_UPSCALER overrides legacy UGEVR_DYNRES_UPSCALER");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Cas,
                key => key == DynamicResolutionUpscalerConfig.CanonicalEnvUpscaler ? "unknown-mode" :
                       key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "bilinear" : null) == DynamicResolutionUpscaler.Cas,
            "Malformed canonical UGEVR_DYNAMIC_RESOLUTION_UPSCALER blocks legacy fallback");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Cas,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "unknown-mode" : null) == DynamicResolutionUpscaler.Cas,
            "Unknown env override falls back to configured mode");
        check(DynamicResolutionUpscalerConfig.ResolveMode((DynamicResolutionUpscaler)99, NoEnv) == DynamicResolutionUpscaler.Auto,
            "Out-of-range configured enum falls back to Auto");

        check(DynamicResolutionUpscalerConfig.ClampSharpness(-0.5f) == 0f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(0f) == 0f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(0.6f) == 0.6f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(1.8f) == 1f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(float.NaN) == 0.6f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(float.PositiveInfinity) == 0.6f,
            "Sharpness clamps to [0, 1] with 0.6 fallback for non-finite values");

        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, true, true) == DynamicResolutionUpscaler.SubRect,
            "Auto admits zero-copy SubRect on D3D11 when VRS is inactive and all sub-rect parity invariants hold");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, true, true, isD3D12: false, vrsActive: true) == DynamicResolutionUpscaler.Cas,
            "Auto chooses Cas on D3D11 when VRS is active even if sub-rect parity holds");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, true, false) == DynamicResolutionUpscaler.Cas,
            "Auto chooses Cas on D3D11 when sub-rect parity is not verified and native upscaler is available");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, false, true) == DynamicResolutionUpscaler.SubRect,
            "Auto admits SubRect on D3D11 when CAS is unavailable and all sub-rect invariants are verified");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, false, false) == DynamicResolutionUpscaler.Bilinear,
            "Auto falls back to Bilinear when CAS is unavailable and sub-rect is refused");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, false, true, false, isD3D12: true) == DynamicResolutionUpscaler.Cas,
            "Auto admits Cas on D3D12 when native upscaler is available");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, false, false, false, isD3D12: true) == DynamicResolutionUpscaler.Bilinear,
            "Auto falls back to Bilinear on D3D12 when native CAS is unavailable");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, false, true, true) == DynamicResolutionUpscaler.Bilinear,
            "Auto falls back to Bilinear on non-D3D11/D3D12 graphics devices");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Cas, true, false, true) == DynamicResolutionUpscaler.Bilinear,
            "Explicit Cas falls back to Bilinear when native export is unavailable");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Bilinear, true, true, true) == DynamicResolutionUpscaler.Bilinear,
            "Explicit Bilinear ignores available native CAS");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, true, true, true) == DynamicResolutionUpscaler.SubRect,
            "SubRect selected when allowed on D3D11");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, true, true, true, isD3D12: false, vrsActive: true) == DynamicResolutionUpscaler.SubRect,
            "Explicit SubRect still honors user request when VRS is active and parity holds");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, false, false, true) == DynamicResolutionUpscaler.Bilinear,
            "SubRect refused on non-D3D11 even when allowSubRect flag is true");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, true, true, false) == DynamicResolutionUpscaler.Cas,
            "SubRect falls back to Cas when sub-rect is disallowed on D3D11");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, false, false, false) == DynamicResolutionUpscaler.Bilinear,
            "SubRect falls back to Bilinear when neither sub-rect nor CAS is available");
    }

    class FakeBaseOnRenderImageEffect : MonoBehaviour
    {
        void OnRenderImage(RenderTexture src, RenderTexture dst) { }
    }

    sealed class FakeDerivedOnRenderImageEffect : FakeBaseOnRenderImageEffect { }

    sealed class FakeOnRenderImageEffect : MonoBehaviour
    {
        void OnRenderImage(RenderTexture src, RenderTexture dst) { }
    }

    sealed class PostProcessLayer : MonoBehaviour { }

    sealed class FakeScreenSpaceRaymarchEffect : MonoBehaviour { }

    sealed class FakeDeferredSsrEffect : MonoBehaviour { }

    sealed class FakeBloomEffect : MonoBehaviour { }

    sealed class FakeHarmlessBehaviour : MonoBehaviour { }

    sealed class FakeUniversalAdditionalCameraData : Behaviour
    {
        public bool renderPostProcessing { get; set; }
        public int antialiasing { get; set; }
    }

    sealed class UniversalRenderPipelineAsset { }
    sealed class HDRenderPipelineAsset { }
    sealed class CustomTestRenderPipelineAsset { }

    static void CheckSubRectAdmissionPolicy(Action<bool, string> check)
    {
        var cleanOpenVr = new SubRectAdmissionContext
        {
            IsOpenVr = true,
            IsD3D11 = true,
            IsD3D12 = false,
            NativeCasAvailable = true,
            HasScreenSpacePostFx = false,
            MsaaParityVerified = true,
            ViewportParityVerified = true,
            VrsActive = false
        };

        // Without VRS and with full parity verified, Auto admits zero-copy SubRect!
        var autoZeroCopy = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, cleanOpenVr);
        check(autoZeroCopy.Effective == DynamicResolutionUpscaler.SubRect && autoZeroCopy.SubRectAdmitted &&
              autoZeroCopy.Reason == "subrect_zero_copy_admitted",
            "Auto admits zero-copy SubRect when VRS is inactive and full Built-in parity holds");

        // When VRS is active, Auto prefers CAS over SubRect to preserve full-target VRS shading savings!
        var vrsActiveClean = cleanOpenVr;
        vrsActiveClean.VrsActive = true;
        var autoVrsCas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, vrsActiveClean);
        check(autoVrsCas.Effective == DynamicResolutionUpscaler.Cas && !autoVrsCas.SubRectAdmitted &&
              autoVrsCas.Reason == "vrs_active_cas_preferred",
            "Auto prefers CAS over SubRect when VRS is active to preserve full-target VRS savings");

        // When VRS is active and CAS is unavailable, Auto stays on pooled Bilinear rather than disabling VRS via SubRect.
        var vrsNoCas = vrsActiveClean;
        vrsNoCas.NativeCasAvailable = false;
        var autoVrsBilinear = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, vrsNoCas);
        check(autoVrsBilinear.Effective == DynamicResolutionUpscaler.Bilinear && !autoVrsBilinear.SubRectAdmitted &&
              autoVrsBilinear.Reason == "cas_native_unavailable",
            "Auto with active VRS and unavailable CAS falls back to pooled Bilinear instead of disabling VRS");

        // Explicit SubRect still honors user request even when VRS is active if parity holds!
        var explicitSubRectWithVrs = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, vrsActiveClean);
        check(explicitSubRectWithVrs.Effective == DynamicResolutionUpscaler.SubRect &&
              explicitSubRectWithVrs.SubRectAdmitted &&
              explicitSubRectWithVrs.Reason == "subrect_admitted",
            "Explicit SubRect honors user request when VRS is active and viewport parity holds");

        // Auto admits SubRect when CAS is unavailable and all safety invariants hold.
        var noCasClean = cleanOpenVr;
        noCasClean.NativeCasAvailable = false;
        var autoSubRect = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, noCasClean);
        check(autoSubRect.Effective == DynamicResolutionUpscaler.SubRect && autoSubRect.SubRectAdmitted &&
              autoSubRect.Reason == "cas_unavailable_subrect_admitted",
            "Auto admits verified zero-copy SubRect when CAS is unavailable and camera has no screen-space post-FX");

        // Explicit SubRect admitted when all safety invariants hold.
        var explicitSubRect = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, cleanOpenVr);
        check(explicitSubRect.Effective == DynamicResolutionUpscaler.SubRect && explicitSubRect.SubRectAdmitted &&
              explicitSubRect.Reason == "subrect_admitted",
            "Explicit SubRect is admitted when OpenVR D3D11 + no post-FX + MSAA/viewport parity hold");

        // Post-FX present -> fail-closed refusal with exact diagnostic reason.
        var withPostFx = cleanOpenVr;
        withPostFx.HasScreenSpacePostFx = true;
        var postFxRefusedCas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, withPostFx);
        check(postFxRefusedCas.Effective == DynamicResolutionUpscaler.Cas && !postFxRefusedCas.SubRectAdmitted &&
              postFxRefusedCas.Reason == "postfx_present_subrect_refused",
            "SubRect refused when screen-space post-FX is present and falls back to CAS with structured reason");

        var postFxAutoCas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, withPostFx);
        check(postFxAutoCas.Effective == DynamicResolutionUpscaler.Cas && !postFxAutoCas.SubRectAdmitted &&
              postFxAutoCas.Reason == "cas_preferred",
            "Auto selects CAS when post-FX blocks SubRect and native CAS is available");

        withPostFx.NativeCasAvailable = false;
        var postFxRefusedAuto = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, withPostFx);
        check(postFxRefusedAuto.Effective == DynamicResolutionUpscaler.Bilinear && !postFxRefusedAuto.SubRectAdmitted &&
              postFxRefusedAuto.Reason == "postfx_present_subrect_refused",
            "Auto without CAS refuses SubRect when post-FX is present and falls back to Bilinear");

        // Non-OpenVR (OpenXR) refused.
        var openXrCtx = cleanOpenVr;
        openXrCtx.IsOpenVr = false;
        var openXrRefused = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, openXrCtx);
        check(openXrRefused.Effective == DynamicResolutionUpscaler.Cas && !openXrRefused.SubRectAdmitted &&
              openXrRefused.Reason == "non_openvr_subrect_refused",
            "Non-OpenVR route refuses SubRect with structured reason");

        // Non-D3D11 refused.
        var nonD3d11Ctx = cleanOpenVr;
        nonD3d11Ctx.IsD3D11 = false;
        var nonD3d11Refused = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, nonD3d11Ctx);
        check(nonD3d11Refused.Effective == DynamicResolutionUpscaler.Bilinear && !nonD3d11Refused.SubRectAdmitted &&
              nonD3d11Refused.Reason == "non_d3d11_subrect_refused",
            "Non-D3D11 device refuses SubRect with structured reason");

        // Unverified MSAA parity refused.
        var msaaCtx = cleanOpenVr;
        msaaCtx.MsaaParityVerified = false;
        var msaaRefused = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, msaaCtx);
        check(msaaRefused.Effective == DynamicResolutionUpscaler.Cas && !msaaRefused.SubRectAdmitted &&
              msaaRefused.Reason == "msaa_parity_unverified",
            "Unverified MSAA parity refuses SubRect with structured reason");

        // Unverified viewport parity refused.
        var viewportCtx = cleanOpenVr;
        viewportCtx.ViewportParityVerified = false;
        var viewportRefused = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, viewportCtx);
        check(viewportRefused.Effective == DynamicResolutionUpscaler.Cas && !viewportRefused.SubRectAdmitted &&
              viewportRefused.Reason == "viewport_parity_unverified",
            "Unverified viewport parity refuses SubRect with structured reason");

        // DynamicEyeTargets exposes UpscalerReason when constructed with SubRectAdmissionContext.
        var cfg = VrPerformanceConfig.Resolve(true, minScale: 0.85f, maxScale: 1.0f, getEnv: NoEnv);
        var alloc = new RecordingAllocator();
        var cas = new FakeSpatialUpscaler();
        using (var dynCas = new DynamicEyeTargets(cfg.Dynamic, 16, alloc.Create, alloc.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, cas, vrsActiveClean))
            check(dynCas.EffectiveUpscaler == DynamicResolutionUpscaler.Cas && dynCas.UpscalerReason == "vrs_active_cas_preferred",
                "DynamicEyeTargets records vrs_active_cas_preferred when VRS and CAS are active under Auto");
        using (var dynZeroCopy = new DynamicEyeTargets(cfg.Dynamic, 16, alloc.Create, alloc.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, cas, cleanOpenVr))
            check(dynZeroCopy.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect &&
                  dynZeroCopy.UpscalerReason == "subrect_zero_copy_admitted",
                "DynamicEyeTargets admits zero-copy SubRect when VRS is inactive and parity holds under Auto");
        using (var dynSubRect = new DynamicEyeTargets(cfg.Dynamic, 16, alloc.Create, alloc.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, null, noCasClean))
            check(dynSubRect.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect &&
                  dynSubRect.UpscalerReason == "cas_unavailable_subrect_admitted",
                "DynamicEyeTargets admits verified SubRect when CAS is unavailable under Auto");

        // ProbeCameraHasScreenSpacePostFx checks.
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(null, null),
            "Null camera fails closed as having screen-space post-FX");
        var cleanCam = new Camera { rect = new Rect(0f, 0f, 1f, 1f), AttachedComponents = new Component[] { new FakeHarmlessBehaviour() } };
        check(!DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(cleanCam, null),
            "Built-in camera without image effects or post-FX components reports clean");
        var onRenderCam = new Camera { AttachedComponents = new Component[] { new FakeOnRenderImageEffect() } };
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(onRenderCam, null),
            "Built-in camera with enabled OnRenderImage effect reports screen-space post-FX");
        var inheritedOnRenderCam = new Camera { AttachedComponents = new Component[] { new FakeDerivedOnRenderImageEffect() } };
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(inheritedOnRenderCam, null),
            "Built-in camera with inherited private OnRenderImage effect reports screen-space post-FX");
        var disabledOnRenderCam = new Camera { AttachedComponents = new Component[] { new FakeOnRenderImageEffect { enabled = false } } };
        check(!DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(disabledOnRenderCam, null),
            "Disabled OnRenderImage effect does not block SubRect");
        var bloomCam = new Camera { AttachedComponents = new Component[] { new FakeBloomEffect() } };
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(bloomCam, null),
            "Enabled Bloom component reports screen-space post-FX");
        var urpCleanData = new FakeUniversalAdditionalCameraData { renderPostProcessing = false, antialiasing = 0 };
        var urpCleanCam = new Camera { AttachedComponents = new Component[] { urpCleanData } };
        var urpAsset = new UniversalRenderPipelineAsset();
        check(!DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(urpCleanCam, urpAsset),
            "URP camera with renderPostProcessing=false and antialiasing=0 reports clean");
        var urpPostData = new FakeUniversalAdditionalCameraData { renderPostProcessing = true, antialiasing = 0 };
        var urpPostCam = new Camera { AttachedComponents = new Component[] { urpPostData } };
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(urpPostCam, urpAsset),
            "URP camera with renderPostProcessing=true reports screen-space post-FX");
        var urpAaData = new FakeUniversalAdditionalCameraData { renderPostProcessing = false, antialiasing = 2 };
        var urpAaCam = new Camera { AttachedComponents = new Component[] { urpAaData } };
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(urpAaCam, urpAsset),
            "URP camera with screen-space antialiasing enabled reports screen-space post-FX");
        check(DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(cleanCam, new HDRenderPipelineAsset()),
            "HDRP pipeline fails closed as having screen-space post-FX");
    }

    static Camera CreateCleanBuiltInCamera()
    {
        return new Camera
        {
            rect = new Rect(0f, 0f, 1f, 1f),
            orthographic = false,
            allowMSAA = false,
            targetTexture = null,
            AttachedComponents = new Component[] { new FakeHarmlessBehaviour() }
        };
    }

    static void CheckSubRectViewportParityAndRuntimeMutation(Action<bool, string> check)
    {
        // 1. Clean Built-in Forward camera without post-FX/VRS -> ViewportParityVerified == true -> SubRect admitted!
        var cleanCam = CreateCleanBuiltInCamera();
        var cleanParity = DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, null, targetAntiAliasing: 1, qualityAntiAliasing: 1, vrsActive: false);
        check(cleanParity.ViewportParityVerified && cleanParity.MsaaParityVerified &&
              !cleanParity.HasScreenSpacePostFx && !cleanParity.VrsActive &&
              cleanParity.PipelineKind == RenderPipelineKind.BuiltIn,
            "Clean Built-in Forward camera without post-FX/VRS verifies ViewportParityVerified=true");

        var ctx = new SubRectAdmissionContext { IsOpenVr = true, IsD3D11 = true, NativeCasAvailable = true };
        DynamicEyePostFxProbe.ApplySubRectParity(ref ctx, cleanCam, null, targetAntiAliasing: 1, qualityAntiAliasing: 1, vrsActive: false);
        var admitted = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, ctx);
        check(admitted.Effective == DynamicResolutionUpscaler.SubRect && admitted.SubRectAdmitted,
            "Clean Built-in Forward camera without post-FX/VRS admits SubRect under Auto");

        // Tolerance boundary check: 5e-5f jitter within 1e-4f passes; 2e-4f fails closed.
        var jitterOkCam = CreateCleanBuiltInCamera();
        jitterOkCam.rect = new Rect(5e-5f, 5e-5f, 1f - 5e-5f, 1f - 5e-5f);
        check(DynamicEyePostFxProbe.EvaluateSubRectParity(jitterOkCam, null).ViewportParityVerified,
            "Camera rect within 1e-4f of (0,0,1,1) passes viewport parity");
        var jitterBadCam = CreateCleanBuiltInCamera();
        jitterBadCam.rect = new Rect(0f, 0f, 1f - 2e-4f, 1f);
        check(!DynamicEyePostFxProbe.EvaluateSubRectParity(jitterBadCam, null).ViewportParityVerified,
            "Camera rect outside 1e-4f of (0,0,1,1) fails closed");

        // allowMSAA=false with QualitySettings.antiAliasing=4 still passes MSAA parity when target AA <= 1.
        check(DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, null, targetAntiAliasing: 1, qualityAntiAliasing: 4).ViewportParityVerified,
            "Camera with allowMSAA=false and target AA=1 passes MSAA parity even when QualitySettings.antiAliasing=4");

        // 2. Every failure mode yields ViewportParityVerified == false and fails closed to Cas (or Bilinear without CAS).
        var onRenderCam = CreateCleanBuiltInCamera();
        onRenderCam.AttachedComponents = new Component[] { new FakeOnRenderImageEffect() };
        var onRenderParity = DynamicEyePostFxProbe.EvaluateSubRectParity(onRenderCam, null);
        check(!onRenderParity.ViewportParityVerified && onRenderParity.HasScreenSpacePostFx,
            "OnRenderImage MonoBehaviour sets ViewportParityVerified=false and HasScreenSpacePostFx=true");

        var ppv2Cam = CreateCleanBuiltInCamera();
        ppv2Cam.AttachedComponents = new Component[] { new PostProcessLayer() };
        var ppv2Parity = DynamicEyePostFxProbe.EvaluateSubRectParity(ppv2Cam, null);
        check(!ppv2Parity.ViewportParityVerified && ppv2Parity.HasScreenSpacePostFx,
            "PostProcessLayer (Post-Processing Stack v2) sets ViewportParityVerified=false");

        var raymarchCam = CreateCleanBuiltInCamera();
        raymarchCam.AttachedComponents = new Component[] { new FakeScreenSpaceRaymarchEffect() };
        check(!DynamicEyePostFxProbe.EvaluateSubRectParity(raymarchCam, null).ViewportParityVerified,
            "Built-in screen-space raymarch script sets ViewportParityVerified=false");

        var ssrCam = CreateCleanBuiltInCamera();
        ssrCam.AttachedComponents = new Component[] { new FakeDeferredSsrEffect() };
        check(!DynamicEyePostFxProbe.EvaluateSubRectParity(ssrCam, null).ViewportParityVerified,
            "Built-in deferred SSR script sets ViewportParityVerified=false");

        var reducedRectCam = CreateCleanBuiltInCamera();
        reducedRectCam.rect = new Rect(0f, 0.1f, 1f, 0.8f);
        check(!DynamicEyePostFxProbe.EvaluateSubRectParity(reducedRectCam, null).ViewportParityVerified,
            "Reduced camera.rect sets ViewportParityVerified=false");

        var foreignTargetCam = CreateCleanBuiltInCamera();
        foreignTargetCam.targetTexture = new NativeRenderTexture(512, 512, new IntPtr(500));
        check(!DynamicEyePostFxProbe.EvaluateSubRectParity(foreignTargetCam, null).ViewportParityVerified,
            "Foreign camera.targetTexture sets ViewportParityVerified=false");

        var orthoCam = CreateCleanBuiltInCamera();
        orthoCam.orthographic = true;
        check(!DynamicEyePostFxProbe.EvaluateSubRectParity(orthoCam, null).ViewportParityVerified,
            "Orthographic camera sets ViewportParityVerified=false");

        var msaaCam = CreateCleanBuiltInCamera();
        msaaCam.allowMSAA = true;
        var msaaQualityParity = DynamicEyePostFxProbe.EvaluateSubRectParity(msaaCam, null, targetAntiAliasing: 1, qualityAntiAliasing: 4);
        check(!msaaQualityParity.ViewportParityVerified && !msaaQualityParity.MsaaParityVerified,
            "Camera with allowMSAA=true and qualityAntiAliasing=4 fails MSAA and viewport parity");
        var msaaTargetParity = DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, null, targetAntiAliasing: 4, qualityAntiAliasing: 1);
        check(!msaaTargetParity.ViewportParityVerified && !msaaTargetParity.MsaaParityVerified,
            "Target eye texture with antiAliasing=4 fails MSAA and viewport parity");

        var urpAsset = new UniversalRenderPipelineAsset();
        var urpParity = DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, urpAsset);
        check(!urpParity.ViewportParityVerified && urpParity.PipelineKind == RenderPipelineKind.Universal,
            "URP pipeline fails ViewportParityVerified closed to pooled CAS/Bilinear");

        var hdrpAsset = new HDRenderPipelineAsset();
        var hdrpParity = DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, hdrpAsset);
        check(!hdrpParity.ViewportParityVerified && hdrpParity.HasScreenSpacePostFx &&
              hdrpParity.PipelineKind == RenderPipelineKind.HighDefinition,
            "HDRP pipeline fails ViewportParityVerified closed");

        var customSrpParity = DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, new CustomTestRenderPipelineAsset());
        check(!customSrpParity.ViewportParityVerified && customSrpParity.HasScreenSpacePostFx,
            "Custom SRP pipeline fails ViewportParityVerified closed");

        // 3. Active VRS prefers Cas over SubRect under Auto, while explicit SubRect still honors user request.
        var vrsParity = DynamicEyePostFxProbe.EvaluateSubRectParity(cleanCam, null, targetAntiAliasing: 1, qualityAntiAliasing: 1, vrsActive: true);
        check(vrsParity.ViewportParityVerified && vrsParity.VrsActive,
            "Active VRS preserves ViewportParityVerified=true while reporting VrsActive=true");
        var vrsCtx = new SubRectAdmissionContext { IsOpenVr = true, IsD3D11 = true, NativeCasAvailable = true };
        DynamicEyePostFxProbe.ApplySubRectParity(ref vrsCtx, cleanCam, null, 1, 1, vrsActive: true);
        var autoWithVrs = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, vrsCtx);
        var explicitWithVrs = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, vrsCtx);
        check(autoWithVrs.Effective == DynamicResolutionUpscaler.Cas && autoWithVrs.Reason == "vrs_active_cas_preferred" &&
              explicitWithVrs.Effective == DynamicResolutionUpscaler.SubRect && explicitWithVrs.Reason == "subrect_admitted",
            "Active VRS prefers Cas under Auto while explicit SubRect still honors user request when parity holds");

        // 4. Runtime mutations immediately fail closed on the very next frame + 0 B steady-state allocations!
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        var config = VrPerformanceConfig.Resolve(true, minScale: 0.7f, maxScale: 1.0f, getEnv: NoEnv);
        var basis = new EyeTargetSize(1200, 900, "1", 4096);
        var allocator = new RecordingAllocator();
        var submission = allocator.Create(basis);
        var fakeCas = new FakeSpatialUpscaler();
        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        var liveCam = CreateCleanBuiltInCamera();
        var ppv2Component = new PostProcessLayer { enabled = false };
        liveCam.AttachedComponents = new Component[] { new FakeHarmlessBehaviour(), ppv2Component };
        object livePipeline = null;
        int liveQualityAa = 1;
        bool liveVrsActive = false;

        SubRectAdmissionContext BuildLiveContext()
        {
            var c = new SubRectAdmissionContext { IsOpenVr = true, IsD3D11 = true, NativeCasAvailable = true };
            DynamicEyePostFxProbe.ApplySubRectParity(ref c, liveCam, livePipeline, 1, liveQualityAa, liveVrsActive);
            return c;
        }

        using (var pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, fakeCas, BuildLiveContext()))
        {
            pool.TryWriteScale(0.8f);
            pool.BeginPair(basis, 4096);
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect && pool.IsSubRectActive &&
                  allocator.Created == 1, // only submission created
                "Live clean Built-in camera starts in zero-copy SubRect with 0 intermediate RTs");

            // Steady-state 0 B allocations across 1,000 parity evaluation frames in SubRect mode!
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                var frameCtx = BuildLiveContext();
                if (pool.UpdateAdmission(frameCtx))
                    throw new InvalidOperationException("Unexpected transition in clean SubRect steady state");
                pool.BeginPair(basis, 4096);
                if (!pool.IsSubRectActive)
                    throw new InvalidOperationException("Expected SubRect active in steady state");
            });

            // Runtime mutation A: camera.rect reduced -> immediately fails closed to Cas on the very next frame!
            liveCam.rect = new Rect(0f, 0.1f, 1f, 0.8f);
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas && !pool.IsSubRectActive,
                "Runtime camera.rect mutation immediately fails closed from SubRect to Cas");
            pool.BeginPair(basis, 4096);
            check(pool.Current != null && pool.Size.Width == 960 && pool.Size.Height == 720,
                "Fail-closed Cas immediately allocates scaled eye target on the next frame");
            pool.Current.ResolveTo(submission);
            check(fakeCas.Calls == 1 && blits == 0, "Fail-closed Cas resolves via native upscaler with 0 blits");

            // Restore rect -> returns cleanly to SubRect and releases pooled targets.
            liveCam.rect = new Rect(0f, 0f, 1f, 1f);
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect,
                "Restoring full camera.rect re-admits zero-copy SubRect cleanly");
            pool.BeginPair(basis, 4096);
            check(pool.IsSubRectActive && pool.Current == null, "Re-admitted SubRect has no active intermediate pool");

            // Runtime mutation B: PostProcessLayer enabled -> immediately fails closed to Cas!
            ppv2Component.enabled = true;
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas,
                "Enabling PostProcessLayer at runtime immediately fails closed to Cas");
            ppv2Component.enabled = false;
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect,
                "Disabling PostProcessLayer restores SubRect");

            // Runtime mutation C: MSAA enabled -> immediately fails closed to Cas!
            liveCam.allowMSAA = true;
            liveQualityAa = 4;
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas,
                "Enabling MSAA at runtime immediately fails closed to Cas");
            liveCam.allowMSAA = false;
            liveQualityAa = 1;
            pool.UpdateAdmission(BuildLiveContext());

            // Runtime mutation D: pipeline switched to URP -> immediately fails closed to Cas!
            livePipeline = urpAsset;
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas,
                "Switching pipeline from Built-in to URP immediately fails closed to Cas");

            // Steady-state 0 B allocations across 1,000 parity evaluations on URP camera too!
            pool.BeginPair(basis, 4096);
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                var frameCtx = BuildLiveContext();
                if (pool.UpdateAdmission(frameCtx))
                    throw new InvalidOperationException("Unexpected transition in URP steady state");
                pool.BeginPair(basis, 4096);
            });

            // Runtime mutation E: Built-in + VRS activated -> immediately transitions to Cas (vrs_active_cas_preferred)!
            livePipeline = null;
            pool.UpdateAdmission(BuildLiveContext());
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect, "Back in Built-in SubRect before VRS");
            liveVrsActive = true;
            check(pool.UpdateAdmission(BuildLiveContext()) &&
                  pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas &&
                  pool.UpscalerReason == "vrs_active_cas_preferred",
                "Activating VRS at runtime immediately switches Auto from SubRect to Cas");
        }

        // Same runtime mutation without native CAS fails closed to Bilinear!
        liveVrsActive = false;
        livePipeline = null;
        liveCam.rect = new Rect(0f, 0f, 1f, 1f);
        var noCasCtx = new SubRectAdmissionContext { IsOpenVr = true, IsD3D11 = true, NativeCasAvailable = false };
        DynamicEyePostFxProbe.ApplySubRectParity(ref noCasCtx, liveCam, null, 1, 1, false);
        using (var poolNoCas = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, null, noCasCtx))
        {
            check(poolNoCas.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect,
                "No-CAS clean Built-in camera starts in SubRect");
            ppv2Component.enabled = true;
            var mutatedNoCas = new SubRectAdmissionContext { IsOpenVr = true, IsD3D11 = true, NativeCasAvailable = false };
            DynamicEyePostFxProbe.ApplySubRectParity(ref mutatedNoCas, liveCam, null, 1, 1, false);
            check(poolNoCas.UpdateAdmission(mutatedNoCas) &&
                  poolNoCas.EffectiveUpscaler == DynamicResolutionUpscaler.Bilinear &&
                  poolNoCas.UpscalerReason == "postfx_present_subrect_refused",
                "Runtime post-FX mutation without native CAS immediately fails closed to Bilinear");
        }
    }

    static void CheckD3D12CasAdmission(Action<bool, string> check)
    {
        var d3d12CasCtx = new SubRectAdmissionContext
        {
            IsOpenVr = true,
            IsD3D11 = false,
            IsD3D12 = true,
            NativeCasAvailable = true,
            HasScreenSpacePostFx = false,
            MsaaParityVerified = false,
            ViewportParityVerified = false,
            VrsActive = false
        };

        var autoD3d12Cas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, d3d12CasCtx);
        check(autoD3d12Cas.Effective == DynamicResolutionUpscaler.Cas && !autoD3d12Cas.SubRectAdmitted &&
              autoD3d12Cas.Reason == "cas_preferred",
            "D3D12 + NativeCasAvailable=true admits Cas cleanly under Auto");

        var explicitD3d12Cas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Cas, d3d12CasCtx);
        check(explicitD3d12Cas.Effective == DynamicResolutionUpscaler.Cas && !explicitD3d12Cas.SubRectAdmitted &&
              explicitD3d12Cas.Reason == "cas_admitted",
            "D3D12 + NativeCasAvailable=true admits explicit Cas cleanly");

        var explicitD3d12SubRect = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.SubRect, d3d12CasCtx);
        check(explicitD3d12SubRect.Effective == DynamicResolutionUpscaler.Cas && !explicitD3d12SubRect.SubRectAdmitted &&
              explicitD3d12SubRect.Reason == "non_d3d11_subrect_refused",
            "D3D12 refuses SubRect (non_d3d11_subrect_refused) and falls back to Cas when available");

        var d3d12NoCasCtx = d3d12CasCtx;
        d3d12NoCasCtx.NativeCasAvailable = false;

        var autoD3d12NoCas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, d3d12NoCasCtx);
        check(autoD3d12NoCas.Effective == DynamicResolutionUpscaler.Bilinear && !autoD3d12NoCas.SubRectAdmitted &&
              autoD3d12NoCas.Reason == "cas_native_unavailable",
            "D3D12 + NativeCasAvailable=false falls back to Bilinear with cas_native_unavailable under Auto");

        var explicitD3d12NoCas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Cas, d3d12NoCasCtx);
        check(explicitD3d12NoCas.Effective == DynamicResolutionUpscaler.Bilinear && !explicitD3d12NoCas.SubRectAdmitted &&
              explicitD3d12NoCas.Reason == "cas_native_unavailable",
            "D3D12 + NativeCasAvailable=false falls back to Bilinear with cas_native_unavailable under explicit Cas");

        // Unsupported backend (neither D3D11 nor D3D12) reports cas_backend_unsupported.
        var unsupportedBackend = new SubRectAdmissionContext
        {
            IsOpenVr = true,
            IsD3D11 = false,
            IsD3D12 = false,
            NativeCasAvailable = true
        };
        var autoUnsupported = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, unsupportedBackend);
        var casUnsupported = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Cas, unsupportedBackend);
        check(autoUnsupported.Effective == DynamicResolutionUpscaler.Bilinear &&
              autoUnsupported.Reason == "cas_backend_unsupported" &&
              casUnsupported.Effective == DynamicResolutionUpscaler.Bilinear &&
              casUnsupported.Reason == "cas_backend_unsupported",
            "Non-D3D11/D3D12 backend falls back to Bilinear with cas_backend_unsupported");

        // End-to-end DynamicEyeTargets with D3D12 admission context and fake CAS upscaler.
        var config = VrPerformanceConfig.Resolve(true, minScale: 0.75f, maxScale: 1.0f, getEnv: NoEnv);
        var basis = new EyeTargetSize(1200, 900, "1", 4096);
        var allocator = new RecordingAllocator();
        var submission = allocator.Create(basis);
        var fakeD3d12Cas = new FakeSpatialUpscaler();
        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        using (var d3d12Pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.7f, fakeD3d12Cas, d3d12CasCtx))
        {
            check(d3d12Pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas &&
                  d3d12Pool.UpscalerReason == "cas_preferred" && !d3d12Pool.IsSubRectMode,
                "DynamicEyeTargets admits D3D12 CAS when native D3D12 upscaler is available");
            d3d12Pool.TryWriteScale(0.75f);
            d3d12Pool.BeginPair(basis, 4096);
            d3d12Pool.Current.ResolveTo(submission);
            check(fakeD3d12Cas.Calls == 1 && fakeD3d12Cas.LastSharpness == 0.7f && blits == 0,
                "D3D12 DynamicEyeTargets resolves scaled eyes via native CAS with 0 blits");
        }

        using (var d3d12PoolNoCas = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.7f, null, d3d12NoCasCtx))
        {
            check(d3d12PoolNoCas.EffectiveUpscaler == DynamicResolutionUpscaler.Bilinear &&
                  d3d12PoolNoCas.UpscalerReason == "cas_native_unavailable",
                "DynamicEyeTargets on D3D12 without native CAS falls back cleanly to Bilinear (cas_native_unavailable)");
        }
    }

    static void CheckAutoHighFloorZeroCostIdleAndPressure(Action<bool, string> check)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        var preset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        var config = VrPerformanceConfig.Resolve(preset.DynamicResolution, preset.DynamicResolutionMinScale, 1.0f,
            preset.VrQualityPreset, targetHz: 90f, getEnv: NoEnv);
        var basis = new EyeTargetSize(2000, 2000, "1", 4096);
        var allocator = new RecordingAllocator();
        var submission = allocator.Create(basis);
        var fakeCas = new FakeSpatialUpscaler();
        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        using (var pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, fakeCas, allowSubRect: false))
        using (var host = new VrPerformancePresetHost(config, () => null, eyeScale: pool))
        {
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas,
                "Auto high-floor DynRes selects D3D11 CAS upscaler");

            // 1. Under budget (8 ms vs 11.1 ms @ 90 Hz): stays strictly at 1.00x with ZERO CAS calls and ZERO blits!
            for (int i = 0; i < 300; ++i)
            {
                host.CompletedPair(8.0f);
                pool.BeginPair(basis, 4096);
                var renderSet = pool.Current ?? submission;
                renderSet.ResolveTo(submission);
                renderSet.ResolveTo(submission.Eyes[0], submission.Eyes[1]);
            }
            check(pool.Current == null && pool.Size == basis && fakeCas.Calls == 0 && blits == 0,
                "At 1.00x under refresh budget, Auto CAS DynRes performs 0 CAS passes and 0 Graphics.Blit calls");

            // 2. Sustained over-budget GPU pressure (18 ms @ 90 Hz): steps down to 0.85x floor (never below) with CAS!
            for (int i = 0; i < 400; ++i)
            {
                host.CompletedPair(18.0f);
                pool.BeginPair(basis, 4096);
                (pool.Current ?? submission).ResolveTo(submission);
            }
            check(pool.Current != null && pool.Size.Width == 1700 && pool.Size.Height == 1700 &&
                  fakeCas.Calls > 0 && blits == 0,
                "Sustained over-budget pressure smoothly steps down to exact 0.85x floor using CAS with 0 blits");

            // 3. Recovery when GPU pressure subsides (6 ms @ 90 Hz): returns to 1.00x and resumes zero-cost idle!
            for (int i = 0; i < 600; ++i)
            {
                host.CompletedPair(6.0f);
                pool.BeginPair(basis, 4096);
            }
            int casCallsBeforeIdle = fakeCas.Calls;
            for (int i = 0; i < 100; ++i)
            {
                host.CompletedPair(6.0f);
                pool.BeginPair(basis, 4096);
                (pool.Current ?? submission).ResolveTo(submission);
            }
            check(pool.Current == null && pool.Size == basis && fakeCas.Calls == casCallsBeforeIdle && blits == 0,
                "Recovery returns to 1.00x native target and resumes zero-cost idle (0 extra CAS/blit passes)");
        }
    }

    static void CheckNativeUpscalerAdapter(Action<bool, string> check)
    {
        // Unavailable export exceptions must fail closed to null without throwing.
        var missingExport = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => throw new EntryPointNotFoundException("missing"),
            () => new IntPtr(1),
            (s, a, b, sh, f) => 1,
            () => 0,
            (cb, id) => { });
        check(missingExport == null, "Missing native export degrades cleanly to null");

        var missingDll = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => throw new DllNotFoundException("missing"),
            () => new IntPtr(1),
            (s, a, b, sh, f) => 1,
            () => 0,
            (cb, id) => { });
        check(missingDll == null, "Missing native DLL degrades cleanly to null");

        int status = 0;
        int stagedCalls = 0, issuedEvents = 0, prewarmEvents = 0;
        int lastFlags0 = -1, lastFlags1 = -1;
        float lastSharp = -1f;
        var cbPtr = new IntPtr(0x1234);
        var upscaler = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => 1,
            () => cbPtr,
            (slot, src, dst, sh, flags) =>
            {
                if (slot == 2) return 1;
                ++stagedCalls;
                lastSharp = sh;
                if (slot == 0) lastFlags0 = flags;
                else if (slot == 1) lastFlags1 = flags;
                return 1;
            },
            () => status,
            (cb, id) =>
            {
                check(cb == cbPtr && (id == 0 || id == 1 || id == 2), "Native plugin event callback and slot match");
                if (id == 2)
                {
                    ++prewarmEvents;
                    status = 2; // Prewarm transitions Idle (0) -> Ready (2) on render thread.
                    return;
                }
                ++issuedEvents;
            });
        check(upscaler != null && upscaler.IsAvailable, "Healthy native CAS adapter reports available");

        var srcL = new NativeRenderTexture(700, 700, new IntPtr(10), srgb: true);
        var srcR = new NativeRenderTexture(700, 700, new IntPtr(11), srgb: false);
        var dstL = new NativeRenderTexture(1000, 1000, new IntPtr(20), srgb: true);
        var dstR = new NativeRenderTexture(1000, 1000, new IntPtr(21), srgb: false);

        // First call while Idle (0) must prewarm on render thread and return false so Bilinear populates this pair.
        // Simulate a native drain resetting status back to Idle BEFORE managed code ever observes Ready:
        // the next pair must re-issue prewarm instead of stranding CAS on Bilinear.
        bool dropFirstPrewarm = true;
        int status2 = 0, prewarms2 = 0, staged2 = 0;
        var drainRaceUpscaler = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => 1,
            () => cbPtr,
            (slot, src, dst, sh, flags) =>
            {
                if (slot != 2) ++staged2;
                return 1;
            },
            () => status2,
            (cb, id) =>
            {
                if (id == 2)
                {
                    ++prewarms2;
                    if (dropFirstPrewarm) { dropFirstPrewarm = false; status2 = 0; }
                    else status2 = 2;
                }
            });
        check(!drainRaceUpscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && prewarms2 == 1 && staged2 == 0,
            "First prewarm issued while Idle; drain resets status to Idle before Ready is observed");
        check(!drainRaceUpscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && prewarms2 == 2 && staged2 == 0,
            "Drain before managed observes Ready re-issues prewarm instead of stranding on Bilinear");
        check(drainRaceUpscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && staged2 == 2,
            "Adapter admits CAS cleanly once post-drain prewarm reaches Ready");

        // First call while Idle (0) must prewarm on render thread and return false so Bilinear populates this pair.
        check(!upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) &&
              prewarmEvents == 1 && stagedCalls == 0 && issuedEvents == 0,
            "First CAS call prewarms pipeline and falls back to Bilinear until native status is Ready");

        // Second call sees Ready (2) and admits CAS.
        check(upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) &&
              stagedCalls == 2 && issuedEvents == 2 &&
              lastFlags0 == 3 && lastFlags1 == 0 && lastSharp == 0.75f,
            "Native adapter stages both eyes with exact sRGB flags and issues both events after prewarm");

        // Post-drain Idle (0) reset must re-prewarm cleanly rather than stranding a retained adapter on Bilinear.
        status = 0;
        check(!upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && prewarmEvents == 2,
            "Post-drain Idle status triggers a fresh prewarm before re-admitting CAS");
        check(upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && stagedCalls == 4 && issuedEvents == 4,
            "Adapter resumes CAS once post-drain prewarm completes");

        // Runtime native fault must latch unavailable and fall back cleanly.
        status = -4;
        check(!upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && !upscaler.IsAvailable,
            "Native render-thread fault latches adapter unavailable for seamless Bilinear fallback");
    }

    static void CheckCasPoolAndFallback(Action<bool, string> check)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        var config = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
        var basis = new EyeTargetSize(1200, 900, "1", 4096);
        var allocator = new RecordingAllocator();
        var submission = allocator.Create(basis);
        var fakeCas = new FakeSpatialUpscaler();

        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        using (var pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.65f, fakeCas, allowSubRect: false))
        {
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas && pool.Sharpness == 0.65f &&
                  !pool.IsSubRectMode && !pool.IsSubRectActive,
                "Auto resolves to Cas on D3D11 when sub-rect parity is not verified and native upscaler is available");
            pool.TryWriteScale(0.75f);
            pool.BeginPair(basis, 4096);
            check(pool.Current != null && pool.Size.Width == 900 && pool.Size.Height == 676,
                "CAS mode allocates scaled eye pair");
            pool.Current.ResolveTo(submission);
            check(fakeCas.Calls == 1 && fakeCas.LastSharpness == 0.65f && blits == 0 &&
                  fakeCas.LastLeftSrc == pool.Current.Eyes[0] && fakeCas.LastRightDst == submission.Eyes[1],
                "CAS resolve invokes native upscaler with zero Graphics.Blit calls");

            // 0 B steady-state allocation verification across 1,000 CAS resolves.
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                pool.BeginPair(basis, 4096);
                pool.Current.ResolveTo(submission);
            });
            check(fakeCas.Calls == 1001 && blits == 0, "1,000 steady-state CAS resolves allocated 0 B and issued 0 blits");

            // Seamless mid-run fallback to Bilinear if CAS fails.
            fakeCas.Succeed = false;
            pool.Current.ResolveTo(submission);
            check(blits == 2, "Failed CAS call seamlessly falls back to Bilinear Graphics.Blit on the same frame");
        }

        // Non-D3D11 must fall back to Bilinear even when native upscaler mock reports available.
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Null;
        fakeCas.Succeed = true;
        using (var nonD3d11 = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, fakeCas, allowSubRect: true))
        {
            check(nonD3d11.EffectiveUpscaler == DynamicResolutionUpscaler.Bilinear,
                "Auto falls back to Bilinear on non-D3D11 devices");
        }
    }

    static void CheckSubRectMode(Action<bool, string> check)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        var config = VrPerformanceConfig.Resolve(true, minScale: 0.7f, maxScale: 1.2f, getEnv: NoEnv);
        var basis = new EyeTargetSize(1200, 900, "1", 4096);
        var allocator = new RecordingAllocator();
        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        using (var pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.SubRect, 0.6f, null, allowSubRect: true))
        using (var host = new VrPerformancePresetHost(config, () => null, eyeScale: pool))
        {
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect && pool.IsSubRectMode &&
                  !pool.IsSubRectActive, "SubRect initializes without active scaling at 1.0x");
            pool.BeginPair(basis, 4096);
            check(allocator.Created == 0 && pool.Current == null && !pool.IsSubRectActive &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "SubRect allocates zero intermediate RTs at native 1.0x");

            // Drive sustained frame pressure down to 0.70x floor.
            for (int i = 0; i < 400; ++i)
            {
                host.CompletedPair(25f);
                pool.BeginPair(basis, 4096);
            }
            check(allocator.Created == 0 && allocator.Released == 0 && pool.Current == null && blits == 0,
                "SubRect reaches 0.70x floor with zero RT allocations and zero blits");
            check(pool.IsSubRectActive && pool.ActiveSubRectWidth == 840 && pool.ActiveSubRectHeight == 630 &&
                  Math.Abs(pool.ActiveViewportRect.width - 0.7f) < 0.001f &&
                  Math.Abs(pool.ActiveViewportRect.height - 0.7f) < 0.001f &&
                  pool.ActivePixelRect.x == 0f && pool.ActivePixelRect.y == 0f &&
                  pool.ActivePixelRect.width == 840f && pool.ActivePixelRect.height == 630f,
                "SubRect computes exact [0, 0, scaledW, scaledH] pixelRect and normalized viewport bounds");

            // 0 B steady-state allocation verification across 1,000 SubRect feedback + selection ticks.
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                host.CompletedPair(i < 300 ? 25f : 4f);
                pool.BeginPair(basis, 4096);
                var vp = pool.ActiveViewportRect;
                var px = pool.ActivePixelRect;
                if (vp.width <= 0f || px.width <= 0f) throw new InvalidOperationException("Invalid sub-rect");
            });
            check(allocator.Created == 0 && blits == 0 && !pool.IsSubRectActive &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "SubRect recovers cleanly to 1.0x (clamping supersample >1.0) with 0 B allocated and 0 RTs created");

            // Verify supersampling request >1.0 never exceeds base RT dimensions.
            check(pool.TryWriteScale(1.15f), "SubRect accepts controller supersample write within configured bounds");
            pool.BeginPair(basis, 4096);
            check(!pool.IsSubRectActive && pool.Size == basis &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "SubRect clamps >1.0 scale safely to base target dimensions");

            // Verify Dispose cleanly resets SubRect state.
            check(pool.TryWriteScale(0.75f), "Stage 0.75x sub-rect");
            pool.BeginPair(basis, 4096);
            check(pool.IsSubRectActive, "SubRect active at 0.75x before dispose");
            pool.Dispose();
            check(!pool.IsSubRectActive && pool.ActiveSubRectWidth == 0 && pool.ActiveSubRectHeight == 0 &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "Disposing SubRect resets viewport state cleanly to (0, 0, 1, 1)");
        }

        CheckSingleContextSubRect(check);
    }

    sealed class FakeUrpAdditionalData : Component
    {
        public enum CameraRenderType { Base, Overlay }
        public CameraRenderType renderType => CameraRenderType.Base;
        public System.Collections.Generic.List<Camera> cameraStack { get; } = new System.Collections.Generic.List<Camera>();
        public bool renderPostProcessing => false;
        public bool m_RenderShadows = true;
    }

    static void CheckSingleContextSubRect(Action<bool, string> check)
    {
        var source = new Camera
        {
            rect = new Rect(0f, 0f, 0.7f, 0.7f),
            depth = 0f,
            nearClipPlane = 0.1f,
            farClipPlane = 100f
        };
        var data = new FakeUrpAdditionalData();
        source.AttachedComponents = new Component[] { data };
        var rightTarget = new NativeRenderTexture(1000, 1000, new IntPtr(77), srgb: true);

        using (var secondary = new SrpSecondaryEyeCamera(RenderPipelineKind.Universal, typeof(FakeUrpAdditionalData)))
        {
            check(secondary.IsValid, "Secondary SRP camera initializes for SubRect single-context check");
            Camera eye1;
            var right = new SrpEyeView(source, rightTarget, Matrix4x4.identity, null);
            check(secondary.Prepare(source, ref right, requireNoPostProcessing: true,
                    disableOcclusionCulling: false, out eye1) && eye1 != null,
                "Secondary SRP camera prepares Eye 1 cleanly");
            check(UnityValue.Same(eye1.rect, source.rect),
                "Single-context Eye 1 inherits Eye 0 SubRect viewport exactly");
            secondary.ReleaseTarget();
            check(eye1.targetTexture == null &&
                  eye1.rect.x == 0f && eye1.rect.y == 0f && eye1.rect.width == 1f && eye1.rect.height == 1f,
                "Single-context ReleaseTarget resets Eye 1 viewport cleanly to (0, 0, 1, 1)");
        }
    }
}
