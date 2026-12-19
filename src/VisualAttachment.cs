using System;
using UnityEngine;

namespace Ugevr
{
    public enum VisualSource { None, Hmd, LeftAim, LeftGrip, RightAim, RightGrip }

    // Supplied by the tracking owner after conversion to Unity world space.
    public sealed class VisualAttachmentSample
    {
        public readonly VisualSource Source;
        public readonly long Frame;
        public readonly RigidPose WorldPose;
        public readonly bool Trusted;

        public VisualAttachmentSample(VisualSource source, long frame, RigidPose worldPose, bool trusted)
        {
            Source = source;
            Frame = frame;
            WorldPose = worldPose;
            Trusted = trusted;
        }
    }

    public sealed class VisualAttachment
    {
        readonly AuthoringHandle selection;
        readonly VisualSource source;
        readonly RigidPose localOffset;

        public VisualAttachment(AuthoringHandle selection, VisualSource source, RigidPose localOffset)
        {
            if (selection == null) throw new ArgumentNullException("selection");
            if (source < VisualSource.Hmd || source > VisualSource.RightGrip)
                throw new ArgumentOutOfRangeException("source");
            if (!Fits(localOffset.Position)) throw new ArgumentException("Invalid offset.");
            this.selection = selection;
            this.source = source;
            this.localOffset = new RigidPose(localOffset.Position, localOffset.Rotation);
        }

        static bool Fits(Position p)
        {
            return Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue &&
                   Math.Abs(p.Z) <= float.MaxValue;
        }

        // False means no draw was attempted. Exceptions after admission propagate.
        public bool TryRender(AuthoringBrowser browser, GameObject[] approvedRoots,
            AuthoringHandle approvedVisual, long currentFrame, VisualAttachmentSample sample, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            if (browser == null || !ReferenceEquals(approvedVisual, selection) ||
                currentFrame < 0 || sample == null || !sample.Trusted ||
                sample.Frame != currentFrame || sample.Source != source ||
                !Fits(sample.WorldPose.Position)) return false;

            Position position;
            Orientation rotation;
            try
            {
                var pose = sample.WorldPose;
                position = pose.Position + pose.Rotation.Rotate(localOffset.Position);
                rotation = pose.Rotation * localOffset.Rotation;
            }
            catch (ArgumentException) { return false; }
            if (!Fits(position) || browser.Validate(approvedRoots, selection) != AuthoringStatus.Unique)
                return false;

            Transform target;
            Vector3 savedPosition;
            Quaternion savedRotation;
            bool changed;
            try
            {
                var obj = selection.Target as GameObject;
                if (obj == null || !SafeLeaf(obj, selection.Root)) return false;
                target = obj.transform;
                savedPosition = target.localPosition;
                savedRotation = target.localRotation;
                changed = target.hasChanged;
            }
            catch (Exception) { return false; }

            try
            {
                target.position = new Vector3((float)position.X, (float)position.Y, (float)position.Z);
                target.rotation = new Quaternion((float)rotation.X, (float)rotation.Y,
                                                 (float)rotation.Z, (float)rotation.W);
                draw();
                return true;
            }
            finally
            {
                // Never resolve a replacement for cleanup. Attempt both fields on partial failure.
                if (target != null)
                {
                    try { target.localPosition = savedPosition; }
                    finally { target.localRotation = savedRotation; }
                    target.hasChanged = changed;
                }
            }
        }

        static bool SafeLeaf(GameObject leaf, GameObject root)
        {
            if (leaf.transform.childCount != 0) return false;
            bool mesh = false;
            var node = leaf;
            for (int depth = 0; depth < AuthoringBrowser.MaxDepth; ++depth)
            {
                foreach (var component in node.GetComponents<Component>())
                {
                    if (component == null) return false;
                    var type = component.GetType();
                    if (type == typeof(Transform)) continue;
                    if (!ReferenceEquals(node, leaf)) return false;
                    if (type == typeof(MeshRenderer)) mesh = true;
                    else if (type != typeof(MeshFilter)) return false;
                }
                var parent = node.transform.parent;
                if (ReferenceEquals(node, root)) return mesh && ReferenceEquals(parent, null);
                if (parent == null) return false;
                node = parent.gameObject;
            }
            return false;
        }
    }
}
