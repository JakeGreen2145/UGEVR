using System;
using UnityEngine;

namespace Ugevr
{
    public sealed class AuthoringCameraInfo
    {
        public readonly AuthoringSelector Selector;
        public readonly bool ActiveInHierarchy;
        public readonly bool Enabled;
        public readonly bool Orthographic;
        public readonly float Depth;
        public readonly int CullingMask;
        internal readonly object InspectionIdentity;

        internal AuthoringCameraInfo(AuthoringHandle handle, GameObject owner, Camera camera)
        {
            Selector = handle.Selector;
            InspectionIdentity = handle.InspectionIdentity;
            ActiveInHierarchy = owner.activeInHierarchy;
            Enabled = camera.enabled;
            Orthographic = camera.orthographic;
            Depth = camera.depth;
            CullingMask = camera.cullingMask;
        }
    }

    public sealed partial class AuthoringBrowser
    {
        // This is an observation of the selected camera, never a selection or edit approval.
        public AuthoringStatus InspectCamera(GameObject[] approvedRoots, AuthoringHandle selected,
                                             out AuthoringCameraInfo info)
        {
            info = null;
            var status = Validate(approvedRoots, selected);
            if (status != AuthoringStatus.Unique) return status;
            var camera = selected.Target as Camera;
            if (ReferenceEquals(camera, null)) return AuthoringStatus.UnsupportedComponent;

            GameObject owner;
            status = ValidateComponentOwner(approvedRoots, selected, camera, out owner);
            if (status != AuthoringStatus.Unique) return status;
            try
            {
                info = new AuthoringCameraInfo(selected, owner, camera);
                return AuthoringStatus.Complete;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }
    }
}
