using System;
using UnityEngine;

namespace Ugevr
{
    // Opt-in only. The outer guarded camera scope owns the parented eye pose.
    // Return that exact pose before it checks ownership and restores the desktop.
    internal sealed class RootEyeCamera : IDisposable
    {
        readonly string cameraName, parentName;
        Transform eye, parent;
        Vector3 local, scale, owned, rootScale;
        Quaternion rotation, rootRotation, requestedRotation, parentRotation;
        int sibling, siblings;

        public RootEyeCamera(string selector)
        {
            string[] parts = selector.Split('/');
            if (parts.Length != 2 || parts[0].Trim().Length == 0 || parts[1].Trim().Length == 0)
                throw new ArgumentException("RootEyeCamera requires camera/parent names");
            cameraName = parts[0];
            parentName = parts[1];
        }

        internal string UnmatchedParent(Transform t)
        {
            return t.name == cameraName && t.parent != null && t.parent.name != parentName
                ? t.parent.name : null;
        }

        public RootEyeCamera Begin(Transform t, Vector3 target, Quaternion requested, double units)
        {
            if (!ReferenceEquals(eye, null)) throw new InvalidOperationException("Nested eye root");
            if (t.name != cameraName || t.parent == null || t.parent.name != parentName) return null;
            var unit = new Vector3(1, 1, 1);
            var world = t.position;
            if (!(units > 0 && units < double.PositiveInfinity &&
                  (world-target).sqrMagnitude <= .002*units*.002*units &&
                  (t.localScale-unit).sqrMagnitude < 1e-10f &&
                  (t.parent.lossyScale-unit).sqrMagnitude < 1e-10f))
                throw new InvalidOperationException("Unsupported root eye scale or displacement");
            parent = t.parent;
            parentRotation = parent.rotation;
            requestedRotation = requested;
            sibling = t.GetSiblingIndex();
            siblings = parent.childCount;
            local = t.localPosition;
            rotation = t.localRotation;
            scale = t.localScale;
            var orientation = t.rotation;
            eye = t;
            owned = world;
            rootRotation = orientation;
            rootScale = scale;
            try
            {
                t.SetParent(null, true);
                if (t.parent != null || !t.position.Equals(world) ||
                    !(Math.Abs(Quaternion.Dot(t.rotation, orientation)) > .999999f) ||
                    !((t.localScale-unit).sqrMagnitude < 1e-10f))
                    throw new InvalidOperationException("Eye changed on detach");
                rootRotation = t.localRotation;
                rootScale = t.localScale;
                t.position = target;
                owned = target;
                if (!OwnsRoot(t)) throw new InvalidOperationException("Root eye position rejected");
                return this;
            }
            catch { Dispose(); throw; }
        }

        bool OwnsRoot(Transform t)
        {
            return t.position.Equals(owned) && t.localRotation.Equals(rootRotation) &&
                   t.localScale.Equals(rootScale);
        }

        public void Dispose()
        {
            Transform t = eye;
            eye = null;
            if (ReferenceEquals(t, null)) return;
            if (t == null || parent == null || !ReferenceEquals(t.parent, null))
                throw new InvalidOperationException("Root eye hierarchy changed");
            bool ours = OwnsRoot(t);
            // Preserve a foreign world pose if a render callback moved the eye.
            // Place the saved local values before attaching. Hierarchy callbacks
            // must never see a world-space eye interpreted as a local offset.
            if (ours)
            {
                t.localPosition = local;
                t.localRotation = rotation;
                t.localScale = scale;
            }
            Quaternion written = t.localRotation;
            t.SetParent(parent, !ours);
            if (t.parent != parent) throw new InvalidOperationException("Eye parent restoration rejected");
            if (parent.childCount == siblings) t.SetSiblingIndex(sibling);
            if (!ours || t.parent != parent || !parent.rotation.Equals(parentRotation) ||
                !t.localRotation.Equals(written) || !t.localPosition.Equals(local) || !t.localScale.Equals(scale))
                throw new InvalidOperationException("Root eye ownership lost");
            // Unity normalizes localRotation on assignment. Replaying the
            // original world setter under the same parent reconstructs the
            // original binary32 local quaternion. Still require exact equality.
            if (!written.Equals(rotation)) t.rotation = requestedRotation;
            if (t.parent != parent || parent.childCount != siblings || t.GetSiblingIndex() != sibling ||
                !t.localPosition.Equals(local) || !t.localRotation.Equals(rotation) || !t.localScale.Equals(scale))
                throw new InvalidOperationException("Root eye restoration mismatch");
        }
    }
}
