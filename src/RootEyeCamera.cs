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
            if (t.name != cameraName) return null;
            var currentParent = t.parent;
            if (currentParent == null) return null;
            var actualParentName = currentParent.name;
            return actualParentName != parentName ? actualParentName : null;
        }

        public RootEyeCamera Begin(Transform t, Vector3 target, Quaternion requested, double units)
        {
            if (!ReferenceEquals(eye, null)) throw new InvalidOperationException("Nested eye root");
            if (t.name != cameraName) return null;
            var currentParent = t.parent;
            if (currentParent == null || currentParent.name != parentName) return null;
            var unit = new Vector3(1, 1, 1);
            var world = t.position;
            var currentScale = t.localScale;
            if (!(units > 0 && units < double.PositiveInfinity &&
                  (world-target).sqrMagnitude <= .002*units*.002*units &&
                  (currentScale-unit).sqrMagnitude < 1e-10f &&
                  (currentParent.lossyScale-unit).sqrMagnitude < 1e-10f))
                throw new InvalidOperationException("Unsupported root eye scale or displacement");
            parent = currentParent;
            parentRotation = currentParent.rotation;
            requestedRotation = requested;
            sibling = t.GetSiblingIndex();
            siblings = currentParent.childCount;
            local = t.localPosition;
            rotation = t.localRotation;
            scale = currentScale;
            var orientation = t.rotation;
            eye = t;
            owned = world;
            rootRotation = orientation;
            rootScale = scale;
            try
            {
                t.SetParent(null, true);
                if (t.parent != null || !UnityValue.Same(t.position, world) ||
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
            return UnityValue.Same(t.position, owned) && UnityValue.Same(t.localRotation, rootRotation) &&
                   UnityValue.Same(t.localScale, rootScale);
        }

        public void Dispose()
        {
            Transform t = eye;
            Transform savedParent = parent;
            eye = null;
            parent = null;
            if (ReferenceEquals(t, null)) return;
            if (t == null || savedParent == null || !ReferenceEquals(t.parent, null))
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
            t.SetParent(savedParent, !ours);
            if (t.parent != savedParent) throw new InvalidOperationException("Eye parent restoration rejected");
            if (savedParent.childCount == siblings) t.SetSiblingIndex(sibling);
            if (!ours || t.parent != savedParent || !UnityValue.Same(savedParent.rotation, parentRotation) ||
                !UnityValue.Same(t.localRotation, written) || !UnityValue.Same(t.localPosition, local) || !UnityValue.Same(t.localScale, scale))
                throw new InvalidOperationException("Root eye ownership lost");
            // Unity normalizes localRotation on assignment. Replaying the
            // original world setter under the same parent reconstructs the
            // original binary32 local quaternion. Still require exact equality.
            if (!UnityValue.Same(written, rotation)) t.rotation = requestedRotation;
            if (t.parent != savedParent || savedParent.childCount != siblings || t.GetSiblingIndex() != sibling ||
                !UnityValue.Same(t.localPosition, local) || !UnityValue.Same(t.localRotation, rotation) || !UnityValue.Same(t.localScale, scale))
                throw new InvalidOperationException("Root eye restoration mismatch");
        }
    }
}
