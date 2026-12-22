using System;
using Ugevr;

static class SrpSinglePassStereoCapabilityDetectorChecks
{
    sealed class MockUniversalRenderPipelineAsset
    {
        public int msaaSampleCount { get; set; } = 1;
        public bool supportsHDR { get; set; } = true;
        public float renderScale { get; set; } = 1.0f;
        public int shadowCascadeCount { get; set; } = 4;
        public bool supportsSinglePassInstanced { get; set; } = true;
    }

    enum MockHdrpMsaaSamples { None = 1, MSAA2x = 2, MSAA4x = 4, MSAA8x = 8 }
    enum MockHdrpColorBufferFormat { R11G11B10 = 0, R16G16B16A16 = 1 }

    struct MockHdrpSettings
    {
        public MockHdrpMsaaSamples msaaSampleCount;
        public MockHdrpColorBufferFormat colorBufferFormat;
        public bool supportXR;
    }

    sealed class MockHDRenderPipelineAsset
    {
        int settingsGetterCount;
        MockHdrpSettings settings;
        public int SettingsGetterCalls => settingsGetterCount;

        public MockHdrpSettings currentPlatformRenderPipelineSettings
        {
            get
            {
                ++settingsGetterCount;
                return settings;
            }
            set => settings = value;
        }
    }

    struct MutatingHdrpSettings
    {
        public MockHdrpMsaaSamples msaaSampleCount;
        public MockHdrpColorBufferFormat colorBufferFormat;
        public int MutationCount;

        public bool supportXR
        {
            get
            {
                ++MutationCount;
                return true;
            }
        }
    }

    sealed class MockHDRenderPipelineMutatingFieldAsset
    {
        public MutatingHdrpSettings currentPlatformRenderPipelineSettings;
    }

    sealed class MockIncompletePipelineAsset
    {
        public int unrelated = 7;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_SPI_PROBE=1 enables it
        var defaultCfg = SrpSinglePassStereoProbeConfig.Resolve(false, _ => null);
        check(!defaultCfg.Enabled, "SrpSinglePassStereoProbeConfig defaults to disabled");

        var envOnCfg = SrpSinglePassStereoProbeConfig.Resolve(
            false,
            k => k == SrpSinglePassStereoProbeConfig.EnvEnableSpiProbe ? "1" : null);
        check(envOnCfg.Enabled, "UGEVR_SRP_SPI_PROBE=1 enables SrpSinglePassStereoProbeConfig");

        check(SrpSinglePassStereoCapabilityDetector.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when disabled (zero cost)");

        object currentAsset = null;
        bool envSpi = true;

        // 2. Disabled detector returns Disabled without probing
        var disabledDetector = new SrpSinglePassStereoCapabilityDetector(
            SrpSinglePassStereoProbeConfig.Disabled, () => currentAsset, () => envSpi);
        var disabledSnap = disabledDetector.Probe();
        check(disabledSnap.Capability == SrpStereoRenderCapability.Disabled &&
              disabledDetector.ReadDiagnostics().TotalProbes == 0,
            "Disabled detector returns Disabled and performs zero probes");

        var detector = new SrpSinglePassStereoCapabilityDetector(envOnCfg, () => currentAsset, () => envSpi);

        // 3. Built-in RP (null asset) -> MultiPassRequired
        var builtInSnap = detector.Probe();
        check(builtInSnap.Capability == SrpStereoRenderCapability.MultiPassRequired &&
              builtInSnap.PipelineKind == RenderPipelineKind.BuiltIn &&
              (builtInSnap.Flags & SrpStereoCapabilityFlags.BuiltInPipeline) != 0,
            "Built-in RP classifies as MultiPassRequired");

        // 4. URP with SPI enabled + renderScale=1.0 -> SinglePassInstancedCandidate
        var urpAsset = new MockUniversalRenderPipelineAsset
        {
            msaaSampleCount = 4,
            supportsHDR = true,
            renderScale = 1.0f,
            shadowCascadeCount = 4,
            supportsSinglePassInstanced = true
        };
        currentAsset = urpAsset;
        var urpSpi = detector.Probe();
        check(urpSpi.IsSinglePassCandidate &&
              urpSpi.PipelineKind == RenderPipelineKind.Universal &&
              urpSpi.MsaaSampleCount == 4 && urpSpi.SupportsHdr && urpSpi.ShadowCascadeCount == 4 &&
              (urpSpi.Flags & (SrpStereoCapabilityFlags.UniversalPipeline |
                               SrpStereoCapabilityFlags.HasHdrEnabled |
                               SrpStereoCapabilityFlags.HasMsaaEnabled |
                               SrpStereoCapabilityFlags.HasShadowCascades |
                               SrpStereoCapabilityFlags.HasXrSinglePassSupport)) ==
              (SrpStereoCapabilityFlags.UniversalPipeline |
               SrpStereoCapabilityFlags.HasHdrEnabled |
               SrpStereoCapabilityFlags.HasMsaaEnabled |
               SrpStereoCapabilityFlags.HasShadowCascades |
               SrpStereoCapabilityFlags.HasXrSinglePassSupport),
            "URP with SPI support and unit renderScale classifies as SinglePassInstancedCandidate");

        // 5. URP with non-unit renderScale (0.75) -> MultiPassRequired + HasNonUnitRenderScale
        urpAsset.renderScale = 0.75f;
        var urpScaled = detector.Probe();
        check(urpScaled.Capability == SrpStereoRenderCapability.MultiPassRequired &&
              (urpScaled.Flags & SrpStereoCapabilityFlags.HasNonUnitRenderScale) != 0,
            "URP with non-unit renderScale=0.75 falls back to MultiPassRequired");
        urpAsset.renderScale = 1.0f;

        // 6. HDRP swap: reads currentPlatformRenderPipelineSettings ONCE per probe; supportXR=true -> SPI candidate, false -> MultiPassRequired
        var hdrpAsset = new MockHDRenderPipelineAsset
        {
            currentPlatformRenderPipelineSettings = new MockHdrpSettings
            {
                msaaSampleCount = MockHdrpMsaaSamples.MSAA2x,
                colorBufferFormat = MockHdrpColorBufferFormat.R16G16B16A16,
                supportXR = true
            }
        };
        currentAsset = hdrpAsset;
        var hdrpSpi = detector.Probe();
        check(hdrpSpi.IsSinglePassCandidate &&
              hdrpSpi.PipelineKind == RenderPipelineKind.HighDefinition &&
              hdrpSpi.MsaaSampleCount == 2 && hdrpSpi.SupportsHdr &&
              hdrpAsset.SettingsGetterCalls == 1,
            "HDRP reads currentPlatformRenderPipelineSettings ONCE and classifies as SinglePassInstancedCandidate");

        hdrpAsset.currentPlatformRenderPipelineSettings = new MockHdrpSettings
        {
            msaaSampleCount = MockHdrpMsaaSamples.MSAA2x,
            colorBufferFormat = MockHdrpColorBufferFormat.R16G16B16A16,
            supportXR = false
        };
        var hdrpNoXr = detector.Probe();
        check(hdrpNoXr.Capability == SrpStereoRenderCapability.MultiPassRequired &&
              !hdrpNoXr.SupportsXrSinglePass &&
              hdrpAsset.SettingsGetterCalls == 2,
            "HDRP with supportXR=false falls back to MultiPassRequired");

        // 7. Unrecognized HDRP colorBufferFormat fails closed -> UnsupportedOrUnavailable
        hdrpAsset.currentPlatformRenderPipelineSettings = new MockHdrpSettings
        {
            msaaSampleCount = MockHdrpMsaaSamples.MSAA2x,
            colorBufferFormat = (MockHdrpColorBufferFormat)99,
            supportXR = true
        };
        var hdrpBadFmt = detector.Probe();
        check(hdrpBadFmt.Capability == SrpStereoRenderCapability.UnsupportedOrUnavailable &&
              (hdrpBadFmt.Flags & SrpStereoCapabilityFlags.UnrecognizedPipelineValue) != 0,
            "Unrecognized HDRP colorBufferFormat fails closed with UnsupportedOrUnavailable");

        // 8. Nested struct field with a mutating property getter copies to local (never mutates asset field!)
        var mutatingAsset = new MockHDRenderPipelineMutatingFieldAsset
        {
            currentPlatformRenderPipelineSettings = new MutatingHdrpSettings
            {
                msaaSampleCount = MockHdrpMsaaSamples.None,
                colorBufferFormat = MockHdrpColorBufferFormat.R11G11B10,
                MutationCount = 0
            }
        };
        var mutSnap = detector.Probe(mutatingAsset);
        check(mutSnap.IsSinglePassCandidate && mutatingAsset.currentPlatformRenderPipelineSettings.MutationCount == 0,
            "Nested struct field with property getter copies to local without mutating asset field");

        // 9. Missing-property unknown pipeline asset fails closed -> UnsupportedOrUnavailable
        var incompleteAsset = new MockIncompletePipelineAsset();
        var missingSnap = detector.Probe(incompleteAsset);
        check(missingSnap.Capability == SrpStereoRenderCapability.UnsupportedOrUnavailable &&
              (missingSnap.Flags & SrpStereoCapabilityFlags.PipelinePropertiesMissing) != 0,
            "Pipeline asset missing MSAA/HDR properties fails closed with UnsupportedOrUnavailable");

        // 10. Diagnostics & FormatDiagnostic
        var diag = detector.ReadDiagnostics();
        check(diag.TotalProbes == 8 && diag.SinglePassCandidateCount == 3 &&
              diag.MultiPassRequiredCount == 3 && diag.UnavailableCount == 2 &&
              diag.TypeCacheMisses == 4,
            "Monotonic diagnostic counters match exact probe history");
        string line = diag.FormatDiagnostic();
        check(line.IndexOf("SRP_SPI_CAPABILITY", StringComparison.Ordinal) == 0 &&
              line.IndexOf("spiCandidates=3", StringComparison.Ordinal) >= 0 &&
              line.IndexOf("multiPass=3", StringComparison.Ordinal) >= 0 &&
              line.IndexOf("unavailable=2", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic emits structured SRP_SPI_CAPABILITY telemetry");

        // 11. Zero-allocation steady state across 2,000 probes (Built-in + URP + HDRP swaps)
        hdrpAsset.currentPlatformRenderPipelineSettings = new MockHdrpSettings
        {
            msaaSampleCount = MockHdrpMsaaSamples.MSAA4x,
            colorBufferFormat = MockHdrpColorBufferFormat.R16G16B16A16,
            supportXR = true
        };
        detector.ResetStats();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; ++i)
        {
            var r0 = detector.Probe(null);
            var r1 = detector.Probe(urpAsset);
            var r2 = detector.Probe(hdrpAsset);
            var r3 = detector.Probe(incompleteAsset);
            if (r0.Capability != SrpStereoRenderCapability.MultiPassRequired ||
                !r1.IsSinglePassCandidate ||
                !r2.IsSinglePassCandidate ||
                r3.Capability != SrpStereoRenderCapability.UnsupportedOrUnavailable)
                throw new InvalidOperationException("Unexpected capability result in 0-alloc steady-state loop");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 2,000 SrpSinglePassStereoCapabilityDetector probes, got " + (after - before));
        var steadyDiag = detector.ReadDiagnostics();
        check(steadyDiag.TotalProbes == 2000 && steadyDiag.TypeCacheMisses == 0,
            "Exact 2,000 steady-state probes with 0 type cache misses");
    }
}
