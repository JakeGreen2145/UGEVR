using System;
using Valve.VR;

namespace Ugevr
{
    public struct NativeInputVec3
    {
        public float X;
        public float Y;
        public float Z;

        public static readonly NativeInputVec3 Zero = new NativeInputVec3(0.0f, 0.0f, 0.0f);

        public NativeInputVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public bool IsFinite()
        {
            return !float.IsNaN(X) && !float.IsInfinity(X) &&
                   !float.IsNaN(Y) && !float.IsInfinity(Y) &&
                   !float.IsNaN(Z) && !float.IsInfinity(Z);
        }
    }

    public struct NativeInputQuat
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public static readonly NativeInputQuat Identity = new NativeInputQuat(0.0f, 0.0f, 0.0f, 1.0f);

        // Unit-length tolerance for incoming runtime quaternions (rejects zero-norm
        // and grossly unnormalized inputs fail-closed while tolerating float32 drift).
        public const float MinUnitNormSquared = 0.9801f; // 0.99^2
        public const float MaxUnitNormSquared = 1.0201f; // 1.01^2

        public NativeInputQuat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public bool IsFinite()
        {
            return !float.IsNaN(X) && !float.IsInfinity(X) &&
                   !float.IsNaN(Y) && !float.IsInfinity(Y) &&
                   !float.IsNaN(Z) && !float.IsInfinity(Z) &&
                   !float.IsNaN(W) && !float.IsInfinity(W);
        }

        public bool TryValidateAndNormalizeUnit(out NativeInputQuat normalized)
        {
            normalized = default(NativeInputQuat);
            if (!IsFinite()) return false;
            double lenSq = (double)X * X + (double)Y * Y + (double)Z * Z + (double)W * W;
            if (double.IsNaN(lenSq) || double.IsInfinity(lenSq) ||
                lenSq < (double)MinUnitNormSquared || lenSq > (double)MaxUnitNormSquared)
            {
                return false;
            }
            double invLen = 1.0 / Math.Sqrt(lenSq);
            normalized.X = (float)(X * invLen);
            normalized.Y = (float)(Y * invLen);
            normalized.Z = (float)(Z * invLen);
            normalized.W = (float)(W * invLen);
            return normalized.IsFinite();
        }

        public static NativeInputQuat Multiply(ref NativeInputQuat a, ref NativeInputQuat b)
        {
            NativeInputQuat r;
            r.X = a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y;
            r.Y = a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X;
            r.Z = a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W;
            r.W = a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z;
            return r;
        }

        public static NativeInputVec3 RotateVector(ref NativeInputQuat q, ref NativeInputVec3 v)
        {
            // v' = v + 2 * cross(q.xyz, cross(q.xyz, v) + q.w * v)
            float tx = 2.0f * (q.Y * v.Z - q.Z * v.Y);
            float ty = 2.0f * (q.Z * v.X - q.X * v.Z);
            float tz = 2.0f * (q.X * v.Y - q.Y * v.X);

            NativeInputVec3 r;
            r.X = v.X + q.W * tx + (q.Y * tz - q.Z * ty);
            r.Y = v.Y + q.W * ty + (q.Z * tx - q.X * tz);
            r.Z = v.Z + q.W * tz + (q.X * ty - q.Y * tx);
            return r;
        }
    }

    public struct NativeInputHandPose
    {
        public bool IsTracked;
        public bool PoseValid;
        public NativeInputVec3 Position;
        public NativeInputQuat Rotation;
        public NativeInputVec3 LinearVelocity;
        public NativeInputVec3 AngularVelocity;
        public bool VelocityValid;
        public ulong TimestampNs;
    }

    public struct NativeInputSixDofSnapshot
    {
        public ulong TimestampNs;
        public NativeInputHandPose Hmd;
        public NativeInputHandPose LeftHand;
        public NativeInputHandPose RightHand;
        public bool Valid;
    }

    public struct NativeInputSixDofDiagnostics
    {
        public ulong FramesSampled;
        public ulong InvalidPosesRejected;
        public ulong LeftTrackingLosses;
        public ulong RightTrackingLosses;
        public ulong HmdTrackingLosses;
    }

    // Zero-allocation 6DOF pose transport implemented by OpenXR and OpenVR adapters.
    public interface ISixDofPoseSource
    {
        bool IsAvailable { get; }
        bool TrySampleRawSnapshot(out NativeInputSixDofSnapshot rawSnapshot);
    }

    // Zero-allocation OpenXR 6DOF pose adapter fed from OpenXRActionRoute / xrLocateSpace.
    public sealed class OpenXrSixDofPoseAdapter : ISixDofPoseSource
    {
        private bool available;
        private NativeInputSixDofSnapshot staged;

        public bool IsAvailable { get { return available; } }

        public void SetAvailable(bool isAvailable)
        {
            available = isAvailable;
            if (!available)
            {
                staged = default(NativeInputSixDofSnapshot);
            }
        }

        public void Clear()
        {
            staged = default(NativeInputSixDofSnapshot);
        }

        public void UpdatePoses(
            ulong timestampNs,
            ref NativeInputHandPose hmd,
            ref NativeInputHandPose leftHand,
            ref NativeInputHandPose rightHand)
        {
            available = true;
            staged.TimestampNs = timestampNs;
            staged.Hmd = hmd;
            staged.LeftHand = leftHand;
            staged.RightHand = rightHand;
            staged.Valid = true;
        }

        public bool TrySampleRawSnapshot(out NativeInputSixDofSnapshot rawSnapshot)
        {
            if (!available || !staged.Valid)
            {
                rawSnapshot = default(NativeInputSixDofSnapshot);
                return false;
            }
            rawSnapshot = staged;
            return true;
        }
    }

    // Zero-allocation OpenVR tracked pose adapter (HmdMatrix34_t -> NativeInputHandPose).
    public sealed class OpenVrSixDofPoseAdapter : ISixDofPoseSource
    {
        private bool available;
        private NativeInputSixDofSnapshot staged;

        public bool IsAvailable { get { return available; } }

        public void SetAvailable(bool isAvailable)
        {
            available = isAvailable;
            if (!available)
            {
                staged = default(NativeInputSixDofSnapshot);
            }
        }

        public void Clear()
        {
            staged = default(NativeInputSixDofSnapshot);
        }

        // Extracts HMD (index 0) and Left/Right controller poses from an OpenVR TrackedDevicePose_t array.
        // Zero heap allocations; invalid/untracked devices produce zeroed poses.
        public void UpdateFromTrackedPoses(
            TrackedDevicePose_t[] poses,
            uint leftControllerIndex,
            uint rightControllerIndex,
            ulong timestampNs)
        {
            if (poses == null || poses.Length == 0)
            {
                available = false;
                staged = default(NativeInputSixDofSnapshot);
                return;
            }

            available = true;
            staged.TimestampNs = timestampNs;

            ExtractOpenVrPose(ref poses[0], timestampNs, out staged.Hmd);
            if (leftControllerIndex < (uint)poses.Length)
            {
                ExtractOpenVrPose(ref poses[leftControllerIndex], timestampNs, out staged.LeftHand);
            }
            else
            {
                staged.LeftHand = default(NativeInputHandPose);
            }
            if (rightControllerIndex < (uint)poses.Length)
            {
                ExtractOpenVrPose(ref poses[rightControllerIndex], timestampNs, out staged.RightHand);
            }
            else
            {
                staged.RightHand = default(NativeInputHandPose);
            }
            staged.Valid = true;
        }

        public bool TrySampleRawSnapshot(out NativeInputSixDofSnapshot rawSnapshot)
        {
            if (!available || !staged.Valid)
            {
                rawSnapshot = default(NativeInputSixDofSnapshot);
                return false;
            }
            rawSnapshot = staged;
            return true;
        }

        // Converts a single OpenVR TrackedDevicePose_t into a NativeInputHandPose.
        // Rejects non-finite or degenerate rotation matrices fail-closed.
        public static bool ExtractOpenVrPose(
            ref TrackedDevicePose_t src,
            ulong timestampNs,
            out NativeInputHandPose dst)
        {
            dst = default(NativeInputHandPose);
            if (!src.bDeviceIsConnected || !src.bPoseIsValid ||
                src.eTrackingResult != ETrackingResult.Running_OK)
            {
                return false;
            }

            HmdMatrix34_t m = src.mDeviceToAbsoluteTracking;
            NativeInputVec3 pos = new NativeInputVec3(m.m3, m.m7, m.m11);
            if (!pos.IsFinite()) return false;

            NativeInputQuat rot;
            if (!TryMatrix34ToUnitQuat(ref m, out rot))
            {
                return false;
            }

            dst.IsTracked = true;
            dst.PoseValid = true;
            dst.Position = pos;
            dst.Rotation = rot;
            dst.TimestampNs = timestampNs;

            NativeInputVec3 linVel = new NativeInputVec3(src.vVelocity.v0, src.vVelocity.v1, src.vVelocity.v2);
            NativeInputVec3 angVel = new NativeInputVec3(src.vAngularVelocity.v0, src.vAngularVelocity.v1, src.vAngularVelocity.v2);
            if (linVel.IsFinite() && angVel.IsFinite())
            {
                dst.LinearVelocity = linVel;
                dst.AngularVelocity = angVel;
                dst.VelocityValid = true;
            }
            return true;
        }

        // Orthonormal 3x3 rotation matrix -> unit quaternion (Shepperd's method).
        // Verifies finite entries, column unit length, and positive determinant (+1).
        public static bool TryMatrix34ToUnitQuat(ref HmdMatrix34_t m, out NativeInputQuat quat)
        {
            quat = default(NativeInputQuat);
            double r00 = m.m0, r01 = m.m1, r02 = m.m2;
            double r10 = m.m4, r11 = m.m5, r12 = m.m6;
            double r20 = m.m8, r21 = m.m9, r22 = m.m10;

            if (double.IsNaN(r00) || double.IsInfinity(r00) ||
                double.IsNaN(r01) || double.IsInfinity(r01) ||
                double.IsNaN(r02) || double.IsInfinity(r02) ||
                double.IsNaN(r10) || double.IsInfinity(r10) ||
                double.IsNaN(r11) || double.IsInfinity(r11) ||
                double.IsNaN(r12) || double.IsInfinity(r12) ||
                double.IsNaN(r20) || double.IsInfinity(r20) ||
                double.IsNaN(r21) || double.IsInfinity(r21) ||
                double.IsNaN(r22) || double.IsInfinity(r22))
            {
                return false;
            }

            // Check column unit norms, mutual orthogonality, and right-handed determinant (+1).
            double c0 = r00 * r00 + r10 * r10 + r20 * r20;
            double c1 = r01 * r01 + r11 * r11 + r21 * r21;
            double c2 = r02 * r02 + r12 * r12 + r22 * r22;
            if (c0 < 0.96 || c0 > 1.04 || c1 < 0.96 || c1 > 1.04 || c2 < 0.96 || c2 > 1.04)
            {
                return false;
            }
            double dot01 = r00 * r01 + r10 * r11 + r20 * r21;
            double dot02 = r00 * r02 + r10 * r12 + r20 * r22;
            double dot12 = r01 * r02 + r11 * r12 + r21 * r22;
            if (Math.Abs(dot01) > 0.05 || Math.Abs(dot02) > 0.05 || Math.Abs(dot12) > 0.05)
            {
                return false;
            }
            double det = r00 * (r11 * r22 - r12 * r21)
                       - r01 * (r10 * r22 - r12 * r20)
                       + r02 * (r10 * r21 - r11 * r20);
            if (det < 0.95 || det > 1.05)
            {
                return false;
            }

            double trace = r00 + r11 + r22;
            double qx, qy, qz, qw;
            if (trace > 0.0)
            {
                double s = Math.Sqrt(trace + 1.0) * 2.0;
                double invS = 1.0 / s;
                qw = 0.25 * s;
                qx = (r21 - r12) * invS;
                qy = (r02 - r20) * invS;
                qz = (r10 - r01) * invS;
            }
            else if (r00 > r11 && r00 > r22)
            {
                double s = Math.Sqrt(1.0 + r00 - r11 - r22) * 2.0;
                double invS = 1.0 / s;
                qw = (r21 - r12) * invS;
                qx = 0.25 * s;
                qy = (r01 + r10) * invS;
                qz = (r02 + r20) * invS;
            }
            else if (r11 > r22)
            {
                double s = Math.Sqrt(1.0 + r11 - r00 - r22) * 2.0;
                double invS = 1.0 / s;
                qw = (r02 - r20) * invS;
                qx = (r01 + r10) * invS;
                qy = 0.25 * s;
                qz = (r12 + r21) * invS;
            }
            else
            {
                double s = Math.Sqrt(1.0 + r22 - r00 - r11) * 2.0;
                double invS = 1.0 / s;
                qw = (r10 - r01) * invS;
                qx = (r02 + r20) * invS;
                qy = (r12 + r21) * invS;
                qz = 0.25 * s;
            }

            NativeInputQuat candidate = new NativeInputQuat((float)qx, (float)qy, (float)qz, (float)qw);
            return candidate.TryValidateAndNormalizeUnit(out quat);
        }
    }

    // Opt-in, fail-closed, net35-compatible 6DOF HMD + Left/Right hand pose provider.
    // Disabled by default (UGEVR_NATIVE_INPUT_SIXDOF=1): performs zero source calls
    // and 0 B allocations when disabled, and 0 B steady-state allocations when active.
    public sealed class NativeInputSixDofPoseProvider
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_INPUT_SIXDOF";

        private readonly bool enabled;
        private readonly ISixDofPoseSource source;

        private NativeInputSixDofDiagnostics diagnostics;
        private bool prevHmdTracked;
        private bool prevLeftTracked;
        private bool prevRightTracked;

        public NativeInputSixDofPoseProvider(ISixDofPoseSource poseSource)
            : this(IsEnvOptInEnabled(), poseSource)
        {
        }

        public NativeInputSixDofPoseProvider(bool optInEnabled, ISixDofPoseSource poseSource)
        {
            enabled = optInEnabled;
            source = poseSource;
        }

        public static bool IsEnvOptInEnabled()
        {
            string value = Environment.GetEnvironmentVariable(OptInEnvironmentKey);
            return string.Equals(value, "1", StringComparison.Ordinal);
        }

        public bool Enabled { get { return enabled; } }

        public bool Available { get { return enabled && source != null && source.IsAvailable; } }

        public void ReadDiagnostics(out NativeInputSixDofDiagnostics output)
        {
            output = diagnostics;
        }

        public void Reset()
        {
            diagnostics = default(NativeInputSixDofDiagnostics);
            prevHmdTracked = false;
            prevLeftTracked = false;
            prevRightTracked = false;
        }

        // Zero-allocation steady-state 6DOF snapshot sampling.
        // Never carries over stale poses when tracking is lost or a pose fails validation.
        public bool Sample(out NativeInputSixDofSnapshot snapshot)
        {
            if (!enabled)
            {
                snapshot = default(NativeInputSixDofSnapshot);
                return false;
            }

            diagnostics.FramesSampled++;

            NativeInputSixDofSnapshot raw;
            if (source == null || !source.IsAvailable || !source.TrySampleRawSnapshot(out raw))
            {
                RecordTrackingLossTransitions(false, false, false);
                snapshot = default(NativeInputSixDofSnapshot);
                return false;
            }

            snapshot.TimestampNs = raw.TimestampNs;

            bool hmdOk = ValidatePose(ref raw.Hmd, out snapshot.Hmd);
            bool leftOk = ValidatePose(ref raw.LeftHand, out snapshot.LeftHand);
            bool rightOk = ValidatePose(ref raw.RightHand, out snapshot.RightHand);

            RecordTrackingLossTransitions(hmdOk, leftOk, rightOk);

            snapshot.Valid = hmdOk || leftOk || rightOk;
            return snapshot.Valid;
        }

        // Composes a weapon-mount / aim-offset local transform onto a validated hand pose.
        // Fail-closed: rejects untracked, invalid, non-finite, or non-unit quaternion inputs.
        public static bool ComposeWeaponMountPose(
            ref NativeInputHandPose handPose,
            ref NativeInputVec3 localPositionOffset,
            ref NativeInputQuat localRotationOffset,
            out NativeInputHandPose composedPose)
        {
            composedPose = default(NativeInputHandPose);
            if (!handPose.IsTracked || !handPose.PoseValid) return false;
            if (!handPose.Position.IsFinite() || !localPositionOffset.IsFinite()) return false;

            NativeInputQuat handRot;
            if (!handPose.Rotation.TryValidateAndNormalizeUnit(out handRot)) return false;

            NativeInputQuat offsetRot;
            if (!localRotationOffset.TryValidateAndNormalizeUnit(out offsetRot)) return false;

            NativeInputVec3 rotatedOffset = NativeInputQuat.RotateVector(ref handRot, ref localPositionOffset);
            NativeInputVec3 worldPos = new NativeInputVec3(
                handPose.Position.X + rotatedOffset.X,
                handPose.Position.Y + rotatedOffset.Y,
                handPose.Position.Z + rotatedOffset.Z);
            if (!worldPos.IsFinite()) return false;

            NativeInputQuat combinedRot = NativeInputQuat.Multiply(ref handRot, ref offsetRot);
            NativeInputQuat normalizedCombinedRot;
            if (!combinedRot.TryValidateAndNormalizeUnit(out normalizedCombinedRot)) return false;

            composedPose.IsTracked = true;
            composedPose.PoseValid = true;
            composedPose.Position = worldPos;
            composedPose.Rotation = normalizedCombinedRot;
            composedPose.TimestampNs = handPose.TimestampNs;

            if (handPose.VelocityValid && handPose.LinearVelocity.IsFinite() && handPose.AngularVelocity.IsFinite())
            {
                // v_mount = v_hand + omega x r_world
                NativeInputVec3 omega = handPose.AngularVelocity;
                NativeInputVec3 mountLinVel = new NativeInputVec3(
                    handPose.LinearVelocity.X + (omega.Y * rotatedOffset.Z - omega.Z * rotatedOffset.Y),
                    handPose.LinearVelocity.Y + (omega.Z * rotatedOffset.X - omega.X * rotatedOffset.Z),
                    handPose.LinearVelocity.Z + (omega.X * rotatedOffset.Y - omega.Y * rotatedOffset.X));
                if (mountLinVel.IsFinite())
                {
                    composedPose.LinearVelocity = mountLinVel;
                    composedPose.AngularVelocity = omega;
                    composedPose.VelocityValid = true;
                }
            }
            return true;
        }

        private bool ValidatePose(ref NativeInputHandPose raw, out NativeInputHandPose validated)
        {
            validated = default(NativeInputHandPose);
            if (!raw.IsTracked || !raw.PoseValid)
            {
                return false;
            }

            if (!raw.Position.IsFinite())
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            NativeInputQuat unitRot;
            if (!raw.Rotation.TryValidateAndNormalizeUnit(out unitRot))
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            if (raw.VelocityValid && (!raw.LinearVelocity.IsFinite() || !raw.AngularVelocity.IsFinite()))
            {
                diagnostics.InvalidPosesRejected++;
                return false;
            }

            validated.IsTracked = true;
            validated.PoseValid = true;
            validated.Position = raw.Position;
            validated.Rotation = unitRot;
            validated.TimestampNs = raw.TimestampNs;
            if (raw.VelocityValid)
            {
                validated.LinearVelocity = raw.LinearVelocity;
                validated.AngularVelocity = raw.AngularVelocity;
                validated.VelocityValid = true;
            }
            return true;
        }

        private void RecordTrackingLossTransitions(bool hmdTracked, bool leftTracked, bool rightTracked)
        {
            if (prevHmdTracked && !hmdTracked) diagnostics.HmdTrackingLosses++;
            if (prevLeftTracked && !leftTracked) diagnostics.LeftTrackingLosses++;
            if (prevRightTracked && !rightTracked) diagnostics.RightTrackingLosses++;
            prevHmdTracked = hmdTracked;
            prevLeftTracked = leftTracked;
            prevRightTracked = rightTracked;
        }
    }
}
