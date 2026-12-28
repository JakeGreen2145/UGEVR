using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class PortalModeHost
    {
        readonly double distance;
        readonly bool recenterOnCommand;
        readonly CameraState cameraState = new CameraState();
        bool anchored;
        ulong recenterRevision;
        RigidPose viewer;

        internal readonly double Width, Height;
        internal RigidPose Window { get; private set; }

        internal PortalModeHost(double width, double height, double distance, bool recenterOnCommand)
        {
            Width = width;
            Height = height;
            this.distance = distance;
            this.recenterOnCommand = recenterOnCommand;
        }

        internal void Reset() { anchored = false; }

        internal void Track(RigidPose head, ulong revision)
        {
            if (anchored && (!recenterOnCommand || revision == recenterRevision)) return;
            var yaw = TrackingMath.Upright(head.Rotation);
            viewer = new RigidPose(head.Position, yaw);
            Window = new RigidPose(head.Position + yaw.Rotate(new Position(0, 0, distance)), yaw);
            recenterRevision = revision;
            anchored = true;
        }

        internal bool TryEye(RigidPose head, RigidPose eyeToHead, double near, double far, out PortalModeProjection.Eye eye)
        {
            var position = head.Position + head.Rotation.Rotate(eyeToHead.Position);
            return PortalModeProjection.TryCreate(Window, Width, Height, position, near, far, out eye);
        }

        internal void RenderEye(Camera camera, RenderTexture target, PortalModeProjection.Eye eye, double unitsPerMeter,
            CameraCurrentScope current)
        {
            var transform = camera.transform;
            // The desktop camera is the virtual counterpart of the nominal viewer.
            // Head motion changes the view through the window without steering the game camera.
            var local = viewer.Rotation.Inverse().Rotate(eye.Pose.Position - viewer.Position) * unitsPerMeter;
            var gameRotation = transform.rotation;
            var delta = new Orientation(gameRotation.x, gameRotation.y, gameRotation.z, gameRotation.w).Rotate(local);
            var active = RenderTexture.active;
            try
            {
                using (var restore = cameraState.Begin(camera, null, CameraTransformRestoration.LocalWithWorldFallback, null, true))
                {
                    transform.position += new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z);
                    restore.RecordOwnedEyePose();
                    camera.ResetWorldToCameraMatrix();
                    camera.targetTexture = target;
                    camera.rect = new Rect(0, 0, 1, 1);
                    camera.projectionMatrix = eye.Projection;
                    camera.useOcclusionCulling = false;
                    restore.PrepareEyeCulling(false);
                    current.MarkRender(camera);
                    camera.Render();
                }
            }
            finally { RenderTexture.active = active; }
        }
    }
}
