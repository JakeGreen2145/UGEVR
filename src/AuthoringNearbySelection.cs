using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public sealed partial class AuthoringBrowser
    {
        // Select by world-space pivot. The caller supplies an explicit protected
        // player subtree and may require a literal component type on the object.
        public AuthoringStatus ResolveNearby(GameObject[] approvedRoots, GameObject protectedRoot,
            Vector3 center, float radius, string requiredComponentType, out AuthoringHandle candidate)
        {
            candidate = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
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
                int componentsRead = 0;
                foreach (var entry in objects)
                {
                    if (ReferenceEquals(entry.Root, protectedRoot)) continue;
                    var node = (GameObject)entry.Target;
                    if (!node.activeInHierarchy) continue;
                    var point = node.transform.position;
                    if (!Finite(point.x) || !Finite(point.y) || !Finite(point.z)) return AuthoringStatus.Unavailable;
                    double x = (double)point.x - center.x, y = (double)point.y - center.y,
                           z = (double)point.z - center.z;
                    if (x*x + y*y + z*z > (double)radius * radius) continue;
                    if (requiredComponentType != null)
                    {
                        var components = node.GetComponents<Component>();
                        if (components.Length > MaxComponents - componentsRead) return AuthoringStatus.LimitExceeded;
                        componentsRead += components.Length;
                        if (!Array.Exists(components, component => component != null &&
                            StringComparer.Ordinal.Equals(component.GetType().AssemblyQualifiedName, requiredComponentType)))
                            continue;
                    }
                    if (match != null) return AuthoringStatus.Ambiguous;
                    match = entry;
                }
                if (match == null) return AuthoringStatus.Missing;
                foreach (var entry in objects)
                    if (!ReferenceEquals(entry, match) && match.Selector.Matches(entry.Selector))
                        return AuthoringStatus.Ambiguous;
                candidate = match;
                return AuthoringStatus.Unique;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }

        static bool Finite(float value) => !Single.IsNaN(value) && !Single.IsInfinity(value);
    }
}
