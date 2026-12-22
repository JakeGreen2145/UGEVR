using System;
using UnityEngine;
using Ugevr;

static class SrpMsaaAndHdrTargetGuardChecks
{
    sealed class MockUniversalRenderPipelineAsset
    {
        public int msaaSampleCount { get; set; } = 1;
        public bool supportsHDR { get; set; } = false;
    }

    enum MockHdrpMsaaSamples { None = 1, MSAA2x = 2, MSAA4x = 4, MSAA8x = 8 }
    enum MockHdrpColorBufferFormat { R11G11B10 = 0, R16G16B16A16 = 1 }

    struct MockHdrpSettings
    {
        public MockHdrpMsaaSamples msaaSampleCount;
        public MockHdrpColorBufferFormat colorBufferFormat;
    }

    sealed class MockHDRenderPipelineAsset
    {
        public MockHdrpSettings currentPlatformRenderPipelineSettings;
    }

    sealed class MockHDRenderPipelinePropertyAsset
    {
        public MockHdrpSettings Settings;
        public int SettingsPropertyReads;
        public MockHdrpSettings currentPlatformRenderPipelineSettings
        {
            get
            {
                ++SettingsPropertyReads;
                return Settings;
            }
        }
    }

    struct MockMutatingHdrpSettings
    {
        public int MutationCount;
        public MockHdrpMsaaSamples RawMsaa;
        public MockHdrpColorBufferFormat RawColorBuffer;

        public MockHdrpMsaaSamples msaaSampleCount
        {
            get
            {
                ++MutationCount;
                return RawMsaa;
            }
        }

        public MockHdrpColorBufferFormat colorBufferFormat
        {
            get
            {
                ++MutationCount;
                return RawColorBuffer;
            }
        }
    }

    sealed class MockHDRenderPipelineMutatingFieldAsset
    {
        public MockMutatingHdrpSettings currentPlatformRenderPipelineSettings;
    }

    sealed class MockIncompletePipelineAsset
    {
        public int unrelatedValue = 42;
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_MSAA_GUARD=1 enables it
        var defaultCfg = SrpMsaaAndHdrTargetGuardConfig.Resolve(false, _ => null);
        check(!defaultCfg.Enabled, "SrpMsaaAndHdrTargetGuardConfig defaults to disabled");

        var envOnCfg = SrpMsaaAndHdrTargetGuardConfig.Resolve(
            false,
            k => k == SrpMsaaAndHdrTargetGuardConfig.EnvEnableMsaaGuard ? "1" : null);
        check(envOnCfg.Enabled, "UGEVR_SRP_MSAA_GUARD=1 enables SrpMsaaAndHdrTargetGuardConfig");

        check(SrpMsaaAndHdrTargetGuard.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when disabled (zero cost)");

        var leftRt = new RenderTexture { width = 1800, height = 1800, format = RenderTextureFormat.ARGB32, antiAliasing = 1, created = true };
        var rightRt = new RenderTexture { width = 1800, height = 1800, format = RenderTextureFormat.ARGB32, antiAliasing = 1, created = true };

        var urpAsset = new MockUniversalRenderPipelineAsset { msaaSampleCount = 1, supportsHDR = false };
        object currentAsset = urpAsset;

        // 2. Disabled guard returns Disabled without touching pipeline asset
        var disabledGuard = new SrpMsaaAndHdrTargetGuard(SrpMsaaAndHdrTargetGuardConfig.Disabled, () => currentAsset);
        var disabledRes = disabledGuard.CheckTargets(leftRt, rightRt);
        check(disabledRes.Status == SrpMsaaHdrStatus.Disabled && disabledGuard.ReadDiagnostics().TotalChecks == 0,
            "Disabled guard returns Disabled and increments zero counters");

        var guard = new SrpMsaaAndHdrTargetGuard(envOnCfg, () => currentAsset);

        // 3. URP MSAA 1x + LDR match -> Ok
        var ok1x = guard.CheckTargets(leftRt, rightRt);
        check(ok1x.IsOk && ok1x.Status == SrpMsaaHdrStatus.Ok &&
              ok1x.PipelineKind == RenderPipelineKind.Universal &&
              ok1x.PipelineMsaaSamples == 1 && !ok1x.PipelineHdrEnabled,
            "URP MSAA 1x + LDR targets pass with Ok");

        // 4. URP MSAA 4x match -> Ok; 4x vs 1x target -> MsaaSampleCountMismatch
        urpAsset.msaaSampleCount = 4;
        var msaaMismatch = guard.CheckTargets(leftRt, rightRt);
        check(!msaaMismatch.IsOk && msaaMismatch.Status == SrpMsaaHdrStatus.MsaaSampleCountMismatch &&
              (msaaMismatch.Flags & SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch) != 0 &&
              msaaMismatch.PipelineMsaaSamples == 4 && msaaMismatch.LeftMsaaSamples == 1,
            "URP MSAA 4x vs 1x targets reports MsaaSampleCountMismatch");

        leftRt.antiAliasing = 4;
        rightRt.antiAliasing = 4;
        var ok4x = guard.CheckTargets(leftRt, rightRt);
        check(ok4x.IsOk && ok4x.PipelineMsaaSamples == 4 && ok4x.LeftMsaaSamples == 4,
            "URP MSAA 4x + 4x targets passes with Ok");

        // 5. HDR vs LDR mismatch -> HdrFormatMismatch; HDR + ARGBHalf -> Ok
        urpAsset.supportsHDR = true;
        var hdrMismatch = guard.CheckTargets(leftRt, rightRt);
        check(!hdrMismatch.IsOk && hdrMismatch.Status == SrpMsaaHdrStatus.HdrFormatMismatch &&
              (hdrMismatch.Flags & SrpMsaaHdrMismatchFlags.HdrFormatMismatch) != 0 &&
              hdrMismatch.PipelineHdrEnabled && !hdrMismatch.LeftIsHdr,
            "URP HDR enabled with LDR ARGB32 targets reports HdrFormatMismatch");

        leftRt.format = RenderTextureFormat.ARGBHalf;
        rightRt.format = RenderTextureFormat.ARGBHalf;
        var okHdr = guard.CheckTargets(leftRt, rightRt);
        check(okHdr.IsOk && okHdr.PipelineHdrEnabled && okHdr.LeftIsHdr && okHdr.RightIsHdr,
            "URP HDR enabled with ARGBHalf targets passes with Ok");

        // 6. Asymmetric Left/Right AA -> EyePairAsymmetry
        rightRt.antiAliasing = 2;
        var asymRes = guard.CheckTargets(leftRt, rightRt);
        check(!asymRes.IsOk && asymRes.Status == SrpMsaaHdrStatus.EyePairAsymmetry &&
              (asymRes.Flags & SrpMsaaHdrMismatchFlags.MsaaAsymmetry) != 0,
            "Asymmetric Left(4x)/Right(2x) AA reports EyePairAsymmetry");
        rightRt.antiAliasing = 4;

        // 7. Pipeline asset swap to HDRP (nested currentPlatformRenderPipelineSettings struct)
        var hdrpAsset = new MockHDRenderPipelineAsset
        {
            currentPlatformRenderPipelineSettings = new MockHdrpSettings
            {
                msaaSampleCount = MockHdrpMsaaSamples.MSAA4x,
                colorBufferFormat = MockHdrpColorBufferFormat.R16G16B16A16
            }
        };
        currentAsset = hdrpAsset;
        var hdrpOk = guard.CheckTargets(leftRt, rightRt);
        check(hdrpOk.IsOk && hdrpOk.PipelineKind == RenderPipelineKind.HighDefinition &&
              hdrpOk.PipelineMsaaSamples == 4 && hdrpOk.PipelineHdrEnabled,
            "Pipeline asset swap to HDRP binds nested settings and passes with Ok");

        // 7b. Regression: unrecognized HDRP colorBufferFormat value fails closed -> UnsupportedOrUnavailable
        hdrpAsset.currentPlatformRenderPipelineSettings.colorBufferFormat = (MockHdrpColorBufferFormat)99;
        var unknownColorBufRes = guard.CheckTargets(leftRt, rightRt);
        check(unknownColorBufRes.Status == SrpMsaaHdrStatus.UnsupportedOrUnavailable &&
              (unknownColorBufRes.Flags & SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable) != 0,
            "Unrecognized HDRP colorBufferFormat value fails closed with UnsupportedOrUnavailable");
        hdrpAsset.currentPlatformRenderPipelineSettings.colorBufferFormat = MockHdrpColorBufferFormat.R16G16B16A16;

        // 8. Missing-property pipeline asset & null pipeline asset fail closed -> UnsupportedOrUnavailable
        currentAsset = new MockIncompletePipelineAsset();
        var incompleteRes = guard.CheckTargets(leftRt, rightRt);
        check(incompleteRes.Status == SrpMsaaHdrStatus.UnsupportedOrUnavailable &&
              (incompleteRes.Flags & SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable) != 0,
            "Pipeline asset missing MSAA/HDR properties fails closed with UnsupportedOrUnavailable");

        currentAsset = null;
        var nullPipeRes = guard.CheckTargets(leftRt, rightRt);
        check(nullPipeRes.Status == SrpMsaaHdrStatus.UnsupportedOrUnavailable,
            "Null pipeline asset fails closed with UnsupportedOrUnavailable");

        // Null / uncreated RenderTexture fails closed -> UnsupportedOrUnavailable
        currentAsset = urpAsset;
        var nullRtRes = guard.CheckTargets(null, rightRt);
        check(nullRtRes.Status == SrpMsaaHdrStatus.UnsupportedOrUnavailable &&
              (nullRtRes.Flags & SrpMsaaHdrMismatchFlags.NullOrUncreatedTarget) != 0,
            "Null eye RenderTexture fails closed with UnsupportedOrUnavailable");

        // 9. Diagnostics counters & FormatDiagnostic
        var diag = guard.ReadDiagnostics();
        check(diag.TotalChecks == 11 && diag.OkCount == 4 &&
              diag.MsaaMismatchCount == 1 && diag.HdrMismatchCount == 1 &&
              diag.EyePairAsymmetryCount == 1 && diag.UnavailableCount == 4 &&
              diag.TypeCacheMisses == 3,
            "Monotonic diagnostic counters match exact check history");
        string line = diag.FormatDiagnostic();
        check(line.IndexOf("SRP_MSAA_HDR_GUARD", StringComparison.Ordinal) == 0 &&
              line.IndexOf("msaaMismatches=1", StringComparison.Ordinal) >= 0 &&
              line.IndexOf("hdrMismatches=1", StringComparison.Ordinal) >= 0 &&
              line.IndexOf("asymmetries=1", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic emits structured SRP_MSAA_HDR_GUARD telemetry");

        // 10. Zero-alloc steady state across 2,000 checks (switching between cached URP & HDRP types)
        guard.ResetStats();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r1 = guard.CheckTargets(leftRt, rightRt, urpAsset);
            var r2 = guard.CheckTargets(leftRt, rightRt, hdrpAsset);
            if (!r1.IsOk || !r2.IsOk)
                throw new InvalidOperationException("Unexpected failure in 0-alloc steady-state MSAA/HDR check loop");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 2,000 SrpMsaaAndHdrTargetGuard checks, got " + (after - before));
        var steadyDiag = guard.ReadDiagnostics();
        check(steadyDiag.TotalChecks == 2000 && steadyDiag.OkCount == 2000 && steadyDiag.TypeCacheMisses == 0,
            "Exact 2,000 steady-state checks with 0 type cache misses");

        // 11. Combined reader fetches HDRP currentPlatformRenderPipelineSettings property ONCE per check (not twice)
        var hdrpPropAsset = new MockHDRenderPipelinePropertyAsset
        {
            Settings = new MockHdrpSettings
            {
                msaaSampleCount = MockHdrpMsaaSamples.MSAA4x,
                colorBufferFormat = MockHdrpColorBufferFormat.R16G16B16A16
            }
        };
        var warmProp = guard.CheckTargets(leftRt, rightRt, hdrpPropAsset);
        check(warmProp.IsOk && warmProp.PipelineMsaaSamples == 4 && warmProp.PipelineHdrEnabled &&
              hdrpPropAsset.SettingsPropertyReads == 1,
            "HDRP property-backed currentPlatformRenderPipelineSettings read once on warm check");

        hdrpPropAsset.SettingsPropertyReads = 0;
        long beforeProp = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r = guard.CheckTargets(leftRt, rightRt, hdrpPropAsset);
            if (!r.IsOk)
                throw new InvalidOperationException("Unexpected failure in HDRP property steady-state loop");
        }
        long afterProp = GC.GetAllocatedBytesForCurrentThread();
        check(afterProp == beforeProp && hdrpPropAsset.SettingsPropertyReads == 1000,
            "Combined HDRP reader performs 1 settings property fetch per check (1,000 reads, 0 B alloc across 1,000 checks; got reads=" +
            hdrpPropAsset.SettingsPropertyReads + ", bytes=" + (afterProp - beforeProp) + ")");

        // 12. Regression: struct field with mutating nested property getters must copy once into a local
        //     and NEVER mutate the asset's live struct field.
        var mutatingAsset = new MockHDRenderPipelineMutatingFieldAsset
        {
            currentPlatformRenderPipelineSettings = new MockMutatingHdrpSettings
            {
                MutationCount = 0,
                RawMsaa = MockHdrpMsaaSamples.MSAA4x,
                RawColorBuffer = MockHdrpColorBufferFormat.R16G16B16A16
            }
        };
        var mutRes = guard.CheckTargets(leftRt, rightRt, mutatingAsset);
        check(mutRes.IsOk && mutRes.PipelineMsaaSamples == 4 && mutRes.PipelineHdrEnabled &&
              mutatingAsset.currentPlatformRenderPipelineSettings.MutationCount == 0,
            "Mutating struct property getter operates on a local copy and never mutates the asset's struct field (MutationCount=" +
            mutatingAsset.currentPlatformRenderPipelineSettings.MutationCount + ")");

        // 12. SrpCoordinatorRuntimeHost integration: strictly opt-in UGEVR_SRP_MSAA_GUARD=1,
        //     BeginPair URP MSAA match/mismatch, HDRP format mismatch, diagnostics & FormatLine,
        //     disposal/fault cleanup, and 0 B steady-state allocations across 1,000 stereo pairs.
        var hostDefaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(hostDefaultCfg.Enabled && !hostDefaultCfg.EnableMsaaAndHdrGuard,
            "EnableMsaaAndHdrGuard defaults to false when UGEVR_SRP_MSAA_GUARD is unset");

        var hostEnvOnCfg = SrpCoordinatorConfig.Resolve(
            true, false, false, false,
            k => k == SrpCoordinatorConfig.EnvEnableMsaaGuard ? "1" : null);
        check(hostEnvOnCfg.Enabled && hostEnvOnCfg.EnableMsaaAndHdrGuard,
            "UGEVR_SRP_MSAA_GUARD=1 enables EnableMsaaAndHdrGuard on SrpCoordinatorConfig");

        var hostDisabledCoordCfg = SrpCoordinatorConfig.Resolve(
            false, false, false, false,
            k => k == SrpCoordinatorConfig.EnvEnableMsaaGuard ? "1" : null);
        check(!hostDisabledCoordCfg.Enabled && !hostDisabledCoordCfg.EnableMsaaAndHdrGuard,
            "EnableMsaaAndHdrGuard stays false when coordinator is disabled");

        using (var unityHostOff = SrpCoordinatorRuntimeHost.CreateForUnity(hostDefaultCfg))
        {
            check(unityHostOff != null && unityHostOff.MsaaAndHdrTargetGuard == null &&
                  unityHostOff.LastMsaaHdrStatus == SrpMsaaHdrStatus.Disabled &&
                  unityHostOff.MsaaHdrMismatches == 0,
                "CreateForUnity leaves MsaaAndHdrTargetGuard null when EnableMsaaAndHdrGuard=false");
        }
        using (var unityHostOn = SrpCoordinatorRuntimeHost.CreateForUnity(hostEnvOnCfg))
        {
            check(unityHostOn != null && unityHostOn.MsaaAndHdrTargetGuard != null,
                "CreateForUnity wires MsaaAndHdrTargetGuard when EnableMsaaAndHdrGuard=true");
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
            var cam = new Camera { enabled = true, allowHDR = true, allowMSAA = true };

            // 11a. Disabled-by-default host: ignores URP MSAA mismatch (zero cost)
            urpAsset.msaaSampleCount = 4;
            urpAsset.supportsHDR = true;
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = urpAsset;
            leftRt.antiAliasing = 1;
            rightRt.antiAliasing = 1;
            leftRt.format = RenderTextureFormat.ARGBHalf;
            rightRt.format = RenderTextureFormat.ARGBHalf;

            using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(hostDefaultCfg, targets))
            {
                SrpEyeTargetParityResult prOff;
                using (var pair = hostOff.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, leftRt, rightRt, out prOff))
                {
                    check(pair.Active && prOff.IsValid && hostOff.MsaaAndHdrTargetGuard == null && hostOff.MsaaHdrMismatches == 0,
                        "Disabled-by-default host runs zero MSAA/HDR checks and allows valid parity pair");
                }
            }

            // 11b. Enabled host: URP MSAA mismatch fails closed, URP MSAA match passes, HDRP format mismatch fails closed
            SrpCoordinatorRuntimeHost hostRef;
            using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets))
            {
                hostRef = hostOn;
                SrpEyeTargetParityResult pr;

                // URP 4x vs 1x target -> MsaaSampleCountMismatch (fails closed!)
                using (var pairMismatch = hostOn.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, leftRt, rightRt, out pr))
                {
                    check(!pairMismatch.Active && pr.IsValid &&
                          hostOn.LastMsaaHdrStatus == SrpMsaaHdrStatus.MsaaSampleCountMismatch &&
                          (hostOn.LastMsaaHdrFlags & SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch) != 0 &&
                          hostOn.MsaaHdrMismatches == 1,
                        "Enabled host fails closed on URP MSAA 4x vs 1x mismatch and records MsaaHdrMismatches=1");
                }

                // Fix targets to 4x -> Ok!
                leftRt.antiAliasing = 4;
                rightRt.antiAliasing = 4;
                using (var pairOk = hostOn.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, leftRt, rightRt, out pr))
                {
                    check(pairOk.Active && pr.IsValid &&
                          hostOn.LastMsaaHdrStatus == SrpMsaaHdrStatus.Ok &&
                          hostOn.LastMsaaHdrFlags == SrpMsaaHdrMismatchFlags.None &&
                          hostOn.MsaaHdrMismatches == 1,
                        "Enabled host succeeds when URP 4x HDR targets match");
                }
                // Regression: diagnostics MUST retain LastMsaaHdrStatus == Ok after normal EndPair() teardown!
                SrpCoordinatorDiagnostics postPairDiag;
                check(hostOn.TryReadDiagnostics(out postPairDiag) &&
                      postPairDiag.LastMsaaHdrStatus == SrpMsaaHdrStatus.Ok &&
                      postPairDiag.LastMsaaHdrFlags == SrpMsaaHdrMismatchFlags.None &&
                      hostOn.LastMsaaHdrStatus == SrpMsaaHdrStatus.Ok,
                    "EndPair() teardown retains LastMsaaHdrStatus=Ok in host and diagnostics");

                // Swap to HDRP with LDR ARGB32 targets -> HdrFormatMismatch (fails closed!)
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = hdrpAsset;
                leftRt.format = RenderTextureFormat.ARGB32;
                rightRt.format = RenderTextureFormat.ARGB32;
                using (var pairHdrMismatch = hostOn.BeginPair(3, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, leftRt, rightRt, out pr))
                {
                    check(!pairHdrMismatch.Active &&
                          hostOn.LastMsaaHdrStatus == SrpMsaaHdrStatus.HdrFormatMismatch &&
                          (hostOn.LastMsaaHdrFlags & SrpMsaaHdrMismatchFlags.HdrFormatMismatch) != 0 &&
                          hostOn.MsaaHdrMismatches == 2,
                        "Enabled host fails closed on HDRP LDR format mismatch and records MsaaHdrMismatches=2");
                }

                SrpCoordinatorDiagnostics hDiag;
                check(hostOn.TryReadDiagnostics(out hDiag) &&
                      hDiag.MsaaHdrMismatches == 2 &&
                      hDiag.LastMsaaHdrStatus == SrpMsaaHdrStatus.HdrFormatMismatch &&
                      (hDiag.LastMsaaHdrFlags & SrpMsaaHdrMismatchFlags.HdrFormatMismatch) != 0,
                    "Host diagnostics reports MsaaHdrMismatches=2 and LastMsaaHdrStatus=HdrFormatMismatch");
                string hLine = SrpCoordinatorDiagnostics.FormatLine(hDiag);
                check(hLine.IndexOf("msaaHdrMismatches=2", StringComparison.Ordinal) >= 0 &&
                      hLine.IndexOf("lastMsaaHdrStatus=HdrFormatMismatch", StringComparison.Ordinal) >= 0 &&
                      hLine.IndexOf("lastMsaaHdrFlags=HdrFormatMismatch", StringComparison.Ordinal) >= 0,
                    "FormatLine includes msaaHdrMismatches, lastMsaaHdrStatus, and lastMsaaHdrFlags");

                // 11c. 0 B steady-state allocations across 1,000 stereo pairs
                leftRt.format = RenderTextureFormat.ARGBHalf;
                rightRt.format = RenderTextureFormat.ARGBHalf;
                // Warm one HDRP Ok pair before measuring
                using (var warm = hostOn.BeginPair(4, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, leftRt, rightRt, out pr))
                {
                    check(warm.Active && hostOn.LastMsaaHdrStatus == SrpMsaaHdrStatus.Ok, "Warm HDRP pair succeeded");
                }

                long beforeHost = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 5; f < 1005; ++f)
                {
                    using (var pair = hostOn.BeginPair(f, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, leftRt, rightRt, out pr))
                    {
                        if (!pair.Active || hostOn.LastMsaaHdrStatus != SrpMsaaHdrStatus.Ok)
                            throw new InvalidOperationException("Unexpected host MSAA/HDR state in 0-alloc loop");
                    }
                }
                long afterHost = GC.GetAllocatedBytesForCurrentThread();
                check(afterHost == beforeHost,
                    "Expected 0 B allocated across 1,000 host BeginPair stereo pairs with MSAA/HDR guard, got " + (afterHost - beforeHost));
            }

            // 11d. Disposal cleanup resets LastMsaaHdrResult cleanly
            check(hostRef.LastMsaaHdrStatus == SrpMsaaHdrStatus.Disabled &&
                  hostRef.LastMsaaHdrFlags == SrpMsaaHdrMismatchFlags.None,
                "Disposed host clears LastMsaaHdrStatus/Flags cleanly");
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
