using System;
using System.Collections.Generic;
using Ugevr;

namespace UnityEngine.Rendering.Universal
{
    sealed class UniversalRenderPipelineAsset { }
}

namespace UnityEngine.Rendering.HighDefinition
{
    sealed class HDRenderPipelineAsset { }
}

namespace PineDraw
{
    sealed class PineRenderPipelineAsset { }
}

namespace MoonSRP
{
    sealed class MoonRenderPipelineAsset { }
}

static class Program
{
    struct FakeScriptableRenderContext
    {
        public IntPtr NativePtr;
    }

    sealed class FakeCamera
    {
        public string Name;
        public delegate void CameraCallback(FakeCamera cam);
        public static CameraCallback onPreRender;
        public static CameraCallback onPostRender;

        public static void ResetCallbacks()
        {
            onPreRender = null;
            onPostRender = null;
        }
    }

    static class FakeGraphicsSettings
    {
        public static object currentRenderPipeline { get; set; }
    }

    static class FakeLegacyGraphicsSettings
    {
        public static object renderPipelineAsset { get; set; }
    }

    // Unity 2023+ / Unity 6 style RenderPipelineManager (context callbacks + camera callbacks)
    static class FakeUnity6RenderPipelineManager
    {
        public static event Action<FakeScriptableRenderContext, List<FakeCamera>> beginContextRendering;
        public static event Action<FakeScriptableRenderContext, List<FakeCamera>> endContextRendering;
        public static event Action<FakeScriptableRenderContext, FakeCamera> beginCameraRendering;
        static Action<FakeScriptableRenderContext, FakeCamera> endCamera;
        public static bool FailAdd, FailRemove;
        public static event Action<FakeScriptableRenderContext, FakeCamera> endCameraRendering
        {
            add
            {
                endCamera += value;
                if (FailAdd) throw new InvalidOperationException("end add");
            }
            remove
            {
                endCamera -= value;
                if (FailRemove) throw new InvalidOperationException("end remove");
            }
        }
        public static event Action activeRenderPipelineTypeChanged;

        public static void FireContextBegin(FakeScriptableRenderContext ctx, List<FakeCamera> cams)
            => beginContextRendering?.Invoke(ctx, cams);
        public static void FireContextEnd(FakeScriptableRenderContext ctx, List<FakeCamera> cams)
            => endContextRendering?.Invoke(ctx, cams);
        public static void FireCameraBegin(FakeScriptableRenderContext ctx, FakeCamera cam)
            => beginCameraRendering?.Invoke(ctx, cam);
        public static void FireCameraEnd(FakeScriptableRenderContext ctx, FakeCamera cam)
            => endCamera?.Invoke(ctx, cam);
        public static void FirePipelineTypeChanged()
            => activeRenderPipelineTypeChanged?.Invoke();

        public static bool HasRenderCallbacks =>
            beginContextRendering != null || endContextRendering != null ||
            beginCameraRendering != null || endCamera != null;

        public static bool HasAnySubscribers =>
            HasRenderCallbacks || activeRenderPipelineTypeChanged != null;
    }

    // Unity 2019-2022 style RenderPipelineManager (frame array callbacks + camera callbacks)
    static class FakeUnity2019RenderPipelineManager
    {
        public static event Action<FakeScriptableRenderContext, FakeCamera[]> beginFrameRendering;
        public static event Action<FakeScriptableRenderContext, FakeCamera[]> endFrameRendering;
        public static event Action<FakeScriptableRenderContext, FakeCamera> beginCameraRendering;
        public static event Action<FakeScriptableRenderContext, FakeCamera> endCameraRendering;

        public static void FireFrameBegin(FakeScriptableRenderContext ctx, FakeCamera[] cams)
            => beginFrameRendering?.Invoke(ctx, cams);
        public static void FireFrameEnd(FakeScriptableRenderContext ctx, FakeCamera[] cams)
            => endFrameRendering?.Invoke(ctx, cams);
        public static void FireCameraBegin(FakeScriptableRenderContext ctx, FakeCamera cam)
            => beginCameraRendering?.Invoke(ctx, cam);
        public static void FireCameraEnd(FakeScriptableRenderContext ctx, FakeCamera cam)
            => endCameraRendering?.Invoke(ctx, cam);

        public static bool HasAnySubscribers =>
            beginFrameRendering != null || endFrameRendering != null ||
            beginCameraRendering != null || endCameraRendering != null;
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    static void TestClassifier()
    {
        Assert(SrpPipelineClassifier.ClassifyAsset(null) == RenderPipelineKind.BuiltIn, "null -> BuiltIn");
        Assert(SrpPipelineClassifier.ClassifyAsset(new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset()) == RenderPipelineKind.Universal, "URP asset");
        Assert(SrpPipelineClassifier.ClassifyAsset(new UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset()) == RenderPipelineKind.HighDefinition, "HDRP asset");
        Assert(SrpPipelineClassifier.ClassifyAsset(new PineDraw.PineRenderPipelineAsset()) == RenderPipelineKind.CustomSrp, "PineDraw -> CustomSrp");
        Assert(SrpPipelineClassifier.ClassifyAsset(new MoonSRP.MoonRenderPipelineAsset()) == RenderPipelineKind.CustomSrp, "MoonSRP -> CustomSrp");
        Assert(SrpPipelineClassifier.ClassifyTypeName("UnityEngine.Rendering.LWRP.LightweightRenderPipelineAsset", "Unity.RenderPipelines.Lightweight.Runtime") == RenderPipelineKind.Universal, "LWRP -> Universal");
    }

    static void TestBuiltInDispatch()
    {
        FakeCamera.ResetCallbacks();
        FakeGraphicsSettings.currentRenderPipeline = null;

        var events = new List<SrpDispatchEvent>();
        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity6RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            Assert(choke.Descriptor.Kind == RenderPipelineKind.BuiltIn, "Built-in kind");
            Assert(!choke.Descriptor.UsesScriptableRenderContext, "Built-in does not use SRC");
            Assert(choke.Descriptor.HasCameraCallbacks, "Built-in has camera callbacks");

            choke.SetListener(e => events.Add(e));
            choke.Attach();

            Assert(!FakeUnity6RenderPipelineManager.HasRenderCallbacks, "Built-in must not subscribe SRP render callbacks");
            Assert(FakeUnity6RenderPipelineManager.HasAnySubscribers, "Built-in still listens to activeRenderPipelineTypeChanged");
            Assert(FakeCamera.onPreRender != null && FakeCamera.onPostRender != null, "Built-in subscribed Camera callbacks");

            var cam = new FakeCamera { Name = "Main" };
            FakeCamera.onPreRender(cam);
            FakeCamera.onPostRender(cam);

            Assert(events.Count == 2, "Expected 2 built-in events");
            Assert(events[0].Stage == SrpRenderStage.CameraBegin && ReferenceEquals(events[0].Camera, cam), "PreRender -> CameraBegin");
            Assert(events[1].Stage == SrpRenderStage.CameraEnd && ReferenceEquals(events[1].Camera, cam), "PostRender -> CameraEnd");
            Assert(choke.ActiveDepth == 0 && choke.MaxObservedDepth == 1, "Depth balanced");
        }

        Assert(FakeCamera.onPreRender == null && FakeCamera.onPostRender == null, "Built-in detached on Dispose");
    }

    static void TestUnity6UrpHdrpAndCustomSrpHotSwap()
    {
        FakeCamera.ResetCallbacks();
        var urp = new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset();
        var hdrp = new UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset();
        var pine = new PineDraw.PineRenderPipelineAsset();
        var moon = new MoonSRP.MoonRenderPipelineAsset();

        FakeGraphicsSettings.currentRenderPipeline = urp;
        var events = new List<SrpDispatchEvent>();

        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity6RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            choke.SetListener(e => events.Add(e));
            choke.Attach();

            Assert(choke.Descriptor.Kind == RenderPipelineKind.Universal, "URP kind");
            Assert(choke.Descriptor.HasContextCallbacks && choke.Descriptor.HasCameraCallbacks, "Unity 6 context + camera hooks");
            Assert(FakeCamera.onPreRender == null, "SRP must not attach Built-in camera hooks");

            var ctx = new FakeScriptableRenderContext { NativePtr = new IntPtr(0x1234) };
            var mainCam = new FakeCamera { Name = "Base" };
            var overlayCam = new FakeCamera { Name = "Overlay" };
            var camList = new List<FakeCamera> { mainCam, overlayCam };

            // URP stacked frame with nested overlay camera
            FakeUnity6RenderPipelineManager.FireContextBegin(ctx, camList);
            FakeUnity6RenderPipelineManager.FireCameraBegin(ctx, mainCam);
            FakeUnity6RenderPipelineManager.FireCameraBegin(ctx, overlayCam);
            FakeUnity6RenderPipelineManager.FireCameraEnd(ctx, overlayCam);
            FakeUnity6RenderPipelineManager.FireCameraEnd(ctx, mainCam);
            FakeUnity6RenderPipelineManager.FireContextEnd(ctx, camList);

            Assert(events.Count == 6, "Expected 6 URP events");
            Assert(choke.MaxObservedDepth == 3, "Frame(1) -> Base(2) -> Overlay(3)");
            Assert(choke.ActiveDepth == 0, "Depth returned to 0");
            Assert(!choke.LastFrameUsedFrameFallbackOnly, "Camera callbacks were seen");

            // Hot-swap to Custom SRP (PineDraw) that ONLY fires context begin/end (no camera callbacks)
            FakeGraphicsSettings.currentRenderPipeline = pine;
            FakeUnity6RenderPipelineManager.FireContextBegin(ctx, camList);
            FakeUnity6RenderPipelineManager.FireContextEnd(ctx, camList);

            Assert(choke.Descriptor.Kind == RenderPipelineKind.CustomSrp, "PineDraw classified as CustomSrp");
            Assert(choke.PipelineChangeCount == 1, "Pipeline hot-swap detected");
            Assert(choke.LastFrameUsedFrameFallbackOnly, "Detected Custom SRP frame-only fallback");
            Assert(events[events.Count - 1].PipelineKind == RenderPipelineKind.CustomSrp, "Event carries CustomSrp kind");

            // Hot-swap to HDRP and then MoonSRP
            FakeGraphicsSettings.currentRenderPipeline = hdrp;
            Assert(choke.RefreshDescriptor() && choke.Descriptor.Kind == RenderPipelineKind.HighDefinition, "HDRP swap");
            FakeGraphicsSettings.currentRenderPipeline = moon;
            Assert(choke.RefreshDescriptor() && choke.Descriptor.Kind == RenderPipelineKind.CustomSrp, "MoonSRP swap");

            // Hot-swap back to Built-in via activeRenderPipelineTypeChanged (no manual RefreshDescriptor, no old SRP callbacks)
            FakeGraphicsSettings.currentRenderPipeline = null;
            FakeUnity6RenderPipelineManager.FirePipelineTypeChanged();
            Assert(choke.Descriptor.Kind == RenderPipelineKind.BuiltIn, "Built-in swap via activeRenderPipelineTypeChanged");
            Assert(!FakeUnity6RenderPipelineManager.HasRenderCallbacks, "SRP render hooks detached after swap to Built-in");
            Assert(FakeCamera.onPreRender != null, "Built-in hooks attached after swap");
        }

        Assert(!FakeUnity6RenderPipelineManager.HasAnySubscribers, "All SRP hooks detached on Dispose");
        Assert(FakeCamera.onPreRender == null && FakeCamera.onPostRender == null, "All Built-in hooks detached on Dispose");
    }

    static void TestUnity2019FrameArrayAndLegacyProperty()
    {
        var pine = new PineDraw.PineRenderPipelineAsset();
        FakeLegacyGraphicsSettings.renderPipelineAsset = pine;
        int frameBegins = 0, camBegins = 0;

        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeLegacyGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity2019RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            Assert(choke.Descriptor.Kind == RenderPipelineKind.CustomSrp, "Legacy property CustomSrp");
            Assert(choke.Descriptor.HasFrameCallbacks && !choke.Descriptor.HasContextCallbacks, "2019 frame array hooks");

            choke.SetListener(e =>
            {
                if (e.Stage == SrpRenderStage.FrameBegin) ++frameBegins;
                if (e.Stage == SrpRenderStage.CameraBegin) ++camBegins;
            });
            choke.Attach();

            var ctx = new FakeScriptableRenderContext { NativePtr = new IntPtr(0x5678) };
            var cams = new[] { new FakeCamera { Name = "EyeL" } };
            FakeUnity2019RenderPipelineManager.FireFrameBegin(ctx, cams);
            FakeUnity2019RenderPipelineManager.FireCameraBegin(ctx, cams[0]);
            FakeUnity2019RenderPipelineManager.FireCameraEnd(ctx, cams[0]);
            FakeUnity2019RenderPipelineManager.FireFrameEnd(ctx, cams);

            Assert(frameBegins == 1 && camBegins == 1, "2019 frame + camera callbacks fired");
        }

        Assert(!FakeUnity2019RenderPipelineManager.HasAnySubscribers, "2019 hooks detached");
    }

    static void TestExceptionIsolation()
    {
        FakeGraphicsSettings.currentRenderPipeline = new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset();
        int faultsObserved = 0;

        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity6RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            choke.SetListener(
                _ => throw new InvalidOperationException("Simulated listener boom"),
                _ => ++faultsObserved);
            choke.Attach();

            var ctx = new FakeScriptableRenderContext();
            var cam = new FakeCamera { Name = "Main" };
            // Must NOT throw out of the Unity render callback!
            FakeUnity6RenderPipelineManager.FireCameraBegin(ctx, cam);
            FakeUnity6RenderPipelineManager.FireCameraEnd(ctx, cam);

            Assert(choke.FaultCount == 2 && faultsObserved == 2, "Both faults isolated");
            Assert(choke.LastException is InvalidOperationException, "LastException recorded");
            Assert(choke.ActiveDepth == 0, "Depth still balanced after listener exception");
        }
    }

    static void TestZeroAllocationHotPath()
    {
        FakeGraphicsSettings.currentRenderPipeline = new PineDraw.PineRenderPipelineAsset();
        var ctx = new FakeScriptableRenderContext { NativePtr = new IntPtr(0xBEEF) };
        var cam = new FakeCamera { Name = "StereoEye" };
        var camList = new List<FakeCamera> { cam };
        long totalEvents = 0;

        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity6RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            choke.SetListener(e => totalEvents += e.CameraCount);
            choke.Attach();

            // JIT warmup
            for (int i = 0; i < 10; ++i)
            {
                FakeUnity6RenderPipelineManager.FireContextBegin(ctx, camList);
                FakeUnity6RenderPipelineManager.FireCameraBegin(ctx, cam);
                FakeUnity6RenderPipelineManager.FireCameraEnd(ctx, cam);
                FakeUnity6RenderPipelineManager.FireContextEnd(ctx, camList);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i)
            {
                FakeUnity6RenderPipelineManager.FireContextBegin(ctx, camList);
                FakeUnity6RenderPipelineManager.FireCameraBegin(ctx, cam);
                FakeUnity6RenderPipelineManager.FireCameraEnd(ctx, cam);
                FakeUnity6RenderPipelineManager.FireContextEnd(ctx, camList);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert(after == before, "Expected 0 B hot-path allocations across 4,000 SRP callbacks, got " + (after - before));
            Assert(totalEvents == 4040, "Unexpected event count: " + totalEvents);
        }
    }

    static void TestAutomaticBuiltInSrpRecoveryWithoutOldCallbacks()
    {
        FakeCamera.ResetCallbacks();
        FakeGraphicsSettings.currentRenderPipeline = null;
        var events = new List<SrpDispatchEvent>();

        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity6RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            Assert(choke.HasPipelineTypeChangedEvent, "Unity 6 exposes activeRenderPipelineTypeChanged");
            choke.SetListener(e => events.Add(e));
            choke.Attach();

            // Built-in -> URP switch: old Built-in callbacks NEVER fire again, and caller does NOT call RefreshDescriptor().
            var urp = new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset();
            FakeGraphicsSettings.currentRenderPipeline = urp;
            FakeUnity6RenderPipelineManager.FirePipelineTypeChanged();

            Assert(FakeCamera.onPreRender == null && FakeCamera.onPostRender == null, "Built-in hooks detached automatically");
            Assert(FakeUnity6RenderPipelineManager.HasRenderCallbacks, "SRP hooks attached automatically");

            var ctx = new FakeScriptableRenderContext { NativePtr = new IntPtr(0xCAFE) };
            var cam = new FakeCamera { Name = "Main" };
            FakeUnity6RenderPipelineManager.FireCameraBegin(ctx, cam);
            FakeUnity6RenderPipelineManager.FireCameraEnd(ctx, cam);
            Assert(events.Count == 2 && events[0].PipelineKind == RenderPipelineKind.Universal, "URP events delivered after automatic switch");

            // URP -> Built-in switch: old SRP callbacks NEVER fire again, and caller does NOT call RefreshDescriptor().
            FakeGraphicsSettings.currentRenderPipeline = null;
            FakeUnity6RenderPipelineManager.FirePipelineTypeChanged();

            Assert(!FakeUnity6RenderPipelineManager.HasRenderCallbacks, "SRP render hooks detached automatically");
            Assert(FakeCamera.onPreRender != null && FakeCamera.onPostRender != null, "Built-in hooks re-attached automatically");

            FakeCamera.onPreRender(cam);
            FakeCamera.onPostRender(cam);
            Assert(events.Count == 4 && events[2].PipelineKind == RenderPipelineKind.BuiltIn, "Built-in events delivered after automatic switch back");
        }

        Assert(!FakeUnity6RenderPipelineManager.HasAnySubscribers, "All hooks including activeRenderPipelineTypeChanged detached on Dispose");
    }

    static void TestPollPipelineChangeFallbackWhenEventAbsent()
    {
        FakeCamera.ResetCallbacks();
        FakeLegacyGraphicsSettings.renderPipelineAsset = null;
        var events = new List<SrpDispatchEvent>();

        using (var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeLegacyGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity2019RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        }))
        {
            Assert(!choke.HasPipelineTypeChangedEvent, "Unity 2019 has no activeRenderPipelineTypeChanged");
            choke.SetListener(e => events.Add(e));
            choke.Attach();

            // Built-in -> Custom SRP switch without firing old Built-in callbacks; recovered via PollPipelineChange().
            var pine = new PineDraw.PineRenderPipelineAsset();
            FakeLegacyGraphicsSettings.renderPipelineAsset = pine;
            Assert(choke.PollPipelineChange(), "PollPipelineChange detected Built-in -> CustomSrp");
            Assert(!choke.PollPipelineChange(), "Second poll with unchanged asset returns false");
            Assert(FakeCamera.onPreRender == null && FakeUnity2019RenderPipelineManager.HasAnySubscribers, "Hooks migrated to 2019 SRP");

            var ctx = new FakeScriptableRenderContext();
            var cam = new FakeCamera { Name = "Eye" };
            FakeUnity2019RenderPipelineManager.FireCameraBegin(ctx, cam);
            FakeUnity2019RenderPipelineManager.FireCameraEnd(ctx, cam);
            Assert(events.Count == 2 && events[0].PipelineKind == RenderPipelineKind.CustomSrp, "CustomSrp events received");

            // Verify 0 B allocation on steady-state PollPipelineChange()
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i)
            {
                if (choke.PollPipelineChange()) throw new InvalidOperationException("Unexpected change");
            }
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert(after == before, "Expected 0 B allocated in PollPipelineChange(), got " + (after - before));
        }

        Assert(!FakeUnity2019RenderPipelineManager.HasAnySubscribers, "2019 hooks detached");
    }

    static void TestFailedSubscriptionCleanup()
    {
        FakeGraphicsSettings.currentRenderPipeline = null;
        using var choke = new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeUnity6RenderPipelineManager),
            CameraType = typeof(FakeCamera)
        });
        choke.Attach();
        FakeGraphicsSettings.currentRenderPipeline = new PineDraw.PineRenderPipelineAsset();
        FakeUnity6RenderPipelineManager.FailAdd = true;
        try { FakeUnity6RenderPipelineManager.FirePipelineTypeChanged(); }
        finally { FakeUnity6RenderPipelineManager.FailAdd = false; }
        Assert(choke.FaultCount == 1 && choke.LastException.Message == "end add", "Switch reports registration failure");
        Assert(!choke.IsAttached && !FakeUnity6RenderPipelineManager.HasAnySubscribers &&
            FakeCamera.onPreRender == null && FakeCamera.onPostRender == null, "Switch rolled back all hooks");

        choke.Attach();
        Assert(choke.IsAttached && FakeUnity6RenderPipelineManager.HasRenderCallbacks, "Retry after failed switch");
        FakeUnity6RenderPipelineManager.FailRemove = true;
        try
        {
            choke.Detach();
            throw new Exception("Expected a removal failure");
        }
        catch (InvalidOperationException ex) when (ex.Message == "end remove") { }
        finally { FakeUnity6RenderPipelineManager.FailRemove = false; }
        Assert(!choke.IsAttached && !FakeUnity6RenderPipelineManager.HasAnySubscribers, "Cleanup ran after a removal failure");
    }

    static int Main()
    {
        TestClassifier();
        TestBuiltInDispatch();
        TestUnity6UrpHdrpAndCustomSrpHotSwap();
        TestAutomaticBuiltInSrpRecoveryWithoutOldCallbacks();
        TestUnity2019FrameArrayAndLegacyProperty();
        TestPollPipelineChangeFallbackWhenEventAbsent();
        TestExceptionIsolation();
        TestFailedSubscriptionCleanup();
        TestZeroAllocationHotPath();
        Console.WriteLine("SrpDispatchChokepoint tests passed (all 4 pipelines + automatic Built-in<->SRP recovery + 0 B hot-path allocations).");
        return 0;
    }
}
