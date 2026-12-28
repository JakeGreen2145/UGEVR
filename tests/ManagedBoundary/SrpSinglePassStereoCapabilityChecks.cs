using System;
using System.Reflection;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using Mode = Ugevr.SrpXrLayoutStereoMode;
using Detector = Ugevr.SrpSinglePassStereoCapabilityDetector;

namespace UnityEngine
{
    public struct Color32 { public byte r, g, b, a; }
    public struct RenderTextureDescriptor { public int width; }
    public partial class RenderTexture
    {
        public RenderTextureDescriptor descriptor => new RenderTextureDescriptor { width = width };
    }
    public partial class Camera
    {
        internal int CullReads;
        public bool TryGetCullingParameters(out LayoutCull value)
        {
            value = new LayoutCull { Stamp = ++CullReads, cullingOptions = (LayoutOptions)127 };
            return true;
        }
    }
    public enum LayoutOptions { None }
    public struct LayoutCull
    {
        public int Stamp;
        public Matrix4x4 stereoViewMatrix { get; set; }
        public Matrix4x4 stereoProjectionMatrix { get; set; }
        public float stereoSeparationDistance { get; set; }
        public float shadowDistance { get; set; }
        public LayoutOptions cullingOptions { get; set; }
    }
}

static class SrpSinglePassStereoCapabilityChecks
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var pipeline in new[] { RenderPipelineKind.Universal, RenderPipelineKind.HighDefinition })
        foreach (string version in new[] { "2022.3.21f1", "6000.0.1f1", "6000.3.1f1" })
        foreach (string api in new[] { "Direct3D11", "Direct3D12", "Vulkan" })
        {
            bool frame = api == "Vulkan";
            XrLayoutDecision Decide(string value, bool bound = true, bool arrays = true,
                bool shaders = true, bool verified = true) =>
                Detector.DecideLayout(Detector.ReadRequest(key => key == "UGEVR_SRP_XRLAYOUT_MODE" ? value : "off"),
                    pipeline, version, !frame, frame, api, bound, arrays, shaders, verified);
            check(Decide(null).Mode == Mode.SinglePassInstanced && Decide(" SPI ").Mode == Mode.SinglePassInstanced,
                "Auto and explicit SPI require complete evidence");
            check(Decide("spi", shaders: false).Mode == Mode.MultiPassSharedCull &&
                Decide("auto", shaders: false).Reason == "shader_variants_unproven", "Stripped shaders refuse SPI");
            check(Decide("auto", verified: false).Mode == Mode.MultiPassSharedCull &&
                Decide("spi", arrays: false).Mode == Mode.MultiPassSharedCull, "No SPI on keyword evidence alone");
            check(Decide("multipass").Mode == Mode.MultiPassSharedCull &&
                Decide("multipass", bound: false).Mode == Mode.FallbackSingleContext, "Multipass needs XRLayout");
            check(Decide("off").Mode == Mode.FallbackSingleContext && Decide("invalid").Reason == "invalid_override" &&
                Decide("").Mode == Mode.FallbackSingleContext, "Off and malformed settings fail closed");
        }
        check(Detector.DecideLayout(XrLayoutRequest.Auto, RenderPipelineKind.Universal, "2019.4.40f1",
            true, false, "Direct3D11", true, true, true, true).Mode == Mode.FallbackSingleContext, "Legacy SRP");
        check(Detector.DecideLayout(XrLayoutRequest.Auto, RenderPipelineKind.HighDefinition, "6000.1.1f1",
            true, false, "Vulkan", true, true, true, true).Mode == Mode.FallbackSingleContext, "Unsupported desktop API");
        check(Detector.DecideLayout(XrLayoutRequest.Auto, RenderPipelineKind.CustomSrp, "6000.1.1f1",
            true, false, "Direct3D11", true, true, true, true).Mode == Mode.FallbackSingleContext, "Custom layout");
        var shaders = new HdrpStereoProbeInput
        {
            KeywordApiAvailable = true, HasGlobalStereoInstancingKeyword = true, XrMaxViews = 2
        };
        check(!Detector.CanProbeSlices(RenderPipelineKind.Universal, shaders), "Global keyword alone is insufficient");
        shaders.HasDefaultShader = shaders.DefaultShaderSupportsStereoInstancing = true;
        shaders.InspectedSceneShaders = 2;
        shaders.StereoInstancingSceneShaders = 1;
        check(!Detector.CanProbeSlices(RenderPipelineKind.HighDefinition, shaders), "Mixed stripped and instanced scene shaders");
        shaders.IsHdrp = shaders.IsUnity6 = shaders.IsD3D11 = shaders.Supports2DArray = true;
        shaders.MultiPassRequested = shaders.SpiRequested = true;
        check(HdrpStereoCapability.Evaluate(HdrpStereoCapability.FrameProbe(shaders)).Route ==
            HdrpStereoRoute.MultiPassXrLayout, "Frame refuses partial shader support");
        shaders.StereoInstancingSceneShaders = 2;
        check(HdrpStereoCapability.Evaluate(HdrpStereoCapability.FrameProbe(shaders)).SpiAdmitted,
            "Frame admits a complete shader set for a private trial");
        check(Detector.CanProbeSlices(RenderPipelineKind.HighDefinition, shaders), "All scene shaders eligible for slice trial");
        shaders.XrMaxViews = 1;
        check(!Detector.CanProbeSlices(RenderPipelineKind.HighDefinition, shaders) &&
            Detector.CanProbeSlices(RenderPipelineKind.Universal, shaders), "Only HDRP requires ShaderConfig max views");

        var pixels = new Color32[64];
        var other = new Color32[64];
        pixels[0].r = 95;
        other[0].r = 95;
        check(!Detector.DistinctSlices(pixels, other), "Duplicated eye fails closed");
        other[1].b = other[2].b = other[3].b = 32;
        check(Detector.DistinctSlices(pixels, other), "Multiple differing samples");

        var blank = new Color32[64];
        check(!Detector.DistinctSlices(blank, other) && !Detector.DistinctSlices(other, blank),
            "Neither a blank left nor a blank right can verify SPI");
        for (int i = 0; i < pixels.Length; ++i) pixels[i].r = 95;
        for (int i = 0; i < 2; ++i)
            check(!Detector.DistinctSlices(pixels, blank), "Uniform frames never authorize a submission");

        CheckLayoutSafety(check);
        foreach (bool spi in new[] { false, true })
        foreach (bool universal in new[] { false, true })
        {
            Exercise<Info14, View5>(check, spi, universal);
            Exercise<Info14, View7>(check, spi, universal);
            Exercise<Info17, View8>(check, spi, universal);
        }
        bool rejected = false;
        try { Bind<BadInfo, View5>(false); }
        catch (TargetInvocationException e) { rejected = e.InnerException is MissingFieldException; }
        check(rejected, "Refuse incorrectly typed layout fields");
        rejected = false;
        try { Bind<Info14, int>(false); }
        catch (TargetInvocationException e) { rejected = e.InnerException is MissingMethodException; }
        check(rejected, "Refuse unknown view constructor");
        Ownership(check, false);
        Ownership(check, true);
        Ownership(check, true, true);
    }

#pragma warning disable CS0649 // Unity package fields are populated by the generated setters.
    struct Info14
    {
        public RenderTargetIdentifier renderTarget;
        public RenderTextureDescriptor renderTargetDesc;
        public LayoutCull cullingParameters;
        public int multipassId, cullingPassId;
    }

    struct Info17
    {
        public RenderTargetIdentifier renderTarget;
        public RenderTextureDescriptor renderTargetDesc;
        public LayoutCull cullingParameters;
        public int multipassId, cullingPassId, renderTargetScaledWidth, renderTargetScaledHeight;
        public bool isLastCameraPass;
    }

    struct BadInfo { public bool cullingParameters; }
#pragma warning restore CS0649

    readonly struct View5
    {
        internal readonly int Slice;
        internal View5(Matrix4x4 p, Matrix4x4 v, Rect rect, Mesh mesh, int slice) { Slice = slice; }
    }
    readonly struct View7
    {
        internal readonly int Slice;
        internal View7(Matrix4x4 p, Matrix4x4 v, Matrix4x4 prev, bool valid, Rect rect, Mesh mesh, int slice)
        { Slice = valid ? -1 : slice; }
    }
    readonly struct View8
    {
        internal readonly int Slice;
        internal View8(Matrix4x4 p, Matrix4x4 v, Matrix4x4 prev, bool valid, Rect rect, Mesh mesh, Mesh visible, int slice)
        { Slice = valid || visible != null ? -1 : slice; }
    }

    class Pass<T, V>
    {
        static readonly Pass<T, V>[] pool = { new Pass<T, V>(), new Pass<T, V>() };
        static int next;
        internal T Info;
        internal V First, Last;
        internal int viewCount { get; private set; }
        internal bool enabled => viewCount > 0;
        internal RenderTargetIdentifier renderTarget => default;
        internal void StartSinglePass(CommandBuffer command) { }
        internal bool Universal;
        internal static Pass<T, V> CreateDefault(T info)
        {
            var pass = pool[next++ & 1];
            pass.viewCount = 0;
            pass.Info = info;
            pass.Universal = false;
            return pass;
        }
        internal void AddView(V view)
        {
            if (viewCount++ == 0) First = view;
            Last = view;
        }
        public virtual void Release() { }
    }

    sealed class UniversalPass<T, V> : Pass<T, V>
    {
        internal static Pass<T, V> Create(T info)
        {
            var result = CreateDefault(info);
            result.Universal = true;
            return result;
        }
    }

    sealed class Layout<T, V>
    {
        internal Pass<T, V> First, Last;
        internal void AddCamera(Camera camera, bool xr) { }
        internal void AddPass(Camera camera, Pass<T, V> pass)
        {
            if (First == null) First = pass;
            Last = pass;
        }
    }

    static class SystemFixture<T, V>
    {
        static readonly Layout<T, V> layout = new Layout<T, V>();
        internal static Layout<T, V> NewLayout()
        {
            layout.First = layout.Last = null;
            return layout;
        }
        internal static int Ends;
        internal static object s_Display = new object();
        internal static float GetRenderViewportScale() { s_Display.GetType(); return 1; }
        internal static void EndLayout() { ++Ends; }
    }

    static void CheckLayoutSafety(Action<bool, string> check)
    {
        var bindings = Bind<Info17, View8>(true);
        foreach (var hook in new[] { bindings.AddCamera, bindings.Starts[0], bindings.EndLayout })
            check(hook.ReturnType == typeof(void) && hook.DeclaringType.IsClass &&
                hook.Name != "get_renderTarget", "Only class or static void XR hooks are admitted");
        bool refused = false;
        try
        {
            XrLayoutBindings.RequireHook(typeof(Pass<Info17, View8>).GetMethod("get_renderTarget",
                BindingFlags.NonPublic | BindingFlags.Instance));
        }
        catch (InvalidOperationException) { refused = true; }
        check(refused, "Cannot register a struct-returning XR target getter");
        SystemFixture<Info17, View8>.s_Display = null;
        try
        {
            refused = false;
            try { Bind<Info17, View8>(true); }
            catch (InvalidOperationException e) { refused = e.Message == "urp_xr_display_unavailable"; }
            check(refused, "Missing URP display refuses synthetic passes before layout creation");
            int before = SystemFixture<Info17, View8>.Ends;
            try
            {
                using (bindings.Scope)
                {
                    bindings.Scope.Enter();
                    bindings.ViewportScale();
                }
            }
            catch (NullReferenceException) { }
            check(SystemFixture<Info17, View8>.Ends == before + 1 && !bindings.Scope.Ended,
                "Lost URP display closes an abandoned layout without crediting a completed draw");
            using (bindings.Scope)
            {
                bindings.Scope.Enter();
                SystemFixture<Info17, View8>.EndLayout();
                bindings.Scope.OnEnd();
            }
            check(SystemFixture<Info17, View8>.Ends == before + 2 && bindings.Scope.Ended,
                "Pipeline-owned EndLayout runs exactly once");
        }
        finally { SystemFixture<Info17, View8>.s_Display = new object(); }
    }

    static XrLayoutBindings Bind<T, V>(bool universal) =>
        XrLayoutBindings.Bind(typeof(SystemFixture<T, V>), typeof(Layout<T, V>), typeof(Pass<T, V>),
            typeof(T), typeof(V), typeof(LayoutCull), universal ? typeof(UniversalPass<T, V>) : null);

    static int Slice(object view) => view is View5 a ? a.Slice : view is View7 b ? b.Slice : ((View8)view).Slice;

    static void Exercise<T, V>(Action<bool, string> check, bool spi, bool universal)
    {
        var bindings = Bind<T, V>(universal);
        var camera = new Camera();
        var left = Target();
        var right = Target();
        var array = Target();
        array.dimension = TextureDimension.Tex2DArray;
        var passes = new XrLayoutPasses(spi, (layout, pass) => bindings.Register(layout, camera, pass), bindings.Release);
        Layout<T, V> Draw()
        {
            var layout = SystemFixture<T, V>.NewLayout();
            using (passes)
            {
                bindings.Cull(camera, default, default, .064f, true, true);
                passes.Build(bindings, left, right, array, new RenderTargetIdentifier(array),
                    default, default, null, default, default, null);
                passes.Register(layout);
                passes.ObserveStart(layout.First);
                if (passes.Consumed != spi) throw new Exception("Incomplete target accounting");
                passes.ObserveStart(layout.Last);
                if (!passes.Consumed) throw new Exception("Missing pair");
                SystemFixture<T, V>.EndLayout();
            }
            return layout;
        }
        var pair = Draw();
        check(ReferenceEquals(pair.First, pair.Last) == spi && pair.First.Universal == universal &&
            pair.Last.Universal == universal && Slice(pair.First.First) == 0 && Slice(pair.Last.Last) == (spi ? 1 : 0),
            "Pass factory, view count and slice topology");
        void Validate(object boxed, int eye, RenderTexture target)
        {
            if (boxed is Info17 modern)
            {
                check(modern.isLastCameraPass == (spi || eye == 1) && modern.renderTargetScaledWidth == 96 &&
                    modern.renderTargetScaledHeight == 64, "Scaled dimensions and final camera marker");
                boxed = new Info14 { renderTarget = modern.renderTarget, renderTargetDesc = modern.renderTargetDesc,
                    cullingParameters = modern.cullingParameters, multipassId = modern.multipassId, cullingPassId = modern.cullingPassId };
            }
            var info = (Info14)boxed;
            check(info.renderTarget.Texture == target && info.renderTargetDesc.width == 96 && info.multipassId == eye &&
                info.cullingPassId == 0 && info.cullingParameters.Stamp == 1 &&
                info.cullingParameters.stereoSeparationDistance == .064f && (int)info.cullingParameters.cullingOptions == 53,
                "Separate targets share one culling snapshot");
        }
        Validate(pair.First.Info, 0, spi ? array : left);
        Validate(pair.Last.Info, spi ? 0 : 1, spi ? array : right);
        for (int i = 0; i < 128; ++i) Draw();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; ++i) Draw();
        check(GC.GetAllocatedBytesForCurrentThread() == start, "Steady-state pass construction and registration allocate zero bytes");
    }

    static RenderTexture Target() => new RenderTexture { width = 96, height = 64 };
    sealed class MockUniversalRenderPipelineAsset { }

    sealed class Renderer : IXrLayoutRenderer, ISrpHookBackend
    {
        internal SrpCoordinatorRuntimeHost Host;
        internal int Draws, Patches, Disposals;
        internal bool Throw, Incomplete, Exclusive;
        public bool SinglePass { get; set; }
        public Mode Mode { get; set; } = Mode.MultiPassSharedCull;
        public bool Draw(Camera camera, ref SrpEyeView left, ref SrpEyeView right)
        {
            ++Draws;
            Exclusive = Host.LayoutOwned && !Host.TryOwnLayout(camera) && !Host.CullBridgeReady &&
                !Host.ShadowBridgeReady && Host.SingleContextBridge == null &&
                !Host.BeginEye(0, camera, 1, 0, 0, 0, false, false).Active;
            camera.targetTexture = null;
            camera.useOcclusionCulling = false;
            camera.rect = default;
            camera.projectionMatrix = default;
            if (Throw) throw new InvalidOperationException("draw");
            return !Incomplete;
        }
        public void Dispose() => ++Disposals;
        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            if (target.Name != "ExecuteCameras" || prefix == null || target.DeclaringType.IsValueType)
                throw new Exception("Unexpected patch");
            ++Patches;
        }
        public void Unpatch(MethodInfo target) => --Patches;
    }

    struct CullContext
    {
        public int Cull(ref LayoutCull cull) => cull.Stamp;
    }

    struct CameraData { public Camera camera { get; set; } }

    sealed class Pipeline
    {
        public void Render(CullContext context, Camera[] cameras) { }
        static void RenderSingleCamera(CullContext context, ref CameraData data)
        {
            data.camera.TryGetCullingParameters(out var cull);
            context.Cull(ref cull);
        }
    }

    sealed class ReuseHooks : ISrpHookBackend
    {
        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            if (transpiler == null) return;
            var call = new HarmonyLib.CodeInstruction(System.Reflection.Emit.OpCodes.Call, typeof(CullContext).GetMethod("Cull"));
            transpiler.Invoke(null, new object[] { new[] { call } });
        }
        public void Unpatch(MethodInfo target) { }
    }

    static void Ownership(Action<bool, string> check, bool exception, bool withReuse = false)
    {
        var previous = GraphicsSettings.currentRenderPipeline;
        try
        {
            var asset = new MockUniversalRenderPipelineAsset();
            GraphicsSettings.currentRenderPipeline = asset;
            var shadows = new SrpCoordinatorConfig(true, false, false, true);
            using (var onlyShadows = SrpCoordinatorRuntimeHost.CreateForUnity(shadows))
            {
                var blocked = new Renderer();
                onlyShadows.AttachLayout(asset, blocked, blocked);
                check(shadows.SingleContextStereo && !shadows.SharedStereoCulling && onlyShadows.XrLayout == null &&
                    blocked.Patches == 0 && blocked.Disposals == 1, "Shadow reuse alone cannot authorize XRLayout");
            }
            var config = new SrpCoordinatorConfig(true, false, true, false);
            using var reuse = withReuse ? SrpStereoReuseInstaller.TryInstall(
                new PipelineCapabilities(asset, RenderPipelineKind.Universal, true), config, false,
                hookBackendOverride: new ReuseHooks(), urpPipelineTypeOverride: typeof(Pipeline),
                scriptableRenderContextTypeOverride: typeof(CullContext), cullingResultsTypeOverride: typeof(int),
                cullingParametersTypeOverride: typeof(LayoutCull)) : null;
            using var host = SrpCoordinatorRuntimeHost.CreateForUnity(config, reuse);
            check(host.SingleContextStereoReady == withReuse, "Expected fallback bridge at startup");
            var left = new Camera { targetTexture = Target(), rect = new Rect(0, 0, 1, 1), useOcclusionCulling = true };
            var right = new Camera { targetTexture = Target() };
            var a = new SrpEyeView(left, left.targetTexture, left.projectionMatrix, null);
            var b = new SrpEyeView(right, right.targetTexture, right.projectionMatrix, null);
            var bounds = EyeProjection.FromOpenVrRaw(-1, 1, -1, 1, .05, 100);
            var fake = new Renderer { Host = host };
            host.AttachLayout(asset, fake, fake);
            var adapter = host.XrLayout;
            using (var frame = new StereoFrameExecutor(host, left,
                new RigidPose(new Position(-.03, 0, 0), Orientation.Identity), bounds,
                new RigidPose(new Position(.03, 0, 0), Orientation.Identity), bounds))
            {
                var bridge = host.SingleContextBridge;
                var outcome = SrpSingleContextOutcome.NotAttempted;
                check(ReferenceEquals(bridge, adapter) != withReuse && frame.SingleContextReady &&
                    !SrpXrLayoutStereoAdapter.BeforeCameras(frame, bridge, left, right, ref a, ref b,
                        false, null, null, ref outcome) && outcome == SrpSingleContextOutcome.CompletedBothEyes,
                    "XRLayout runs at the prepared camera boundary even without legacy cull hooks");
                left.rect = new Rect(0, 0, .5f, 1);
                check(SrpXrLayoutStereoAdapter.BeforeCameras(frame, bridge, left, right, ref a, ref b,
                    false, null, null, ref outcome) && fake.Draws == 1 && !host.LayoutOwned,
                    "Unsupported viewport retains original render path");
                left.rect = new Rect(0, 0, 1, 1);
                var depthFrame = frame;
                depthFrame.RequireEyeDepthTargets = true;
                fake.SinglePass = true;
                fake.Mode = Mode.MultiPassSharedCull;
                check(SrpXrLayoutStereoAdapter.BeforeCameras(depthFrame, bridge, left, right, ref a, ref b,
                    false, null, null, ref outcome) && fake.Draws == 1 && !host.LayoutOwned,
                    "OpenXR explicit depth submission excludes unverified pending SPI candidates even when Mode reports multipass");
                fake.Mode = Mode.SinglePassInstanced;
                check(SrpXrLayoutStereoAdapter.BeforeCameras(depthFrame, bridge, left, right, ref a, ref b,
                    false, null, null, ref outcome) && fake.Draws == 1 && !host.LayoutOwned,
                    "OpenXR explicit depth submission excludes verified depthless coordinated SPI");
                fake.SinglePass = false;
                fake.Mode = Mode.MultiPassSharedCull;
                check(!SrpXrLayoutStereoAdapter.BeforeCameras(depthFrame, bridge, left, right, ref a, ref b,
                    false, null, null, ref outcome) && fake.Draws == 2 && !host.LayoutOwned,
                    "OpenXR explicit depth submission keeps direct-target coordinated multipass eligible");
                check(adapter.TryDraw(left, right, ref a, ref b) && fake.Exclusive && fake.Patches == 1 &&
                    !host.LayoutOwned && left.targetTexture == a.Target && left.useOcclusionCulling && left.rect.width == 1,
                    "Exclusive draw restores borrowed camera and host");
                for (int i = 0; i < 128; ++i) adapter.TryDraw(left, right, ref a, ref b);
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1024; ++i)
                    if (!adapter.TryDraw(left, right, ref a, ref b)) throw new Exception("Unexpected fallback");
                check(GC.GetAllocatedBytesForCurrentThread() == start, "Ownership and camera restoration allocate zero bytes");
                fake.Throw = exception;
                fake.Incomplete = !exception;
                int draws = fake.Draws;
                check(SrpXrLayoutStereoAdapter.BeforeCameras(frame, bridge, left, right, ref a, ref b,
                    false, null, null, ref outcome) && !host.LayoutOwned && host.SingleContextStereoReady == withReuse &&
                    !adapter.TryDraw(left, right, ref a, ref b) && fake.Draws == draws + 1 && fake.Disposals == 1 &&
                    adapter.Mode == Mode.FallbackSingleContext && host.Active && left.targetTexture == a.Target,
                    "First exception or incomplete pair permanently disarms the layout");
                if (withReuse)
                {
                    check(host.SingleContextBridge == bridge && bridge.Arm(left, right) && host.CullBridgeReady,
                        "Original bridge and cull hooks rearm on the failed pair");
                    bridge.Disarm();
                }
                using var eye = host.BeginEye(0, left, 1, 0, 0, 0, false, false);
                check(eye.Active && !host.TryOwnLayout(left), "Reuse owns fallback eye exclusively");
            }
            check(fake.Patches == 0 && fake.Disposals == 1, "Unpatch and release once");
        }
        finally { GraphicsSettings.currentRenderPipeline = previous; }
    }
}
