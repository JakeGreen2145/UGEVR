using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // Unity 2017 must load the plugin without linking ScriptableRenderContext.
    // Bind the concrete context type once when the user selects an SRP route.
    internal abstract class SrpCameraPass
    {
        readonly string name, assetType;
        readonly SrpEventPair events;
        protected readonly Func<object> getCurrentPipeline;
        protected readonly Type additional;
        protected Type cachedPipelineAssetType;
        protected Camera rendering, overlay;
        protected RenderTexture target;
        protected Matrix4x4 view, projection;
        protected float near, far;
        protected object asset;
        // OpenXR can render a different camera (HDRP history) from the
        // predicted view. Check the actual rendering camera at both callbacks.
        internal Camera ExpectedOpenXrView { get; set; }
        EyeView evidence;
        int phase;
        bool changed;

        protected SrpCameraPass(string name, string cameraData, string assetType, Type manager = null)
        {
            if (Application.unityVersion != "2019.4.31f1")
                throw new InvalidOperationException("The " + name + " 7 camera route requires Unity 2019.4.31f1.");
            this.name = name;
            this.assetType = assetType;
            getCurrentPipeline = SrpReflection.BindPipelineGetter(typeof(UnityEngine.Rendering.GraphicsSettings), allowLegacy: false)
                ?? throw new InvalidOperationException("Missing current render pipeline.");
            additional = Type.GetType(cameraData, true);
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

        protected void RequireIdle()
        {
            if (ReferenceEquals(rendering, null))
            {
                changed = false;
                return;
            }
            changed = true;
            throw new InvalidOperationException("Recursive " + name + " render.");
        }

        protected SrpEventPair ObserveRender(EyeView sample, RenderTexture expected)
        {
            phase = 0;
            evidence = sample;
            target = expected;
            near = rendering.nearClipPlane;
            far = rendering.farClipPlane;
            return events.Attach();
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
            var expected = ExpectedOpenXrView;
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

        protected void VerifyRender()
        {
            if (changed || phase != ExpectedEvents || !Matches())
                throw new InvalidOperationException(name + " eye camera callbacks missing, nested or changed during render.");
        }

        protected void ReleaseRender()
        {
            rendering = overlay = null;
            target = null;
            evidence = null;
        }
    }
}
