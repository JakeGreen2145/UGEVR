using System;

namespace Ugevr
{
    internal enum InWorldAnchor { World, LeftHand, RightHand, Head }
    internal enum InWorldTool { Translate, Rotate, Scale }

    internal sealed class InWorldGizmo
    {
        RigidPose gripStart;
        StoredVisualAttachment.EditorOffset beforeGrab;
        internal bool Grabbing { get; private set; }
        internal StoredVisualAttachment.EditorOffset Preview { get; private set; }

        internal void Begin(StoredVisualAttachment.EditorOffset initial, RigidPose anchor, RigidPose grip)
        {
            if (Grabbing) return;
            gripStart = Relative(anchor, grip);
            Preview = beforeGrab = initial;
            Grabbing = true;
        }

        internal void Update(InWorldTool tool, RigidPose anchor, RigidPose grip, double unitsPerMeter)
        {
            if (!Grabbing) return;
            var current = Relative(anchor, grip);
            var delta = current.Position - gripStart.Position;
            var pose = beforeGrab.Pose;
            var scale = beforeGrab.Scale;
            switch (tool)
            {
                case InWorldTool.Translate:
                    pose.Position = pose.Position + delta;
                    break;
                case InWorldTool.Rotate:
                    pose.Rotation = current.Rotation * gripStart.Rotation.Inverse() * pose.Rotation;
                    break;
                case InWorldTool.Scale:
                    var local = gripStart.Rotation.Inverse().Rotate(delta);
                    scale = Math.Max(.1, Math.Min(10, scale * Math.Exp(local.Z / unitsPerMeter)));
                    break;
            }
            Preview = new StoredVisualAttachment.EditorOffset(beforeGrab.Anchor, pose, scale);
        }

        internal void Commit(StoredVisualAttachment.EditorMount stored, AuthoringHandle target)
        {
            if (!Grabbing) return;
            stored.Commit(target, Preview);
            Grabbing = false;
        }

        internal void Cancel()
        {
            if (!Grabbing) return;
            Preview = beforeGrab;
            Grabbing = false;
        }

        internal static RigidPose Relative(RigidPose anchor, RigidPose pose)
        {
            var inverse = anchor.Rotation.Inverse();
            return new RigidPose(inverse.Rotate(pose.Position - anchor.Position), inverse * pose.Rotation);
        }
    }
}
