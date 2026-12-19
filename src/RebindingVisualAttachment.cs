using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public sealed class VisualAttachmentReset
    {
        public readonly AuthoringHandle Target;
        public readonly RigidPose SessionOffset, SavedOffset;

        internal VisualAttachmentReset(AuthoringHandle target, RigidPose sessionOffset, RigidPose savedOffset)
        {
            Target = target;
            SessionOffset = sessionOffset;
            SavedOffset = savedOffset;
        }
    }

    // Owns the live approval separately from the exact saved rule and calibration.
    public sealed class RebindingVisualAttachment
    {
        readonly Thread thread;
        readonly StoredVisualAttachment stored;
        AuthoringHandle offered, attached;
        RigidPose? sessionOffset;
        VisualAttachmentReset pendingReset;
        bool busy;

        public RebindingVisualAttachment(Thread mainThread, string snapshot, string gameId, string buildSha256,
            AuthoringSelector reviewedSelector, long selectorRevision, long ruleRevision, long calibrationRevision,
            VisualSource reviewedSource, Func<string> resolveCurrent)
            : this(mainThread, snapshot, gameId, buildSha256, reviewedSelector, selectorRevision, ruleRevision,
                   calibrationRevision, reviewedSource, resolveCurrent, null)
        {
        }

        public RebindingVisualAttachment(Thread mainThread, string snapshot, string gameId, string buildSha256,
            AuthoringSelector reviewedSelector, long selectorRevision, long ruleRevision, long calibrationRevision,
            VisualSource reviewedSource, Func<string> resolveCurrent, string selectorRole)
        {
            stored = new StoredVisualAttachment(mainThread, snapshot, gameId, buildSha256, reviewedSelector,
                selectorRevision, ruleRevision, calibrationRevision, reviewedSource, resolveCurrent, selectorRole);
            thread = mainThread;
        }

        // The candidate is transient and grants no authority to render.
        public AuthoringStatus InspectTarget(GameObject[] approvedRoots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            var status = stored.ResolveTarget(approvedRoots, out candidate);
            if (!SameTarget(attached, candidate)) ClearApproval();
            offered = candidate;
            return status;
        }

        // Confirm the exact candidate shown by the most recent inspection, at most once.
        public AuthoringStatus ConfirmTarget(GameObject[] approvedRoots, AuthoringHandle approvedCandidate)
        {
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (approvedCandidate == null || !ReferenceEquals(offered, approvedCandidate))
                return AuthoringStatus.Stale;

            var retainedOffset = SameTarget(attached, approvedCandidate) ? sessionOffset : null;
            busy = true;
            ClearApproval();
            try
            {
                var status = CheckCurrentApproval(approvedRoots, approvedCandidate);
                if (status == AuthoringStatus.Unique)
                {
                    attached = approvedCandidate;
                    sessionOffset = retainedOffset;
                }
                return status;
            }
            finally { busy = false; }
        }

        public void Detach()
        {
            if (Thread.CurrentThread != thread || busy)
                throw new InvalidOperationException("Detach on the Unity thread outside the synchronous operation.");
            ClearApproval();
        }

        public AuthoringStatus InspectSavedCalibration(GameObject[] approvedRoots, AuthoringHandle approvedTarget,
            out RigidPose savedOffset)
        {
            savedOffset = default(RigidPose);
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (approvedTarget == null || !ReferenceEquals(approvedTarget, attached))
                return AuthoringStatus.Stale;
            busy = true;
            try
            {
                var status = CheckCurrentApproval(approvedRoots, approvedTarget);
                if (status == AuthoringStatus.Unique) savedOffset = stored.SavedOffset;
                else ClearApproval();
                return status;
            }
            catch { ClearApproval(); throw; }
            finally { busy = false; }
        }

        // The caller has explicitly approved a temporary, source-local pose for this live target.
        public AuthoringStatus SetSessionOffset(GameObject[] approvedRoots, AuthoringHandle approvedTarget,
            RigidPose localOffset)
        {
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (approvedTarget == null || !ReferenceEquals(approvedTarget, attached))
                return AuthoringStatus.Stale;
            var p = localOffset.Position;
            if (!(Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue &&
                  Math.Abs(p.Z) <= float.MaxValue)) throw new ArgumentException("Invalid session offset.");
            var normalized = new RigidPose(p, localOffset.Rotation);

            busy = true;
            try
            {
                var status = CheckCurrentApproval(approvedRoots, approvedTarget);
                if (status != AuthoringStatus.Unique) { ClearApproval(); return status; }
                sessionOffset = normalized;
                pendingReset = null;
                return AuthoringStatus.Complete;
            }
            catch { ClearApproval(); throw; }
            finally { busy = false; }
        }

        public AuthoringStatus PreviewReset(GameObject[] approvedRoots, out VisualAttachmentReset reset)
        {
            reset = null;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy || attached == null) return AuthoringStatus.Disabled;
            pendingReset = null;
            var status = CheckTarget(approvedRoots, attached);
            if (status != AuthoringStatus.Unique) { ClearApproval(); return status; }
            if (!sessionOffset.HasValue) return AuthoringStatus.Missing;
            reset = pendingReset = new VisualAttachmentReset(attached, sessionOffset.Value, stored.SavedOffset);
            return AuthoringStatus.Unique;
        }

        // Consume the exact reviewed preview once. A successful reset keeps live approval.
        public AuthoringStatus ConfirmReset(GameObject[] approvedRoots, VisualAttachmentReset approvedReset)
        {
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (approvedReset == null || !ReferenceEquals(approvedReset, pendingReset) ||
                !ReferenceEquals(approvedReset.Target, attached)) return AuthoringStatus.Stale;
            busy = true;
            pendingReset = null;
            try
            {
                var status = CheckCurrentApproval(approvedRoots, approvedReset.Target);
                if (status != AuthoringStatus.Unique) { ClearApproval(); return status; }
                sessionOffset = null;
                return AuthoringStatus.Complete;
            }
            catch { ClearApproval(); throw; }
            finally { busy = false; }
        }

        // False means no draw ran. Unique on refusal means the target still matches,
        // but the pose, frame, or visual-only render admission check refused the draw.
        public bool TryRender(GameObject[] approvedRoots, long frame, VisualAttachmentSample sample, Action draw,
            out AuthoringStatus targetStatus)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            targetStatus = AuthoringStatus.WrongThread;
            if (Thread.CurrentThread != thread) return false;
            targetStatus = AuthoringStatus.Disabled;
            if (busy || attached == null) return false;

            busy = true;
            try
            {
                if (stored.TryRender(approvedRoots, attached, frame, sample, sessionOffset, draw))
                {
                    targetStatus = AuthoringStatus.Unique;
                    return true;
                }
                targetStatus = CheckTarget(approvedRoots, attached);
                if (targetStatus != AuthoringStatus.Unique) ClearApproval();
                return false;
            }
            catch
            {
                ClearApproval();
                throw;
            }
            finally { busy = false; }
        }

        AuthoringStatus CheckCurrentApproval(GameObject[] approvedRoots, AuthoringHandle expected)
        {
            var status = CheckTarget(approvedRoots, expected);
            if (status != AuthoringStatus.Unique) return status;
            if (!stored.CheckReviewedSnapshot()) return AuthoringStatus.Disabled;
            return CheckTarget(approvedRoots, expected);
        }

        AuthoringStatus CheckTarget(GameObject[] approvedRoots, AuthoringHandle expected)
        {
            AuthoringHandle current;
            var status = stored.ResolveTarget(approvedRoots, out current);
            if (status == AuthoringStatus.Disabled) return status;
            if (expected.Target == null || expected.Root == null) return AuthoringStatus.Destroyed;
            if (status != AuthoringStatus.Unique) return status;
            return SameTarget(expected, current) ? AuthoringStatus.Unique : AuthoringStatus.Stale;
        }

        static bool SameTarget(AuthoringHandle left, AuthoringHandle right)
        {
            return left != null && right != null && ReferenceEquals(left.Target, right.Target) &&
                ReferenceEquals(left.Root, right.Root) && left.Scene == right.Scene;
        }

        void ClearApproval()
        {
            offered = null;
            attached = null;
            sessionOffset = null;
            pendingReset = null;
        }
    }
}
