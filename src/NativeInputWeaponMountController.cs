using System;
using UnityEngine;

namespace Ugevr
{
    public enum NativeInputMountHand
    {
        Right = 0,
        Left = 1,
    }

    public struct NativeInputWeaponMountConfig
    {
        public NativeInputMountHand Hand;
        public NativeInputVec3 LocalPositionOffset;
        public NativeInputQuat LocalRotationOffset;
        public bool UseLocalSpace;
        // Camera-relative weapon targets need a local baseline even when the
        // hand position is supplied in world coordinates.
        internal bool RestoreLocalBaseline;
        public bool RestoreOnTrackingLoss;

        public static NativeInputWeaponMountConfig DefaultRightHand()
        {
            return new NativeInputWeaponMountConfig
            {
                Hand = NativeInputMountHand.Right,
                LocalPositionOffset = NativeInputVec3.Zero,
                LocalRotationOffset = NativeInputQuat.Identity,
                UseLocalSpace = false,
                RestoreOnTrackingLoss = true,
            };
        }

        public static NativeInputWeaponMountConfig DefaultLeftHand()
        {
            return new NativeInputWeaponMountConfig
            {
                Hand = NativeInputMountHand.Left,
                LocalPositionOffset = NativeInputVec3.Zero,
                LocalRotationOffset = NativeInputQuat.Identity,
                UseLocalSpace = false,
                RestoreOnTrackingLoss = true,
            };
        }
    }

    public struct NativeInputWeaponMountDiagnostics
    {
        public ulong FramesApplied;
        public ulong TwoHandedFramesApplied;
        public ulong SingleHandFallbackFramesApplied;
        public ulong TrackingLossRestores;
        public ulong InvalidPosesSkipped;
        public ulong DestroyedTargetSkips;
        public ulong RollbackFailures;
    }

    // Opt-in, fail-closed, zero-allocation net35 transactional 6DOF weapon/hand mount
    // controller for Mono Unity Transforms. Records original Transform position + rotation
    // before mutating, composes poses via NativeInputSixDofPoseProvider.ComposeWeaponMountPose(),
    // and restores cleanly on tracking loss, Restore(), target switch, or Dispose().
    public sealed class NativeInputWeaponMountController : IDisposable
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_WEAPON_MOUNT";

        private readonly bool enabled;
        private NativeInputWeaponMountConfig config;
        private NativeInputTwoHandedAimSolver twoHandedAimSolver;
        private NativeInputWeaponMountDiagnostics diagnostics;

        private Transform boundTarget;
        private Vector3 baselinePosition;
        private Quaternion baselineRotation;
        private bool baselineUseLocalSpace;
        private bool hasRecordedBaseline;
        private bool isMutated;
        private bool disposed;

        public NativeInputWeaponMountController(NativeInputWeaponMountConfig mountConfig)
            : this(IsEnvOptInEnabled(), mountConfig, null)
        {
        }

        public NativeInputWeaponMountController(bool optInEnabled, NativeInputWeaponMountConfig mountConfig)
            : this(optInEnabled, mountConfig, null)
        {
        }

        public NativeInputWeaponMountController(
            bool optInEnabled,
            NativeInputWeaponMountConfig mountConfig,
            NativeInputTwoHandedAimSolver optionalTwoHandedSolver)
        {
            enabled = optInEnabled;
            config = mountConfig;
            twoHandedAimSolver = optionalTwoHandedSolver;
        }

        public static bool IsEnvOptInEnabled() => Environment.GetEnvironmentVariable(OptInEnvironmentKey) == "1";

        public bool Enabled { get { return enabled && !disposed; } }
        public bool IsMutated { get { return isMutated; } }
        public bool HasBoundTarget { get { return !ReferenceEquals(boundTarget, null); } }
        public NativeInputTwoHandedAimSolver TwoHandedAimSolver { get { return twoHandedAimSolver; } }
        public bool TwoHandedAimEnabled { get { return enabled && !disposed && twoHandedAimSolver != null && twoHandedAimSolver.Enabled; } }

        public bool AttachTwoHandedAimSolver(NativeInputTwoHandedAimSolver solver)
        {
            if (solver == null || !solver.Enabled || !enabled || disposed || twoHandedAimSolver != null)
            {
                return false;
            }
            twoHandedAimSolver = solver;
            return true;
        }

        public void UpdateConfig(NativeInputWeaponMountConfig nextConfig)
        {
            config = nextConfig;
        }

        public void ReadDiagnostics(out NativeInputWeaponMountDiagnostics output)
        {
            output = diagnostics;
        }

        // Zero-allocation steady-state 6DOF weapon-mount apply from a full snapshot.
        public bool Apply(Transform target, ref NativeInputSixDofSnapshot snapshot)
        {
            if (!enabled || disposed) return false;
            if (twoHandedAimSolver != null && twoHandedAimSolver.Enabled)
            {
                NativeInputHandPose solvedPose;
                bool isTwoHanded;
                bool solved = config.Hand == NativeInputMountHand.Left
                    ? twoHandedAimSolver.SolveHands(ref snapshot.LeftHand, ref snapshot.RightHand, out solvedPose, out isTwoHanded)
                    : twoHandedAimSolver.SolveHands(ref snapshot.RightHand, ref snapshot.LeftHand, out solvedPose, out isTwoHanded);
                if (!solved)
                {
                    // Route through ApplyHandPose so destroyed-target checks, tracking-loss
                    // auto-restore, and invalid-pose diagnostics remain 100% consistent.
                    return config.Hand == NativeInputMountHand.Left
                        ? ApplyHandPose(target, ref snapshot.LeftHand)
                        : ApplyHandPose(target, ref snapshot.RightHand);
                }
                if (ApplyHandPose(target, ref solvedPose))
                {
                    if (isTwoHanded) diagnostics.TwoHandedFramesApplied++;
                    else diagnostics.SingleHandFallbackFramesApplied++;
                    return true;
                }
                return false;
            }
            return config.Hand == NativeInputMountHand.Left
                ? ApplyHandPose(target, ref snapshot.LeftHand)
                : ApplyHandPose(target, ref snapshot.RightHand);
        }

        // Zero-allocation steady-state 6DOF weapon-mount apply from a single hand pose.
        public bool ApplyHandPose(Transform target, ref NativeInputHandPose handPose)
        {
            if (!enabled || disposed) return false;

            if (ReferenceEquals(target, null) || target == null)
            {
                if (!ReferenceEquals(target, null))
                {
                    diagnostics.DestroyedTargetSkips++;
                }
                if (!ReferenceEquals(boundTarget, null) && boundTarget == null)
                {
                    ClearBinding();
                }
                return false;
            }

            if (!ReferenceEquals(boundTarget, null) && !ReferenceEquals(boundTarget, target))
            {
                if (!Restore())
                {
                    return false;
                }
            }

            if (!handPose.IsTracked || !handPose.PoseValid)
            {
                if (config.RestoreOnTrackingLoss && isMutated)
                {
                    if (RestoreInternal(false))
                    {
                        diagnostics.TrackingLossRestores++;
                    }
                }
                return false;
            }

            NativeInputHandPose composed;
            if (!NativeInputSixDofPoseProvider.ComposeWeaponMountPose(
                    ref handPose,
                    ref config.LocalPositionOffset,
                    ref config.LocalRotationOffset,
                    out composed))
            {
                diagnostics.InvalidPosesSkipped++;
                if (config.RestoreOnTrackingLoss && isMutated)
                {
                    if (RestoreInternal(false))
                    {
                        diagnostics.TrackingLossRestores++;
                    }
                }
                return false;
            }

            // Record baseline before first mutation on this target.
            if (!hasRecordedBaseline)
            {
                try
                {
                    baselineUseLocalSpace = config.UseLocalSpace || config.RestoreLocalBaseline;
                    if (baselineUseLocalSpace)
                    {
                        baselinePosition = target.localPosition;
                        baselineRotation = target.localRotation;
                    }
                    else
                    {
                        baselinePosition = target.position;
                        baselineRotation = target.rotation;
                    }
                    boundTarget = target;
                    hasRecordedBaseline = true;
                }
                catch (Exception)
                {
                    ClearBinding();
                    diagnostics.RollbackFailures++;
                    return false;
                }
            }

            Vector3 nextPos = new Vector3(composed.Position.X, composed.Position.Y, composed.Position.Z);
            Quaternion nextRot = new Quaternion(composed.Rotation.X, composed.Rotation.Y, composed.Rotation.Z, composed.Rotation.W);

            try
            {
                if (config.UseLocalSpace)
                {
                    target.localPosition = nextPos;
                    target.localRotation = nextRot;
                }
                else
                {
                    target.position = nextPos;
                    target.rotation = nextRot;
                }
                isMutated = true;
                diagnostics.FramesApplied++;
                return true;
            }
            catch (Exception)
            {
                // Roll back partial mutation to recorded baseline.
                isMutated = true;
                if (!RestoreInternal(false))
                {
                    diagnostics.RollbackFailures++;
                }
                return false;
            }
        }

        // Restores the recorded baseline Transform pose (if still alive and mutated)
        // and releases the retained Transform reference.
        public bool Restore()
        {
            return RestoreInternal(true);
        }

        public void Dispose()
        {
            disposed = true;
            RestoreInternal(true);
        }

        private bool RestoreInternal(bool clearBinding)
        {
            if (hasRecordedBaseline && isMutated)
            {
                if (ReferenceEquals(boundTarget, null) || boundTarget == null)
                {
                    diagnostics.DestroyedTargetSkips++;
                    ClearBinding();
                    return false;
                }

                try
                {
                    if (baselineUseLocalSpace)
                    {
                        boundTarget.localPosition = baselinePosition;
                        boundTarget.localRotation = baselineRotation;
                    }
                    else
                    {
                        boundTarget.position = baselinePosition;
                        boundTarget.rotation = baselineRotation;
                    }
                    isMutated = false;
                }
                catch (Exception)
                {
                    // Keep isMutated, boundTarget, and recorded baseline intact so a
                    // subsequent Restore() or Dispose() retry can recover the original pose.
                    diagnostics.RollbackFailures++;
                    return false;
                }
            }
            if (clearBinding)
            {
                ClearBinding();
            }
            return true;
        }

        private void ClearBinding()
        {
            boundTarget = null;
            baselinePosition = default(Vector3);
            baselineRotation = default(Quaternion);
            baselineUseLocalSpace = false;
            hasRecordedBaseline = false;
            isMutated = false;
        }
    }
}
