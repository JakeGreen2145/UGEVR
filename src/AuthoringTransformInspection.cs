using System;
using UnityEngine;

namespace Ugevr
{
    public sealed class AuthoringTransformInfo
    {
        public readonly AuthoringSelector Selector;
        public readonly Vector3 LocalPosition, WorldPosition;
        public readonly Quaternion LocalRotation, WorldRotation;

        internal AuthoringTransformInfo(AuthoringSelector selector, Transform transform)
        {
            Selector = selector;
            LocalPosition = transform.localPosition;
            LocalRotation = transform.localRotation;
            WorldPosition = transform.position;
            WorldRotation = transform.rotation;
        }
    }

    public sealed partial class AuthoringBrowser
    {
        // A socket is an explicitly selected built-in Transform, including bones.
        // Copy the pose into a snapshot without exposing a writable component.
        public AuthoringStatus InspectTransform(GameObject[] approvedRoots, AuthoringHandle selected,
            out AuthoringTransformInfo info)
        {
            info = null;
            var status = Validate(approvedRoots, selected);
            if (status != AuthoringStatus.Unique) return status;
            try
            {
                var owner = selected.Target as GameObject;
                var transform = selected.Target as Transform;
                if (ReferenceEquals(owner, null))
                {
                    if (ReferenceEquals(transform, null)) return AuthoringStatus.UnsupportedComponent;
                    status = ValidateComponentOwner(approvedRoots, selected, transform, out owner);
                    if (status != AuthoringStatus.Unique) return status;
                    if (!ReferenceEquals(owner.transform, transform)) return AuthoringStatus.Stale;
                }
                else transform = owner.transform;
                if (transform == null) return AuthoringStatus.Destroyed;
                info = new AuthoringTransformInfo(selected.Selector, transform);
                return AuthoringStatus.Complete;
            }
            catch (MissingReferenceException) { return AuthoringStatus.Destroyed; }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }
    }
}
