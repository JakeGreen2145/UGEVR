using System;
using Ugevr;
using UnityEngine;

static class SrpEyeTargetParityChecks
{
    sealed class SpyNativePtrRenderTexture : RenderTexture
    {
        public int NativePtrCalls;

        public IntPtr GetNativeTexturePtr()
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
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var r1 = validator.Validate(leftHdr, rightHdr, hdrUrpCam);
            var r2 = validator.Validate(spyLeft, spyRight, cam, RenderPipelineKind.Universal, true, new IntPtr(0x1001), new IntPtr(0x2002));
            if (!r1.IsValid || !r2.IsValid)
                throw new InvalidOperationException("Expected valid parity in 0-alloc steady-state loop");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 2,000 SrpEyeTargetParityValidator checks, got " + (after - before));
        check(spyLeft.NativePtrCalls == 0 && spyRight.NativePtrCalls == 0,
            "Steady-state validation never invoked GetNativeTexturePtr() across 1,000 RenderTexture checks");
        check(validator.TotalChecks == 2000 && validator.PassedChecks == 2000 && validator.FailedChecks == 0,
            "Exact validator telemetry counts across 2,000 checks");
    }
}
