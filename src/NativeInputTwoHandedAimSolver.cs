using System;

namespace Ugevr
{
    public enum NativeInputDominantHand
    {
        Right = 0,
        Left = 1,
    }

    public struct NativeInputTwoHandedAimConfig
    {
        public NativeInputDominantHand DominantHand;
        public float MinGripDistanceMeters;
        public float MaxGripDistanceMeters;
        public float AimBlendWeight;
        public float SmoothingAlpha;

        public static NativeInputTwoHandedAimConfig DefaultRightHanded()
        {
            return new NativeInputTwoHandedAimConfig
            {
                DominantHand = NativeInputDominantHand.Right,
                MinGripDistanceMeters = 0.08f,
                MaxGripDistanceMeters = 1.20f,
                AimBlendWeight = 1.0f,
                SmoothingAlpha = 1.0f,
            };
        }

        public static NativeInputTwoHandedAimConfig DefaultLeftHanded()
        {
            return new NativeInputTwoHandedAimConfig
            {
                DominantHand = NativeInputDominantHand.Left,
                MinGripDistanceMeters = 0.08f,
                MaxGripDistanceMeters = 1.20f,
                AimBlendWeight = 1.0f,
                SmoothingAlpha = 1.0f,
            };
        }
    }

    public struct NativeInputTwoHandedAimDiagnostics
    {
        public ulong FramesSolved;
        public ulong TwoHandedFrames;
        public ulong SingleHandFallbacks;
        public ulong DegenerateGripRejections;
    }

    // Opt-in, fail-closed, zero-allocation net35 two-handed weapon/rifle aim solver.
    // Computes a roll-stabilized LookRotation from dominant grip -> support grip using
    // the dominant hand's up vector, falling back cleanly to the dominant hand pose
    // whenever the support hand is untracked or outside grip distance bounds.
    public sealed class NativeInputTwoHandedAimSolver
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_TWO_HAND_AIM";
        public const float AbsoluteMinGripDistanceMeters = 0.01f;
        public const float AbsoluteMaxGripDistanceMeters = 2.50f;

        private readonly bool enabled;
        private NativeInputTwoHandedAimConfig config;
        private NativeInputTwoHandedAimDiagnostics diagnostics;
        private NativeInputQuat smoothedRotation;
        private bool hasSmoothedRotation;

        public NativeInputTwoHandedAimSolver(NativeInputTwoHandedAimConfig solverConfig)
            : this(IsEnvOptInEnabled(), solverConfig)
        {
        }

        public NativeInputTwoHandedAimSolver(bool optInEnabled, NativeInputTwoHandedAimConfig solverConfig)
        {
            enabled = optInEnabled;
            config = SanitizeConfig(solverConfig);
        }

        public static bool IsEnvOptInEnabled()
        {
            string value = Environment.GetEnvironmentVariable(OptInEnvironmentKey);
            return string.Equals(value, "1", StringComparison.Ordinal);
        }

        public bool Enabled { get { return enabled; } }

        public void UpdateConfig(NativeInputTwoHandedAimConfig nextConfig)
        {
            config = SanitizeConfig(nextConfig);
        }

        public void Reset()
        {
            diagnostics = default(NativeInputTwoHandedAimDiagnostics);
            smoothedRotation = default(NativeInputQuat);
            hasSmoothedRotation = false;
        }

        public void ReadDiagnostics(out NativeInputTwoHandedAimDiagnostics output)
        {
            output = diagnostics;
        }

        // Zero-allocation steady-state two-handed aim solve from a 6DOF snapshot.
        public bool Solve(
            ref NativeInputSixDofSnapshot snapshot,
            out NativeInputHandPose solvedPose,
            out bool isTwoHanded)
        {
            if (!enabled)
            {
                solvedPose = default(NativeInputHandPose);
                isTwoHanded = false;
                return false;
            }

            return config.DominantHand == NativeInputDominantHand.Left
                ? SolveHands(ref snapshot.LeftHand, ref snapshot.RightHand, out solvedPose, out isTwoHanded)
                : SolveHands(ref snapshot.RightHand, ref snapshot.LeftHand, out solvedPose, out isTwoHanded);
        }

        // Zero-allocation steady-state two-handed aim solve from explicit dominant + support hand poses.
        public bool SolveHands(
            ref NativeInputHandPose dominantHand,
            ref NativeInputHandPose supportHand,
            out NativeInputHandPose solvedPose,
            out bool isTwoHanded)
        {
            solvedPose = default(NativeInputHandPose);
            isTwoHanded = false;
            if (!enabled) return false;

            // Validate dominant hand pose strictly (fail-closed if invalid/untracked).
            if (!dominantHand.IsTracked || !dominantHand.PoseValid || !dominantHand.Position.IsFinite())
            {
                hasSmoothedRotation = false;
                return false;
            }
            NativeInputQuat domRot;
            if (!dominantHand.Rotation.TryValidateAndNormalizeUnit(out domRot))
            {
                hasSmoothedRotation = false;
                return false;
            }

            solvedPose.IsTracked = true;
            solvedPose.PoseValid = true;
            solvedPose.Position = dominantHand.Position;
            solvedPose.TimestampNs = dominantHand.TimestampNs;

            diagnostics.FramesSolved++;

            // If support hand is untracked or invalid, fall back cleanly to single-hand dominant pose.
            if (!supportHand.IsTracked || !supportHand.PoseValid)
            {
                hasSmoothedRotation = false;
                diagnostics.SingleHandFallbacks++;
                PopulateFallbackPose(ref dominantHand, ref domRot, ref solvedPose);
                return true;
            }
            if (!supportHand.Position.IsFinite())
            {
                hasSmoothedRotation = false;
                diagnostics.DegenerateGripRejections++;
                diagnostics.SingleHandFallbacks++;
                PopulateFallbackPose(ref dominantHand, ref domRot, ref solvedPose);
                return true;
            }

            double dx = (double)supportHand.Position.X - (double)dominantHand.Position.X;
            double dy = (double)supportHand.Position.Y - (double)dominantHand.Position.Y;
            double dz = (double)supportHand.Position.Z - (double)dominantHand.Position.Z;
            double distSq = dx * dx + dy * dy + dz * dz;
            double minD = (double)config.MinGripDistanceMeters;
            double maxD = (double)config.MaxGripDistanceMeters;
            if (double.IsNaN(distSq) || double.IsInfinity(distSq) ||
                distSq < minD * minD || distSq > maxD * maxD)
            {
                hasSmoothedRotation = false;
                diagnostics.DegenerateGripRejections++;
                diagnostics.SingleHandFallbacks++;
                PopulateFallbackPose(ref dominantHand, ref domRot, ref solvedPose);
                return true;
            }
            double invDist = 1.0 / Math.Sqrt(distSq);

            NativeInputVec3 forward = new NativeInputVec3(
                (float)(dx * invDist),
                (float)(dy * invDist),
                (float)(dz * invDist));

            NativeInputVec3 unitY = new NativeInputVec3(0.0f, 1.0f, 0.0f);
            NativeInputVec3 domUp = NativeInputQuat.RotateVector(ref domRot, ref unitY);

            NativeInputQuat lookRot;
            if (!TryBuildLookRotation(ref forward, ref domUp, ref domRot, out lookRot))
            {
                hasSmoothedRotation = false;
                diagnostics.DegenerateGripRejections++;
                diagnostics.SingleHandFallbacks++;
                PopulateFallbackPose(ref dominantHand, ref domRot, ref solvedPose);
                return true;
            }

            NativeInputQuat targetRot = config.AimBlendWeight >= 1.0f
                ? lookRot
                : (config.AimBlendWeight <= 0.0f
                    ? domRot
                    : SlerpShortest(ref domRot, ref lookRot, config.AimBlendWeight));

            NativeInputQuat finalRot;
            if (hasSmoothedRotation && config.SmoothingAlpha < 1.0f)
            {
                finalRot = SlerpShortest(ref smoothedRotation, ref targetRot, config.SmoothingAlpha);
            }
            else
            {
                finalRot = targetRot;
            }

            NativeInputQuat validatedFinal;
            if (!finalRot.TryValidateAndNormalizeUnit(out validatedFinal))
            {
                hasSmoothedRotation = false;
                diagnostics.DegenerateGripRejections++;
                diagnostics.SingleHandFallbacks++;
                PopulateFallbackPose(ref dominantHand, ref domRot, ref solvedPose);
                return true;
            }

            smoothedRotation = validatedFinal;
            hasSmoothedRotation = true;

            // Synthesized two-hand orientation does not compute combined velocity;
            // solvedPose velocities are already zeroed with VelocityValid = false.
            solvedPose.Rotation = validatedFinal;
            isTwoHanded = true;
            diagnostics.TwoHandedFrames++;
            return true;
        }

        private static void PopulateFallbackPose(
            ref NativeInputHandPose dominantHand,
            ref NativeInputQuat domRot,
            ref NativeInputHandPose solvedPose)
        {
            solvedPose.Rotation = domRot;
            if (dominantHand.VelocityValid && dominantHand.LinearVelocity.IsFinite() && dominantHand.AngularVelocity.IsFinite())
            {
                solvedPose.LinearVelocity = dominantHand.LinearVelocity;
                solvedPose.AngularVelocity = dominantHand.AngularVelocity;
                solvedPose.VelocityValid = true;
            }
        }

        // Builds a left-handed (+X right, +Y up, +Z forward) unit quaternion aligning
        // +Z with forward and keeping +Y aligned with upReference (falling back to
        // dominant hand's right/world axes if forward is collinear with upReference).
        public static bool TryBuildLookRotation(
            ref NativeInputVec3 forward,
            ref NativeInputVec3 upReference,
            ref NativeInputQuat dominantRotation,
            out NativeInputQuat rotation)
        {
            rotation = default(NativeInputQuat);
            if (!forward.IsFinite() || !upReference.IsFinite()) return false;

            double fLenSq = (double)forward.X * forward.X + (double)forward.Y * forward.Y + (double)forward.Z * forward.Z;
            if (fLenSq < 1e-8) return false;
            double invF = 1.0 / Math.Sqrt(fLenSq);
            double fx = forward.X * invF;
            double fy = forward.Y * invF;
            double fz = forward.Z * invF;

            // right = cross(upRef, forward)
            double rx = (double)upReference.Y * fz - (double)upReference.Z * fy;
            double ry = (double)upReference.Z * fx - (double)upReference.X * fz;
            double rz = (double)upReference.X * fy - (double)upReference.Y * fx;
            double rLenSq = rx * rx + ry * ry + rz * rz;

            if (rLenSq < 1e-6)
            {
                // Forward is nearly collinear with dominant up; use dominant right projected orthogonal to forward.
                NativeInputVec3 unitX = new NativeInputVec3(1.0f, 0.0f, 0.0f);
                NativeInputVec3 domRight = NativeInputQuat.RotateVector(ref dominantRotation, ref unitX);
                double dotRF = (double)domRight.X * fx + (double)domRight.Y * fy + (double)domRight.Z * fz;
                rx = domRight.X - dotRF * fx;
                ry = domRight.Y - dotRF * fy;
                rz = domRight.Z - dotRF * fz;
                rLenSq = rx * rx + ry * ry + rz * rz;
                if (rLenSq < 1e-6)
                {
                    // Last-resort world axis orthogonal to forward.
                    double ax = Math.Abs(fy) < 0.9 ? 0.0 : 1.0;
                    double ay = Math.Abs(fy) < 0.9 ? 1.0 : 0.0;
                    double az = 0.0;
                    rx = ay * fz - az * fy;
                    ry = az * fx - ax * fz;
                    rz = ax * fy - ay * fx;
                    rLenSq = rx * rx + ry * ry + rz * rz;
                    if (rLenSq < 1e-8) return false;
                }
            }

            double invR = 1.0 / Math.Sqrt(rLenSq);
            rx *= invR;
            ry *= invR;
            rz *= invR;

            // orthoUp = cross(forward, right)
            double ux = fy * rz - fz * ry;
            double uy = fz * rx - fx * rz;
            double uz = fx * ry - fy * rx;

            // Columns of rotation matrix M are [r, u, f]:
            // m00=rx, m01=ux, m02=fx
            // m10=ry, m11=uy, m12=fy
            // m20=rz, m21=uz, m22=fz
            double trace = rx + uy + fz;
            double qx, qy, qz, qw;
            if (trace > 0.0)
            {
                double s = Math.Sqrt(trace + 1.0) * 2.0;
                double invS = 1.0 / s;
                qw = 0.25 * s;
                qx = (uz - fy) * invS;
                qy = (fx - rz) * invS;
                qz = (ry - ux) * invS;
            }
            else if (rx > uy && rx > fz)
            {
                double s = Math.Sqrt(1.0 + rx - uy - fz) * 2.0;
                double invS = 1.0 / s;
                qw = (uz - fy) * invS;
                qx = 0.25 * s;
                qy = (ux + ry) * invS;
                qz = (fx + rz) * invS;
            }
            else if (uy > fz)
            {
                double s = Math.Sqrt(1.0 + uy - rx - fz) * 2.0;
                double invS = 1.0 / s;
                qw = (fx - rz) * invS;
                qx = (ux + ry) * invS;
                qy = 0.25 * s;
                qz = (fy + uz) * invS;
            }
            else
            {
                double s = Math.Sqrt(1.0 + fz - rx - uy) * 2.0;
                double invS = 1.0 / s;
                qw = (ry - ux) * invS;
                qx = (fx + rz) * invS;
                qy = (fy + uz) * invS;
                qz = 0.25 * s;
            }

            NativeInputQuat candidate = new NativeInputQuat((float)qx, (float)qy, (float)qz, (float)qw);
            return candidate.TryValidateAndNormalizeUnit(out rotation);
        }

        private static NativeInputQuat SlerpShortest(ref NativeInputQuat a, ref NativeInputQuat b, float t)
        {
            double dot = (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W;
            double bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
            if (dot < 0.0)
            {
                dot = -dot;
                bx = -bx; by = -by; bz = -bz; bw = -bw;
            }
            double x, y, z, w;
            if (dot > 0.9995)
            {
                x = a.X + t * (bx - a.X);
                y = a.Y + t * (by - a.Y);
                z = a.Z + t * (bz - a.Z);
                w = a.W + t * (bw - a.W);
            }
            else
            {
                if (dot > 1.0) dot = 1.0;
                double theta = Math.Acos(dot);
                double invSinTheta = 1.0 / Math.Sin(theta);
                double w0 = Math.Sin((1.0 - t) * theta) * invSinTheta;
                double w1 = Math.Sin(t * theta) * invSinTheta;
                x = w0 * a.X + w1 * bx;
                y = w0 * a.Y + w1 * by;
                z = w0 * a.Z + w1 * bz;
                w = w0 * a.W + w1 * bw;
            }
            double invLen = 1.0 / Math.Sqrt(x * x + y * y + z * z + w * w);
            return new NativeInputQuat((float)(x * invLen), (float)(y * invLen), (float)(z * invLen), (float)(w * invLen));
        }

        private static NativeInputTwoHandedAimConfig SanitizeConfig(NativeInputTwoHandedAimConfig cfg)
        {
            float minD = ClampFinite(cfg.MinGripDistanceMeters, AbsoluteMinGripDistanceMeters, AbsoluteMaxGripDistanceMeters, 0.08f);
            float maxD = ClampFinite(cfg.MaxGripDistanceMeters, minD + 0.01f, AbsoluteMaxGripDistanceMeters, 1.20f);
            if (maxD <= minD) maxD = minD + 0.01f;
            float blend = ClampFinite(cfg.AimBlendWeight, 0.0f, 1.0f, 1.0f);
            float smooth = ClampFinite(cfg.SmoothingAlpha, 0.01f, 1.0f, 1.0f);
            cfg.MinGripDistanceMeters = minD;
            cfg.MaxGripDistanceMeters = maxD;
            cfg.AimBlendWeight = blend;
            cfg.SmoothingAlpha = smooth;
            return cfg;
        }

        private static float ClampFinite(float value, float min, float max, float fallback)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
