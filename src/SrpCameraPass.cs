using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    internal readonly struct SrpEyeView
    {
        internal readonly RenderTexture Target;
        internal readonly Vector3 Position;
        internal readonly Quaternion Rotation;
        internal readonly Matrix4x4 View, Projection;
        internal readonly HiddenAreaMeshPass Mask;

        internal SrpEyeView(Camera camera, RenderTexture target, Matrix4x4 projection, HiddenAreaMeshPass mask)
        {
            var transform = camera.transform;
            Position = transform.position;
            Rotation = transform.rotation;
            View = camera.worldToCameraMatrix;
            Projection = projection;
            Target = target;
            Mask = mask;
        }

        // Private eyes borrow their viewport from the source, including reduced render scales.
        internal void PreparePrivate(Camera source, Camera eye, bool disableOcclusion)
        {
            eye.CopyFrom(source);
            eye.enabled = false;
            if (disableOcclusion) eye.useOcclusionCulling = false;
            eye.rect = source.rect.width > 0f && source.rect.height > 0f
                ? source.rect : new Rect(0, 0, 1, 1);
            eye.targetTexture = Target;
            eye.transform.position = Position;
            eye.transform.rotation = Rotation;
            eye.worldToCameraMatrix = View;
            eye.projectionMatrix = Projection;
            eye.ResetCullingMatrix();
        }

        internal static void ReleasePrivate(Camera eye)
        {
            if (!eye) return;
            eye.targetTexture = null;
            eye.rect = new Rect(0, 0, 1, 1);
        }
    }

    // Unity 2017 must load the plugin without linking ScriptableRenderContext.
    // Bind the concrete context type once when the user selects an SRP route.
    internal abstract class SrpCameraPass : ISrpDesktopPass, IDisposable, IStereoCameraDraw<SrpCameraPass.PreparedDraw>
    {
        readonly string name, assetType;
        readonly SrpEventPair events;
        readonly Func<object> getCurrentPipeline;
        protected readonly Type additional, eventManager;
        protected SrpSingleContextEyeSession singleContextSession;
        Type cachedPipelineAssetType;
        protected Camera rendering, overlay;
        protected RenderTexture target;
        protected Matrix4x4 view, projection;
        float near, far;
        protected object asset;
        // OpenXR can render a different camera (HDRP history) from the
        // predicted view. Check the actual rendering camera at both callbacks.
        Camera expectedView;
        protected Camera MotionView { get; private set; }
        protected bool RequestMotion { get; private set; }
        EyeView evidence;
        int phase;
        bool changed;

        protected SrpCameraPass(string name, string cameraData, string assetType, Type manager = null)
        {
            if (Application.unityVersion != SessionRoute.CameraUnityVersion &&
                !Application.unityVersion.StartsWith("2022.3.", StringComparison.Ordinal) &&
                !Application.unityVersion.StartsWith("6000.", StringComparison.Ordinal))
                throw new InvalidOperationException("The " + name + " camera route requires Unity " +
                    SessionRoute.CameraUnityVersion + ", 2022.3, or 6000.x.");
            this.name = name;
            this.assetType = assetType;
            getCurrentPipeline = SrpReflection.BindPipelineGetter(UnityPipelineAccess.GraphicsSettingsType, allowLegacy: false)
                ?? throw new InvalidOperationException("Missing current render pipeline.");
            additional = Type.GetType(cameraData, true);
            eventManager = manager;
            events = BindCameraEvents(manager, camera => Observe(camera, 0), camera => Observe(camera, 1), true)
                ?? throw new InvalidOperationException("Missing or incompatible " + name + " camera event.");
        }

        internal static SrpEventPair BindCameraEvents(Type manager, Action<Camera> onBegin, Action<Camera> onEnd, bool strict)
        {
            manager = manager ?? typeof(Camera).Assembly.GetType("UnityEngine.Rendering.RenderPipelineManager", false);
            if (manager == null) return null;
            return SrpEventPair.Bind(manager, "CameraRendering", (ev, begin) =>
            {
                var args = ev.EventHandlerType.GetMethod("Invoke").GetParameters();
                if (args.Length != 2 || args[1].ParameterType != typeof(Camera) ||
                    (strict && args[0].ParameterType.FullName != "UnityEngine.Rendering.ScriptableRenderContext"))
                    return null;
                var method = typeof(SrpCameraPass).GetMethod(nameof(ForwardCamera), BindingFlags.Static | BindingFlags.NonPublic);
                return Delegate.CreateDelegate(ev.EventHandlerType, begin ? onBegin : onEnd,
                    method.MakeGenericMethod(args[0].ParameterType));
            });
        }

        public object Select()
        {
            var pipeline = getCurrentPipeline();
            var type = pipeline?.GetType();
            if (type != null && ReferenceEquals(type, cachedPipelineAssetType)) return pipeline;
            if (type == null || type.Assembly != additional.Assembly || type.FullName != assetType)
                throw new InvalidOperationException("Expected an active " + name + " pipeline asset.");
            cachedPipelineAssetType = type;
            return pipeline;
        }

        internal virtual SrpCameraStackClassifier Stack => null;
        internal abstract RenderPipelineKind Pipeline { get; }
        public virtual object SelectPair(RenderTexture left, RenderTexture right) => Select();
        public abstract bool CanSuppressDesktop(Camera source, Camera child, object pipeline);
        public virtual void Dispose()
        {
            var session = singleContextSession;
            singleContextSession = null;
            session?.Dispose();
        }

        internal SrpSingleContextOutcome TryRenderPair(Camera source, EyeView sample, object pipeline,
            ref SrpEyeView left, ref SrpEyeView right, StereoFrameExecutor frame, D3D11VrsCamera vrs,
            Camera predictedLeft = null, Camera predictedRight = null)
        {
            var bridge = frame.Host?.SingleContextBridge;
            if (bridge == null || bridge.PipelineKind != Pipeline ||
                !ReferenceEquals(rendering, null) || !source || !left.Target || !right.Target ||
                left.Target == right.Target || source.targetTexture != left.Target || !ReferenceEquals(Select(), pipeline))
                return SrpSingleContextOutcome.NotAttempted;
            return TryRenderSingleContextPair(source, sample, pipeline, ref left, ref right, frame, bridge, vrs,
                predictedLeft, predictedRight);
        }

        protected abstract SrpSingleContextOutcome TryRenderSingleContextPair(Camera source, EyeView sample, object pipeline,
            ref SrpEyeView left, ref SrpEyeView right, StereoFrameExecutor frame, ISrpSingleContextStereoBridge bridge,
            D3D11VrsCamera vrs, Camera predictedLeft = null, Camera predictedRight = null);

        // URP normally borrows the source while HDRP prepares private history cameras.
        // For motion, both pipelines prepare private cameras to isolate previous view-projection matrices.
        // Enter the coordinator only after copying any per-camera pipeline data.
        internal Camera RenderEye(Camera source, EyeView sample, object pipeline, int eye, StereoFrameExecutor frame,
            StereoDrawFeatures features, Matrix4x4 stableProjection, Camera child = null, Matrix4x4 childProjection = default,
            Camera predicted = null, bool requestMotion = false)
        {
            if (!ReferenceEquals(rendering, null))
            {
                changed = true;
                throw new InvalidOperationException("Recursive " + name + " render.");
            }
            changed = false;
            try
            {
                if (!source || !source.targetTexture || !ReferenceEquals(Select(), pipeline))
                    throw new InvalidOperationException(name + " source, target or pipeline changed.");
                expectedView = predicted;
                RequestMotion = requestMotion;
                MotionView = requestMotion ? predicted : null;
                target = source.targetTexture;
                overlay = child;
                view = source.worldToCameraMatrix;
                projection = source.projectionMatrix;
                Prepare(source, pipeline, eye);
                if (MotionView && rendering != source)
                {
#if UGEVR_UNITY53
                    throw new NotSupportedException("Motion vectors require Unity 5.4.");
#else
                    rendering.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                    rendering.nonJitteredProjectionMatrix = projection;
#endif
                }
                asset = pipeline;
                if (!(stableProjection[0, 0] > 0 && stableProjection[1, 1] > 0)) stableProjection = projection;
                var pass = this;
                frame.RenderCamera(ref pass, new PreparedDraw
                {
                    Sample = sample, Features = features, Stable = stableProjection, Child = childProjection
                }, eye, rendering, preparedCamera: !ReferenceEquals(rendering, source));
                return rendering;
            }
            catch { Dispose(); throw; }
            finally
            {
                try
                {
                    if (ReferenceEquals(rendering, source)) asset = null;
                    else if (rendering && rendering != expectedView) rendering.targetTexture = null;
                }
                finally
                {
                    rendering = overlay = expectedView = MotionView = null;
                    RequestMotion = false;
                    target = null;
                    evidence = null;
                }
            }
        }

        internal struct PreparedDraw
        {
            internal EyeView Sample;
            internal StereoDrawFeatures Features;
            internal Matrix4x4 Stable, Child;
        }

        bool IStereoCameraDraw<PreparedDraw>.Render(int eye, PreparedDraw draw, SrpCoordinatorRuntimeHost.EyeLease lease)
        {
            using (draw.Features.Begin(rendering, target, eye, draw.Stable))
                DrawPrepared(draw.Sample, eye, lease, draw.Child);
            return true;
        }

        protected abstract void Prepare(Camera source, object pipeline, int eye);
        protected abstract void DrawPrepared(EyeView sample, int eye, SrpCoordinatorRuntimeHost.EyeLease lease,
            Matrix4x4 childProjection);

        protected void RenderObserved(EyeView sample)
        {
            phase = 0;
            evidence = sample;
            near = rendering.nearClipPlane;
            far = rendering.farClipPlane;
            if (!Matches()) throw new InvalidOperationException(name + " eye changed during setup.");
            using (events.Attach()) rendering.Render();
            if (changed || phase != ExpectedEvents || !Matches())
                throw new InvalidOperationException(name + " eye camera callbacks missing, nested or changed during render.");
        }

        static void ForwardCamera<T>(Action<Camera> callback, T context, Camera camera) => callback(camera);

        int ExpectedEvents => ReferenceEquals(overlay, null) ? 2 : 4;

        void Observe(Camera camera, int expected)
        {
            // An exception must invalidate this eye without crossing Unity's callback.
            try
            {
                if (phase % 2 != expected || phase >= ExpectedEvents ||
                    camera != (phase < 2 ? rendering : overlay) || !Matches())
                {
                    changed = true;
                    return;
                }
                ++phase;
                if (expected == 0) ObserveBegin(camera, evidence);
            }
            catch (Exception) { changed = true; }
        }

        bool Matches()
        {
            var expected = expectedView;
            if (!ReferenceEquals(expected, null) && (!expected || expected.targetTexture != target ||
                expected.nearClipPlane != near || expected.farClipPlane != far ||
                !UnityValue.ExactFiniteMatrixEqual(expected.projectionMatrix, projection) ||
                !UnityValue.ExactFiniteMatrixEqual(expected.worldToCameraMatrix, view))) return false;
            return rendering != null && target != null && rendering.targetTexture == target &&
                rendering.nearClipPlane == near && rendering.farClipPlane == far &&
                ReferenceEquals(getCurrentPipeline(), asset) &&
                UnityValue.ExactFiniteMatrixEqual(rendering.worldToCameraMatrix, view) &&
                UnityValue.ExactFiniteMatrixEqual(rendering.projectionMatrix, projection) && MatchesPass();
        }

        protected abstract void ObserveBegin(Camera camera, EyeView sample);
        protected abstract bool MatchesPass();
    }
}
