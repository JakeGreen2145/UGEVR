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

        internal AuthoringCameraInfo(AuthoringSelector selector, GameObject owner, Camera camera)
        {
            Selector = selector;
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

            var selector = selected.Selector;
            AuthoringHandle owner;
            status = Resolve(approvedRoots, new AuthoringSelector(selector.SceneName, selector.Path), out owner);
            if (status != AuthoringStatus.Unique) return status;
            try
            {
                if (camera == null) return AuthoringStatus.Destroyed;
                if (!ReferenceEquals(camera.gameObject, owner.Target)) return AuthoringStatus.Stale;
                info = new AuthoringCameraInfo(selector, (GameObject)owner.Target, camera);
                return AuthoringStatus.Complete;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }
    }
}
