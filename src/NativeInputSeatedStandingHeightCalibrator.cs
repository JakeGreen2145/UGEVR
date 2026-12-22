using System;

namespace Ugevr
{
    public enum NativeInputPlayspaceMode
    {
        Standing = 0,
        Seated = 1,
    }

    public struct NativeInputHeightCalibratorConfig
    {
        public NativeInputPlayspaceMode Mode;
        public float TargetStandingEyeHeightMeters;
        public float SeatedHeightOffsetMeters;
        public float MinVerticalOffsetMeters;
        public float MaxVerticalOffsetMeters;
        public float MinHorizontalGazeLength;

        public static NativeInputHeightCalibratorConfig DefaultStanding()
        {
            return new NativeInputHeightCalibratorConfig
            {
                Mode = NativeInputPlayspaceMode.Standing,
                TargetStandingEyeHeightMeters = 1.65f,
                SeatedHeightOffsetMeters = 0.45f,
                MinVerticalOffsetMeters = -1.50f,
                MaxVerticalOffsetMeters = 1.50f,
                MinHorizontalGazeLength = 0.15f,
            };
        }

        public static NativeInputHeightCalibratorConfig DefaultSeated()
        {
            var cfg = DefaultStanding();
            cfg.Mode = NativeInputPlayspaceMode.Seated;
            return cfg;
        }
    }

    public struct NativeInputRigCalibrationOffset
    {
        public NativeInputVec3 PositionOffset;
        public float YawOffsetRadians;
        public float YawOffsetDegrees;
        public NativeInputQuat YawRotation;
        public NativeInputPlayspaceMode Mode;
        public bool Valid;
    }

    public struct NativeInputHeightCalibratorDiagnostics
    {
        public ulong HeightCalibrations;
        public ulong YawRecenters;
        public ulong ModeToggles;
        public ulong InvalidPosesRejected;
        public ulong GimbalLockRejections;
    }

    // Opt-in, fail-closed, zero-allocation net35 seated/standing height & playspace
    // yaw/position recenter calibrator. Disabled by default (UGEVR_NATIVE_HEIGHT_CALIBRATION=1):
    // performs zero updates and 0 B allocations when disabled, and 0 B steady-state when active.
    public sealed class NativeInputSeatedStandingHeightCalibrator
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_HEIGHT_CALIBRATION";
        public const float AbsoluteMinVerticalOffsetMeters = -1.50f;
        public const float AbsoluteMaxVerticalOffsetMeters = 1.50f;
        private const double RadToDeg = 180.0 / Math.PI;

        private readonly bool enabled;
        private NativeInputHeightCalibratorConfig config;
        private NativeInputHeightCalibratorDiagnostics diagnostics;
        private NativeInputRigCalibrationOffset currentOffset;

        private NativeInputPlayspaceMode currentMode;
        private float calibratedStandingOffsetY;
        private bool hasHeightCalibration;
        private float recenterOffsetX;
        private float recenterOffsetZ;
        private float yawOffsetRadians;
        private NativeInputQuat yawRotation;
        private bool hasYawRotation;
        private float yawCos;
        private float yawSin;

        public NativeInputSeatedStandingHeightCalibrator(NativeInputHeightCalibratorConfig calibratorConfig)
            : this(IsEnvOptInEnabled(), calibratorConfig)
        {
        }

        public NativeInputSeatedStandingHeightCalibrator(bool optInEnabled, NativeInputHeightCalibratorConfig calibratorConfig)
        {
            enabled = optInEnabled;
            config = SanitizeConfig(calibratorConfig);
            currentMode = config.Mode;
            yawRotation = NativeInputQuat.Identity;
            RebuildCurrentOffset();
        }

        public static bool IsEnvOptInEnabled()
        {
            string value = Environment.GetEnvironmentVariable(OptInEnvironmentKey);
            return string.Equals(value, "1", StringComparison.Ordinal);
        }

        public bool Enabled { get { return enabled; } }
        public NativeInputPlayspaceMode Mode { get { return currentMode; } }

        public void ReadOffset(out NativeInputRigCalibrationOffset output)
        {
            if (!enabled)
            {
                output = default(NativeInputRigCalibrationOffset);
                return;
            }
            output = currentOffset;
        }

        public void ReadDiagnostics(out NativeInputHeightCalibratorDiagnostics output)
        {
            output = diagnostics;
        }

        public bool SetMode(NativeInputPlayspaceMode nextMode)
        {
            if (!enabled) return false;
            if (nextMode != currentMode)
            {
                currentMode = nextMode;
                diagnostics.ModeToggles++;
                RebuildCurrentOffset();
            }
            return true;
        }

        public bool ToggleMode()
        {
            if (!enabled) return false;
            return SetMode(currentMode == NativeInputPlayspaceMode.Standing
                ? NativeInputPlayspaceMode.Seated
                : NativeInputPlayspaceMode.Standing);
        }

        // Computes a bounded vertical rig offset [-1.5m, +1.5m] aligning current HMD Y
        // to TargetStandingEyeHeightMeters. Fail-closed on invalid/untracked HMD poses.
        public bool RecalibrateHeight(ref NativeInputHandPose hmdPose)
        {
            if (!enabled) return false;
            NativeInputQuat hmdRot;
            if (!ValidateHmdPose(ref hmdPose, out hmdRot))
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            float rawOffset = config.TargetStandingEyeHeightMeters - hmdPose.Position.Y;
            if (!IsFinite(rawOffset))
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            calibratedStandingOffsetY = Clamp(rawOffset, config.MinVerticalOffsetMeters, config.MaxVerticalOffsetMeters);
            hasHeightCalibration = true;
            diagnostics.HeightCalibrations++;
            RebuildCurrentOffset();
            return true;
        }

        // Computes a horizontal-only yaw rotation + XZ translation offset aligning the user's
        // current horizontal gaze to +Z and horizontal position to (0, 0). Ignores pitch/roll
        // and rejects straight-up/down gimbal-locked gaze fail-closed.
        public bool RecenterYawAndPosition(ref NativeInputHandPose hmdPose)
        {
            if (!enabled) return false;
            NativeInputQuat hmdRot;
            if (!ValidateHmdPose(ref hmdPose, out hmdRot))
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            NativeInputVec3 unitZ = new NativeInputVec3(0.0f, 0.0f, 1.0f);
            NativeInputVec3 fwd = NativeInputQuat.RotateVector(ref hmdRot, ref unitZ);
            if (!fwd.IsFinite())
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            double hx = fwd.X;
            double hz = fwd.Z;
            double hLenSq = hx * hx + hz * hz;
            double minLen = config.MinHorizontalGazeLength;
            if (double.IsNaN(hLenSq) || double.IsInfinity(hLenSq) || hLenSq < minLen * minLen)
            {
                diagnostics.GimbalLockRejections++;
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            double headingRad = Math.Atan2(hx, hz);
            double nextYawRad = -headingRad;
            double halfYaw = nextYawRad * 0.5;
            NativeInputQuat nextYawQuat = new NativeInputQuat(
                0.0f,
                (float)Math.Sin(halfYaw),
                0.0f,
                (float)Math.Cos(halfYaw));
            NativeInputQuat validatedYawQuat;
            if (!nextYawQuat.TryValidateAndNormalizeUnit(out validatedYawQuat))
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            NativeInputVec3 hmdHorizontal = new NativeInputVec3(hmdPose.Position.X, 0.0f, hmdPose.Position.Z);
            NativeInputVec3 rotatedHorizontal = NativeInputQuat.RotateVector(ref validatedYawQuat, ref hmdHorizontal);
            if (!rotatedHorizontal.IsFinite())
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            yawOffsetRadians = (float)nextYawRad;
            yawRotation = validatedYawQuat;
            recenterOffsetX = -rotatedHorizontal.X;
            recenterOffsetZ = -rotatedHorizontal.Z;
            diagnostics.YawRecenters++;
            RebuildCurrentOffset();
            return true;
        }

        // Zero-allocation application of the active rig calibration offset to a tracked pose.
        public bool ApplyToPose(ref NativeInputHandPose rawPose, out NativeInputHandPose calibratedPose)
        {
            if (!enabled)
            {
                calibratedPose = default(NativeInputHandPose);
                return false;
            }
            NativeInputQuat rawRot;
            if (!ValidateHmdPose(ref rawPose, out rawRot))
            {
                diagnostics.InvalidPosesRejected++;
                calibratedPose = default(NativeInputHandPose);
                return false;
            }

            NativeInputVec3 finalPos;
            NativeInputQuat finalRot;
            if (!hasYawRotation)
            {
                finalPos.X = rawPose.Position.X + currentOffset.PositionOffset.X;
                finalPos.Y = rawPose.Position.Y + currentOffset.PositionOffset.Y;
                finalPos.Z = rawPose.Position.Z + currentOffset.PositionOffset.Z;
                if (!finalPos.IsFinite())
                {
                    diagnostics.InvalidPosesRejected++;
                    calibratedPose = default(NativeInputHandPose);
                    return false;
                }
                finalRot = rawRot;
            }
            else
            {
                finalPos.X = rawPose.Position.X * yawCos + rawPose.Position.Z * yawSin + currentOffset.PositionOffset.X;
                finalPos.Y = rawPose.Position.Y + currentOffset.PositionOffset.Y;
                finalPos.Z = -rawPose.Position.X * yawSin + rawPose.Position.Z * yawCos + currentOffset.PositionOffset.Z;
                if (!finalPos.IsFinite())
                {
                    diagnostics.InvalidPosesRejected++;
                    calibratedPose = default(NativeInputHandPose);
                    return false;
                }

                float qy = yawRotation.Y;
                float qw = yawRotation.W;
                NativeInputQuat combinedRot = new NativeInputQuat(
                    qw * rawRot.X + qy * rawRot.Z,
                    qw * rawRot.Y + qy * rawRot.W,
                    qw * rawRot.Z - qy * rawRot.X,
                    qw * rawRot.W - qy * rawRot.Y);
                if (!combinedRot.TryValidateAndNormalizeUnit(out finalRot))
                {
                    diagnostics.InvalidPosesRejected++;
                    calibratedPose = default(NativeInputHandPose);
                    return false;
                }
            }

            calibratedPose.IsTracked = true;
            calibratedPose.PoseValid = true;
            calibratedPose.Position = finalPos;
            calibratedPose.Rotation = finalRot;
            calibratedPose.TimestampNs = rawPose.TimestampNs;
            if (rawPose.VelocityValid && rawPose.LinearVelocity.IsFinite() && rawPose.AngularVelocity.IsFinite())
            {
                if (!hasYawRotation)
                {
                    calibratedPose.LinearVelocity = rawPose.LinearVelocity;
                    calibratedPose.AngularVelocity = rawPose.AngularVelocity;
                    calibratedPose.VelocityValid = true;
                }
                else
                {
                    float lx = rawPose.LinearVelocity.X;
                    float ly = rawPose.LinearVelocity.Y;
                    float lz = rawPose.LinearVelocity.Z;
                    float ax = rawPose.AngularVelocity.X;
                    float ay = rawPose.AngularVelocity.Y;
                    float az = rawPose.AngularVelocity.Z;
                    calibratedPose.LinearVelocity.X = lx * yawCos + lz * yawSin;
                    calibratedPose.LinearVelocity.Y = ly;
                    calibratedPose.LinearVelocity.Z = -lx * yawSin + lz * yawCos;
                    calibratedPose.AngularVelocity.X = ax * yawCos + az * yawSin;
                    calibratedPose.AngularVelocity.Y = ay;
                    calibratedPose.AngularVelocity.Z = -ax * yawSin + az * yawCos;
                    calibratedPose.VelocityValid = calibratedPose.LinearVelocity.IsFinite() && calibratedPose.AngularVelocity.IsFinite();
                }
            }
            else
            {
                calibratedPose.LinearVelocity = default(NativeInputVec3);
                calibratedPose.AngularVelocity = default(NativeInputVec3);
                calibratedPose.VelocityValid = false;
            }
            return true;
        }

        public void Reset()
        {
            diagnostics = default(NativeInputHeightCalibratorDiagnostics);
            currentMode = config.Mode;
            calibratedStandingOffsetY = 0.0f;
            hasHeightCalibration = false;
            recenterOffsetX = 0.0f;
            recenterOffsetZ = 0.0f;
            yawOffsetRadians = 0.0f;
            yawRotation = NativeInputQuat.Identity;
            RebuildCurrentOffset();
        }

        private void RebuildCurrentOffset()
        {
            float baseY = hasHeightCalibration ? calibratedStandingOffsetY : 0.0f;
            float effectiveY = currentMode == NativeInputPlayspaceMode.Seated
                ? Clamp(baseY + config.SeatedHeightOffsetMeters, config.MinVerticalOffsetMeters, config.MaxVerticalOffsetMeters)
                : Clamp(baseY, config.MinVerticalOffsetMeters, config.MaxVerticalOffsetMeters);

            hasYawRotation = yawRotation.Y != 0.0f;
            yawCos = 1.0f - 2.0f * yawRotation.Y * yawRotation.Y;
            yawSin = 2.0f * yawRotation.W * yawRotation.Y;

            currentOffset.PositionOffset = new NativeInputVec3(recenterOffsetX, effectiveY, recenterOffsetZ);
            currentOffset.YawOffsetRadians = yawOffsetRadians;
            currentOffset.YawOffsetDegrees = (float)(yawOffsetRadians * RadToDeg);
            currentOffset.YawRotation = yawRotation;
            currentOffset.Mode = currentMode;
            currentOffset.Valid = enabled;
        }

        private static bool ValidateHmdPose(ref NativeInputHandPose pose, out NativeInputQuat unitRot)
        {
            if (!pose.IsTracked || !pose.PoseValid || !pose.Position.IsFinite())
            {
                unitRot = default(NativeInputQuat);
                return false;
            }
            return pose.Rotation.TryValidateAndNormalizeUnit(out unitRot);
        }

        private static NativeInputHeightCalibratorConfig SanitizeConfig(NativeInputHeightCalibratorConfig cfg)
        {
            cfg.TargetStandingEyeHeightMeters = ClampFinite(cfg.TargetStandingEyeHeightMeters, 0.80f, 2.30f, 1.65f);
            cfg.SeatedHeightOffsetMeters = ClampFinite(
                cfg.SeatedHeightOffsetMeters,
                AbsoluteMinVerticalOffsetMeters,
                AbsoluteMaxVerticalOffsetMeters,
                0.45f);
            cfg.MinVerticalOffsetMeters = ClampFinite(
                cfg.MinVerticalOffsetMeters,
                AbsoluteMinVerticalOffsetMeters,
                0.0f,
                AbsoluteMinVerticalOffsetMeters);
            cfg.MaxVerticalOffsetMeters = ClampFinite(
                cfg.MaxVerticalOffsetMeters,
                0.0f,
                AbsoluteMaxVerticalOffsetMeters,
                AbsoluteMaxVerticalOffsetMeters);
            cfg.MinHorizontalGazeLength = ClampFinite(cfg.MinHorizontalGazeLength, 0.05f, 0.50f, 0.15f);
            return cfg;
        }

        private static bool IsFinite(float v)
        {
            return (v - v) == 0.0f;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private static float ClampFinite(float v, float min, float max, float fallback)
        {
            if (!IsFinite(v)) return fallback;
            return Clamp(v, min, max);
        }
    }
}
