using System;
using Ugevr;
using UnityEngine;

static class SrpEyeTargetParityChecks
{
    sealed class SpyNativePtrRenderTexture : RenderTexture
    {
        public int NativePtrCalls;

        public override IntPtr GetNativeTexturePtr()
        {
            ++NativePtrCalls;
            throw new InvalidOperationException("SrpEyeTargetParityValidator must never call GetNativeTexturePtr() per-frame");
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var validator = new SrpEyeTargetParityValidator();

        var hdrUrpCam = new SrpEyeTargetCameraExpectation(
            allowHdr: true,
            allowMsaa: true,
            pipelineKind: RenderPipelineKind.Universal,
            requireDepthBuffer: true);

        var leftHdr = new SrpEyeTargetDescriptor(
            isPresent: true, isCreated: true, width: 2048, height: 2048,
            formatCode: (int)RenderTextureFormat.ARGBHalf, isSrgb: false, isHdrFormat: true,
            antiAliasing: 4, depthBits: 24, instanceId: 101, nativeTexturePtr: 0x1000L);

        var rightHdr = new SrpEyeTargetDescriptor(
            isPresent: true, isCreated: true, width: 2048, height: 2048,
            formatCode: (int)RenderTextureFormat.ARGBHalf, isSrgb: false, isHdrFormat: true,
            antiAliasing: 4, depthBits: 24, instanceId: 102, nativeTexturePtr: 0x2000L);

        // 1. Parity pass
        var pass = validator.Validate(leftHdr, rightHdr, hdrUrpCam);
        check(pass.IsValid && pass.Issues == SrpEyeTargetParityIssue.None &&
              validator.TotalChecks == 1 && validator.PassedChecks == 1 && validator.FailedChecks == 0,
            "Matching HDR URP L/R eye targets pass parity validation");

        // 2. Dimension mismatch & invalid dimensions
        var rightWrongDim = new SrpEyeTargetDescriptor(
            true, true, 1024, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 4, 24, 102, 0x2000L);
        var dimRes = validator.Validate(leftHdr, rightWrongDim, hdrUrpCam);
        check(!dimRes.IsValid && (dimRes.Issues & SrpEyeTargetParityIssue.DimensionMismatch) != 0,
            "Dimension mismatch detected cleanly");

        var rightZeroDim = new SrpEyeTargetDescriptor(
            true, true, 0, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 4, 24, 102, 0x2000L);
        var zeroDimRes = validator.Validate(leftHdr, rightZeroDim, hdrUrpCam);
        check(!zeroDimRes.IsValid && (zeroDimRes.Issues & SrpEyeTargetParityIssue.InvalidDimensions) != 0,
            "Zero/invalid dimensions detected cleanly");

        // 3. MSAA mismatch & camera allowMSAA=false mismatch
        var rightWrongMsaa = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 1, 24, 102, 0x2000L);
        var msaaRes = validator.Validate(leftHdr, rightWrongMsaa, hdrUrpCam);
        check(!msaaRes.IsValid && (msaaRes.Issues & SrpEyeTargetParityIssue.MsaaMismatch) != 0,
            "L/R MSAA mismatch detected cleanly");

        var noMsaaCam = new SrpEyeTargetCameraExpectation(true, false, RenderPipelineKind.HighDefinition, true);
        var msaaCamRes = validator.Validate(leftHdr, rightHdr, noMsaaCam);
        check(!msaaCamRes.IsValid && (msaaCamRes.Issues & SrpEyeTargetParityIssue.MsaaCameraTargetMismatch) != 0,
            "MSAA > 1 target with camera allowMSAA=false detected cleanly");

        // 4. Format mismatch, sRGB mismatch, HDR+sRGB conflict, and HDR camera -> LDR target mismatch
        var rightLdr = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGB32, true, false, 4, 24, 102, 0x2000L);
        var fmtRes = validator.Validate(leftHdr, rightLdr, hdrUrpCam);
        check(!fmtRes.IsValid &&
              (fmtRes.Issues & SrpEyeTargetParityIssue.FormatMismatch) != 0 &&
              (fmtRes.Issues & SrpEyeTargetParityIssue.SrgbMismatch) != 0 &&
              (fmtRes.Issues & SrpEyeTargetParityIssue.HdrCameraLdrTargetMismatch) != 0,
            "Format, sRGB, and HDR-camera/LDR-target mismatches all detected");

        var leftHdrSrgb = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, true, true, 4, 24, 101, 0x1000L);
        var rightHdrSrgb = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, true, true, 4, 24, 102, 0x2000L);
        var hdrSrgbRes = validator.Validate(leftHdrSrgb, rightHdrSrgb, hdrUrpCam);
        check(!hdrSrgbRes.IsValid && (hdrSrgbRes.Issues & SrpEyeTargetParityIssue.HdrSrgbConflict) != 0,
            "HDR target with sRGB=true flagged as HdrSrgbConflict");

        // 5. Depth mismatch & required depth missing
        var leftNoDepth = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 4, 0, 101, 0x1000L);
        var rightNoDepth = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 4, 0, 102, 0x2000L);
        var depthReqRes = validator.Validate(leftNoDepth, rightNoDepth, hdrUrpCam);
        check(!depthReqRes.IsValid && (depthReqRes.Issues & SrpEyeTargetParityIssue.DepthMismatch) != 0,
            "Missing depth buffer flagged when RequireDepthBuffer is true");

        // 6. Aliased L/R textures (by InstanceId, by NativeTexturePtr, and by RenderTexture reference)
        var aliasedById = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 4, 24, 101, 0x2000L);
        var aliasIdRes = validator.Validate(leftHdr, aliasedById, hdrUrpCam);
        check(!aliasIdRes.IsValid && (aliasIdRes.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0,
            "Aliased L/R InstanceId refused cleanly");

        var aliasedByPtr = new SrpEyeTargetDescriptor(
            true, true, 2048, 2048, (int)RenderTextureFormat.ARGBHalf, false, true, 4, 24, 102, 0x1000L);
        var aliasPtrRes = validator.Validate(leftHdr, aliasedByPtr, hdrUrpCam);
        check(!aliasPtrRes.IsValid && (aliasPtrRes.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0,
            "Aliased L/R NativeTexturePtr refused cleanly");

        // 7. Null, destroyed, and uncreated RenderTexture checks via Unity RenderTexture overload
        var cam = new Camera { allowHDR = true, allowMSAA = true };
        var rtLeft = new RenderTexture { width = 1800, height = 1800, format = RenderTextureFormat.ARGBHalf, sRGB = false, created = true };
        var rtRight = new RenderTexture { width = 1800, height = 1800, format = RenderTextureFormat.ARGBHalf, sRGB = false, created = true };

        var rtPass = validator.Validate(rtLeft, rtRight, cam, RenderPipelineKind.Universal, true);
        check(rtPass.IsValid, "Distinct created HDR RenderTextures pass Unity Validate overload");

        var rtAlias = validator.Validate(rtLeft, rtLeft, cam, RenderPipelineKind.Universal, true);
        check(!rtAlias.IsValid && (rtAlias.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0,
            "Aliased RenderTexture reference refused cleanly");

        var rtNull = validator.Validate(null, rtRight, cam, RenderPipelineKind.Universal, true);
        check(!rtNull.IsValid && (rtNull.Issues & SrpEyeTargetParityIssue.NullOrDestroyedLeft) != 0,
            "Null Left RenderTexture refused cleanly");

        rtRight.created = false;
        var rtUncreated = validator.Validate(rtLeft, rtRight, cam, RenderPipelineKind.Universal, true);
        check(!rtUncreated.IsValid && (rtUncreated.Issues & SrpEyeTargetParityIssue.NotCreatedRight) != 0,
            "Destroyed/uncreated Right RenderTexture (IsCreated == false) refused cleanly");
        string diagLine = rtUncreated.FormatDiagnostic();
        check(diagLine.IndexOf("SRP_EYE_TARGET_PARITY valid=false", StringComparison.Ordinal) == 0 &&
              diagLine.IndexOf("NotCreatedRight", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic emits structured diagnostic summary");
        rtRight.created = true;

        // 8. Regression: per-frame validation NEVER invokes GetNativeTexturePtr() (no render-thread stall),
        //    while still rejecting aliased creation-time native texture pointers passed by the caller.
        var spyLeft = new SpyNativePtrRenderTexture { width = 1800, height = 1800, format = RenderTextureFormat.ARGBHalf, sRGB = false, created = true };
        var spyRight = new SpyNativePtrRenderTexture { width = 1800, height = 1800, format = RenderTextureFormat.ARGBHalf, sRGB = false, created = true };

        var spyPass = validator.Validate(
            spyLeft, spyRight, cam, RenderPipelineKind.Universal, true,
            new IntPtr(0x1001), new IntPtr(0x2002));
        check(spyPass.IsValid && spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Distinct creation-time native IDs pass without ever invoking GetNativeTexturePtr()");

        var spyAliased = validator.Validate(
            spyLeft, spyRight, cam, RenderPipelineKind.Universal, true,
            new IntPtr(0xBEEF), new IntPtr(0xBEEF));
        check(!spyAliased.IsValid &&
              (spyAliased.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0 &&
              spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Aliased creation-time native IDs are rejected without invoking GetNativeTexturePtr()");

        // 9. Zero-alloc steady-state verification across 2,000 validations (both POD and RenderTexture overloads)
        validator.ResetStats();
        NoAllocations.OnCurrentThread(check, 1000, i =>
        {
            var r1 = validator.Validate(leftHdr, rightHdr, hdrUrpCam);
            var r2 = validator.Validate(spyLeft, spyRight, cam, RenderPipelineKind.Universal, true, new IntPtr(0x1001), new IntPtr(0x2002));
            if (!r1.IsValid || !r2.IsValid)
                throw new InvalidOperationException("Expected valid parity in 0-alloc steady-state loop");
        });
        check(spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Steady-state validation never invoked GetNativeTexturePtr() across 1,000 RenderTexture checks");
        check(validator.TotalChecks == 2000 && validator.PassedChecks == 2000 && validator.FailedChecks == 0,
            "Exact validator telemetry counts across 2,000 checks");

        // 10. SrpCoordinatorRuntimeHost BeginPair eye-target parity wiring, diagnostics & 0 B steady state
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUrpPipelineAsset();
            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                CameraType = typeof(Camera)
            };
            var cfg = new SrpCoordinatorConfig(true, false, false, false);
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
            var hostCam = new Camera { enabled = true, allowHDR = true, allowMSAA = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };

            // A pipeline getter may end the pair and start the next one during validation.
            // The late result and the stale lease must leave that replacement untouched.
            var guardConfig = new SrpCoordinatorConfig(true, false, false, false, enableRenderScaleGuard: true);
            Action replace = null;
            var scale = new SrpRenderScaleAndViewportGuard(new SrpRenderScaleGuardConfig(true), () =>
            {
                replace?.Invoke();
                return null;
            });
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(guardConfig, targets, renderScaleGuard: scale))
            {
                var first = host.BeginPair(1, hostCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                var stale = first;
                SrpCoordinatorRuntimeHost.PairLease next = default;
                replace = () =>
                {
                    replace = null;
                    first.Dispose();
                    next = host.BeginPair(2, hostCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                };
                var source = new Camera { pixelWidth = 128, pixelHeight = 128, rect = new Rect(0, 0, 1, 1) };
                check(!host.TryCheckPairRenderScaleAndViewport(source, source, out var late) &&
                    late.LeftWidth == 0 && host.LastRenderScaleResult.LeftWidth == 0 && next.Current,
                    "A replaced pair never publishes late viewport observations");
                stale.Dispose();
                check(next.Current && host.TryCheckPairRenderScaleAndViewport(source, source, out var current) &&
                    current.LeftWidth == 128 && host.LastRenderScaleResult.LeftWidth == 128,
                    "The replacement pair owns its viewport results after stale disposal");
                next.Dispose();
            }

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets))
            {
                // Valid L/R eye targets -> pair starts, 0 failures, never calls GetNativeTexturePtr()
                SrpEyeTargetParityResult pRes;
                using (var pair = host.BeginPair(
                    1, hostCam, leftPose, leftF, rightPose, rightF, 80f, 4, false,
                    spyLeft, spyRight, out pRes, true, new IntPtr(0x1001), new IntPtr(0x2002)))
                {
                    check(pair.Active && pRes.IsValid && host.EyeTargetParityFailures == 0 &&
                          host.LastEyeTargetParityStatus == SrpEyeTargetParityIssue.None,
                        "Host BeginPair with valid L/R eye targets starts pair cleanly with 0 parity failures");
                }
                check(spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
                    "Host BeginPair parity check never invokes GetNativeTexturePtr()");

                // Aliased creation-time native IDs -> fail-closed (pair does NOT start), failure counter incremented
                using (var pair = host.BeginPair(
                    2, hostCam, leftPose, leftF, rightPose, rightF, 80f, 4, false,
                    spyLeft, spyRight, out pRes, true, new IntPtr(0xDEAD), new IntPtr(0xDEAD)))
                {
                    check(!pair.Active && !pRes.IsValid &&
                          (pRes.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0 &&
                          host.EyeTargetParityFailures == 1 &&
                          (host.LastEyeTargetParityStatus & SrpEyeTargetParityIssue.AliasedTargets) != 0,
                        "Host BeginPair refuses aliased eye targets fail-closed and records parity failure");
                }

                // Dimension mismatch -> fail-closed, counter == 2, diagnostics & FormatLine reflect exact status
                spyRight.width = 900;
                using (var pair = host.BeginPair(
                    3, hostCam, leftPose, leftF, rightPose, rightF, 80f, 4, false,
                    spyLeft, spyRight, out pRes, true, new IntPtr(0x1001), new IntPtr(0x2002)))
                {
                    check(!pair.Active && !pRes.IsValid &&
                          (pRes.Issues & SrpEyeTargetParityIssue.DimensionMismatch) != 0,
                        "Host BeginPair refuses mismatched dimensions fail-closed");
                }
                spyRight.width = 1800;

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag) &&
                      diag.PairsStarted == 1 &&
                      diag.EyeTargetParityFailures == 2 &&
                      (diag.LastEyeTargetParityStatus & SrpEyeTargetParityIssue.DimensionMismatch) != 0,
                    "Host diagnostics reports exact PairsStarted=1, EyeTargetParityFailures=2, LastEyeTargetParityStatus=DimensionMismatch");
                string line = SrpCoordinatorDiagnostics.FormatLine(diag);
                check(line.IndexOf("eyeTargetParityFailures=2", StringComparison.Ordinal) >= 0 &&
                      line.IndexOf("lastEyeTargetParity=DimensionMismatch", StringComparison.Ordinal) >= 0,
                    "FormatLine includes eyeTargetParityFailures=2 and lastEyeTargetParity=DimensionMismatch");

                // 0 B steady-state allocation across 1,000 host BeginPair parity-validated pairs
                NoAllocations.OnCurrentThread(check, 1000, i =>
                {
                    SrpEyeTargetParityResult loopRes;
                    using (var pair = host.BeginPair(
                        i, hostCam, leftPose, leftF, rightPose, rightF, 80f, 4, false,
                        spyLeft, spyRight, out loopRes, true, new IntPtr(0x1001), new IntPtr(0x2002)))
                    {
                        if (!pair.Active || !loopRes.IsValid)
                            throw new InvalidOperationException("Expected valid host BeginPair parity in 0-alloc loop");
                    }
                }, start: 4);
                check(spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
                    "1,000 host BeginPair parity checks never invoked GetNativeTexturePtr()");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }

    sealed class MockUrpPipelineAsset { }
}
