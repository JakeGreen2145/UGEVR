using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    internal interface IXrLayoutRenderer : IDisposable
    {
        bool SinglePass { get; }
        SrpXrLayoutStereoMode Mode { get; }
        bool Draw(Camera camera, ref SrpEyeView left, ref SrpEyeView right);
    }

    // ExecuteCameras is the common prepared-camera boundary for OpenVR and OpenXR.
    // Intercept it before the bridge arms, authorizes culls or opens an eye lease.
    // The original method remains the same-frame fallback.
    internal sealed class SrpXrLayoutStereoAdapter : ISrpSingleContextStereoBridge, IDisposable
    {
        readonly SrpCoordinatorRuntimeHost host;
        readonly object asset;
        readonly Action<string> log;
        readonly SrpHookSet hooks;
        readonly Type hdData;
        readonly Func<object, int> antialiasing;
        readonly int noAntialiasing;
        IXrLayoutRenderer renderer;
        bool disposed, drawing;
        internal SrpXrLayoutStereoMode Mode => renderer?.Mode ?? SrpXrLayoutStereoMode.FallbackSingleContext;
        internal bool UsesDepthlessStereoArray => renderer != null &&
            (renderer.SinglePass || renderer.Mode == SrpXrLayoutStereoMode.SinglePassInstanced);

        // Some package versions have XRLayout but no compatible TryCull hook.
        // Advertise paired camera support there without patching Render a second
        // time. Only the legacy bridge can expand the pipeline's camera list.
        public RenderPipelineKind PipelineKind { get; }
        public bool IsValid => host.Config.AllowSharedLayout && !disposed && renderer != null && UnityPipelineAccess.IsCurrent(asset);
        public bool IsExpanding => drawing;
        public bool IsArmed => false;
        public bool UsesCameraList => false;
        public bool LastRenderExpanded => false;
        public bool LastRenderFaulted { get; private set; }
        public long PairsExpanded => 0;
        public long PairsCompleted { get; private set; }
        public long Fallbacks { get; private set; }
        public bool Arm(Camera eye0, Camera eye1) => false;
        public void Disarm() { }
        public void RecordPairCompleted() => ++PairsCompleted;
        public void RecordFallback() => ++Fallbacks;

        internal SrpXrLayoutStereoAdapter(SrpCoordinatorRuntimeHost host, object asset,
            IXrLayoutRenderer renderer, Action<string> log, ISrpHookBackend backend = null)
        {
            PipelineKind = SrpPipelineClassifier.ClassifyAsset(asset);
            this.host = host;
            this.asset = asset;
            this.renderer = renderer;
            this.log = log;
            try
            {
                if (PipelineKind == RenderPipelineKind.HighDefinition)
                {
                    hdData = asset.GetType().Assembly.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData");
                    var mode = hdData?.GetField("antialiasing");
                    antialiasing = SrpReflection.TryBindIntOrEnumField(mode);
                    if (antialiasing != null) noAntialiasing = Convert.ToInt32(Enum.Parse(mode.FieldType, "None"));
                }
                hooks = new SrpHookSet(backend, "xrlayout");
                var target = typeof(SrpSingleContextEyeSession).GetMethod("ExecuteCameras", BindingFlags.Instance | BindingFlags.NonPublic);
                var prefix = typeof(SrpXrLayoutStereoAdapter).GetMethod(nameof(BeforeCameras), BindingFlags.Static | BindingFlags.NonPublic);
                if (target == null || prefix == null || !target.DeclaringType.IsClass ||
                    target.ReturnType != typeof(SrpSingleContextOutcome) || !target.ReturnType.IsEnum)
                    throw new MissingMethodException("ExecuteCameras");
                hooks.Patch(target, prefix: prefix);
            }
            catch { Dispose(); throw; }
        }

        internal static bool BeforeCameras(StereoFrameExecutor frame, ISrpSingleContextStereoBridge bridge, Camera left, Camera right,
            ref SrpEyeView leftView, ref SrpEyeView rightView, bool privateLeft, Camera predictedLeft, Camera predictedRight,
            ref SrpSingleContextOutcome __result)
        {
            var adapter = frame.Host?.XrLayout;
            if (adapter == null || !frame.LayoutPairCurrent || !frame.SingleContextReady || bridge == null ||
                !ReferenceEquals(frame.Host.SingleContextBridge, bridge) || bridge.IsArmed || bridge.IsExpanding ||
                (frame.RequireEyeDepthTargets && adapter.UsesDepthlessStereoArray))
                return true;
            if (!adapter.TryDraw(left, right, ref leftView, ref rightView, predictedLeft, predictedRight, privateLeft))
            {
                // A lost asset or destroyed camera cannot safely be retried.
                if (!frame.LayoutPairCurrent || (adapter.LastRenderFaulted &&
                    (!UnityPipelineAccess.IsCurrent(adapter.asset) || !left || !right ||
                     left.targetTexture != leftView.Target || right.targetTexture != rightView.Target)))
                {
                    __result = SrpSingleContextOutcome.FailedMidPair;
                    return false;
                }
                return true;
            }
            __result = frame.LayoutPairCurrent ? SrpSingleContextOutcome.CompletedBothEyes :
                SrpSingleContextOutcome.FailedMidPair;
            return false;
        }

        static bool Matches(Camera camera, ref SrpEyeView eye) =>
            camera && eye.Target && eye.Target.IsCreated() && camera.targetTexture == eye.Target &&
#if UGEVR_UNITY53
            Unity53.Flat(eye.Target) &&
#else
            eye.Target.dimension == TextureDimension.Tex2D &&
#endif
            UnityValue.ExactFiniteMatrixEqual(camera.worldToCameraMatrix, eye.View) &&
            UnityValue.ExactFiniteMatrixEqual(camera.projectionMatrix, eye.Projection);

        internal bool TryDraw(Camera left, Camera right, ref SrpEyeView a, ref SrpEyeView b,
            Camera predictedLeft = null, Camera predictedRight = null, bool privateLeft = false)
        {
            if (disposed || drawing || renderer == null || !UnityPipelineAccess.IsCurrent(asset) ||
                !host.TryOwnLayout(left, right)) return false;
            drawing = true;
            try
            {
                if (!Matches(left, ref a) || !Matches(right, ref b) || a.Target == b.Target ||
                    left.nearClipPlane != right.nearClipPlane || left.farClipPlane != right.farClipPlane ||
                    a.Target.width != b.Target.width || a.Target.height != b.Target.height ||
                    a.Target.format != b.Target.format || a.Target.sRGB != b.Target.sRGB ||
                    a.Target.antiAliasing != 1 || b.Target.antiAliasing != 1 ||
                    (!ReferenceEquals(predictedLeft, null) && (!Matches(predictedLeft, ref a) || !Matches(predictedRight, ref b))))
                    return false;

                // The private HDRP TAA route verifies two independent camera
                // histories after ExecuteCameras. One XR camera cannot supply them.
                if (privateLeft && PipelineKind == RenderPipelineKind.HighDefinition)
                {
                    if (antialiasing == null) return false;
                    var data = left.GetComponent(hdData);
                    if (!data || antialiasing(data) != noAntialiasing) return false;
                }
                var target = left.targetTexture;
                var rect = left.rect;
                if (rect.x != 0 || rect.y != 0 || rect.width != 1 || rect.height != 1) return false;
                var occlusion = left.useOcclusionCulling;
                var fov = left.fieldOfView;
                float near = left.nearClipPlane, far = left.farClipPlane;
                bool complete;
                if (!host.LayoutAdmitted) return false;
                try { complete = renderer.Draw(left, ref a, ref b); }
                finally
                {
                    if (left)
                    {
                        left.targetTexture = target;
                        left.rect = rect;
                        left.useOcclusionCulling = occlusion;
                        if (left.fieldOfView != fov) left.fieldOfView = fov;
                        if (left.nearClipPlane != near) left.nearClipPlane = near;
                        if (left.farClipPlane != far) left.farClipPlane = far;
                        left.worldToCameraMatrix = a.View;
                        left.projectionMatrix = a.Projection;
                    }
                }
                if (complete && !disposed && host.LayoutAdmitted && host.Active && UnityPipelineAccess.IsCurrent(asset) &&
                    Matches(left, ref a) && Matches(right, ref b) && left.nearClipPlane == near &&
                    left.farClipPlane == far && right.nearClipPlane == near && right.farClipPlane == far &&
                    (ReferenceEquals(predictedLeft, null) || (Matches(predictedLeft, ref a) && Matches(predictedRight, ref b))))
                {
                    RecordPairCompleted();
                    return true;
                }
                Disarm("incomplete_pair");
            }
            catch (Exception error) { Disarm(error.GetType().Name); }
            finally
            {
                host.ReleaseLayout();
                drawing = false;
                if (disposed) ReleaseRenderer();
            }
            return false;
        }

        void Disarm(string reason)
        {
            disposed = true;
            LastRenderFaulted = true;
            RecordFallback();
            try { log?.Invoke("SRP_XRLAYOUT mode=FallbackSingleContext reason=" + reason); } catch { }
        }

        void ReleaseRenderer()
        {
            var current = renderer;
            renderer = null;
            try { current?.Dispose(); } catch { }
        }

        public void Dispose()
        {
            disposed = true;
            hooks?.Dispose();
            if (!drawing) ReleaseRenderer();
        }
    }
}
