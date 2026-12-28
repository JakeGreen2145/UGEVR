using System;
using System.Collections.ObjectModel;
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
        object pendingDetach;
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

        // The host supplies an explicit set of live owners. No discovery, storage
        // reads or callbacks run during preview or confirmation.
        public sealed class DetachPreview
        {
            public const int MaxTargets = 32;
            public ReadOnlyCollection<AuthoringHandle> Targets { get { return targets; } }
            readonly ReadOnlyCollection<AuthoringHandle> targets;
            readonly RebindingVisualAttachment[] owners;
            readonly Thread thread;
            internal readonly object Identity = new object();
            bool consumed;

            internal DetachPreview(Thread thread, RebindingVisualAttachment[] owners, AuthoringHandle[] targets)
            {
                this.thread = thread;
                this.owners = owners;
                this.targets = Array.AsReadOnly(targets);
            }

            public AuthoringStatus Confirm()
            {
                var status = Consume();
                if (status != AuthoringStatus.Complete) return status;
                foreach (var owner in owners) owner.ClearApproval();
                return AuthoringStatus.Complete;
            }

            public AuthoringStatus Cancel()
            {
                return Consume();
            }

            AuthoringStatus Consume()
            {
                if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
                if (consumed) return AuthoringStatus.Stale;
                consumed = true;
                var status = AuthoringStatus.Complete;
                for (int i = 0; i < owners.Length; i++)
                {
                    var owner = owners[i];
                    bool current = ReferenceEquals(owner.pendingDetach, Identity);
                    if (status == AuthoringStatus.Complete)
                    {
                        if (!current || !ReferenceEquals(owner.attached, Targets[i])) status = AuthoringStatus.Stale;
                        else if (owner.busy) status = AuthoringStatus.Disabled;
                    }
                    if (current) owner.pendingDetach = null;
                }
                return status;
            }
        }

        public static AuthoringStatus PreviewDetach(RebindingVisualAttachment[] owners, out DetachPreview preview)
        {
            preview = null;
            if (owners == null || owners.Length == 0) return AuthoringStatus.InvalidScope;
            if (owners.Length > DetachPreview.MaxTargets) return AuthoringStatus.LimitExceeded;
            var thread = Thread.CurrentThread;
            var scope = (RebindingVisualAttachment[])owners.Clone();
            var targets = new AuthoringHandle[scope.Length];
            for (int i = 0; i < scope.Length; i++)
            {
                var owner = scope[i];
                if (owner == null) return AuthoringStatus.InvalidScope;
                if (owner.thread != thread) return AuthoringStatus.WrongThread;
                if (owner.busy || owner.attached == null) return AuthoringStatus.Disabled;
                var target = owner.attached;
                for (int j = 0; j < i; j++)
                    if (ReferenceEquals(target.Target, targets[j].Target)) return AuthoringStatus.Ambiguous;
                targets[i] = target;
            }
            preview = new DetachPreview(thread, scope, targets);
            foreach (var owner in scope) owner.pendingDetach = preview.Identity;
            return AuthoringStatus.Complete;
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

        internal AuthoringStatus PrepareReload(Func<GameObject[]> roots, RebindingVisualAttachment previous)
        {
            AuthoringHandle candidate;
            var status = InspectTarget(roots(), out candidate);
            if (status != AuthoringStatus.Unique) return status;
            busy = true;
            try
            {
                // The storage callback can synchronously replace the approved scene scope.
                if (!stored.CheckReviewedSnapshot()) return AuthoringStatus.Disabled;
                status = CheckTarget(roots(), candidate);
                if (status == AuthoringStatus.Unique && previous != null && previous.attached != null)
                {
                    // A scene or respawn may reuse both the path and Unity instance ID.
                    // Never transfer approval or report a successful rebind to that object.
                    if (!SameTarget(previous.attached, candidate)) return AuthoringStatus.Stale;
                    attached = candidate;
                }
                return status;
            }
            finally { busy = false; }
        }

        internal AuthoringStatus SaveSessionOffset(GameObject[] roots, Func<VisualAttachmentReset, AuthoringStatus> save)
        {
            if (Thread.CurrentThread != thread) return AuthoringStatus.WrongThread;
            if (busy || attached == null) return AuthoringStatus.Disabled;
            if (!sessionOffset.HasValue) return AuthoringStatus.Missing;
            busy = true;
            try
            {
                var status = CheckCurrentApproval(roots, attached);
                if (status != AuthoringStatus.Unique) { ClearApproval(); return status; }
                return save(new VisualAttachmentReset(attached, sessionOffset.Value, stored.SavedOffset));
            }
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
            pendingDetach = null;
        }
    }
}
