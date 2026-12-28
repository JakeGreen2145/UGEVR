using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Owned OpenXR targets are linear RGBA8. A borrowed preview may use
    // other formats and is validated by its caller instead.
    internal static class OpenXREyeTarget
    {
        internal static RenderTexture Create(int width, int height, out IntPtr pointer, bool resolve4x = false)
        {
            if (width <= 0 || height <= 0 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
                throw new InvalidOperationException("Unsupported runtime eye extent.");
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try
            {
                target.hideFlags = HideFlags.HideAndDontSave;
                target.useMipMap = false;
                target.antiAliasing = resolve4x ? 4 : 1;
#if UGEVR_V5_MONO
                target.bindTextureMS = resolve4x;
#endif
                if (!target.Create() || !Matches(target, width, height, resolve4x))
                    throw new InvalidOperationException("Invalid linear RGBA8 eye texture.");
                pointer = target.GetNativeTexturePtr();
                if (pointer == IntPtr.Zero) throw new InvalidOperationException("Missing OpenXR texture pointer.");
                return target;
            }
            catch { Retire(target); throw; }
        }

        internal static bool Matches(RenderTexture target, int width, int height, bool resolve4x)
        {
            if (!target || !target.IsCreated() || target.width != width || target.height != height ||
                target.depth <= 0 || target.sRGB || target.format != RenderTextureFormat.ARGB32 ||
                target.dimension != TextureDimension.Tex2D || target.useMipMap ||
                target.antiAliasing != (resolve4x ? 4 : 1)) return false;
#if UGEVR_V5_MONO
            // The native resource may be typeless. Check the actual Unity color view.
            return target.bindTextureMS == resolve4x &&
                target.graphicsFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm;
#else
            return !resolve4x;
#endif
        }

        internal static bool Current(RenderTexture target, IntPtr pointer, int width, int height, bool resolve4x)
        {
            return pointer != IntPtr.Zero && Matches(target, width, height, resolve4x) && target.GetNativeTexturePtr() == pointer;
        }

        internal static void Retire(RenderTexture target)
        {
            if (!target) return;
            if (target.IsCreated()) target.Release();
            UnityEngine.Object.Destroy(target);
        }
    }

    // D3D11 and D3D12 render the same predicted views. The transport owns
    // admission, depth and resource retirement. This camera owns neither target.
    internal abstract class OpenXRPredictedCamera
    {
        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        internal EyeClipLimits ClipLimits { get; set; }
        internal RigidPose? MotionAnchor { get; set; }
        protected Camera eye;
        Transform eyeTransform;
        GameObject owner;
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
            owner = null;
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
                if (!EyeClipLimits.FiniteDepth(Projection.m22, Projection.m23))
                    throw new ArgumentException("Unity projection lost its finite far plane.");
                if (!Finite(Projection.m00) || !Finite(Projection.m01) || !Finite(Projection.m02) || !Finite(Projection.m03) ||
                    !Finite(Projection.m10) || !Finite(Projection.m11) || !Finite(Projection.m12) || !Finite(Projection.m13) ||
                    !Finite(Projection.m20) || !Finite(Projection.m21) ||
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
            if (!ClipLimits.TryResolve(near, far, scale, out drawNear, out drawFar)) return false;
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
                leftPose = pair.ComposeEye(0, anchor, origin, scale, retainTilt);
                rightPose = pair.ComposeEye(1, anchor, origin, scale, retainTilt);
                leftFrustum = pair.Left.Frustum(drawNear, drawFar);
                rightFrustum = pair.Right.Frustum(drawNear, drawFar);
                pass.left = new View(leftPose, leftFrustum, flipY);
                pass.right = new View(rightPose, rightFrustum, flipY);
            }
            catch (ArgumentException) { return false; }

            if (!eye)
            {
                DestroyEye();
                owner = new GameObject("UGEVR predicted eye");
                owner.hideFlags = HideFlags.HideAndDontSave;
                eye = owner.AddComponent<Camera>();
                eyeTransform = eye.transform;
                eye.enabled = false;
            }

            var active = RenderTexture.active;
            try
            {
                eye.CopyFrom(source);
                eye.enabled = false;
                eye.nearClipPlane = drawNear;
                eye.farClipPlane = drawFar;
                eye.stereoTargetEye = StereoTargetEyeMask.None;
                eye.rect = new Rect(0, 0, 1, 1);
                PreparePair(pair, drawNear, drawFar);
                using (var frame = new StereoFrameExecutor(CoordinatorHost, source,
                    leftPose, leftFrustum, rightPose, rightFrustum))
                    return frame.Execute(ref pass, left, right);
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

        protected virtual void PreparePair(OpenXRStereo pair, float near, float far) {}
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
