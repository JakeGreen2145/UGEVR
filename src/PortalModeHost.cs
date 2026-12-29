using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class PortalModeHost
    {
        internal readonly double Distance;
        readonly bool recenterOnCommand;
        internal readonly PortalUiCamera Ui = new PortalUiCamera();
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
            Distance = distance;
            this.recenterOnCommand = recenterOnCommand;
        }

        internal readonly PortalOpenVrTracking Tracking = new PortalOpenVrTracking();

        internal void Reset() { anchored = false; Tracking.Reset(); }

        internal void ChangeStandingSpace(RigidPose previous, RigidPose current)
        {
            if (!anchored) return;
            // Preserve both physical points in raw tracking space. A change to
            // SteamVR's standing origin is independent of the user's head motion.
            var rotation = current.Rotation * previous.Rotation.Inverse();
            RigidPose Convert(RigidPose pose) => new RigidPose(
                current.Position + rotation.Rotate(pose.Position - previous.Position), rotation * pose.Rotation);
            viewer = Convert(viewer);
            Window = Convert(Window);
        }

        internal void Recenter() { if (recenterOnCommand) Reset(); }

        internal void Track(RigidPose head, ulong revision)
        {
            if (anchored && (!recenterOnCommand || revision == recenterRevision)) return;
            var yaw = TrackingMath.Upright(head.Rotation);
            viewer = new RigidPose(head.Position, yaw);
            Window = new RigidPose(head.Position + yaw.Rotate(new Position(0, 0, Distance)), yaw);
            recenterRevision = revision;
            anchored = true;
        }

        internal bool TryEye(RigidPose head, RigidPose eyeToHead, double near, double far, out PortalModeProjection.Eye eye)
        {
            var position = head.Position + head.Rotation.Rotate(eyeToHead.Position);
            return PortalModeProjection.TryCreate(Window, Width, Height, position, near, far, out eye);
        }

        // The authored FOV defines a virtual opening in game space. Scale
        // only travel towards it so crossing still occurs at the real window,
        // preserving lateral motion, stereo baseline and convergence.
        internal bool FitEye(PortalModeProjection.Eye eye, double distance, Camera camera,
            out PortalModeProjection.Eye fitted)
        {
            var q = viewer.Rotation;
            var local = q.Inverse().Rotate(eye.Pose.Position - viewer.Position);
            var position = viewer.Position + q.Rotate(new Position(local.X, local.Y, local.Z * distance / Distance));
            var window = new RigidPose(viewer.Position + q.Rotate(new Position(0, 0, distance)), q);
            return PortalModeProjection.TryCreate(window, Width, Height, position,
                camera.nearClipPlane, camera.farClipPlane, out fitted);
        }

        // Project the tracking-space eye into the desktop camera's frame without
        // steering the game camera. SRP culling must see exactly the pose we render.
        internal RigidPose GameEye(RigidPose desktop, PortalModeProjection.Eye eye, double unitsPerMeter)
        {
            var local = viewer.Rotation.Inverse().Rotate(eye.Pose.Position - viewer.Position) * unitsPerMeter;
            return new RigidPose(desktop.Position + desktop.Rotation.Rotate(local), desktop.Rotation);
        }

        internal void RenderEye(Camera camera, RenderTexture target, PortalModeProjection.Eye eye, double unitsPerMeter,
            CameraCurrentScope current, int index = 0, SrpCameraPass pipeline = null, object asset = null,
            Camera child = null, StereoFrameExecutor frame = default)
        {
            var transform = camera.transform;
            var p = transform.position;
            var q = transform.rotation;
            var desktop = new RigidPose(new Position(p.x, p.y, p.z), new Orientation(q.x, q.y, q.z, q.w));
            var position = GameEye(desktop, eye, unitsPerMeter).Position;
            var active = RenderTexture.active;
            try
            {
                using (var restore = cameraState.Begin(camera, null, CameraTransformRestoration.LocalWithWorldFallback, null, true))
                {
                    transform.position = new Vector3((float)position.X, (float)position.Y, (float)position.Z);
                    restore.RecordOwnedEyePose();
                    camera.ResetWorldToCameraMatrix();
                    camera.targetTexture = target;
                    camera.rect = new Rect(0, 0, 1, 1);
                    camera.projectionMatrix = eye.Projection;
                    camera.useOcclusionCulling = false;
                    restore.PrepareEyeCulling(false);
                    current.MarkRender(camera);
                    var view = camera.worldToCameraMatrix;
                    var childProjection = default(Matrix4x4);
                    if (child)
                    {
                        if (!PortalModeProjection.TryCreate(Window, Width, Height, eye.Pose.Position,
                            child.nearClipPlane, child.farClipPlane, out var childEye))
                            throw new InvalidOperationException("Invalid portal viewmodel clips.");
                        childProjection = childEye.Projection;
                    }
                    if (pipeline != null)
                        pipeline.RenderEye(camera, null, asset, index, frame, default, eye.Projection, child, childProjection);
                    else
                    {
                        using (var lease = frame.BeginEye(index, camera))
                        {
                            camera.Render();
                            if (lease.Active) lease.CommitLeftEyeIfAuthorized();
                        }
                        if (child) ViewmodelPass.Render(camera, child, target, view, childProjection, 0);
                    }
                }
            }
            finally { RenderTexture.active = active; }
        }
    }
}
