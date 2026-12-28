using System;
using Ugevr;
using UnityEngine;
using static SrpPairFixture;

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

    static SpyNativePtrRenderTexture SpyTarget() =>
        new() { width = 1800, height = 1800, format = RenderTextureFormat.ARGBHalf, sRGB = false, created = true };

    static SrpEyeTargetDescriptor Target(int id, long ptr, int width = 2048, int samples = 4,
        bool hdr = true, bool srgb = false, int depth = 24) =>
        new(true, true, width, 2048, (int)(hdr ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32),
            srgb, hdr, samples, depth, id, ptr);

    public static void Run(Action<bool, string> check)
    {
        CheckPipeline(check, RenderPipelineKind.Universal, new MockUniversalRenderPipelineAsset());
        CheckPipeline(check, RenderPipelineKind.HighDefinition, new MockHDRenderPipelineAsset());
        // An unrecognized pipeline still enforces creation-time identity and dimension checks.
        CheckHost(check, RenderPipelineKind.CustomSrp, new object(), SpyTarget(), SpyTarget());
    }

    static void CheckPipeline(Action<bool, string> assert, RenderPipelineKind pipeline, object asset)
    {
        void Check(bool valid, string label) => assert(valid, pipeline + " " + label);
        var validator = new SrpEyeTargetParityValidator();
        var hdrCamera = new SrpEyeTargetCameraExpectation(true, true, pipeline, true);
        var leftHdr = Target(101, 0x1000);
        var rightHdr = Target(102, 0x2000);
        var pass = validator.Validate(leftHdr, rightHdr, hdrCamera);
        Check(pass.IsValid && pass.Issues == SrpEyeTargetParityIssue.None &&
            validator.TotalChecks == 1 && validator.PassedChecks == 1 && validator.FailedChecks == 0,
            "Matching HDR targets pass parity validation");

        void Reject(SrpEyeTargetDescriptor left, SrpEyeTargetDescriptor right,
            SrpEyeTargetParityIssue expected, bool allowMsaa = true)
        {
            var camera = new SrpEyeTargetCameraExpectation(true, allowMsaa, pipeline, true);
            var result = validator.Validate(left, right, camera);
            Check(!result.IsValid && result.Issues == expected,
                $"Expected {expected} for IDs {left.InstanceId}/{right.InstanceId}, got {result.Issues}");
        }

        Reject(leftHdr, Target(102, 0x2000, width: 1024), SrpEyeTargetParityIssue.DimensionMismatch);
        Reject(leftHdr, Target(102, 0x2000, width: 0), SrpEyeTargetParityIssue.InvalidDimensions);
        Reject(leftHdr, Target(102, 0x2000, samples: 1), SrpEyeTargetParityIssue.MsaaMismatch);
        Reject(leftHdr, rightHdr, SrpEyeTargetParityIssue.MsaaCameraTargetMismatch, allowMsaa: false);
        Reject(leftHdr, Target(102, 0x2000, hdr: false, srgb: true),
            SrpEyeTargetParityIssue.FormatMismatch | SrpEyeTargetParityIssue.SrgbMismatch |
            SrpEyeTargetParityIssue.HdrCameraLdrTargetMismatch);
        Reject(Target(101, 0x1000, srgb: true), Target(102, 0x2000, srgb: true), SrpEyeTargetParityIssue.HdrSrgbConflict);
        Reject(Target(101, 0x1000, depth: 0), Target(102, 0x2000, depth: 0), SrpEyeTargetParityIssue.DepthMismatch);
        Reject(leftHdr, Target(101, 0x2000), SrpEyeTargetParityIssue.AliasedTargets);
        Reject(leftHdr, Target(102, 0x1000), SrpEyeTargetParityIssue.AliasedTargets);

        // Null, destroyed, and uncreated RenderTexture checks via Unity RenderTexture overload
        var cam = new Camera { allowHDR = true, allowMSAA = true };
        var spyLeft = SpyTarget();
        var spyRight = SpyTarget();

        var rtPass = validator.Validate(spyLeft, spyRight, cam, pipeline, true);
        Check(rtPass.IsValid, "Distinct created HDR RenderTextures pass Unity Validate overload");

        var rtAlias = validator.Validate(spyLeft, spyLeft, cam, pipeline, true);
        Check(!rtAlias.IsValid && (rtAlias.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0,
            "Aliased RenderTexture reference refused cleanly");

        var rtNull = validator.Validate(null, spyRight, cam, pipeline, true);
        Check(!rtNull.IsValid && (rtNull.Issues & SrpEyeTargetParityIssue.NullOrDestroyedLeft) != 0,
            "Null Left RenderTexture refused cleanly");

        spyRight.created = false;
        var rtUncreated = validator.Validate(spyLeft, spyRight, cam, pipeline, true);
        Check(!rtUncreated.IsValid && (rtUncreated.Issues & SrpEyeTargetParityIssue.NotCreatedRight) != 0,
            "Destroyed/uncreated Right RenderTexture (IsCreated == false) refused cleanly");
        string diagLine = rtUncreated.FormatDiagnostic();
        Check(diagLine.IndexOf("SRP_EYE_TARGET_PARITY valid=false", StringComparison.Ordinal) == 0 &&
              diagLine.IndexOf("NotCreatedRight", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic emits structured diagnostic summary");

        // Regression: per-frame validation NEVER invokes GetNativeTexturePtr() (no render-thread stall),
        //    while still rejecting aliased creation-time native texture pointers passed by the caller.
        spyRight.created = true;
        var spyPass = validator.Validate(
            spyLeft, spyRight, cam, pipeline, true,
            new IntPtr(0x1001), new IntPtr(0x2002));
        Check(spyPass.IsValid && spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Distinct creation-time native IDs pass without ever invoking GetNativeTexturePtr()");

        var spyAliased = validator.Validate(
            spyLeft, spyRight, cam, pipeline, true,
            new IntPtr(0xBEEF), new IntPtr(0xBEEF));
        Check(!spyAliased.IsValid &&
              (spyAliased.Issues & SrpEyeTargetParityIssue.AliasedTargets) != 0 &&
              spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Aliased creation-time native IDs are rejected without invoking GetNativeTexturePtr()");

        // Zero-alloc steady-state verification across 2,000 validations (both POD and RenderTexture overloads)
        validator.ResetStats();
        NoAllocations.OnCurrentThread(Check, 1000, i =>
        {
            var r1 = validator.Validate(leftHdr, rightHdr, hdrCamera);
            var r2 = validator.Validate(spyLeft, spyRight, cam, pipeline, true, new IntPtr(0x1001), new IntPtr(0x2002));
            if (!r1.IsValid || !r2.IsValid)
                throw new InvalidOperationException("Expected valid parity in 0-alloc steady-state loop");
        });
        Check(spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Steady-state validation never invoked GetNativeTexturePtr() across 1,000 RenderTexture checks");
        Check(validator.TotalChecks == 2000 && validator.PassedChecks == 2000 && validator.FailedChecks == 0,
            "Exact validator telemetry counts across 2,000 checks");

        CheckHost(Check, pipeline, asset, spyLeft, spyRight);
    }

    static void CheckHost(Action<bool, string> check, RenderPipelineKind pipeline, object asset,
        SpyNativePtrRenderTexture spyLeft, SpyNativePtrRenderTexture spyRight)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = asset;
            var targets = Bindings();
            var cfg = new SrpCoordinatorConfig(true, false, false, false);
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
                var first = BeginPair(host, 1, hostCam);
                var stale = first;
                SrpCoordinatorRuntimeHost.PairLease next = default;
                replace = () =>
                {
                    replace = null;
                    first.Dispose();
                    next = BeginPair(host, 2, hostCam);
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
                    1, hostCam, LeftPose, LeftFrustum, RightPose, RightFrustum, 80f, 4, false,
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
                    2, hostCam, LeftPose, LeftFrustum, RightPose, RightFrustum, 80f, 4, false,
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
                    3, hostCam, LeftPose, LeftFrustum, RightPose, RightFrustum, 80f, 4, false,
                    spyLeft, spyRight, out pRes, true, new IntPtr(0x1001), new IntPtr(0x2002)))
                {
                    check(!pair.Active && !pRes.IsValid &&
                          (pRes.Issues & SrpEyeTargetParityIssue.DimensionMismatch) != 0,
                        "Host BeginPair refuses mismatched dimensions fail-closed");
                }
                spyRight.width = 1800;

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag) &&
                      diag.PipelineKind == pipeline && diag.PairsStarted == 1 &&
                      diag.EyeTargetParityFailures == 2 &&
                      (diag.LastEyeTargetParityStatus & SrpEyeTargetParityIssue.DimensionMismatch) != 0,
                    "Host reports the selected pipeline, one started pair and two parity failures ending in DimensionMismatch");
                string line = SrpCoordinatorDiagnostics.FormatLine(diag);
                check(line.IndexOf("eyeTargetParityFailures=2", StringComparison.Ordinal) >= 0 &&
                      line.IndexOf("lastEyeTargetParity=DimensionMismatch", StringComparison.Ordinal) >= 0,
                    "FormatLine includes eyeTargetParityFailures=2 and lastEyeTargetParity=DimensionMismatch");

                // 0 B steady-state allocation across 1,000 host BeginPair parity-validated pairs
                NoAllocations.OnCurrentThread(check, 1000, i =>
                {
                    SrpEyeTargetParityResult loopRes;
                    using (var pair = host.BeginPair(
                        i, hostCam, LeftPose, LeftFrustum, RightPose, RightFrustum, 80f, 4, false,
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
}
