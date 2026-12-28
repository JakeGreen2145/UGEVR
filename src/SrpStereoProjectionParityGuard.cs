using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    public enum SrpStereoProjectionParityStatus
    {
        Disabled = 0,
        Ok = 1,
        InvalidMatrix = 2,
        ClipPlaneMismatch = 3,
        FocalOrDeterminantInvalid = 4,
        BaselineInvalid = 5,
        InvalidCamera = 6
    }

    [Flags]
    public enum SrpStereoProjectionParityFlags
    {
        None = 0,
        NullOrDestroyedCamera = 1 << 0,
        NonFiniteProjectionMatrix = 1 << 1,
        NonFiniteViewMatrix = 1 << 2,
        InvalidClipPlanes = 1 << 3,
        ClipPlaneMismatch = 1 << 4,
        InvalidFocalScale = 1 << 5,
        DegenerateProjectionDeterminant = 1 << 6,
        DegenerateViewDeterminant = 1 << 7,
        InvalidBaselineDistance = 1 << 8
    }

    public readonly struct SrpStereoProjectionParityConfig
    {
        public const string EnvEnableProjectionParityGuard = "UGEVR_SRP_PROJECTION_PARITY_GUARD";
        public const float DefaultClipPlaneEpsilon = 1e-3f;
        public const float DefaultMinBaselineMeters = 0.02f;
        public const float DefaultMaxBaselineMeters = 0.20f;
        public const float DefaultMinDeterminantAbs = 1e-6f;

        public readonly bool Enabled;
        public readonly float ClipPlaneEpsilon;
        public readonly float MinBaselineMeters;
        public readonly float MaxBaselineMeters;
        public readonly float MinDeterminantAbs;

        public SrpStereoProjectionParityConfig(
            bool enabled,
            float clipPlaneEpsilon = DefaultClipPlaneEpsilon,
            float minBaselineMeters = DefaultMinBaselineMeters,
            float maxBaselineMeters = DefaultMaxBaselineMeters,
            float minDeterminantAbs = DefaultMinDeterminantAbs)
        {
            Enabled = enabled;
            ClipPlaneEpsilon = (!float.IsNaN(clipPlaneEpsilon) && !float.IsInfinity(clipPlaneEpsilon) && clipPlaneEpsilon >= 0f)
                ? clipPlaneEpsilon
                : DefaultClipPlaneEpsilon;
            bool validBaseline =
                !float.IsNaN(minBaselineMeters) && !float.IsInfinity(minBaselineMeters) &&
                !float.IsNaN(maxBaselineMeters) && !float.IsInfinity(maxBaselineMeters) &&
                minBaselineMeters > 0f && maxBaselineMeters >= minBaselineMeters;
            MinBaselineMeters = validBaseline ? minBaselineMeters : DefaultMinBaselineMeters;
            MaxBaselineMeters = validBaseline ? maxBaselineMeters : DefaultMaxBaselineMeters;
            MinDeterminantAbs = (!float.IsNaN(minDeterminantAbs) && !float.IsInfinity(minDeterminantAbs) && minDeterminantAbs > 0f)
                ? minDeterminantAbs
                : DefaultMinDeterminantAbs;
        }

        public static SrpStereoProjectionParityConfig Disabled => new SrpStereoProjectionParityConfig(false);

        public static SrpStereoProjectionParityConfig Resolve(
            bool configEnabled = false,
            float clipPlaneEpsilon = DefaultClipPlaneEpsilon,
            float minBaselineMeters = DefaultMinBaselineMeters,
            float maxBaselineMeters = DefaultMaxBaselineMeters,
            float minDeterminantAbs = DefaultMinDeterminantAbs,
            Func<string, string> getEnv = null)
        {
            bool enabled = RuntimeSettings.Flag(EnvEnableProjectionParityGuard, configEnabled, getEnv);
            return new SrpStereoProjectionParityConfig(
                enabled,
                clipPlaneEpsilon,
                minBaselineMeters,
                maxBaselineMeters,
                minDeterminantAbs);
        }
    }

    public readonly struct SrpStereoProjectionParityResult
    {
        public readonly SrpStereoProjectionParityStatus Status;
        public readonly SrpStereoProjectionParityFlags Flags;
        public readonly float LeftNearClip;
        public readonly float LeftFarClip;
        public readonly float RightNearClip;
        public readonly float RightFarClip;
        public readonly float LeftFocalX;
        public readonly float LeftFocalY;
        public readonly float RightFocalX;
        public readonly float RightFocalY;
        public readonly float BaselineMeters;
        public readonly bool BaselineChecked;

        public bool IsOk => Status == SrpStereoProjectionParityStatus.Ok;

        public SrpStereoProjectionParityResult(
            SrpStereoProjectionParityStatus status,
            SrpStereoProjectionParityFlags flags,
            float leftNearClip,
            float leftFarClip,
            float rightNearClip,
            float rightFarClip,
            float leftFocalX,
            float leftFocalY,
            float rightFocalX,
            float rightFocalY,
            float baselineMeters,
            bool baselineChecked)
        {
            Status = status;
            Flags = flags;
            LeftNearClip = leftNearClip;
            LeftFarClip = leftFarClip;
            RightNearClip = rightNearClip;
            RightFarClip = rightFarClip;
            LeftFocalX = leftFocalX;
            LeftFocalY = leftFocalY;
            RightFocalX = rightFocalX;
            RightFocalY = rightFocalY;
            BaselineMeters = baselineMeters;
            BaselineChecked = baselineChecked;
        }
    }

    public readonly struct SrpStereoProjectionParityDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpStereoProjectionParityStatus LastStatus;
        public readonly SrpStereoProjectionParityFlags LastFlags;
        public readonly float LastBaselineMeters;
        public readonly long TotalChecks;
        public readonly long OkCount;
        public readonly long InvalidMatrixCount;
        public readonly long ClipPlaneMismatchCount;
        public readonly long FocalOrDeterminantInvalidCount;
        public readonly long BaselineInvalidCount;
        public readonly long InvalidCameraCount;

        public SrpStereoProjectionParityDiagnostics(
            bool enabled,
            SrpStereoProjectionParityStatus lastStatus,
            SrpStereoProjectionParityFlags lastFlags,
            float lastBaselineMeters,
            long totalChecks,
            long okCount,
            long invalidMatrixCount,
            long clipPlaneMismatchCount,
            long focalOrDeterminantInvalidCount,
            long baselineInvalidCount,
            long invalidCameraCount)
        {
            Enabled = enabled;
            LastStatus = lastStatus;
            LastFlags = lastFlags;
            LastBaselineMeters = lastBaselineMeters;
            TotalChecks = totalChecks;
            OkCount = okCount;
            InvalidMatrixCount = invalidMatrixCount;
            ClipPlaneMismatchCount = clipPlaneMismatchCount;
            FocalOrDeterminantInvalidCount = focalOrDeterminantInvalidCount;
            BaselineInvalidCount = baselineInvalidCount;
            InvalidCameraCount = invalidCameraCount;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(256);
            sb.Append("SRP_PROJECTION_PARITY_GUARD enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" status=").Append(LastStatus);
            sb.Append(" flags=").Append(LastFlags);
            sb.Append(" baselineM=").Append(LastBaselineMeters.ToString("0.####", CultureInfo.InvariantCulture));
            sb.Append(" checks=").Append(TotalChecks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" ok=").Append(OkCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" badMatrix=").Append(InvalidMatrixCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" clipMismatch=").Append(ClipPlaneMismatchCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" badFocalDet=").Append(FocalOrDeterminantInvalidCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" badBaseline=").Append(BaselineInvalidCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" badCamera=").Append(InvalidCameraCount.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc-steady-state guard validating Left/Right stereo projection matrices,
    // view matrices, clip-plane parity, focal scale, matrix invertibility (determinant), and
    // inter-eye baseline distance. Zero retained Unity object references.
    public sealed class SrpStereoProjectionParityGuard
    {
        readonly SrpStereoProjectionParityConfig config;

        SrpStereoProjectionParityStatus lastStatus;
        SrpStereoProjectionParityFlags lastFlags;
        float lastBaselineMeters;
        long totalChecks;
        long okCount;
        long invalidMatrixCount;
        long clipPlaneMismatchCount;
        long focalOrDeterminantInvalidCount;
        long baselineInvalidCount;
        long invalidCameraCount;

        public SrpStereoProjectionParityConfig Config => config;
        public bool Enabled => config.Enabled;
        internal long FailedChecks => totalChecks - okCount;
        internal long TotalChecks => totalChecks;

        public static SrpStereoProjectionParityGuard CreateForUnity(SrpStereoProjectionParityConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpStereoProjectionParityGuard(config);
        }

        public SrpStereoProjectionParityGuard(SrpStereoProjectionParityConfig config)
        {
            this.config = config;
            ResetStats();
        }

        public void ResetStats()
        {
            lastStatus = config.Enabled
                ? SrpStereoProjectionParityStatus.Ok
                : SrpStereoProjectionParityStatus.Disabled;
            lastFlags = SrpStereoProjectionParityFlags.None;
            lastBaselineMeters = 0f;
            totalChecks = 0;
            okCount = 0;
            invalidMatrixCount = 0;
            clipPlaneMismatchCount = 0;
            focalOrDeterminantInvalidCount = 0;
            baselineInvalidCount = 0;
            invalidCameraCount = 0;
        }

        public SrpStereoProjectionParityDiagnostics ReadDiagnostics()
        {
            return new SrpStereoProjectionParityDiagnostics(
                config.Enabled,
                lastStatus,
                lastFlags,
                lastBaselineMeters,
                totalChecks,
                okCount,
                invalidMatrixCount,
                clipPlaneMismatchCount,
                focalOrDeterminantInvalidCount,
                baselineInvalidCount,
                invalidCameraCount);
        }

        public SrpStereoProjectionParityResult ValidateCameras(Camera leftEyeCamera, Camera rightEyeCamera) =>
            ValidateCamerasCore(leftEyeCamera, rightEyeCamera, null);

        // A baseline check requires an explicit physical scale.
        public SrpStereoProjectionParityResult ValidateCameras(
            Camera leftEyeCamera, Camera rightEyeCamera, float worldUnitsPerMeter) =>
            ValidateCamerasCore(leftEyeCamera, rightEyeCamera, worldUnitsPerMeter);

        internal readonly struct Eye
        {
            internal readonly Matrix4x4 Projection, View;
            internal readonly float Near, Far;

            internal Eye(Camera camera)
                : this(camera.projectionMatrix, camera.worldToCameraMatrix, camera.nearClipPlane, camera.farClipPlane) { }

            internal Eye(Matrix4x4 projection, Matrix4x4 view, float near, float far)
            {
                Projection = projection;
                View = view;
                Near = near;
                Far = far;
            }

            internal bool ValidClips => IsFinitePositive(Near) && IsFinitePositive(Far) && Near < Far;
        }

        SrpStereoProjectionParityResult ValidateCamerasCore(
            Camera left, Camera right, float? units)
        {
            if (!Enabled) return default;
            if (left == null || right == null) return InvalidCamera(default, default);

            var l = new Eye(left);
            var r = new Eye(right);
            if (!units.HasValue) return Validate(l, r);
            var lt = left.transform;
            var rt = right.transform;
            if (lt == null || rt == null) return InvalidCamera(l, r);
            return Validate(l, r, true, lt.position, rt.position, units.Value);
        }

        SrpStereoProjectionParityResult InvalidCamera(in Eye left, in Eye right)
        {
            ++totalChecks;
            ++invalidCameraCount;
            lastStatus = SrpStereoProjectionParityStatus.InvalidCamera;
            lastFlags = SrpStereoProjectionParityFlags.NullOrDestroyedCamera;
            lastBaselineMeters = 0f;
            return new SrpStereoProjectionParityResult(lastStatus, lastFlags,
                left.Near, left.Far, right.Near, right.Far, 0, 0, 0, 0, 0, false);
        }

        // Validates explicit Left/Right projection and view matrices, clip planes, and optional
        // inter-eye world positions (converted to meters via worldUnitsPerMeter). Pure value-type math, 0 B allocated.
        public SrpStereoProjectionParityResult ValidateMatrices(
            Matrix4x4 leftProjection,
            Matrix4x4 rightProjection,
            Matrix4x4 leftView,
            Matrix4x4 rightView,
            float leftNearClip,
            float leftFarClip,
            float rightNearClip,
            float rightFarClip,
            bool hasEyePositions = false,
            Vector3 leftEyeWorldPosition = default(Vector3),
            Vector3 rightEyeWorldPosition = default(Vector3),
            float worldUnitsPerMeter = 1.0f)
        {
            return Validate(new Eye(leftProjection, leftView, leftNearClip, leftFarClip),
                new Eye(rightProjection, rightView, rightNearClip, rightFarClip),
                hasEyePositions, leftEyeWorldPosition, rightEyeWorldPosition, worldUnitsPerMeter);
        }

        internal SrpStereoProjectionParityResult Validate(in Eye left, in Eye right,
            bool hasEyePositions = false, Vector3 leftEyeWorldPosition = default,
            Vector3 rightEyeWorldPosition = default, float worldUnitsPerMeter = 1f)
        {
            if (!Enabled) return default;
            ++totalChecks;

            SrpStereoProjectionParityFlags flags = SrpStereoProjectionParityFlags.None;

            bool leftProjFinite = TryComputeFiniteDeterminant4x4(
                in left.Projection, out float leftFocalX, out float leftFocalY, out double leftProjDet);
            bool rightProjFinite = TryComputeFiniteDeterminant4x4(
                in right.Projection, out float rightFocalX, out float rightFocalY, out double rightProjDet);
            if (!leftProjFinite || !rightProjFinite)
                flags |= SrpStereoProjectionParityFlags.NonFiniteProjectionMatrix;

            bool leftViewFinite = TryComputeFiniteDeterminant4x4(in left.View, out double leftViewDet);
            bool rightViewFinite = TryComputeFiniteDeterminant4x4(in right.View, out double rightViewDet);
            if (!leftViewFinite || !rightViewFinite)
                flags |= SrpStereoProjectionParityFlags.NonFiniteViewMatrix;

            if (!left.ValidClips || !right.ValidClips)
                flags |= SrpStereoProjectionParityFlags.InvalidClipPlanes;
            else if (Math.Abs(left.Near - right.Near) > config.ClipPlaneEpsilon ||
                     Math.Abs(left.Far - right.Far) > config.ClipPlaneEpsilon)
                flags |= SrpStereoProjectionParityFlags.ClipPlaneMismatch;

            if (leftProjFinite && rightProjFinite)
            {
                if (leftFocalX <= 0f || leftFocalY <= 0f || rightFocalX <= 0f || rightFocalY <= 0f)
                    flags |= SrpStereoProjectionParityFlags.InvalidFocalScale;
                if (Degenerate(leftProjDet) || Degenerate(rightProjDet))
                    flags |= SrpStereoProjectionParityFlags.DegenerateProjectionDeterminant;
            }
            if (leftViewFinite && rightViewFinite && (Degenerate(leftViewDet) || Degenerate(rightViewDet)))
                flags |= SrpStereoProjectionParityFlags.DegenerateViewDeterminant;

            float baselineMeters = 0f;
            if (hasEyePositions)
            {
                if (!IsFinitePositive(worldUnitsPerMeter) ||
                    !IsVectorFinite(in leftEyeWorldPosition) ||
                    !IsVectorFinite(in rightEyeWorldPosition))
                {
                    baselineMeters = float.NaN;
                    flags |= SrpStereoProjectionParityFlags.InvalidBaselineDistance;
                }
                else
                {
                    double dx = (double)rightEyeWorldPosition.x - leftEyeWorldPosition.x;
                    double dy = (double)rightEyeWorldPosition.y - leftEyeWorldPosition.y;
                    double dz = (double)rightEyeWorldPosition.z - leftEyeWorldPosition.z;
                    double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    double distMeters = worldUnitsPerMeter == 1.0f ? dist : dist / worldUnitsPerMeter;
                    baselineMeters = (float)distMeters;
                    if (double.IsNaN(distMeters) || double.IsInfinity(distMeters) ||
                        baselineMeters < config.MinBaselineMeters ||
                        baselineMeters > config.MaxBaselineMeters)
                    {
                        flags |= SrpStereoProjectionParityFlags.InvalidBaselineDistance;
                    }
                }
            }

            SrpStereoProjectionParityStatus status;
            if ((flags & (SrpStereoProjectionParityFlags.NonFiniteProjectionMatrix |
                          SrpStereoProjectionParityFlags.NonFiniteViewMatrix)) != 0)
            {
                status = SrpStereoProjectionParityStatus.InvalidMatrix;
                ++invalidMatrixCount;
            }
            else if ((flags & (SrpStereoProjectionParityFlags.InvalidClipPlanes |
                               SrpStereoProjectionParityFlags.ClipPlaneMismatch)) != 0)
            {
                status = SrpStereoProjectionParityStatus.ClipPlaneMismatch;
                ++clipPlaneMismatchCount;
            }
            else if ((flags & (SrpStereoProjectionParityFlags.InvalidFocalScale |
                               SrpStereoProjectionParityFlags.DegenerateProjectionDeterminant |
                               SrpStereoProjectionParityFlags.DegenerateViewDeterminant)) != 0)
            {
                status = SrpStereoProjectionParityStatus.FocalOrDeterminantInvalid;
                ++focalOrDeterminantInvalidCount;
            }
            else if ((flags & SrpStereoProjectionParityFlags.InvalidBaselineDistance) != 0)
            {
                status = SrpStereoProjectionParityStatus.BaselineInvalid;
                ++baselineInvalidCount;
            }
            else
            {
                status = SrpStereoProjectionParityStatus.Ok;
                ++okCount;
            }

            lastStatus = status;
            lastFlags = flags;
            lastBaselineMeters = baselineMeters;

            return new SrpStereoProjectionParityResult(
                status,
                flags,
                left.Near,
                left.Far,
                right.Near,
                right.Far,
                leftFocalX,
                leftFocalY,
                rightFocalX,
                rightFocalY,
                baselineMeters,
                hasEyePositions);
        }

        bool Degenerate(double determinant) =>
            double.IsNaN(determinant) || double.IsInfinity(determinant) ||
            Math.Abs(determinant) < config.MinDeterminantAbs;

        static bool IsFinitePositive(float v)
        {
            return v > 0f && !float.IsInfinity(v);
        }

        static bool IsVectorFinite(in Vector3 v)
        {
            return (v.x - v.x) == 0f &&
                   (v.y - v.y) == 0f &&
                   (v.z - v.z) == 0f;
        }

        static bool TryComputeFiniteDeterminant4x4(in Matrix4x4 m, out double determinant)
        {
            return TryComputeFiniteDeterminant4x4(in m, out _, out _, out determinant);
        }

        // Single-pass flat-indexed finiteness check + 4x4 determinant.
        // Always writes focalX = m[0,0] (m[0]) and focalY = m[1,1] (m[5]) so result fields match
        // even when a matrix is non-finite. Column-major layout: m[row, col] == m[row + 4 * col].
        static bool TryComputeFiniteDeterminant4x4(
            in Matrix4x4 m,
            out float focalX,
            out float focalY,
            out double determinant)
        {
            float f00 = m[0];
            float f11 = m[5];
            focalX = f00;
            focalY = f11;

            float f10 = m[1], f20 = m[2], f30 = m[3];
            float f01 = m[4], f21 = m[6], f31 = m[7];
            float f02 = m[8], f12 = m[9], f22 = m[10], f32 = m[11];
            float f03 = m[12], f13 = m[13], f23 = m[14], f33 = m[15];

            if ((f00 - f00) != 0f || (f10 - f10) != 0f || (f20 - f20) != 0f || (f30 - f30) != 0f ||
                (f01 - f01) != 0f || (f11 - f11) != 0f || (f21 - f21) != 0f || (f31 - f31) != 0f ||
                (f02 - f02) != 0f || (f12 - f12) != 0f || (f22 - f22) != 0f || (f32 - f32) != 0f ||
                (f03 - f03) != 0f || (f13 - f13) != 0f || (f23 - f23) != 0f || (f33 - f33) != 0f)
            {
                determinant = 0.0;
                return false;
            }

            double m00 = f00, m01 = f01, m02 = f02, m03 = f03;
            double m10 = f10, m11 = f11, m12 = f12, m13 = f13;
            double m20 = f20, m21 = f21, m22 = f22, m23 = f23;
            double m30 = f30, m31 = f31, m32 = f32, m33 = f33;

            double s0 = m00 * m11 - m10 * m01;
            double s1 = m00 * m12 - m10 * m02;
            double s2 = m00 * m13 - m10 * m03;
            double s3 = m01 * m12 - m11 * m02;
            double s4 = m01 * m13 - m11 * m03;
            double s5 = m02 * m13 - m12 * m03;

            double c5 = m22 * m33 - m32 * m23;
            double c4 = m21 * m33 - m31 * m23;
            double c3 = m21 * m32 - m31 * m22;
            double c2 = m20 * m33 - m30 * m23;
            double c1 = m20 * m32 - m30 * m22;
            double c0 = m20 * m31 - m30 * m21;

            determinant = s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
            return true;
        }
    }
}
