using System;
using Ugevr;
using UnityEngine;

static class SrpSettingsReaderChecks
{
    sealed class CustomUrpBridge
    {
        public int msaaSampleCount => 1;
        public bool supportsHDR => false;
        public float renderScale = float.NaN;
    }

    sealed class MixedAsset
    {
        public int Reads;
        public int msaaSampleCount => 4;
        public bool supportsHDR => true;
        public Platform currentPlatformRenderPipelineSettings
        {
            get { ++Reads; return Settings; }
        }
        public Platform Settings = new Platform();
    }

    sealed class Platform
    {
        public bool supportsXR => true;
        public int shadowCascadeCount => 2;
        public Range dynamicResolutionSettings = default;
    }

    struct Range
    {
        public int Reads;
        public float minPercentage { get { ++Reads; return 80; } }
        public float maxPercentage => Reads == 1 ? 120 : 0;
        public bool enabled => true;
    }

    public static void Run(Action<bool, string> check)
    {
        var asset = new MixedAsset();
        var targets = SrpTargetBinding.Targets(asset.GetType());
        var capabilities = SrpTargetBinding.Capabilities(asset.GetType());
        check(targets.TryRead(asset, out var target) && target.Msaa == 4 && target.Hdr == 1 &&
            asset.Reads == 0, "MSAA and HDR do not evaluate unrelated platform settings");
        check(capabilities.TryRead(asset, out var caps) && caps.Xr == 1 && caps.Cascades == 2 &&
            caps.Scale == 1 && caps.Msaa == 4 && asset.Reads == 1, "mixed settings use one platform snapshot");

        var scale = new SrpRenderScaleAndViewportGuard(new SrpRenderScaleGuardConfig(true, .5f, 1.5f), () => asset);
        var left = new Camera { pixelWidth = 32, pixelHeight = 32, rect = new Rect(0, 0, 1, 1) };
        var right = new Camera { pixelWidth = 32, pixelHeight = 32, rect = new Rect(0, 0, 1, 1) };
        var result = scale.Validate(left, right);
        check(result.IsOk && result.HdrpDynamicResolutionEnabled && Math.Abs(result.RenderScale - .8f) < 1e-5f &&
            asset.Settings.dynamicResolutionSettings.Reads == 0 && asset.Reads == 2,
            "range getters share a copy and leave the asset untouched");

        asset.Settings = null;
        check(!capabilities.TryRead(asset, out _) && !scale.Validate(left, right).IsOk &&
            targets.TryRead(asset, out _), "null settings only block dependent readers");
        asset.Settings = new Platform();
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool ok = true;
        for (int i = 0; i < 1000; ++i)
            ok &= capabilities.TryRead(asset, out _) && targets.TryRead(asset, out _) && scale.Validate(left, right).IsOk;
        check(ok && before == GC.GetAllocatedBytesForCurrentThread(), "warm settings reads recover without allocations");

        var custom = new CustomUrpBridge();
        bool fault = false;
        Func<object> provider = () => fault ? throw new InvalidOperationException() : custom;
        var guard = new SrpRenderScaleAndViewportGuard(scale.Config, provider);
        var probe = new SrpSinglePassStereoCapabilityDetector(new SrpSinglePassStereoProbeConfig(true), provider, () => true);
        right.pixelWidth = 16;
        var mismatch = guard.Validate(left, right);
        var capability = probe.Probe();
        check(mismatch.PipelineKind == RenderPipelineKind.CustomSrp && capability.PipelineKind == mismatch.PipelineKind &&
            capability.Capability == SrpStereoRenderCapability.UnsupportedOrUnavailable,
            "A custom pipeline containing Urp in its name uses the dispatch classifier in both guards");
        var diag = guard.ReadDiagnostics();
        check(diag.TotalChecks == 1 && diag.EyeDimensionMismatchCount == 1 && diag.RenderScaleOutOfRangeCount == 0 &&
            diag.LastFlags == (SrpRenderScaleFlags.EyeDimensionMismatch | SrpRenderScaleFlags.InvalidRenderScale),
            "Multiple failures count once under the primary status and retain both flags");
        fault = true;
        check(guard.Validate(left, right).Status == SrpRenderScaleStatus.UnsupportedOrUnavailable &&
            probe.Probe().Capability == SrpStereoRenderCapability.MultiPassRequired,
            "A failed provider blocks scale validation while the single-pass probe falls back to multi-pass");
        fault = false;
        custom.renderScale = 1;
        right.pixelWidth = left.pixelWidth;
        guard.ResetStats();
        probe.ResetStats();
        check(guard.Validate(left, right).IsOk && guard.ReadDiagnostics().TotalChecks == 1 &&
            guard.ReadDiagnostics().TypeCacheMisses == 0 && guard.ReadDiagnostics().UnavailableCount == 0 &&
            probe.Probe().Capability == SrpStereoRenderCapability.MultiPassRequired &&
            probe.ReadDiagnostics().TotalProbes == 1 && probe.ReadDiagnostics().TypeCacheMisses == 0,
            "Reset clears outcomes without discarding compiled readers or promoting a custom pipeline");
    }
}
