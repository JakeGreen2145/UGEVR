using System;
using UnityEngine;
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

        // 12. SrpCoordinatorRuntimeHost integration: strictly opt-in UGEVR_SRP_SPI_PROBE=1,
        //     BeginPair probing, post-EndPair diagnostics preservation, pipeline-swap updates,
        //     Dispose()/TripFault() cleanup, and 0 B disabled + steady-state allocations.
        var hostDefaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(hostDefaultCfg.Enabled && !hostDefaultCfg.EnableSinglePassStereoProbe,
            "EnableSinglePassStereoProbe defaults to false when UGEVR_SRP_SPI_PROBE is unset");

        var hostEnvOnCfg = SrpCoordinatorConfig.Resolve(
            true, false, false, false,
            k => k == SrpCoordinatorConfig.EnvEnableSpiProbe ? "1" : null);
        check(hostEnvOnCfg.Enabled && hostEnvOnCfg.EnableSinglePassStereoProbe,
            "UGEVR_SRP_SPI_PROBE=1 enables EnableSinglePassStereoProbe on SrpCoordinatorConfig");

        var hostDisabledCoordCfg = SrpCoordinatorConfig.Resolve(
            false, false, false, false,
            k => k == SrpCoordinatorConfig.EnvEnableSpiProbe ? "1" : null);
        check(!hostDisabledCoordCfg.Enabled && !hostDisabledCoordCfg.EnableSinglePassStereoProbe,
            "EnableSinglePassStereoProbe stays false when coordinator is disabled");

        using (var unityHostOff = SrpCoordinatorRuntimeHost.CreateForUnity(hostDefaultCfg))
        {
            check(unityHostOff != null && unityHostOff.SinglePassStereoDetector == null &&
                  unityHostOff.LastStereoCapability == SrpStereoRenderCapability.Disabled &&
                  unityHostOff.LastStereoCapabilityFlags == SrpStereoCapabilityFlags.None,
                "CreateForUnity leaves SinglePassStereoDetector null when EnableSinglePassStereoProbe=false");
        }
        using (var unityHostOn = SrpCoordinatorRuntimeHost.CreateForUnity(hostEnvOnCfg))
        {
            check(unityHostOn != null && unityHostOn.SinglePassStereoDetector != null,
                "CreateForUnity wires SinglePassStereoDetector when EnableSinglePassStereoProbe=true");
        }

        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                CameraType = typeof(Camera)
            };
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
            var cam = new Camera { enabled = true };

            // 12a. Disabled-by-default host: 0 B steady-state, SinglePassStereoDetector == null
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = urpAsset;
            using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(hostDefaultCfg, targets))
            {
                // Warm 1 pair
                using (var p0 = hostOff.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false)) { }
                long beforeOff = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 2; f < 202; ++f)
                {
                    using (var p = hostOff.BeginPair(f, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        if (!p.Active || hostOff.SinglePassStereoDetector != null)
                            throw new InvalidOperationException("Disabled SPI probe host must not allocate or activate detector");
                    }
                }
                long afterOff = GC.GetAllocatedBytesForCurrentThread();
                check(afterOff == beforeOff && hostOff.LastStereoCapability == SrpStereoRenderCapability.Disabled,
                    "Disabled SPI probe host allocates 0 B and keeps LastStereoCapability=Disabled");
            }

            // 12b. Enabled host: URP SPI candidate -> post-EndPair preservation -> HDRP swap -> 0 B across 1,000 pairs -> Dispose cleanup
            var hostSpiDetector = new SrpSinglePassStereoCapabilityDetector(
                new SrpSinglePassStereoProbeConfig(true),
                () => UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline,
                () => true);

            SrpCoordinatorRuntimeHost hostRef;
            using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(
                hostEnvOnCfg, targets, singlePassStereoDetector: hostSpiDetector))
            {
                hostRef = hostOn;
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = urpAsset;
                using (var p1 = hostOn.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(p1.Active &&
                          hostOn.LastStereoCapability == SrpStereoRenderCapability.SinglePassInstancedCandidate &&
                          (hostOn.LastStereoCapabilityFlags & SrpStereoCapabilityFlags.UniversalPipeline) != 0,
                        "Host BeginPair probes URP as SinglePassInstancedCandidate");
                }
                // Post-EndPair diagnostics preservation
                SrpCoordinatorDiagnostics postEndPairDiag;
                check(hostOn.TryReadDiagnostics(out postEndPairDiag) &&
                      postEndPairDiag.LastStereoCapability == SrpStereoRenderCapability.SinglePassInstancedCandidate &&
                      (postEndPairDiag.LastStereoCapabilityFlags & SrpStereoCapabilityFlags.UniversalPipeline) != 0 &&
                      hostOn.LastStereoCapability == SrpStereoRenderCapability.SinglePassInstancedCandidate,
                    "Normal EndPair() preserves LastStereoCapability and LastStereoCapabilityFlags in host and diagnostics");
                string lineDiag = SrpCoordinatorDiagnostics.FormatLine(postEndPairDiag);
                check(lineDiag.IndexOf("lastStereoCapability=SinglePassInstancedCandidate", StringComparison.Ordinal) >= 0 &&
                      lineDiag.IndexOf("lastStereoCapabilityFlags=", StringComparison.Ordinal) >= 0,
                    "FormatLine includes lastStereoCapability and lastStereoCapabilityFlags");

                // Pipeline swap URP -> HDRP updates snapshot cleanly
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = hdrpAsset;
                using (var p2 = hostOn.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(p2.Active &&
                          hostOn.LastStereoCapability == SrpStereoRenderCapability.SinglePassInstancedCandidate &&
                          (hostOn.LastStereoCapabilityFlags & SrpStereoCapabilityFlags.HighDefinitionPipeline) != 0,
                        "Pipeline swap URP -> HDRP updates LastStereoCapabilityFlags to HighDefinitionPipeline");
                }

                // 0 B steady-state across 1,000 host BeginPair cycles
                long beforeHost = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 3; f < 1003; ++f)
                {
                    using (var p = hostOn.BeginPair(f, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        if (!p.Active || hostOn.LastStereoCapability != SrpStereoRenderCapability.SinglePassInstancedCandidate)
                            throw new InvalidOperationException("Unexpected host SPI capability state in 0-alloc loop");
                    }
                }
                long afterHost = GC.GetAllocatedBytesForCurrentThread();
                check(afterHost == beforeHost,
                    "Expected 0 B allocated across 1,000 host BeginPair cycles with SPI probe, got " + (afterHost - beforeHost));
            }
            // Dispose cleanup
            check(hostRef.LastStereoCapability == SrpStereoRenderCapability.Disabled &&
                  hostRef.LastStereoCapabilityFlags == SrpStereoCapabilityFlags.None,
                "Host Dispose() clears LastStereoCapability and LastStereoCapabilityFlags");

            // 12c. TripFault() cleanup clears LastStereoCapabilitySnapshot
            var faultDetector = new SrpSinglePassStereoCapabilityDetector(
                new SrpSinglePassStereoProbeConfig(true),
                () => UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline,
                () => true);
            var faultCfg = new SrpCoordinatorConfig(true, false, true, false, false, false, false, true);
            var throwingConsumer = new ThrowingCullConsumer();
            using (var faultHost = SrpCoordinatorRuntimeHost.CreateForTargets(
                faultCfg, targets, singlePassStereoDetector: faultDetector))
            {
                using (var pf = faultHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, throwingConsumer))
                {
                    check(pf.Active && faultHost.LastStereoCapability == SrpStereoRenderCapability.SinglePassInstancedCandidate,
                        "Fault fixture probed SinglePassInstancedCandidate before fault");
                    using (var el = faultHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false)) { el.CommitLeftEyeIfAuthorized(); }
                    using (var er = faultHost.BeginEye(1, cam, 1, 80f, 4, 0UL, true, false)) { }
                }
                SrpCoordinatorDiagnostics faultDiag;
                check(faultHost.Faulted &&
                      faultHost.LastStereoCapability == SrpStereoRenderCapability.Disabled &&
                      faultHost.LastStereoCapabilityFlags == SrpStereoCapabilityFlags.None &&
                      faultHost.TryReadDiagnostics(out faultDiag) &&
                      faultDiag.LastStereoCapability == SrpStereoRenderCapability.Disabled,
                    "TripFault() clears LastStereoCapability and LastStereoCapabilityFlags cleanly");
            }

            // 12d. Regression: re-entrant SPI probe callback calling host.Dispose() during BeginPair()
            //      MUST return an inactive PairLease and NOT publish a stale probe result.
            SrpCoordinatorRuntimeHost reentrantHost = null;
            var reentrantDetector = new SrpSinglePassStereoCapabilityDetector(
                new SrpSinglePassStereoProbeConfig(true),
                () =>
                {
                    if (reentrantHost != null)
                        reentrantHost.Dispose();
                    return urpAsset;
                },
                () => true);
            reentrantHost = SrpCoordinatorRuntimeHost.CreateForTargets(
                hostEnvOnCfg, targets, singlePassStereoDetector: reentrantDetector);
            try
            {
                using (var pr = reentrantHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(!pr.Active && !reentrantHost.Active &&
                          reentrantHost.LastStereoCapability == SrpStereoRenderCapability.Disabled &&
                          reentrantHost.LastStereoCapabilityFlags == SrpStereoCapabilityFlags.None,
                        "Re-entrant SPI probe Dispose() during BeginPair returns inactive PairLease and publishes no stale snapshot");
                }
            }
            finally
            {
                if (reentrantHost != null)
                    reentrantHost.Dispose();
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }

    sealed class ThrowingCullConsumer : ISrpRightEyeCullConsumer
    {
        public bool ConsumeCullToken(ulong cullToken) => throw new InvalidOperationException("Simulated cull consumer fault");
    }
}
