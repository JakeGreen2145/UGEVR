using System;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.OpenXRD3D11Scheduler;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    // One main-thread producer per scheduler. The owner leases the pair through drain.
    internal sealed class OpenXRBuiltInEyes
    {
        readonly Scheduler scheduler;
        readonly CameraLifetime selection;
        readonly TrackingOrigin origin;
        readonly double scale;
        readonly bool retainTilt;
        readonly RenderTexture left, right;
        Camera eye;
        GameObject owner;

        internal OpenXRBuiltInEyes(Scheduler scheduler, CameraLifetime selection, TrackingOrigin origin,
            double unitsPerMeter, bool retainGameTilt, RenderTexture left, RenderTexture right)
        {
            if (scheduler == null || selection == null || origin == null)
                throw new ArgumentNullException();
            this.scheduler = scheduler;
            this.selection = selection;
            this.origin = origin;
            scale = unitsPerMeter;
            retainTilt = retainGameTilt;
            this.left = left;
            this.right = right;
        }

        internal Scheduler.Pass Pump(long selectionToken)
        {
            return scheduler.Pump(delegate(CommandBuffer unused, Prediction prediction,
                out RenderTexture l, out RenderTexture r)
            {
                l = r = null;
                if (!Render(selectionToken, prediction)) return false;
                l = left;
                r = right;
                return true;
            });
        }

        internal bool TryDrain()
        {
            if (!scheduler.TryDrain()) return false;
            if (owner) UnityEngine.Object.Destroy(owner);
            owner = null;
            eye = null;
            return true;
        }

        static bool Ready(RenderTexture target, Prediction p)
        {
            return target && target.IsCreated() && target.width == p.Width && target.height == p.Height &&
                target.dimension == TextureDimension.Tex2D && target.antiAliasing == 1 && !target.useMipMap &&
                target.depth > 0 && (target.format == RenderTextureFormat.ARGB32 || target.format == RenderTextureFormat.BGRA32);
        }

        bool Valid(long token, Camera source, Prediction p)
        {
            return selection.Valid(token) && ReferenceEquals(source, selection.Current) &&
                CameraLifetime.DesktopCandidate(source) && ViewmodelPass.BuiltIn &&
                (source.clearFlags == CameraClearFlags.Skybox || source.clearFlags == CameraClearFlags.SolidColor) &&
                Ready(left, p) && Ready(right, p) && left != right &&
                left.format == right.format && left.sRGB == right.sRGB;
        }

        struct View
        {
            internal readonly Vector3 Position;
            internal readonly Quaternion Rotation;
            internal readonly Matrix4x4 Projection;

            internal View(RigidPose pose, EyeFrustum bounds)
            {
                var p = pose.Position;
                var q = pose.Rotation;
                Position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                Rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                if (!Finite(Position.x) || !Finite(Position.y) || !Finite(Position.z) ||
                    (float)bounds.Left >= (float)bounds.Right || (float)bounds.Bottom >= (float)bounds.Top)
                    throw new ArgumentException("Unrepresentable Unity eye view.");
                Projection = Matrix4x4.Frustum((float)bounds.Left, (float)bounds.Right,
                    (float)bounds.Bottom, (float)bounds.Top, (float)bounds.Near, (float)bounds.Far);
                for (int i = 0; i < 16; ++i)
                    if (!Finite(Projection[i])) throw new ArgumentException("Nonfinite Unity projection.");
            }

            static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        }

        bool Render(long token, Prediction p)
        {
            var source = selection.Current;
            if (!Valid(token, source, p) || !origin.Initialized || origin.Offset == null) return false;
            var leftPtr = left.GetNativeTexturePtr();
            var rightPtr = right.GetNativeTexturePtr();
            if (leftPtr == IntPtr.Zero || rightPtr == IntPtr.Zero || leftPtr == rightPtr) return false;
            var position = source.transform.position;
            var rotation = source.transform.rotation;
            float near = source.nearClipPlane, far = source.farClipPlane;
            int mask = source.cullingMask;
            var projection = source.projectionMatrix;
            var worldToCamera = source.worldToCameraMatrix;
            var clear = source.clearFlags;
            // Resolve both views before any camera callback can change the calibration.
            View l, r;
            try
            {
                var pair = new OpenXRStereo(p);
                var anchor = new RigidPose(new Position(position.x, position.y, position.z),
                    new Orientation(rotation.x, rotation.y, rotation.z, rotation.w));
                l = new View(pair.ComposeEye(0, anchor, origin, scale, retainTilt), pair.Left.Frustum(near, far));
                r = new View(pair.ComposeEye(1, anchor, origin, scale, retainTilt), pair.Right.Frustum(near, far));
            }
            catch (ArgumentException) { return false; }

            if (!eye)
            {
                if (owner) UnityEngine.Object.Destroy(owner);
                owner = new GameObject("UGEVR OpenXR eye");
                owner.hideFlags = HideFlags.HideAndDontSave;
                eye = owner.AddComponent<Camera>();
                eye.enabled = false;
            }

            var active = RenderTexture.active;
            try
            {
                eye.CopyFrom(source);
                eye.enabled = false;
                eye.stereoTargetEye = StereoTargetEyeMask.None;
                eye.rect = new Rect(0, 0, 1, 1);
                for (int i = 0; i < 2; ++i)
                {
                    if (!Draw(i == 0 ? l : r, i == 0 ? left : right) ||
                        !Valid(token, source, p) || !source.transform.position.Equals(position) ||
                        !source.transform.rotation.Equals(rotation) || source.nearClipPlane != near ||
                        source.farClipPlane != far || source.cullingMask != mask || source.clearFlags != clear ||
                        !source.projectionMatrix.Equals(projection) ||
                        !source.worldToCameraMatrix.Equals(worldToCamera)) return false;
                    // A callback may have recreated either texture. Never draw the right
                    // eye into a replacement or submit a pair from different resources.
                    if (left.GetNativeTexturePtr() != leftPtr || right.GetNativeTexturePtr() != rightPtr)
                        return false;
                }
                return true;
            }
            finally
            {
                try
                {
                    if (eye)
                    {
                        eye.enabled = false;
                        eye.targetTexture = null;
                    }
                }
                finally { RenderTexture.active = active; }
            }
        }

        bool Draw(View view, RenderTexture target)
        {
            eye.targetTexture = target;
            eye.transform.position = view.Position;
            eye.transform.rotation = view.Rotation;
            eye.ResetWorldToCameraMatrix();
            eye.projectionMatrix = view.Projection;
            eye.ResetCullingMatrix();
            var worldToCamera = eye.worldToCameraMatrix;
            var culling = eye.cullingMatrix;
            int mask = eye.cullingMask;
            var clear = eye.clearFlags;
            var rect = eye.rect;
            Func<bool> unchanged = () => eye && eye.targetTexture == target && !eye.enabled &&
                eye.stereoTargetEye == StereoTargetEyeMask.None && !eye.orthographic &&
                eye.cullingMask == mask && eye.clearFlags == clear && eye.rect.Equals(rect) &&
                eye.worldToCameraMatrix.Equals(worldToCamera) && eye.cullingMatrix.Equals(culling) &&
                eye.projectionMatrix.Equals(view.Projection);
            int observed = 0;
            Camera.CameraCallback check = delegate(Camera camera)
            {
                if (camera == eye) observed = observed == 0 && unchanged() ? 1 : -1;
            };
            Camera.onPreRender += check;
            try { eye.Render(); }
            finally { Camera.onPreRender -= check; }
            return observed == 1 && unchanged();
        }
    }
}
