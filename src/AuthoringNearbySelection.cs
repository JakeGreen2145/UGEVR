using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
#if UGEVR_NO_PHYSICS
using Collider = UnityEngine.Component;
#endif

namespace Ugevr
{
    public sealed class AuthoringColliderPreview
    {
        public readonly AuthoringSelector Selector;
        internal readonly AuthoringHandle Handle;
        internal readonly Collider Collider;
        internal readonly GameObject[] Roots;
        internal readonly GameObject ProtectedRoot;
        internal readonly Vector3 Center;
        internal readonly float Radius;
        internal readonly string RequiredComponent;

        internal AuthoringColliderPreview(AuthoringHandle handle, Collider collider, GameObject[] roots,
            GameObject protectedRoot, Vector3 center, float radius, string requiredComponent)
        {
            Selector = handle.Selector;
            Handle = handle;
            Collider = collider;
            Roots = (GameObject[])roots.Clone();
            ProtectedRoot = protectedRoot;
            Center = center;
            Radius = radius;
            RequiredComponent = requiredComponent;
        }
    }

    public sealed partial class AuthoringBrowser
    {
        AuthoringColliderPreview pendingColliderPreview;

        // Select by world-space pivot. The caller supplies an explicit protected
        // player subtree and may require a literal component type on the object.
        public AuthoringStatus ResolveNearby(GameObject[] approvedRoots, GameObject protectedRoot,
            Vector3 center, float radius, string requiredComponentType, out AuthoringHandle candidate)
        {
            Collider unused;
            return ResolveNearbyCore(approvedRoots, protectedRoot, center, radius, requiredComponentType,
                false, out candidate, out unused);
        }

        // Collider selection previews a sphere overlap, not the object's pivot.
        public AuthoringStatus PreviewNearbyCollider(GameObject[] approvedRoots, GameObject protectedRoot,
            Vector3 center, float radius, string requiredComponentType, out AuthoringColliderPreview preview)
        {
            preview = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            pendingColliderPreview = null;
            AuthoringHandle candidate;
            Collider collider;
            var status = ResolveNearbyCore(approvedRoots, protectedRoot, center, radius, requiredComponentType,
                true, out candidate, out collider);
            if (status == AuthoringStatus.Unique)
                preview = pendingColliderPreview = new AuthoringColliderPreview(candidate, collider, approvedRoots, protectedRoot,
                    center, radius, requiredComponentType);
            return status;
        }

        public AuthoringStatus ConfirmNearbyCollider(GameObject[] approvedRoots, AuthoringColliderPreview preview,
            out AuthoringHandle candidate)
        {
            candidate = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            if (preview == null || !ReferenceEquals(preview, pendingColliderPreview)) return AuthoringStatus.Stale;
            pendingColliderPreview = null;
            if (approvedRoots == null || approvedRoots.Length != preview.Roots.Length) return AuthoringStatus.Stale;
            for (int i = 0; i < approvedRoots.Length; i++)
                if (!ReferenceEquals(approvedRoots[i], preview.Roots[i])) return AuthoringStatus.Stale;
            var status = Validate(approvedRoots, preview.Handle);
            if (status != AuthoringStatus.Unique) return status;
            AuthoringHandle current;
            Collider collider;
            status = ResolveNearbyCore(approvedRoots, preview.ProtectedRoot, preview.Center, preview.Radius,
                preview.RequiredComponent, true, out current, out collider);
            if (status != AuthoringStatus.Unique) return status;
            if (!ReferenceEquals(current.Target, preview.Handle.Target) ||
                !ReferenceEquals(current.Root, preview.Handle.Root) || current.Scene != preview.Handle.Scene ||
                !ReferenceEquals(collider, preview.Collider)) return AuthoringStatus.Stale;
            candidate = preview.Handle;
            return AuthoringStatus.Unique;
        }

        public AuthoringStatus CancelNearbyCollider(AuthoringColliderPreview preview)
        {
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            if (preview == null || !ReferenceEquals(preview, pendingColliderPreview)) return AuthoringStatus.Stale;
            pendingColliderPreview = null;
            return AuthoringStatus.Complete;
        }

        AuthoringStatus ResolveNearbyCore(GameObject[] approvedRoots, GameObject protectedRoot,
            Vector3 center, float radius, string requiredComponentType, bool colliderOverlap,
            out AuthoringHandle candidate, out Collider selectedCollider)
        {
            candidate = null;
            selectedCollider = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
#if UGEVR_NO_PHYSICS
            // A stripped player still supports pivot queries. Never approximate a surface with its pivot.
            if (colliderOverlap) return AuthoringStatus.Unavailable;
#endif
            if (!Finite(center.x) || !Finite(center.y) || !Finite(center.z) || !Finite(radius) ||
                radius <= 0 || (requiredComponentType != null &&
                    (requiredComponentType.Length == 0 || requiredComponentType.Length > MaxText)))
                return AuthoringStatus.InvalidScope;

            var objects = new List<AuthoringHandle>();
            var status = new Scan(this, null, objects).Run(approvedRoots);
            if (status != AuthoringStatus.Complete) return status;
            try
            {
                if (protectedRoot == null ||
                    !Array.Exists(approvedRoots, root => ReferenceEquals(root, protectedRoot)))
                    return AuthoringStatus.InvalidScope;
                // Overlapping approved roots must not expose the protected tree
                // through a second path, or expose an ancestor as a movable target.
                foreach (var entry in objects)
                {
                    bool underProtection = ReferenceEquals(entry.Root, protectedRoot);
                    var node = (GameObject)entry.Target;
                    if ((!underProtection && ReferenceEquals(node, protectedRoot)) ||
                        (underProtection && !ReferenceEquals(node, protectedRoot) &&
                         Array.Exists(approvedRoots, root => ReferenceEquals(root, node))))
                        return AuthoringStatus.InvalidScope;
                }

                AuthoringHandle match = null;
                Collider matchedCollider = null;
                int componentsRead = 0;
                foreach (var entry in objects)
                {
                    if (ReferenceEquals(entry.Root, protectedRoot)) continue;
                    var node = (GameObject)entry.Target;
                    if (!node.activeInHierarchy) continue;
                    if (!colliderOverlap && !InSphere(node.transform.position, center, radius)) continue;
                    Collider overlap = null;
                    if (colliderOverlap || requiredComponentType != null)
                    {
                        var components = node.GetComponents<Component>();
                        if (components.Length > MaxComponents - componentsRead) return AuthoringStatus.LimitExceeded;
                        componentsRead += components.Length;
                        if (requiredComponentType != null && !Array.Exists(components, component => component != null &&
                            StringComparer.Ordinal.Equals(component.GetType().AssemblyQualifiedName, requiredComponentType)))
                            continue;
                        if (colliderOverlap)
                        {
                            overlap = FindOverlap(components, node, center, radius);
                            if (overlap == null) continue;
                        }
                    }
                    if (match != null) return AuthoringStatus.Ambiguous;
                    match = entry;
                    matchedCollider = overlap;
                }
                if (match == null) return AuthoringStatus.Missing;
                foreach (var entry in objects)
                    if (!ReferenceEquals(entry, match) && match.Selector.Matches(entry.Selector))
                        return AuthoringStatus.Ambiguous;
                candidate = match;
                selectedCollider = matchedCollider;
                return AuthoringStatus.Unique;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }

        static Collider FindOverlap(Component[] components, GameObject node, Vector3 center, float radius)
        {
#if !UGEVR_NO_PHYSICS
            foreach (var component in components)
            {
                var collider = component as Collider;
                if (!(collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider) ||
                    collider == null || !collider.enabled || collider.isTrigger ||
                    !ReferenceEquals(node, collider.gameObject)) continue;
                if (InSphere(collider.ClosestPoint(center), center, radius)) return collider;
            }
#endif
            return null;
        }

        static bool InSphere(Vector3 point, Vector3 center, float radius)
        {
            if (!Finite(point.x) || !Finite(point.y) || !Finite(point.z))
                throw new InvalidOperationException("Nonfinite Unity position.");
            double x = (double)point.x - center.x, y = (double)point.y - center.y, z = (double)point.z - center.z;
            return x*x + y*y + z*z <= (double)radius * radius;
        }

        static bool Finite(float value)
        {
            return !Single.IsNaN(value) && !Single.IsInfinity(value);
        }
    }
}
