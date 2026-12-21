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

    public sealed class VisualRestorationException : Exception
    {
        public readonly Exception Operation, Position, Rotation, ChangedFlag;

        internal VisualRestorationException(Exception operation, Exception position,
            Exception rotation, Exception changedFlag)
            : base("Visual attachment restoration failed. Stop rendering this attachment.",
                operation ?? position ?? rotation ?? changedFlag)
        {
            Operation = operation;
            Position = position;
            Rotation = rotation;
            ChangedFlag = changedFlag;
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
            return TryRenderValidated(selection, source, localOffset, browser, approvedRoots,
                approvedVisual, currentFrame, sample, draw);
        }

        internal static bool TryRenderStatic(AuthoringHandle selection, VisualSource source, RigidPose localOffset,
            AuthoringBrowser browser, GameObject[] approvedRoots, AuthoringHandle approvedVisual,
            long currentFrame, VisualAttachmentSample sample, Action draw)
        {
            if (selection == null) throw new ArgumentNullException("selection");
            if (source < VisualSource.Hmd || source > VisualSource.RightGrip)
                throw new ArgumentOutOfRangeException("source");
            if (!Fits(localOffset.Position)) throw new ArgumentException("Invalid offset.");
            var normalized = new RigidPose(localOffset.Position, localOffset.Rotation);
            return TryRenderValidated(selection, source, normalized, browser, approvedRoots,
                approvedVisual, currentFrame, sample, draw);
        }

        static bool TryRenderValidated(AuthoringHandle selection, VisualSource source, RigidPose localOffset,
            AuthoringBrowser browser, GameObject[] approvedRoots, AuthoringHandle approvedVisual,
            long currentFrame, VisualAttachmentSample sample, Action draw)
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
            }
            catch (Exception error)
            {
                Restore(target, savedPosition, savedRotation, changed, error);
                throw;
            }
            Restore(target, savedPosition, savedRotation, changed, null);
            return true;
        }

        static void Restore(Transform target, Vector3 savedPosition, Quaternion savedRotation,
            bool changed, Exception operation)
        {
            // Never resolve a replacement. Preserve the original failure and all cleanup errors.
            if (target != null)
            {
                Exception positionError = null, rotationError = null, flagError = null;
                try { target.localPosition = savedPosition; }
                catch (Exception error) { positionError = error; }
                try { target.localRotation = savedRotation; }
                catch (Exception error) { rotationError = error; }
                // Do not hide a potentially modified pose from other transform readers.
                try { target.hasChanged = changed || positionError != null || rotationError != null; }
                catch (Exception error) { flagError = error; }
                if (positionError != null || rotationError != null || flagError != null)
                    throw new VisualRestorationException(operation, positionError, rotationError, flagError);
            }
        }

        static bool SafeLeaf(GameObject leaf, GameObject root)
        {
            if (leaf.transform.childCount != 0) return false;
            bool mesh = false;
            var node = leaf;
            for (int depth = 0; depth < AuthoringBrowser.MaxDepth; ++depth)
            {
                var components = node.GetComponents<Component>();
                for (int i = 0; i < components.Length; ++i)
                {
                    var component = components[i];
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
