using System;
using System.Threading;
using UGEVR.Pose;
using UnityEngine;

namespace Ugevr
{
    // Exact profile identity and reviewed controller output. The trusted host owns the resolver.
    public sealed class HmdAttachmentProfile
    {
        public readonly string GameId, BuildSha256, ReviewedSnapshot, SelectorRole;
        public readonly AuthoringSelector Selector;
        public readonly long SelectorRevision, RuleRevision, CalibrationRevision;
        internal readonly Func<string> ResolveCurrent;

        public HmdAttachmentProfile(string gameId, string buildSha256, AuthoringSelector selector,
            long selectorRevision, long ruleRevision, long calibrationRevision,
            string reviewedSnapshot, Func<string> resolveCurrent)
            : this(gameId, buildSha256, selector, selectorRevision, ruleRevision, calibrationRevision,
                   reviewedSnapshot, resolveCurrent, null)
        {
        }

        public HmdAttachmentProfile(string gameId, string buildSha256, AuthoringSelector selector,
            long selectorRevision, long ruleRevision, long calibrationRevision,
            string reviewedSnapshot, Func<string> resolveCurrent, string selectorRole)
        {
            GameId = gameId;
            BuildSha256 = buildSha256;
            Selector = selector;
            SelectorRevision = selectorRevision;
            RuleRevision = ruleRevision;
            CalibrationRevision = calibrationRevision;
            ReviewedSnapshot = reviewedSnapshot;
            ResolveCurrent = resolveCurrent;
            SelectorRole = selectorRole;
        }
    }

    // Explicit opt-in consumer of PoseClient v1. The host owns scheduling, approved roots and drawing.
    public sealed partial class ProfileHmdVisualAttachment
    {
        public delegate PoseStatus Subscribe(Action<PoseBorrow> consume, out PoseClient client);

        static readonly RigidPose NoEyeOffset = new RigidPose(new Position(), Orientation.Identity);
        readonly Thread owner = Thread.CurrentThread;
        RebindingVisualAttachment attachment;
        HmdAttachmentProfile profile;
        AuthoringHandle approvedTarget;
        PoseClient client;
        HeadPose latest;
        ulong generation, frame;
        long sequence;
        bool ready, busy;

        public PoseStatus Enable(HmdAttachmentProfile profile, OpenVrPoseHost poseHost)
        {
            return Enable(profile, delegate(Action<PoseBorrow> consume, out PoseClient registration)
            {
                return global::OpenVrPoseRegistration.Attach(poseHost, consume, out registration);
            });
        }

        // Use the same contract for an explicitly supplied host that publishes the PoseClient v1 ABI.
        public PoseStatus Enable(HmdAttachmentProfile profile, Subscribe subscribe)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (busy || client != null || attachment != null) return PoseStatus.Busy;
            if (profile == null || subscribe == null) return PoseStatus.Invalid;
            busy = true;
            try
            {
                // Fail before subscribing if the controller output does not match the binding.
                var pending = new RebindingVisualAttachment(owner, profile.ReviewedSnapshot,
                    profile.GameId, profile.BuildSha256, profile.Selector, profile.SelectorRevision,
                    profile.RuleRevision, profile.CalibrationRevision, VisualSource.Hmd, profile.ResolveCurrent,
                    profile.SelectorRole);
                if (!String.Equals(profile.ResolveCurrent(), profile.ReviewedSnapshot, StringComparison.Ordinal))
                    return PoseStatus.Stopped;
                PoseStatus status = subscribe(Receive, out client);
                if (status != PoseStatus.Ok) return status;
                if (client == null) return PoseStatus.Invalid;
                generation = frame = 0;
                sequence = 0;
                smoothingRetention = 0;
                previousDrawHead = null;
                attachment = pending;
                this.profile = profile;
                return PoseStatus.Ok;
            }
            finally { busy = false; }
        }

        public PoseStatus Disable()
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (busy) return PoseStatus.Busy;
            Retire();
            if (client == null) return PoseStatus.Ok;
            busy = true;
            try
            {
                PoseStatus status = client.Stop();
                if (status == PoseStatus.Ok) client = null;
                return status;
            }
            finally { busy = false; }
        }

        public AuthoringStatus InspectTarget(GameObject[] roots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (attachment == null || busy) return AuthoringStatus.Disabled;
            ClearApproval();
            return attachment.InspectTarget(roots, out candidate);
        }

        public AuthoringStatus ConfirmTarget(GameObject[] roots, AuthoringHandle candidate)
        {
            if (Thread.CurrentThread != owner) return AuthoringStatus.WrongThread;
            if (attachment == null || busy) return AuthoringStatus.Disabled;
            busy = true;
            try
            {
                var status = attachment.ConfirmTarget(roots, candidate);
                if (status == AuthoringStatus.Disabled) Retire();
                if (status == AuthoringStatus.Unique)
                {
                    approvedTarget = candidate;
                    ready = false;
                    previousDrawHead = null;
                }
                return status;
            }
            catch { Retire(); throw; }
            finally { busy = false; }
        }

        void Receive(PoseBorrow borrow)
        {
            if (attachment == null || busy) return;
            HeadPose head;
            if (borrow.TryRead(out head) != PoseStatus.Ok || head.Generation == 0 || head.Frame == 0)
            {
                ready = false;
                previousDrawHead = null;
                return;
            }
            if (head.Generation < generation || (head.Generation == generation && head.Frame <= frame)) return;
            if (generation != 0 && head.Generation != generation) ClearApproval();
            generation = head.Generation;
            frame = head.Frame;
            latest = head;
            ready = approvedTarget != null;
        }

        public bool TryGetPendingFrame(out ulong poseGeneration, out ulong poseFrame)
        {
            poseGeneration = poseFrame = 0;
            if (Thread.CurrentThread != owner || busy || !ready) return false;
            poseGeneration = generation;
            poseFrame = frame;
            return true;
        }

        public bool TryRender(GameObject[] roots, ulong poseGeneration, ulong poseFrame, RigidPose anchor,
            TrackingOrigin origin, double unitsPerMeter, bool retainGameTilt, Action draw,
            out AuthoringStatus targetStatus)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            targetStatus = AuthoringStatus.WrongThread;
            if (Thread.CurrentThread != owner) return false;
            targetStatus = approvedTarget != null ? AuthoringStatus.Unique : AuthoringStatus.Disabled;
            if (attachment == null || busy || !ready || generation != poseGeneration || frame != poseFrame)
                return false;
            ready = false;
            if (sequence == long.MaxValue) { Retire(); targetStatus = AuthoringStatus.Disabled; return false; }
            RigidPose world, head;
            if (!TryComposeHead(anchor, origin, unitsPerMeter, retainGameTilt, true, out world, out head))
            {
                previousDrawHead = null;
                return false;
            }

            busy = true;
            try
            {
                ++sequence;
                var sample = new VisualAttachmentSample(VisualSource.Hmd, sequence, world, true);
                bool drawn = attachment.TryRender(roots, sequence, sample, draw, out targetStatus);
                if (drawn) previousDrawHead = head;
                if (targetStatus == AuthoringStatus.Disabled) Retire();
                else if (targetStatus != AuthoringStatus.Unique) ClearApproval();
                return drawn;
            }
            catch { Retire(); throw; }
            finally { busy = false; }
        }

        bool TryComposeHead(RigidPose anchor, TrackingOrigin origin, double unitsPerMeter,
            bool retainGameTilt, out RigidPose world)
        {
            RigidPose head;
            // Calibration is persisted in raw source-local space. Filter lag
            // belongs only to drawing and must never enter the saved offset.
            return TryComposeHead(anchor, origin, unitsPerMeter, retainGameTilt, false, out world, out head);
        }

        bool TryComposeHead(RigidPose anchor, TrackingOrigin origin, double unitsPerMeter,
            bool retainGameTilt, bool smooth, out RigidPose world, out RigidPose head)
        {
            world = default(RigidPose);
            head = default(RigidPose);
            if (origin == null || !origin.Initialized) return false;
            try
            {
                head = new RigidPose(new Position(latest.X, latest.Y, latest.Z),
                    new Orientation(latest.Qx, latest.Qy, latest.Qz, latest.Qw));
                if (smooth) head = SmoothHead(head);
                world = TrackingMath.ComposeEye(anchor, head, NoEyeOffset, origin, unitsPerMeter, retainGameTilt);
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        void ClearApproval()
        {
            approvedTarget = null;
            calibrationPreview = null;
            ready = false;
            previousDrawHead = null;
            attachment.Detach();
        }

        void Retire()
        {
            approvedTarget = null;
            calibrationPreview = null;
            ready = false;
            previousDrawHead = null;
            smoothingRetention = 0;
            attachment = null;
            profile = null;
            latest = default(HeadPose);
        }
    }
}
