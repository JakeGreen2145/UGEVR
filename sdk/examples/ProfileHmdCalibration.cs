using System;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public sealed class HmdCalibrationPreview
    {
        public readonly HmdAttachmentProfile Profile;
        public readonly AuthoringHandle Target;
        public readonly RigidPose SavedOffset, ProposedOffset, DesiredWorldPose;
        public readonly ulong PoseGeneration, PoseFrame;

        internal HmdCalibrationPreview(HmdAttachmentProfile profile, AuthoringHandle target, RigidPose saved,
            RigidPose proposed, RigidPose desired, ulong generation, ulong frame)
        {
            Profile = profile;
            Target = target;
            SavedOffset = saved;
            ProposedOffset = proposed;
            DesiredWorldPose = desired;
            PoseGeneration = generation;
            PoseFrame = frame;
        }

        public string OffsetWorld
        {
            get
            {
                var p = ProposedOffset.Position;
                return String.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}", p.X, p.Y, p.Z);
            }
        }

        public string RotationXyzw
        {
            get
            {
                var q = ProposedOffset.Rotation;
                return String.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}", q.X, q.Y, q.Z, q.W);
            }
        }
    }

    public sealed partial class ProfileHmdVisualAttachment
    {
        HmdCalibrationPreview calibrationPreview;

        public AuthoringStatus PreviewCalibration(GameObject[] roots, ulong poseGeneration, ulong poseFrame,
            RigidPose anchor, TrackingOrigin origin, double unitsPerMeter, bool retainGameTilt,
            RigidPose desiredWorldPose, out HmdCalibrationPreview preview)
        {
            preview = null;
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (attachment == null || busy) return AuthoringStatus.Disabled;
            calibrationPreview = null;
            if (!ready || generation != poseGeneration || frame != poseFrame) return AuthoringStatus.Stale;

            RigidPose head, proposed;
            if (!TryComposeHead(anchor, origin, unitsPerMeter, retainGameTilt, out head) ||
                !FitsCalibration(desiredWorldPose.Position)) return AuthoringStatus.InvalidScope;
            try
            {
                var inverse = head.Rotation.Inverse();
                proposed = new RigidPose(inverse.Rotate(desiredWorldPose.Position - head.Position),
                    inverse * desiredWorldPose.Rotation);
            }
            catch (ArgumentException) { return AuthoringStatus.InvalidScope; }
            if (!FitsCalibration(proposed.Position)) return AuthoringStatus.InvalidScope;

            busy = true;
            try
            {
                RigidPose saved;
                var status = CheckCalibrationTarget(roots, out saved);
                if (status != AuthoringStatus.Unique) return status;
                preview = calibrationPreview = new HmdCalibrationPreview(profile, approvedTarget, saved,
                    proposed, desiredWorldPose, generation, frame);
                return AuthoringStatus.Unique;
            }
            catch { Retire(); throw; }
            finally { busy = false; }
        }

        public AuthoringStatus CancelCalibration(HmdCalibrationPreview preview)
        {
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (preview == null || !ReferenceEquals(calibrationPreview, preview)) return AuthoringStatus.Stale;
            calibrationPreview = null;
            return AuthoringStatus.Complete;
        }

        // Commit through the trusted controller writer with all the preview's pins. Retire the old binding
        // before invoking it. Even an uncertain result must be resolved and reviewed before re-enabling.
        public AuthoringStatus ConfirmCalibration(GameObject[] roots, HmdCalibrationPreview preview,
            Func<HmdCalibrationPreview, bool> save)
        {
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (preview == null || !ReferenceEquals(calibrationPreview, preview)) return AuthoringStatus.Stale;
            if (save == null) throw new ArgumentNullException("save");
            calibrationPreview = null;
            busy = true;
            try
            {
                RigidPose saved;
                var status = CheckCalibrationTarget(roots, out saved);
                if (status != AuthoringStatus.Unique) return status;
                Retire();
                return save(preview) ? AuthoringStatus.Complete : AuthoringStatus.Unavailable;
            }
            catch { Retire(); throw; }
            finally { busy = false; }
        }

        AuthoringStatus CheckCalibrationTarget(GameObject[] roots, out RigidPose saved)
        {
            var status = attachment.InspectSavedCalibration(roots, approvedTarget, out saved);
            if (status == AuthoringStatus.Disabled) Retire();
            else if (status != AuthoringStatus.Unique) ClearApproval();
            return status;
        }

        static bool FitsCalibration(Position p)
        {
            return Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue &&
                   Math.Abs(p.Z) <= float.MaxValue;
        }
    }
}
