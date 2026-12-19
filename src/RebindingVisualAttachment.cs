using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // Owns the live approval separately from the exact saved rule and calibration.
    public sealed class RebindingVisualAttachment
    {
        readonly Thread thread;
        readonly StoredVisualAttachment stored;
        AuthoringHandle offered, attached;
        bool busy;

        public RebindingVisualAttachment(Thread mainThread, string snapshot, string gameId, string buildSha256,
            AuthoringSelector reviewedSelector, long selectorRevision, long ruleRevision, long calibrationRevision,
            VisualSource reviewedSource, Func<string> resolveCurrent)
        {
            stored = new StoredVisualAttachment(mainThread, snapshot, gameId, buildSha256, reviewedSelector,
                selectorRevision, ruleRevision, calibrationRevision, reviewedSource, resolveCurrent);
            thread = mainThread;
        }

        // The candidate is transient and grants no authority to render.
        public AuthoringStatus InspectTarget(GameObject[] approvedRoots, out AuthoringHandle candidate)
        {
            candidate = null;
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            var status = stored.ResolveTarget(approvedRoots, out candidate);
            offered = candidate;
            if (!SameTarget(attached, candidate)) attached = null;
            return status;
        }

        // Confirm the exact candidate shown by the most recent inspection, at most once.
        public AuthoringStatus ConfirmTarget(GameObject[] approvedRoots, AuthoringHandle approvedCandidate)
        {
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy) return AuthoringStatus.Disabled;
            if (approvedCandidate == null || !ReferenceEquals(offered, approvedCandidate))
                return AuthoringStatus.Stale;

            busy = true;
            offered = null;
            attached = null;
            try
            {
                var status = CheckTarget(approvedRoots, approvedCandidate);
                if (status != AuthoringStatus.Unique) return status;
                if (!stored.CheckReviewedSnapshot()) return AuthoringStatus.Disabled;
                status = CheckTarget(approvedRoots, approvedCandidate);
                if (status == AuthoringStatus.Unique) attached = approvedCandidate;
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
                if (stored.TryRender(approvedRoots, attached, frame, sample, draw))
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
        }
    }
}
