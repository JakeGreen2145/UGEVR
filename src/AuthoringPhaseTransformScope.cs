using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;

namespace Ugevr
{
    public sealed class AuthoringPhaseRestorationException : Exception
    {
        public readonly Exception Operation;
        public readonly ReadOnlyCollection<Exception> RestorationErrors;

        internal AuthoringPhaseRestorationException(Exception operation, List<Exception> restoration)
            : base("Gameplay phase transform restoration failed.", operation ?? restoration[0])
        {
            Operation = operation;
            RestorationErrors = Array.AsReadOnly(restoration.ToArray());
        }
    }

    // Cooperative host scope for a synchronous gameplay consumer. The host
    // owns the simulation phase, temporary target and any physics sync.
    public sealed class AuthoringPhaseTransformScope
    {
        static readonly HashSet<Transform> Borrowed = new HashSet<Transform>();
        readonly AuthoringBrowser browser;
        readonly object phaseOwner;
        readonly bool enabled;
        AuthoringHandle offered, attached;
        long lastStep = -1;
        bool busy;

        public AuthoringPhaseTransformScope(AuthoringBrowser browser, object phaseOwner, bool explicitlyEnabled = false)
        {
            if (browser == null) throw new ArgumentNullException("browser");
            if (phaseOwner == null) throw new ArgumentNullException("phaseOwner");
            this.browser = browser;
            this.phaseOwner = phaseOwner;
            enabled = explicitlyEnabled;
        }

        public AuthoringStatus PreviewTarget(GameObject[] roots, AuthoringSelector selector, out AuthoringHandle candidate)
        {
            candidate = null;
            if (!enabled || busy) return AuthoringStatus.Disabled;
            if (selector == null || selector.ComponentType != null) return AuthoringStatus.InvalidScope;
            var status = browser.Resolve(roots, selector, out candidate);
            if (status == AuthoringStatus.WrongThread) return status;
            offered = attached = null;
            if (status != AuthoringStatus.Unique) return status;
            if (IsRoot(roots, candidate))
            {
                candidate = null;
                return AuthoringStatus.InvalidScope;
            }
            offered = candidate;
            return AuthoringStatus.Unique;
        }

        public AuthoringStatus ConfirmTarget(GameObject[] roots, AuthoringHandle approval)
        {
            if (!enabled || busy) return AuthoringStatus.Disabled;
            if (approval == null || !ReferenceEquals(approval, offered)) return AuthoringStatus.Stale;
            var status = browser.Validate(roots, approval);
            if (status == AuthoringStatus.WrongThread) return status;
            offered = null;
            if (status == AuthoringStatus.Unique && IsRoot(roots, approval)) return AuthoringStatus.InvalidScope;
            if (status == AuthoringStatus.Unique) attached = approval;
            return status;
        }

        public AuthoringStatus Detach(GameObject[] roots)
        {
            if (!enabled || busy) return AuthoringStatus.Disabled;
            // Validate checks thread admission even with a null handle.
            var status = browser.Validate(roots, null);
            if (status == AuthoringStatus.WrongThread || status == AuthoringStatus.Disabled) return status;
            offered = attached = null;
            return AuthoringStatus.Complete;
        }

        public bool TryRunPhase(GameObject[] roots, object owner, AuthoringHandle approval, long step,
            Vector3 localPosition, Quaternion localRotation, Action consume)
        {
            if (consume == null) throw new ArgumentNullException("consume");
            if (!enabled || busy || !ReferenceEquals(owner, phaseOwner) || attached == null ||
                !ReferenceEquals(attached, approval) || step <= lastStep) return false;
            var status = browser.Validate(roots, approval);
            if (status != AuthoringStatus.Unique || IsRoot(roots, approval))
            {
                if (status != AuthoringStatus.WrongThread) attached = null;
                return false;
            }
            if (!(Math.Abs(localPosition.x) <= float.MaxValue && Math.Abs(localPosition.y) <= float.MaxValue &&
                  Math.Abs(localPosition.z) <= float.MaxValue)) return false;
            if (!(Math.Abs(Quaternion.Dot(localRotation, localRotation) - 1) <= .00001f)) return false;
            var target = ((GameObject)approval.Target).transform;
            lock (Borrowed) if (!Borrowed.Add(target)) return false;
            busy = true;
            lastStep = step;
            try
            {
                RunOwned(target, localPosition, localRotation, consume);
                return true;
            }
            catch { attached = null; throw; }
            finally
            {
                busy = false;
                lock (Borrowed) Borrowed.Remove(target);
            }
        }

        static void RunOwned(Transform target, Vector3 position, Quaternion rotation, Action consume)
        {
            var parent = target.parent;
            var savedPosition = target.localPosition;
            var savedRotation = target.localRotation;
            var savedScale = target.localScale;
            bool savedFlag = target.hasChanged;
            var ownedRotation = rotation;
            bool positionAttempted = false, rotationAttempted = false;
            Exception operation = null;
            try
            {
                positionAttempted = true;
                target.localPosition = position;
                if (!Same(target.localPosition, position)) throw new InvalidOperationException("Phase position rejected.");
                rotationAttempted = true;
                target.localRotation = rotation;
                var observedRotation = target.localRotation;
                if (!(Math.Abs(Quaternion.Dot(observedRotation, rotation)) >= .99999f))
                    throw new InvalidOperationException("Phase rotation rejected.");
                ownedRotation = observedRotation;
                if (!Same(target.localPosition, position) || !SameParent(target, parent))
                    throw new InvalidOperationException("Phase transform changed before consumption.");
                consume();
            }
            catch (Exception error) { operation = error; throw; }
            finally
            {
                List<Exception> failures = null;
                try
                {
                    if (!SameParent(target, parent))
                        throw new InvalidOperationException("Phase target or parent changed.");
                }
                catch (Exception error) { (failures ?? (failures = new List<Exception>())).Add(error); }
                if (failures == null)
                {
                    bool finalFlag = savedFlag;
                    try { if (!target.hasChanged) finalFlag = false; }
                    catch (Exception error) { (failures ?? (failures = new List<Exception>())).Add(error); }
                    if (positionAttempted)
                    {
                        try
                        {
                            var current = target.localPosition;
                            if (!Same(current, savedPosition))
                            {
                                if (!Same(current, position)) throw new InvalidOperationException("Phase position ownership lost.");
                                target.localPosition = savedPosition;
                                if (!Same(target.localPosition, savedPosition)) throw new InvalidOperationException("Phase position not restored.");
                            }
                        }
                        catch (Exception error) { (failures ?? (failures = new List<Exception>())).Add(error); }
                    }
                    if (rotationAttempted)
                    {
                        try
                        {
                            var current = target.localRotation;
                            if (!Same(current, savedRotation))
                            {
                                if (!Same(current, ownedRotation)) throw new InvalidOperationException("Phase rotation ownership lost.");
                                target.localRotation = savedRotation;
                                if (!(Math.Abs(Quaternion.Dot(target.localRotation, savedRotation)) >= .99999f))
                                    throw new InvalidOperationException("Phase rotation not restored.");
                            }
                        }
                        catch (Exception error) { (failures ?? (failures = new List<Exception>())).Add(error); }
                    }
                    if (failures == null)
                    {
                        try { target.hasChanged = finalFlag || !Same(target.localScale, savedScale); }
                        catch (Exception error) { (failures ?? (failures = new List<Exception>())).Add(error); }
                    }
                }
                if (failures != null)
                    throw new AuthoringPhaseRestorationException(operation, failures);
            }
        }

        static bool Same(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }
        static bool Same(Quaternion a, Quaternion b) { return a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w; }
        static bool SameParent(Transform target, Transform parent)
        {
            return target != null && (ReferenceEquals(parent, null) || parent != null) &&
                ReferenceEquals(target.parent, parent);
        }
        static bool IsRoot(GameObject[] roots, AuthoringHandle handle)
        {
            return Array.Exists(roots, root => ReferenceEquals(root, handle.Target));
        }
    }
}
