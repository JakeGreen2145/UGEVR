using System;
using UnityEngine;

namespace Ugevr
{
    // D3D11 and D3D12 render the same predicted views. The transport owns
    // admission, depth and resource retirement. This camera owns neither target.
    internal abstract class OpenXRPredictedCamera
    {
        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        internal Func<int, int, EyeTargetSet> SelectTargets { get; set; }
        internal float NearLimitMeters { get; set; }
        internal float FarLimitMeters { get; set; }
        internal RigidPose? MotionAnchor { get; set; }
        protected Camera eye;
        Transform eyeTransform;
        GameObject owner, rightOwner;
        Camera leftCamera, rightCamera;
        protected virtual bool SeparateEyes { get { return false; } }
        protected RigidPose AppAnchor { get; private set; }
        readonly Camera.CameraCallback onPreRenderCheck;
        RenderTexture drawTarget;
        Matrix4x4 drawWorldToCamera, drawCulling, drawProjection;
        float drawNear, drawFar;
        int drawMask, drawObserved;
        CameraClearFlags drawClear;
        Rect drawRect;

        protected OpenXRPredictedCamera()
        {
            this.onPreRenderCheck = OnPreRenderCheck;
        }

        protected void DestroyEye()
        {
            if (owner) UnityEngine.Object.Destroy(owner);
            if (rightOwner) UnityEngine.Object.Destroy(rightOwner);
            owner = rightOwner = null;
            leftCamera = rightCamera = null;
            eye = null;
            eyeTransform = null;
        }

        struct View
        {
            internal readonly Vector3 Position;
            internal readonly Quaternion Rotation;
            internal readonly Matrix4x4 Projection;

            internal View(RigidPose pose, EyeFrustum bounds, bool flipY)
            {
                var p = pose.Position;
                var q = pose.Rotation;
                Position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                Rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                if (!Finite(Position.x) || !Finite(Position.y) || !Finite(Position.z) ||
                    (float)bounds.Left >= (float)bounds.Right || (float)bounds.Bottom >= (float)bounds.Top)
                    throw new ArgumentException("Unrepresentable Unity eye view.");
                Projection = Matrix4x4.Frustum((float)bounds.Left, (float)bounds.Right,
                    (float)(flipY ? bounds.Top : bounds.Bottom), (float)(flipY ? bounds.Bottom : bounds.Top),
                    (float)bounds.Near, (float)bounds.Far);
                if (!(Projection.m22 < -1 && Projection.m23 < 0))
                    throw new ArgumentException("Unity projection lost its finite far plane.");
                if (!Finite(Projection.m00) || !Finite(Projection.m01) || !Finite(Projection.m02) || !Finite(Projection.m03) ||
                    !Finite(Projection.m10) || !Finite(Projection.m11) || !Finite(Projection.m12) || !Finite(Projection.m13) ||
                    !Finite(Projection.m20) || !Finite(Projection.m21) || !Finite(Projection.m22) || !Finite(Projection.m23) ||
                    !Finite(Projection.m30) || !Finite(Projection.m31) || !Finite(Projection.m32) || !Finite(Projection.m33))
                    throw new ArgumentException("Nonfinite Unity projection.");
            }

            static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        }

        struct PredictedEyes : IStereoEyePass
        {
            internal OpenXRPredictedCamera renderer;
            internal OpenXRStereo pair;
            internal View left, right;
            internal Camera source;
            internal Transform transform;
            internal Vector3 position;
            internal Quaternion rotation;
            internal float near, far;
            internal int mask;
            internal CameraClearFlags clear;
            internal Matrix4x4 projection, worldToCamera;

            public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
            {
                var view = index == 0 ? left : right;
                if (index == 1 && renderer.SeparateEyes)
                    renderer.SelectEye(renderer.rightCamera, source);
                renderer.PrepareEye(index, target, pair);
                var camera = renderer.eye;
                camera.targetTexture = target;
                renderer.eyeTransform.position = view.Position;
                renderer.eyeTransform.rotation = view.Rotation;
                camera.ResetWorldToCameraMatrix();
                camera.projectionMatrix = view.Projection;
                camera.ResetCullingMatrix();
                return renderer.Draw(index, target, ref view, frame);
            }

            public bool Current
            {
                get
                {
                    return renderer.PairCurrent(source) && source &&
                        UnityValue.Same(transform.position, position) && UnityValue.Same(transform.rotation, rotation) &&
                        source.nearClipPlane == near && source.farClipPlane == far && source.cullingMask == mask &&
                        source.clearFlags == clear && UnityValue.Same(source.projectionMatrix, projection) &&
                        UnityValue.Same(source.worldToCameraMatrix, worldToCamera);
                }
            }
        }

        protected bool RenderPair(Camera source, OpenXRStereo pair, TrackingOrigin origin, double scale,
            bool retainTilt, RenderTexture left, RenderTexture right, bool flipY)
        {
            var transform = source.transform;
            var position = transform.position;
            var rotation = transform.rotation;
            float near = source.nearClipPlane, far = source.farClipPlane;
            if (!(near > 0 && near < far && far <= float.MaxValue)) return false;
            drawNear = NearLimitMeters > 0 ? Math.Min(near, (float)(NearLimitMeters * scale)) : near;
            drawFar = FarLimitMeters > 0 ? Math.Min(far, (float)(FarLimitMeters * scale)) : far;
            if (!(drawNear > 0 && drawNear < drawFar)) return false;
            var pass = new PredictedEyes
            {
                renderer = this, source = source, pair = pair, transform = transform,
                position = position, rotation = rotation, near = near, far = far,
                mask = source.cullingMask, clear = source.clearFlags,
                projection = source.projectionMatrix, worldToCamera = source.worldToCameraMatrix
            };

            // Resolve both views before a render callback can change calibration.
            RigidPose leftPose, rightPose;
            EyeFrustum leftFrustum, rightFrustum;
            try
            {
                var anchor = new RigidPose(new Position(position.x, position.y, position.z),
                    new Orientation(rotation.x, rotation.y, rotation.z, rotation.w));
                if (MotionAnchor.HasValue) anchor = MotionAnchor.Value;
                AppAnchor = anchor;
                leftPose = pair.ComposeEye(0, anchor, origin, scale, retainTilt);
                rightPose = pair.ComposeEye(1, anchor, origin, scale, retainTilt);
                leftFrustum = pair.Left.Frustum(drawNear, drawFar);
                rightFrustum = pair.Right.Frustum(drawNear, drawFar);
                pass.left = new View(leftPose, leftFrustum, flipY);
                pass.right = new View(rightPose, rightFrustum, flipY);
            }
            catch (ArgumentException) { return false; }

            if (!leftCamera || (SeparateEyes && !rightCamera))
            {
                DestroyEye();
                owner = new GameObject("UGEVR predicted eye");
                owner.hideFlags = HideFlags.HideAndDontSave;
                leftCamera = owner.AddComponent<Camera>();
                leftCamera.enabled = false;
                if (SeparateEyes)
                {
                    rightOwner = new GameObject("UGEVR predicted right eye");
                    rightOwner.hideFlags = HideFlags.HideAndDontSave;
                    rightCamera = rightOwner.AddComponent<Camera>();
                    rightCamera.enabled = false;
                }
            }

            // Freeze both render targets before any camera callbacks. Only the
            // original pair may be handed to the transport, even on a scale step.
            var scaled = SelectTargets == null || !CanScale ? null : SelectTargets(left.width, left.height);
            var drawLeft = scaled == null ? left : scaled.Eyes[0];
            var drawRight = scaled == null ? right : scaled.Eyes[1];
            var active = RenderTexture.active;
            try
            {
                SelectEye(leftCamera, source);
                PreparePair(pair, drawNear, drawFar, drawLeft, drawRight);
                using (var frame = new StereoFrameExecutor(CoordinatorHost, source,
                    leftPose, leftFrustum, rightPose, rightFrustum))
                    if (!frame.Execute(ref pass, drawLeft, drawRight)) return false;
            }
            finally
            {
                try
                {
                    if (leftCamera) { leftCamera.enabled = false; leftCamera.targetTexture = null; }
                    if (rightCamera) { rightCamera.enabled = false; rightCamera.targetTexture = null; }
                }
                finally { RenderTexture.active = active; }
            }
            if (scaled != null)
            {
                if (!pass.Current) return false;
                scaled.ResolveTo(left, right);
            }
            return true;
        }

        protected virtual bool CanScale { get { return true; } }

        void SelectEye(Camera camera, Camera source)
        {
            eye = camera;
            eyeTransform = eye.transform;
            eye.CopyFrom(source);
            eye.enabled = false;
            eye.nearClipPlane = drawNear;
            eye.farClipPlane = drawFar;
            eye.stereoTargetEye = StereoTargetEyeMask.None;
            eye.rect = new Rect(0, 0, 1, 1);
        }

        protected virtual void PreparePair(OpenXRStereo pair, float near, float far,
            RenderTexture drawLeft, RenderTexture drawRight) {}
        protected virtual void PrepareEye(int index, RenderTexture target, OpenXRStereo pair) {}
        protected abstract bool PairCurrent(Camera source);
        protected abstract void RenderEye(int index, RenderTexture target, Matrix4x4 projection);
        protected virtual bool TryRenderCustomEye(int index, RenderTexture target, StereoFrameExecutor frame) { return false; }
        protected virtual bool ViewCurrent() { return true; }

        bool DrawUnchanged()
        {
            return eye && eye.targetTexture == drawTarget && !eye.enabled && ViewCurrent() &&
                eye.nearClipPlane == drawNear && eye.farClipPlane == drawFar &&
                eye.stereoTargetEye == StereoTargetEyeMask.None && !eye.orthographic &&
                eye.cullingMask == drawMask && eye.clearFlags == drawClear && UnityValue.Same(eye.rect, drawRect) &&
                UnityValue.Same(eye.worldToCameraMatrix, drawWorldToCamera) && UnityValue.Same(eye.cullingMatrix, drawCulling) &&
                UnityValue.Same(eye.projectionMatrix, drawProjection);
        }

        void OnPreRenderCheck(Camera camera)
        {
            if (camera == eye) drawObserved = drawObserved == 0 && DrawUnchanged() ? 1 : -1;
        }

        bool Draw(int index, RenderTexture target, ref View view, StereoFrameExecutor frame)
        {
            drawTarget = target;
            drawWorldToCamera = eye.worldToCameraMatrix;
            drawCulling = eye.cullingMatrix;
            drawProjection = view.Projection;
            drawMask = eye.cullingMask;
            drawClear = eye.clearFlags;
            drawRect = eye.rect;
            drawObserved = 0;
            try
            {
                if (!ViewCurrent()) return false;
                if (TryRenderCustomEye(index, target, frame)) return DrawUnchanged();
                using (var lease = frame.BeginEye(index, eye))
                {
                    Camera.onPreRender += onPreRenderCheck;
                    try { RenderEye(index, target, drawProjection); }
                    finally { Camera.onPreRender -= onPreRenderCheck; }
                    if (drawObserved != 1) return false;
                    if (lease.Active) lease.CommitLeftEyeIfAuthorized();
                }
                return DrawUnchanged();
            }
            finally { drawTarget = null; }
        }
    }
}
