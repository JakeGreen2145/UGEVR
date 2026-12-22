using System;
using UnityEngine;
using Ugevr;

static class SrpRenderScaleAndViewportGuardChecks
{
    sealed class FakeUniversalRenderPipelineAsset
    {
        public float renderScale = 1.0f;
    }

    struct FakeHdrpDynamicResolutionSettingsFields
    {
        public bool enabled;
        public float minPercentage;
        public float maxPercentage;
    }

    struct FakeHdrpRenderPipelineSettingsFields
    {
        public FakeHdrpDynamicResolutionSettingsFields dynamicResolutionSettings;
    }

    sealed class FakeHDRenderPipelineAssetFields
    {
        public FakeHdrpRenderPipelineSettingsFields currentPlatformRenderPipelineSettings;
    }

    struct FakeHdrpDynamicResolutionSettingsProps
    {
        public bool EnabledValue;
        public float MinValue;
        public float MaxValue;
        public bool enabled => EnabledValue;
        public float minPercentage => MinValue;
        public float maxPercentage => MaxValue;
    }

    struct FakeHdrpRenderPipelineSettingsProps
    {
        public FakeHdrpDynamicResolutionSettingsProps DynResValue;
        public FakeHdrpDynamicResolutionSettingsProps dynamicResolutionSettings => DynResValue;
    }

    sealed class FakeHDRenderPipelineAssetProps
    {
        public FakeHdrpRenderPipelineSettingsProps SettingsValue;
        public FakeHdrpRenderPipelineSettingsProps currentPlatformRenderPipelineSettings => SettingsValue;
    }

    sealed class FakeUnrecognizedPipelineAsset
    {
        public int unrelatedSetting = 42;
    }

    static Camera CreateStereoEyeCamera(int width = 1920, int height = 1080)
    {
        return new Camera
        {
            enabled = true,
            pixelWidth = width,
            pixelHeight = height,
            rect = new Rect(0f, 0f, 1f, 1f)
        };
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_RENDER_SCALE_GUARD=1 enables it
        var defaultCfg = SrpRenderScaleGuardConfig.Resolve(false, getEnv: _ => null);
        check(!defaultCfg.Enabled &&
              Math.Abs(defaultCfg.MinRenderScale - SrpRenderScaleGuardConfig.DefaultMinRenderScale) < 1e-6f &&
              Math.Abs(defaultCfg.MaxRenderScale - SrpRenderScaleGuardConfig.DefaultMaxRenderScale) < 1e-6f &&
              defaultCfg.RequireFullFrameViewport,
            "SrpRenderScaleGuardConfig defaults to disabled with standard bounds and RequireFullFrameViewport");

        var envOnCfg = SrpRenderScaleGuardConfig.Resolve(
            false,
            getEnv: k => k == SrpRenderScaleGuardConfig.EnvEnableRenderScaleGuard ? "1" : null);
        check(envOnCfg.Enabled,
            "UGEVR_SRP_RENDER_SCALE_GUARD=1 enables SrpRenderScaleGuardConfig");

        check(SrpRenderScaleAndViewportGuard.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when SrpRenderScaleGuardConfig is disabled");

        var unityGuard = SrpRenderScaleAndViewportGuard.CreateForUnity(envOnCfg);
        check(unityGuard != null && unityGuard.Enabled,
            "CreateForUnity returns enabled guard when UGEVR_SRP_RENDER_SCALE_GUARD=1");

        // 2. Disabled guard allocates 0 B and never invokes pipeline provider
        int disabledProviderCalls = 0;
        var leftCam = CreateStereoEyeCamera(2048, 2048);
        var rightCam = CreateStereoEyeCamera(2048, 2048);
        var disabledGuard = new SrpRenderScaleAndViewportGuard(
            SrpRenderScaleGuardConfig.Disabled,
            () => { ++disabledProviderCalls; return null; });

        var disRes = disabledGuard.Validate(leftCam, rightCam);
        check(disRes.Status == SrpRenderScaleStatus.Disabled && disabledProviderCalls == 0,
            "Disabled guard returns Disabled without touching pipeline provider");

        long beforeDis = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r = disabledGuard.Validate(leftCam, rightCam);
            if (r.Status != SrpRenderScaleStatus.Disabled)
                throw new InvalidOperationException("Unexpected status from disabled render-scale guard");
        }
        long afterDis = GC.GetAllocatedBytesForCurrentThread();
        check(afterDis == beforeDis && disabledProviderCalls == 0,
            "Disabled SrpRenderScaleAndViewportGuard allocates 0 B across 1,000 checks, got " + (afterDis - beforeDis));

        // 3. URP valid renderScale + 0 B steady-state across 1,000 checks
        var urpAsset = new FakeUniversalRenderPipelineAsset { renderScale = 1.0f };
        object activeAsset = urpAsset;
        var guard = new SrpRenderScaleAndViewportGuard(envOnCfg, () => activeAsset);

        var urpOk = guard.Validate(leftCam, rightCam);
        check(urpOk.IsOk &&
              urpOk.PipelineKind == RenderPipelineKind.Universal &&
              Math.Abs(urpOk.RenderScale - 1.0f) < 1e-6f &&
              !urpOk.HdrpDynamicResolutionEnabled &&
              urpOk.LeftWidth == 2048 && urpOk.RightWidth == 2048 &&
              guard.ReadDiagnostics().TypeCacheMisses == 1,
            "URP valid renderScale=1.0 passes with single type-cache bind");

        long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r = guard.Validate(leftCam, rightCam);
            if (!r.IsOk)
                throw new InvalidOperationException("Expected URP steady-state check to pass");
        }
        long afterSteady = GC.GetAllocatedBytesForCurrentThread();
        check(afterSteady == beforeSteady && guard.ReadDiagnostics().TypeCacheMisses == 1,
            "Expected 0 B allocated across 1,000 URP steady-state checks, got " + (afterSteady - beforeSteady));

        // 4. URP invalid / out-of-range renderScale (NaN, Inf, <=0, <min, >max)
        urpAsset.renderScale = float.NaN;
        var nanRes = guard.Validate(leftCam, rightCam);
        check(nanRes.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (nanRes.Flags & SrpRenderScaleFlags.InvalidRenderScale) != 0,
            "URP NaN renderScale rejected with InvalidRenderScale");

        urpAsset.renderScale = float.PositiveInfinity;
        var infRes = guard.Validate(leftCam, rightCam);
        check(infRes.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (infRes.Flags & SrpRenderScaleFlags.InvalidRenderScale) != 0,
            "URP Infinity renderScale rejected with InvalidRenderScale");

        urpAsset.renderScale = 0f;
        var zeroRes = guard.Validate(leftCam, rightCam);
        check(zeroRes.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (zeroRes.Flags & SrpRenderScaleFlags.InvalidRenderScale) != 0,
            "URP zero renderScale rejected with InvalidRenderScale");

        urpAsset.renderScale = -0.5f;
        var negRes = guard.Validate(leftCam, rightCam);
        check(negRes.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (negRes.Flags & SrpRenderScaleFlags.InvalidRenderScale) != 0,
            "URP negative renderScale rejected with InvalidRenderScale");

        urpAsset.renderScale = 0.1f;
        var lowRes = guard.Validate(leftCam, rightCam);
        check(lowRes.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (lowRes.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0,
            "URP renderScale below MinRenderScale rejected with RenderScaleOutOfBounds");

        urpAsset.renderScale = 2.5f;
        var highRes = guard.Validate(leftCam, rightCam);
        check(highRes.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (highRes.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0,
            "URP renderScale above MaxRenderScale rejected with RenderScaleOutOfBounds");

        urpAsset.renderScale = 1.0f;

        // 5. HDRP direct-field struct chain (Ldflda path) & property-getter struct path (local copy)
        var hdrpFields = new FakeHDRenderPipelineAssetFields
        {
            currentPlatformRenderPipelineSettings = new FakeHdrpRenderPipelineSettingsFields
            {
                dynamicResolutionSettings = new FakeHdrpDynamicResolutionSettingsFields
                {
                    enabled = true,
                    minPercentage = 75f,
                    maxPercentage = 100f
                }
            }
        };
        activeAsset = hdrpFields;
        var hdrpOk = guard.Validate(leftCam, rightCam);
        check(hdrpOk.IsOk &&
              hdrpOk.PipelineKind == RenderPipelineKind.HighDefinition &&
              hdrpOk.HdrpDynamicResolutionEnabled &&
              (hdrpOk.Flags & SrpRenderScaleFlags.HdrpDynamicResolutionEnabled) != 0 &&
              Math.Abs(hdrpOk.RenderScale - 0.75f) < 1e-5f,
            "HDRP direct-field dynamicResolutionSettings (75%..100%) passes");

        // HDRP out-of-range minPercentage
        hdrpFields.currentPlatformRenderPipelineSettings.dynamicResolutionSettings.minPercentage = 10f;
        var hdrpLow = guard.Validate(leftCam, rightCam);
        check(hdrpLow.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (hdrpLow.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0,
            "HDRP dynamicResolutionSettings minPercentage=10% rejected as out-of-bounds");

        // HDRP inverted min > max
        hdrpFields.currentPlatformRenderPipelineSettings.dynamicResolutionSettings.minPercentage = 120f;
        hdrpFields.currentPlatformRenderPipelineSettings.dynamicResolutionSettings.maxPercentage = 80f;
        var hdrpInv = guard.Validate(leftCam, rightCam);
        check(hdrpInv.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (hdrpInv.Flags & SrpRenderScaleFlags.InvalidRenderScale) != 0,
            "HDRP dynamicResolutionSettings min > max rejected as InvalidRenderScale");

        // HDRP property-getter nested struct path (must copy to local, never Ldflda on property)
        var hdrpProps = new FakeHDRenderPipelineAssetProps
        {
            SettingsValue = new FakeHdrpRenderPipelineSettingsProps
            {
                DynResValue = new FakeHdrpDynamicResolutionSettingsProps
                {
                    EnabledValue = true,
                    MinValue = 80f,
                    MaxValue = 100f
                }
            }
        };
        activeAsset = hdrpProps;
        var hdrpPropsOk = guard.Validate(leftCam, rightCam);
        check(hdrpPropsOk.IsOk &&
              hdrpPropsOk.PipelineKind == RenderPipelineKind.HighDefinition &&
              Math.Abs(hdrpPropsOk.RenderScale - 0.8f) < 1e-5f,
            "HDRP nested property-getter dynamicResolutionSettings passes cleanly");

        // 0 B steady-state on HDRP property path
        long beforeHdrp = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r = guard.Validate(leftCam, rightCam);
            if (!r.IsOk)
                throw new InvalidOperationException("Expected HDRP steady-state check to pass");
        }
        long afterHdrp = GC.GetAllocatedBytesForCurrentThread();
        check(afterHdrp == beforeHdrp,
            "Expected 0 B allocated across 1,000 HDRP steady-state checks, got " + (afterHdrp - beforeHdrp));

        // 6. Built-in RP (null pipeline asset) passes when cameras match
        activeAsset = null;
        var builtInOk = guard.Validate(leftCam, rightCam);
        check(builtInOk.IsOk &&
              builtInOk.PipelineKind == RenderPipelineKind.BuiltIn &&
              Math.Abs(builtInOk.RenderScale - 1.0f) < 1e-6f,
            "Built-in RP (null asset) passes with RenderScale=1.0");

        // 7. Left/right eye pixel dimension mismatch & invalid zero dimensions
        activeAsset = urpAsset;
        var mismatchedRight = CreateStereoEyeCamera(1920, 1080);
        var dimMismatch = guard.Validate(leftCam, mismatchedRight);
        check(dimMismatch.Status == SrpRenderScaleStatus.EyeDimensionMismatch &&
              (dimMismatch.Flags & SrpRenderScaleFlags.EyeDimensionMismatch) != 0 &&
              dimMismatch.LeftWidth == 2048 && dimMismatch.RightWidth == 1920,
            "Mismatched Left/Right eye dimensions rejected with EyeDimensionMismatch");

        var zeroDimCam = CreateStereoEyeCamera(0, 1080);
        var invalidDim = guard.Validate(zeroDimCam, rightCam);
        check(invalidDim.Status == SrpRenderScaleStatus.InvalidCameraOrDimensions &&
              (invalidDim.Flags & SrpRenderScaleFlags.InvalidEyeDimensions) != 0,
            "Zero eye pixel dimension rejected with InvalidCameraOrDimensions");

        // 8. Asymmetric & non-full-frame viewport sub-rects
        var leftHalf = CreateStereoEyeCamera(2048, 2048);
        leftHalf.rect = new Rect(0f, 0f, 0.5f, 1f);
        var rightHalf = CreateStereoEyeCamera(2048, 2048);
        rightHalf.rect = new Rect(0.5f, 0f, 0.5f, 1f);
        var asymVp = guard.Validate(leftHalf, rightHalf);
        check(asymVp.Status == SrpRenderScaleStatus.ViewportMismatch &&
              (asymVp.Flags & SrpRenderScaleFlags.AsymmetricViewportRect) != 0 &&
              (asymVp.Flags & SrpRenderScaleFlags.NonFullFrameViewport) != 0,
            "Asymmetric split-screen sub-rects rejected with ViewportMismatch");

        var subLeft = CreateStereoEyeCamera(2048, 2048);
        subLeft.rect = new Rect(0.1f, 0.1f, 0.8f, 0.8f);
        var subRight = CreateStereoEyeCamera(2048, 2048);
        subRight.rect = new Rect(0.1f, 0.1f, 0.8f, 0.8f);
        var nonFullVp = guard.Validate(subLeft, subRight);
        check(nonFullVp.Status == SrpRenderScaleStatus.ViewportMismatch &&
              (nonFullVp.Flags & SrpRenderScaleFlags.NonFullFrameViewport) != 0 &&
              (nonFullVp.Flags & SrpRenderScaleFlags.AsymmetricViewportRect) == 0,
            "Symmetric non-full-frame viewport rejected when RequireFullFrameViewport=true");

        var badRectCam = CreateStereoEyeCamera(2048, 2048);
        badRectCam.rect = new Rect(0.5f, 0f, 0.8f, 1f);
        var invalidVp = guard.Validate(badRectCam, rightCam);
        check(invalidVp.Status == SrpRenderScaleStatus.ViewportMismatch &&
              (invalidVp.Flags & SrpRenderScaleFlags.InvalidViewportRect) != 0,
            "Out-of-bounds viewport rect rejected with InvalidViewportRect");

        // 9. Null / destroyed camera fails closed
        var nullCamRes = guard.Validate(null, rightCam);
        check(nullCamRes.Status == SrpRenderScaleStatus.InvalidCameraOrDimensions &&
              (nullCamRes.Flags & SrpRenderScaleFlags.NullOrDestroyedCamera) != 0,
            "Null eye camera rejected with NullOrDestroyedCamera");

        var destroyedCam = CreateStereoEyeCamera(2048, 2048);
        UnityEngine.Object.Destroy(destroyedCam);
        var destCamRes = guard.Validate(leftCam, destroyedCam);
        check(destCamRes.Status == SrpRenderScaleStatus.InvalidCameraOrDimensions &&
              (destCamRes.Flags & SrpRenderScaleFlags.NullOrDestroyedCamera) != 0,
            "Destroyed eye camera rejected with NullOrDestroyedCamera");

        // 10. Unrecognized pipeline asset fails closed (UnsupportedOrUnavailable)
        activeAsset = new FakeUnrecognizedPipelineAsset();
        var unrecRes = guard.Validate(leftCam, rightCam);
        check(unrecRes.Status == SrpRenderScaleStatus.UnsupportedOrUnavailable &&
              (unrecRes.Flags & SrpRenderScaleFlags.PipelinePropertiesMissing) != 0 &&
              unrecRes.PipelineKind == RenderPipelineKind.CustomSrp,
            "Unrecognized pipeline asset fails closed with UnsupportedOrUnavailable");

        // 11. Diagnostics snapshot & FormatDiagnostic + ResetStats
        var diag = guard.ReadDiagnostics();
        check(diag.Enabled &&
              diag.TotalChecks == 2020 &&
              diag.OkCount == 2004 &&
              diag.RenderScaleOutOfRangeCount == 8 &&
              diag.EyeDimensionMismatchCount == 1 &&
              diag.ViewportMismatchCount == 3 &&
              diag.InvalidCameraCount == 3 &&
              diag.UnavailableCount == 1 &&
              diag.TypeCacheMisses == 4,
            "SrpRenderScaleDiagnostics counters match exact validation counts (total=" + diag.TotalChecks +
            " ok=" + diag.OkCount + " scale=" + diag.RenderScaleOutOfRangeCount +
            " dim=" + diag.EyeDimensionMismatchCount + " vp=" + diag.ViewportMismatchCount +
            " cam=" + diag.InvalidCameraCount + " unavail=" + diag.UnavailableCount +
            " misses=" + diag.TypeCacheMisses + ")");

        string formatted = diag.FormatDiagnostic();
        check(formatted.IndexOf("SRP_RENDER_SCALE_GUARD enabled=true", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("status=UnsupportedOrUnavailable", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("scaleOutOfRange=8", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("dimMismatch=1", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("viewportMismatch=3", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic includes expected structured fields");

        guard.ResetStats();
        var afterReset = guard.ReadDiagnostics();
        check(afterReset.TotalChecks == 0 && afterReset.OkCount == 0 && afterReset.UnavailableCount == 0,
            "ResetStats zeroes all diagnostic counters");

        // 12. Fixed-scale paths (Built-in RP & HDRP with dynamic resolution disabled) enforce MinRenderScale/MaxRenderScale
        var cappedCfg = new SrpRenderScaleGuardConfig(true, minRenderScale: 0.5f, maxRenderScale: 0.9f);
        object cappedAsset = null;
        var cappedGuard = new SrpRenderScaleAndViewportGuard(cappedCfg, () => cappedAsset);

        var builtInCapped = cappedGuard.Validate(leftCam, rightCam);
        check(builtInCapped.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (builtInCapped.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0 &&
              builtInCapped.PipelineKind == RenderPipelineKind.BuiltIn &&
              Math.Abs(builtInCapped.RenderScale - 1.0f) < 1e-6f,
            "Built-in RP fixed scale 1.0 is rejected when MaxRenderScale=0.9 excludes 1.0");

        var hdrpDisabledDynRes = new FakeHDRenderPipelineAssetFields
        {
            currentPlatformRenderPipelineSettings = new FakeHdrpRenderPipelineSettingsFields
            {
                dynamicResolutionSettings = new FakeHdrpDynamicResolutionSettingsFields
                {
                    enabled = false,
                    minPercentage = 60f,
                    maxPercentage = 80f
                }
            }
        };
        cappedAsset = hdrpDisabledDynRes;
        var hdrpFixedCapped = cappedGuard.Validate(leftCam, rightCam);
        check(hdrpFixedCapped.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (hdrpFixedCapped.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0 &&
              hdrpFixedCapped.PipelineKind == RenderPipelineKind.HighDefinition &&
              !hdrpFixedCapped.HdrpDynamicResolutionEnabled &&
              Math.Abs(hdrpFixedCapped.RenderScale - 1.0f) < 1e-6f,
            "HDRP with dynamicResolutionSettings.enabled=false (fixed scale 1.0) is rejected when MaxRenderScale=0.9 excludes 1.0");

        var urpInRange = new FakeUniversalRenderPipelineAsset { renderScale = 0.8f };
        cappedAsset = urpInRange;
        var urpCappedOk = cappedGuard.Validate(leftCam, rightCam);
        check(urpCappedOk.IsOk && Math.Abs(urpCappedOk.RenderScale - 0.8f) < 1e-6f,
            "URP renderScale=0.8 passes inside [0.5, 0.9]");

        // Also check lower bound excluding 1.0 ([1.1, 1.5])
        var floorCfg = new SrpRenderScaleGuardConfig(true, minRenderScale: 1.1f, maxRenderScale: 1.5f);
        object floorAsset = null;
        var floorGuard = new SrpRenderScaleAndViewportGuard(floorCfg, () => floorAsset);
        var builtInFloor = floorGuard.Validate(leftCam, rightCam);
        floorAsset = hdrpDisabledDynRes;
        var hdrpFixedFloor = floorGuard.Validate(leftCam, rightCam);
        check(builtInFloor.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (builtInFloor.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0 &&
              hdrpFixedFloor.Status == SrpRenderScaleStatus.RenderScaleOutOfRange &&
              (hdrpFixedFloor.Flags & SrpRenderScaleFlags.RenderScaleOutOfBounds) != 0,
            "Built-in RP and HDRP fixed-scale 1.0 are both rejected when MinRenderScale=1.1 excludes 1.0");
    }
}
