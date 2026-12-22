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
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableProjectionParityGuard), configEnabled);
            return new SrpStereoProjectionParityConfig(
                enabled,
                clipPlaneEpsilon,
                minBaselineMeters,
                maxBaselineMeters,
                minDeterminantAbs);
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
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

        public static SrpStereoProjectionParityGuard CreateForUnity(SrpStereoProjectionParityConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpStereoProjectionParityGuard(config);
        }

        public SrpStereoProjectionParityGuard(SrpStereoProjectionParityConfig config)
        {
            this.config = config;
            lastStatus = config.Enabled
                ? SrpStereoProjectionParityStatus.Ok
                : SrpStereoProjectionParityStatus.Disabled;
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

        // Validates two Unity Camera instances directly (reading projectionMatrix, worldToCameraMatrix,
        // nearClipPlane, and farClipPlane) without checking transform baseline distance.
        // Zero retained Unity references and 0 B allocations in steady state.
        public SrpStereoProjectionParityResult ValidateCameras(
            Camera leftEyeCamera,
            Camera rightEyeCamera)
        {
            return ValidateCamerasCore(leftEyeCamera, rightEyeCamera, false, 1.0f);
        }

        // Validates two Unity Camera instances including inter-eye baseline distance derived from
        // camera.transform.position, converted to physical meters using the required explicit
        // worldUnitsPerMeter scale factor (e.g. 1.0f for 1 unit = 1 m, 100.0f for 1 unit = 1 cm).
        // Fails closed with InvalidBaselineDistance if worldUnitsPerMeter is non-finite or <= 0.
        public SrpStereoProjectionParityResult ValidateCameras(
            Camera leftEyeCamera,
            Camera rightEyeCamera,
            float worldUnitsPerMeter)
        {
            return ValidateCamerasCore(leftEyeCamera, rightEyeCamera, true, worldUnitsPerMeter);
        }

        SrpStereoProjectionParityResult ValidateCamerasCore(
            Camera leftEyeCamera,
            Camera rightEyeCamera,
            bool checkBaselineFromTransforms,
            float worldUnitsPerMeter)
        {
            if (!config.Enabled)
                return DisabledResult();

            if (leftEyeCamera == null || rightEyeCamera == null)
            {
                ++totalChecks;
                ++invalidCameraCount;
                lastStatus = SrpStereoProjectionParityStatus.InvalidCamera;
                lastFlags = SrpStereoProjectionParityFlags.NullOrDestroyedCamera;
                lastBaselineMeters = 0f;
                return new SrpStereoProjectionParityResult(
                    SrpStereoProjectionParityStatus.InvalidCamera,
                    SrpStereoProjectionParityFlags.NullOrDestroyedCamera,
                    0f, 0f, 0f, 0f,
                    0f, 0f, 0f, 0f,
                    0f,
                    false);
            }

            Matrix4x4 leftProj = leftEyeCamera.projectionMatrix;
            Matrix4x4 rightProj = rightEyeCamera.projectionMatrix;
            Matrix4x4 leftView = leftEyeCamera.worldToCameraMatrix;
            Matrix4x4 rightView = rightEyeCamera.worldToCameraMatrix;
            float leftNear = leftEyeCamera.nearClipPlane;
            float leftFar = leftEyeCamera.farClipPlane;
            float rightNear = rightEyeCamera.nearClipPlane;
            float rightFar = rightEyeCamera.farClipPlane;

            if (checkBaselineFromTransforms)
            {
                Transform leftTr = leftEyeCamera.transform;
                Transform rightTr = rightEyeCamera.transform;
                if (leftTr == null || rightTr == null)
                {
                    ++totalChecks;
                    ++invalidCameraCount;
                    lastStatus = SrpStereoProjectionParityStatus.InvalidCamera;
                    lastFlags = SrpStereoProjectionParityFlags.NullOrDestroyedCamera;
                    lastBaselineMeters = 0f;
                    return new SrpStereoProjectionParityResult(
                        SrpStereoProjectionParityStatus.InvalidCamera,
                        SrpStereoProjectionParityFlags.NullOrDestroyedCamera,
                        leftNear, leftFar, rightNear, rightFar,
                        0f, 0f, 0f, 0f,
                        0f,
                        false);
                }

                return ValidateMatrices(
                    leftProj,
                    rightProj,
                    leftView,
                    rightView,
                    leftNear,
                    leftFar,
                    rightNear,
                    rightFar,
                    true,
                    leftTr.position,
                    rightTr.position,
                    worldUnitsPerMeter);
            }

            return ValidateMatrices(
                leftProj,
                rightProj,
                leftView,
                rightView,
                leftNear,
                leftFar,
                rightNear,
                rightFar,
                false,
                default(Vector3),
                default(Vector3),
                1.0f);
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
            if (!config.Enabled)
                return DisabledResult();

            ++totalChecks;

            SrpStereoProjectionParityFlags flags = SrpStereoProjectionParityFlags.None;

            bool leftProjFinite = IsMatrixFinite(in leftProjection);
            bool rightProjFinite = IsMatrixFinite(in rightProjection);
            if (!leftProjFinite || !rightProjFinite)
                flags |= SrpStereoProjectionParityFlags.NonFiniteProjectionMatrix;

            bool leftViewFinite = IsMatrixFinite(in leftView);
            bool rightViewFinite = IsMatrixFinite(in rightView);
            if (!leftViewFinite || !rightViewFinite)
                flags |= SrpStereoProjectionParityFlags.NonFiniteViewMatrix;

            bool clipsFiniteAndOrdered =
                IsFinitePositive(leftNearClip) && IsFinitePositive(leftFarClip) &&
                IsFinitePositive(rightNearClip) && IsFinitePositive(rightFarClip) &&
                leftNearClip < leftFarClip && rightNearClip < rightFarClip;

            if (!clipsFiniteAndOrdered)
            {
                flags |= SrpStereoProjectionParityFlags.InvalidClipPlanes;
            }
            else if (Math.Abs(leftNearClip - rightNearClip) > config.ClipPlaneEpsilon ||
                     Math.Abs(leftFarClip - rightFarClip) > config.ClipPlaneEpsilon)
            {
                flags |= SrpStereoProjectionParityFlags.ClipPlaneMismatch;
            }

            float leftFocalX = leftProjection[0, 0];
            float leftFocalY = leftProjection[1, 1];
            float rightFocalX = rightProjection[0, 0];
            float rightFocalY = rightProjection[1, 1];

            if (leftProjFinite && rightProjFinite)
            {
                if (leftFocalX <= 0f || leftFocalY <= 0f || rightFocalX <= 0f || rightFocalY <= 0f)
                    flags |= SrpStereoProjectionParityFlags.InvalidFocalScale;

                double leftProjDet = ComputeDeterminant4x4(in leftProjection);
                double rightProjDet = ComputeDeterminant4x4(in rightProjection);
                if (double.IsNaN(leftProjDet) || double.IsInfinity(leftProjDet) ||
                    double.IsNaN(rightProjDet) || double.IsInfinity(rightProjDet) ||
                    Math.Abs(leftProjDet) < config.MinDeterminantAbs ||
                    Math.Abs(rightProjDet) < config.MinDeterminantAbs)
                {
                    flags |= SrpStereoProjectionParityFlags.DegenerateProjectionDeterminant;
                }
            }

            if (leftViewFinite && rightViewFinite)
            {
                double leftViewDet = ComputeDeterminant4x4(in leftView);
                double rightViewDet = ComputeDeterminant4x4(in rightView);
                if (double.IsNaN(leftViewDet) || double.IsInfinity(leftViewDet) ||
                    double.IsNaN(rightViewDet) || double.IsInfinity(rightViewDet) ||
                    Math.Abs(leftViewDet) < config.MinDeterminantAbs ||
                    Math.Abs(rightViewDet) < config.MinDeterminantAbs)
                {
                    flags |= SrpStereoProjectionParityFlags.DegenerateViewDeterminant;
                }
            }

            float baselineMeters = 0f;
            if (hasEyePositions)
            {
                if (!IsFinitePositive(worldUnitsPerMeter) ||
                    !IsVectorFinite(leftEyeWorldPosition) ||
                    !IsVectorFinite(rightEyeWorldPosition))
                {
                    baselineMeters = float.NaN;
                    flags |= SrpStereoProjectionParityFlags.InvalidBaselineDistance;
                }
                else
                {
                    double dx = (double)rightEyeWorldPosition.x - leftEyeWorldPosition.x;
                    double dy = (double)rightEyeWorldPosition.y - leftEyeWorldPosition.y;
                    double dz = (double)rightEyeWorldPosition.z - leftEyeWorldPosition.z;
                    double distMeters = Math.Sqrt(dx * dx + dy * dy + dz * dz) / worldUnitsPerMeter;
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
                leftNearClip,
                leftFarClip,
                rightNearClip,
                rightFarClip,
                leftFocalX,
                leftFocalY,
                rightFocalX,
                rightFocalY,
                baselineMeters,
                hasEyePositions);
        }

        static SrpStereoProjectionParityResult DisabledResult()
        {
            return new SrpStereoProjectionParityResult(
                SrpStereoProjectionParityStatus.Disabled,
                SrpStereoProjectionParityFlags.None,
                0f, 0f, 0f, 0f,
                0f, 0f, 0f, 0f,
                0f,
                false);
        }

        static bool IsFinitePositive(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v) && v > 0f;
        }

        static bool IsVectorFinite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x) &&
                   !float.IsNaN(v.y) && !float.IsInfinity(v.y) &&
                   !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }

        static bool IsMatrixFinite(in Matrix4x4 m)
        {
            for (int r = 0; r < 4; ++r)
            {
                for (int c = 0; c < 4; ++c)
                {
                    float v = m[r, c];
                    if (float.IsNaN(v) || float.IsInfinity(v))
                        return false;
                }
            }
            return true;
        }

        static double ComputeDeterminant4x4(in Matrix4x4 m)
        {
            double m00 = m[0, 0], m01 = m[0, 1], m02 = m[0, 2], m03 = m[0, 3];
            double m10 = m[1, 0], m11 = m[1, 1], m12 = m[1, 2], m13 = m[1, 3];
            double m20 = m[2, 0], m21 = m[2, 1], m22 = m[2, 2], m23 = m[2, 3];
            double m30 = m[3, 0], m31 = m[3, 1], m32 = m[3, 2], m33 = m[3, 3];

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

            return s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
        }
    }
}
