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
#if UGEVR_UNITY53
                !Unity53.Flat(target) || target.useMipMap ||
#else
                target.dimension != TextureDimension.Tex2D || target.useMipMap ||
#endif
                target.antiAliasing != (resolve4x ? 4 : 1)) return false;
#if UGEVR_V5_MONO
            // The native resource may be typeless. Check the actual Unity color view.
            return target.bindTextureMS == resolve4x &&
                target.graphicsFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm;
#else
            return !resolve4x;
#endif
        }

        internal static bool Current(RenderTexture left, RenderTexture right, StereoHandles handles,
            int width, int height, bool resolve4x)
        {
            return Matches(left, width, height, resolve4x) && Matches(right, width, height, resolve4x) &&
                handles.Current(left, right);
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
    internal abstract class OpenXRPredictedCamera : IStereoCameraDraw<RenderTexture>
    {
        internal delegate bool PortalDraw(OpenXRPredictedCamera renderer, Camera source, OpenXRStereo pair,
            RenderTexture left, RenderTexture right, bool flipY);
        internal PortalDraw Portal { get; set; }
        internal bool PortalCurrent(Camera source) { return PairCurrent(source); }

        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        internal Func<int, int, EyeTargetSet> SelectTargets { get; set; }
        internal Func<EyeTargetSize> SelectSubRect { get; set; }
        internal EyeClipLimits ClipLimits { get; set; }
        internal RigidPose? MotionAnchor { get; set; }
        internal int ActiveSubRectWidth { get; private set; }
        internal int ActiveSubRectHeight { get; private set; }
        Rect activeEyeRect = new Rect(0, 0, 1, 1);
        protected Camera eye;
        Transform eyeTransform;
        GameObject owner, rightOwner;
        Camera leftCamera, rightCamera;
        protected virtual bool SeparateEyes { get { return false; } }
        protected RigidPose AppAnchor { get; private set; }
        readonly Camera.CameraCallback onPreRenderCheck;
        bool observing;
        // A live producer can keep one subscription across draws. Combining
        // delegates for each eye allocates whenever the game has listeners.
        protected void ObserveDraws()
        {
            if (observing) return;
            Camera.onPreRender += onPreRenderCheck;
            observing = true;
        }
        RenderTexture drawTarget;
        Matrix4x4 drawWorldToCamera, drawProjection;
#if !UGEVR_UNITY53
        Matrix4x4 drawCulling;
#endif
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
            if (observing)
            {
                Camera.onPreRender -= onPreRenderCheck;
                observing = false;
            }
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
#if UGEVR_LEGACY_UNITY
                Projection = MonolithicUnity.Frustum(bounds, flipY);
#else
                Projection = Matrix4x4.Frustum((float)bounds.Left, (float)bounds.Right,
                    (float)(flipY ? bounds.Top : bounds.Bottom), (float)(flipY ? bounds.Bottom : bounds.Top),
                    (float)bounds.Near, (float)bounds.Far);
#endif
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

        struct PredictedEyes : ISingleContextEyePass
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
            internal RenderTexture scaledLeft, scaledRight;
            StereoHandles scaledHandles;

            void Prepare(int index, RenderTexture target, ref View view)
            {
                renderer.PrepareEye(index, target, pair);
                var camera = renderer.eye;
                camera.targetTexture = target;
                renderer.eyeTransform.position = view.Position;
                renderer.eyeTransform.rotation = view.Rotation;
                camera.ResetWorldToCameraMatrix();
                camera.projectionMatrix = view.Projection;
#if UGEVR_UNITY53
                Unity53.RequireMono(camera);
#else
                camera.ResetCullingMatrix();
#endif
            }

            public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
            {
                var view = index == 0 ? left : right;
                if (index == 1 && renderer.SeparateEyes)
                    renderer.SelectEye(renderer.rightCamera, source);
                Prepare(index, target, ref view);
                return renderer.Draw(index, target, ref view, frame);
            }

            public SrpSingleContextOutcome TryRenderSingleContextPair(RenderTexture l, RenderTexture r,
                StereoFrameExecutor frame)
            {
                if (!ReferenceEquals(scaledLeft, null))
                {
                    scaledHandles = new StereoHandles(l, r);
                    if (!scaledHandles.Valid) return SrpSingleContextOutcome.FailedMidPair;
                }
                renderer.SelectEye(renderer.rightCamera, source);
                Prepare(1, r, ref right);
                renderer.SelectEye(renderer.leftCamera, source);
                Prepare(0, l, ref left);
                if (!Current || !Matches(renderer.leftCamera, l, ref left) || !Matches(renderer.rightCamera, r, ref right))
                    return SrpSingleContextOutcome.FailedMidPair;
                var outcome = renderer.TryRenderSingleContextPair(source, renderer.leftCamera, renderer.rightCamera, frame);
                if (!Matches(renderer.leftCamera, l, ref left) || !Matches(renderer.rightCamera, r, ref right))
                    return SrpSingleContextOutcome.FailedMidPair;
                return outcome;
            }

            bool Matches(Camera camera, RenderTexture target, ref View view)
            {
                return camera && !camera.enabled && camera.targetTexture == target &&
                    camera.nearClipPlane == renderer.drawNear && camera.farClipPlane == renderer.drawFar &&
#if UGEVR_UNITY53
                    !camera.stereoEnabled && !camera.orthographic &&
#else
                    camera.stereoTargetEye == StereoTargetEyeMask.None && !camera.orthographic &&
#endif
                    camera.cullingMask == mask && camera.clearFlags == clear &&
                    UnityValue.Same(camera.rect, renderer.activeEyeRect) &&
                    UnityValue.ExactFiniteMatrixEqual(camera.projectionMatrix, view.Projection);
            }

            public bool Current
            {
                get
                {
                    return (!scaledHandles.Valid || scaledHandles.Current(scaledLeft, scaledRight)) &&
                        renderer.PairCurrent(source) && source &&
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
            if (Portal != null)
            {
                ActiveSubRectWidth = ActiveSubRectHeight = 0;
                return PairCurrent(source) && Portal(this, source, pair, left, right, flipY) && PairCurrent(source);
            }
            var transform = source.transform;
            var position = transform.position;
            var rotation = transform.rotation;
            float near = source.nearClipPlane, far = source.farClipPlane;
            if (!ClipLimits.TryResolve(near, far, scale, out drawNear, out drawFar)) return false;
            var pass = new PredictedEyes
            {
                renderer = this, pair = pair, source = source, transform = transform,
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

            bool singleContext = CanRenderSingleContext && CoordinatorHost != null && CoordinatorHost.SingleContextStereoReady;
            bool separate = SeparateEyes || singleContext;
            if (!leftCamera)
            {
                DestroyEye();
                owner = new GameObject("UGEVR predicted eye");
                owner.hideFlags = HideFlags.HideAndDontSave;
                leftCamera = owner.AddComponent<Camera>();
                leftCamera.enabled = false;
            }
            if (separate && !rightCamera)
            {
                if (rightOwner) UnityEngine.Object.Destroy(rightOwner);
                rightOwner = new GameObject("UGEVR predicted right eye");
                rightOwner.hideFlags = HideFlags.HideAndDontSave;
                rightCamera = rightOwner.AddComponent<Camera>();
                rightCamera.enabled = false;
            }

            // Freeze both render targets before any camera callbacks. Only the
            // original pair may be handed to the transport, even on a scale step.
            ActiveSubRectWidth = 0;
            ActiveSubRectHeight = 0;
            activeEyeRect = new Rect(0, 0, 1, 1);
            var scaled = SelectTargets == null || !CanScale ? null : SelectTargets(left.width, left.height);
            if (scaled == null && CanSubRect && SelectSubRect != null)
            {
                var sub = SelectSubRect();
                if (sub != null && sub.Width > 0 && sub.Height > 0 &&
                    sub.Width <= left.width && sub.Height <= left.height &&
                    (sub.Width < left.width || sub.Height < left.height))
                {
                    ActiveSubRectWidth = sub.Width;
                    ActiveSubRectHeight = sub.Height;
                    activeEyeRect = new Rect(0f, 0f,
                        Math.Min(1f, (float)sub.Width / left.width),
                        Math.Min(1f, (float)sub.Height / left.height));
                }
            }
            var drawLeft = scaled == null ? left : scaled.Eyes[0];
            var drawRight = scaled == null ? right : scaled.Eyes[1];
            var active = RenderTexture.active;
            try
            {
                SelectEye(leftCamera, source);
                PreparePair(pair, drawNear, drawFar, drawLeft, drawRight);
                using (var frame = new StereoFrameExecutor(CoordinatorHost, source,
                    leftPose, leftFrustum, rightPose, rightFrustum, singleContext))
                {
                    if (singleContext && frame.SingleContextReady)
                    {
                        if (scaled != null) { pass.scaledLeft = drawLeft; pass.scaledRight = drawRight; }
                        if (!frame.ExecuteSingleContext(ref pass, drawLeft, drawRight)) return false;
                    }
                    else if (!frame.Execute(ref pass, drawLeft, drawRight)) return false;
                }
            }
            finally
            {
                try
                {
                    if (leftCamera) { leftCamera.enabled = false; leftCamera.targetTexture = null; leftCamera.rect = new Rect(0, 0, 1, 1); }
                    if (rightCamera) { rightCamera.enabled = false; rightCamera.targetTexture = null; rightCamera.rect = new Rect(0, 0, 1, 1); }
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

        protected virtual bool CanRenderSingleContext { get { return false; } }
        protected virtual SrpSingleContextOutcome TryRenderSingleContextPair(Camera source,
            Camera leftView, Camera rightView, StereoFrameExecutor frame)
        {
            return SrpSingleContextOutcome.NotAttempted;
        }

        protected virtual bool CanScale { get { return true; } }
        protected virtual bool CanSubRect { get { return CanScale; } }

        void SelectEye(Camera camera, Camera source)
        {
            eye = camera;
            eyeTransform = eye.transform;
            eye.CopyFrom(source);
            eye.enabled = false;
            eye.nearClipPlane = drawNear;
            eye.farClipPlane = drawFar;
#if UGEVR_UNITY53
            Unity53.RequireMono(eye);
#else
            eye.stereoTargetEye = StereoTargetEyeMask.None;
#endif
            eye.rect = activeEyeRect;
        }

        protected virtual void PreparePair(OpenXRStereo pair, float near, float far,
            RenderTexture drawLeft, RenderTexture drawRight) {}
        protected virtual void PrepareEye(int index, RenderTexture target, OpenXRStereo pair) {}
        protected abstract bool PairCurrent(Camera source);
        protected abstract void RenderEye(int index, RenderTexture target, Matrix4x4 projection);
        protected enum CustomEyeResult { Unhandled, Rendered, Aborted }
        protected virtual CustomEyeResult TryRenderCustomEye(int index, RenderTexture target, StereoFrameExecutor frame) { return CustomEyeResult.Unhandled; }
        protected virtual bool ViewCurrent() { return true; }

        bool DrawUnchanged()
        {
            return eye && eye.targetTexture == drawTarget && !eye.enabled && ViewCurrent() &&
                eye.nearClipPlane == drawNear && eye.farClipPlane == drawFar &&
#if UGEVR_UNITY53
                !eye.stereoEnabled && !eye.orthographic &&
#else
                eye.stereoTargetEye == StereoTargetEyeMask.None && !eye.orthographic &&
#endif
                eye.cullingMask == drawMask && eye.clearFlags == drawClear && UnityValue.Same(eye.rect, drawRect) &&
                UnityValue.Same(eye.worldToCameraMatrix, drawWorldToCamera) &&
#if !UGEVR_UNITY53
                UnityValue.Same(eye.cullingMatrix, drawCulling) &&
#endif
                UnityValue.Same(eye.projectionMatrix, drawProjection);
        }

        void OnPreRenderCheck(Camera camera)
        {
            if (drawTarget && camera == eye) drawObserved = drawObserved == 0 && DrawUnchanged() ? 1 : -1;
        }

        bool Draw(int index, RenderTexture target, ref View view, StereoFrameExecutor frame)
        {
            drawTarget = target;
            drawWorldToCamera = eye.worldToCameraMatrix;
#if !UGEVR_UNITY53
            drawCulling = eye.cullingMatrix;
#endif
            drawProjection = view.Projection;
            drawMask = eye.cullingMask;
            drawClear = eye.clearFlags;
            drawRect = eye.rect;
            drawObserved = 0;
            try
            {
                if (!ViewCurrent()) return false;
                CustomEyeResult custom = TryRenderCustomEye(index, target, frame);
                if (custom == CustomEyeResult.Aborted) return false;
                if (custom == CustomEyeResult.Rendered) return DrawUnchanged();
                var renderer = this;
                return frame.RenderCamera(ref renderer, target, index, eye) && DrawUnchanged();
            }
            finally { drawTarget = null; }
        }

        bool IStereoCameraDraw<RenderTexture>.Render(int index, RenderTexture target, SrpCoordinatorRuntimeHost.EyeLease lease)
        {
            if (!observing) Camera.onPreRender += onPreRenderCheck;
            try { RenderEye(index, target, drawProjection); }
            finally { if (!observing) Camera.onPreRender -= onPreRenderCheck; }
            return drawObserved == 1 && (!lease.Active || DrawUnchanged());
        }
    }
}
