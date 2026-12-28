using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    [Flags]
    public enum SrpEyeTargetParityIssue
    {
        None = 0,
        NullOrDestroyedLeft = 1 << 0,
        NullOrDestroyedRight = 1 << 1,
        NotCreatedLeft = 1 << 2,
        NotCreatedRight = 1 << 3,
        AliasedTargets = 1 << 4,
        InvalidDimensions = 1 << 5,
        DimensionMismatch = 1 << 6,
        FormatMismatch = 1 << 7,
        SrgbMismatch = 1 << 8,
        MsaaMismatch = 1 << 9,
        DepthMismatch = 1 << 10,
        HdrCameraLdrTargetMismatch = 1 << 11,
        MsaaCameraTargetMismatch = 1 << 12,
        HdrSrgbConflict = 1 << 13
    }

    public readonly struct SrpEyeTargetDescriptor
    {
        public readonly bool IsPresent;
        public readonly bool IsCreated;
        public readonly int Width;
        public readonly int Height;
        public readonly int FormatCode;
        public readonly bool IsSrgb;
        public readonly bool IsHdrFormat;
        public readonly int AntiAliasing;
        public readonly int DepthBits;
        public readonly int InstanceId;
        public readonly long NativeTexturePtr;

        public SrpEyeTargetDescriptor(
            bool isPresent,
            bool isCreated,
            int width,
            int height,
            int formatCode,
            bool isSrgb,
            bool isHdrFormat,
            int antiAliasing,
            int depthBits,
            int instanceId = 0,
            long nativeTexturePtr = 0L)
        {
            IsPresent = isPresent;
            IsCreated = isCreated;
            Width = width;
            Height = height;
            FormatCode = formatCode;
            IsSrgb = isSrgb;
            IsHdrFormat = isHdrFormat;
            AntiAliasing = antiAliasing;
            DepthBits = depthBits;
            InstanceId = instanceId;
            NativeTexturePtr = nativeTexturePtr;
        }
    }

    public readonly struct SrpEyeTargetCameraExpectation
    {
        public readonly bool AllowHdr;
        public readonly bool AllowMsaa;
        public readonly RenderPipelineKind PipelineKind;
        public readonly bool RequireDepthBuffer;

        public SrpEyeTargetCameraExpectation(
            bool allowHdr,
            bool allowMsaa,
            RenderPipelineKind pipelineKind = RenderPipelineKind.BuiltIn,
            bool requireDepthBuffer = false)
        {
            AllowHdr = allowHdr;
            AllowMsaa = allowMsaa;
            PipelineKind = pipelineKind;
            RequireDepthBuffer = requireDepthBuffer;
        }
    }

    public readonly struct SrpEyeTargetParityResult
    {
        public readonly SrpEyeTargetParityIssue Issues;
        public readonly SrpEyeTargetDescriptor Left;
        public readonly SrpEyeTargetDescriptor Right;

        public bool IsValid => Issues == SrpEyeTargetParityIssue.None;

        public SrpEyeTargetParityResult(
            SrpEyeTargetParityIssue issues,
            SrpEyeTargetDescriptor left,
            SrpEyeTargetDescriptor right)
        {
            Issues = issues;
            Left = left;
            Right = right;
        }

        // Formats a single-line diagnostic summary. Call only on failure / logging, never per-frame.
        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(192);
            sb.Append("SRP_EYE_TARGET_PARITY valid=").Append(IsValid ? "true" : "false");
            sb.Append(" issues=").Append(Issues);
            sb.Append(" left=").Append(Left.Width.ToString(CultureInfo.InvariantCulture))
              .Append('x').Append(Left.Height.ToString(CultureInfo.InvariantCulture))
              .Append("/fmt=").Append(Left.FormatCode.ToString(CultureInfo.InvariantCulture))
              .Append("/srgb=").Append(Left.IsSrgb ? "1" : "0")
              .Append("/aa=").Append(Left.AntiAliasing.ToString(CultureInfo.InvariantCulture))
              .Append("/depth=").Append(Left.DepthBits.ToString(CultureInfo.InvariantCulture));
            sb.Append(" right=").Append(Right.Width.ToString(CultureInfo.InvariantCulture))
              .Append('x').Append(Right.Height.ToString(CultureInfo.InvariantCulture))
              .Append("/fmt=").Append(Right.FormatCode.ToString(CultureInfo.InvariantCulture))
              .Append("/srgb=").Append(Right.IsSrgb ? "1" : "0")
              .Append("/aa=").Append(Right.AntiAliasing.ToString(CultureInfo.InvariantCulture))
              .Append("/depth=").Append(Right.DepthBits.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Zero-allocation stereo RenderTexture parity validator for Built-in, URP, and HDRP.
    // Detects null/destroyed/uncreated/aliased L/R eye textures, dimension/format/sRGB/MSAA/depth
    // mismatches, and source-camera HDR/MSAA incompatibilities before stereo rendering.
    public sealed class SrpEyeTargetParityValidator
    {

        long totalChecks;
        long passedChecks;
        long failedChecks;
        SrpEyeTargetParityIssue lastIssues;

        public long TotalChecks => totalChecks;
        public long PassedChecks => passedChecks;
        public long FailedChecks => failedChecks;
        public SrpEyeTargetParityIssue LastIssues => lastIssues;

        public void ResetStats()
        {
            totalChecks = 0;
            passedChecks = 0;
            failedChecks = 0;
            lastIssues = SrpEyeTargetParityIssue.None;
        }

        // Never calls RenderTexture.GetNativeTexturePtr() per-frame (which can stall Unity's
        // multithreaded render thread). Callers may pass native texture identities captured once
        // at target creation/replacement; defaults to IntPtr.Zero when unknown.
        public static SrpEyeTargetDescriptor Describe(RenderTexture rt, IntPtr nativeTexturePtr = default(IntPtr))
        {
            // UnityEngine.Object operator == detects both C# null and destroyed native objects.
            if (ReferenceEquals(rt, null) || rt == null)
                return default(SrpEyeTargetDescriptor);

            int fmtCode = (int)rt.format;
            bool created = rt.IsCreated();
            long nativePtr = created ? nativeTexturePtr.ToInt64() : 0L;
            return new SrpEyeTargetDescriptor(
                isPresent: true,
                isCreated: created,
                width: rt.width,
                height: rt.height,
                formatCode: fmtCode,
                isSrgb: rt.sRGB,
                isHdrFormat: SrpEyeTargetFormat.IsHdrFormatCode(fmtCode),
                antiAliasing: SrpEyeTargetFormat.GetAntiAliasing(rt),
                depthBits: SrpEyeTargetFormat.GetDepthBits(rt),
                instanceId: rt.GetInstanceID(),
                nativeTexturePtr: nativePtr);
        }

        public SrpEyeTargetParityResult Validate(
            RenderTexture left,
            RenderTexture right,
            Camera sourceCamera,
            RenderPipelineKind pipelineKind = RenderPipelineKind.BuiltIn,
            bool requireDepthBuffer = false,
            IntPtr leftNativeTexturePtr = default(IntPtr),
            IntPtr rightNativeTexturePtr = default(IntPtr))
        {
            var leftDesc = Describe(left, leftNativeTexturePtr);
            var rightDesc = Describe(right, rightNativeTexturePtr);
            var expectation = (!ReferenceEquals(sourceCamera, null) && sourceCamera != null)
                ? new SrpEyeTargetCameraExpectation(sourceCamera.allowHDR, sourceCamera.allowMSAA, pipelineKind, requireDepthBuffer)
                : new SrpEyeTargetCameraExpectation(false, true, pipelineKind, requireDepthBuffer);

            var result = ValidateCore(ref leftDesc, ref rightDesc, ref expectation);

            // Also guard direct managed reference aliasing even when InstanceId/NativePtr are 0.
            if (ReferenceEquals(left, right) && leftDesc.IsPresent &&
                (result.Issues & SrpEyeTargetParityIssue.AliasedTargets) == 0)
            {
                var issues = result.Issues | SrpEyeTargetParityIssue.AliasedTargets;
                if (result.IsValid)
                {
                    --passedChecks;
                    ++failedChecks;
                }
                lastIssues = issues;
                return new SrpEyeTargetParityResult(issues, leftDesc, rightDesc);
            }

            return result;
        }

        public SrpEyeTargetParityResult Validate(
            SrpEyeTargetDescriptor left,
            SrpEyeTargetDescriptor right,
            SrpEyeTargetCameraExpectation camera)
        {
            return ValidateCore(ref left, ref right, ref camera);
        }

        SrpEyeTargetParityResult ValidateCore(
            ref SrpEyeTargetDescriptor left,
            ref SrpEyeTargetDescriptor right,
            ref SrpEyeTargetCameraExpectation camera)
        {
            SrpEyeTargetParityIssue issues = SrpEyeTargetParityIssue.None;

            if (!left.IsPresent)
                issues |= SrpEyeTargetParityIssue.NullOrDestroyedLeft;
            if (!right.IsPresent)
                issues |= SrpEyeTargetParityIssue.NullOrDestroyedRight;

            if (left.IsPresent && right.IsPresent)
            {
                if (!left.IsCreated)
                    issues |= SrpEyeTargetParityIssue.NotCreatedLeft;
                if (!right.IsCreated)
                    issues |= SrpEyeTargetParityIssue.NotCreatedRight;

                if ((left.InstanceId != 0 && left.InstanceId == right.InstanceId) ||
                    (left.NativeTexturePtr != 0L && left.NativeTexturePtr == right.NativeTexturePtr))
                    issues |= SrpEyeTargetParityIssue.AliasedTargets;

                if (left.Width <= 0 || left.Height <= 0 || right.Width <= 0 || right.Height <= 0)
                    issues |= SrpEyeTargetParityIssue.InvalidDimensions;
                else if (left.Width != right.Width || left.Height != right.Height)
                    issues |= SrpEyeTargetParityIssue.DimensionMismatch;

                if (left.FormatCode != right.FormatCode)
                    issues |= SrpEyeTargetParityIssue.FormatMismatch;

                if (left.IsSrgb != right.IsSrgb)
                    issues |= SrpEyeTargetParityIssue.SrgbMismatch;

                if (left.AntiAliasing < 1 || right.AntiAliasing < 1 || left.AntiAliasing != right.AntiAliasing)
                    issues |= SrpEyeTargetParityIssue.MsaaMismatch;

                if (left.DepthBits != right.DepthBits ||
                    (camera.RequireDepthBuffer && (left.DepthBits <= 0 || right.DepthBits <= 0)))
                    issues |= SrpEyeTargetParityIssue.DepthMismatch;

                if ((left.IsHdrFormat && left.IsSrgb) || (right.IsHdrFormat && right.IsSrgb))
                    issues |= SrpEyeTargetParityIssue.HdrSrgbConflict;

                // On URP/HDRP, an HDR-enabled camera writing into a non-HDR target causes clamped/black-eye
                // output when post-processing or linear lighting expects a floating-point target.
                if (camera.AllowHdr &&
                    (camera.PipelineKind == RenderPipelineKind.Universal ||
                     camera.PipelineKind == RenderPipelineKind.HighDefinition) &&
                    (!left.IsHdrFormat || !right.IsHdrFormat))
                    issues |= SrpEyeTargetParityIssue.HdrCameraLdrTargetMismatch;

                // An eye target with MSAA > 1 when the source camera has allowMSAA == false triggers
                // URP/HDRP MSAA resolve mismatches and blank/corrupted eye textures.
                if (!camera.AllowMsaa && (left.AntiAliasing > 1 || right.AntiAliasing > 1))
                    issues |= SrpEyeTargetParityIssue.MsaaCameraTargetMismatch;
            }

            ++totalChecks;
            if (issues == SrpEyeTargetParityIssue.None)
                ++passedChecks;
            else
                ++failedChecks;
            lastIssues = issues;

            return new SrpEyeTargetParityResult(issues, left, right);
        }
    }
}
