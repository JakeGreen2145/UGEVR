using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

static class DynamicEyeTargetsChecks
{
    sealed class NativeRenderTexture : RenderTexture
    {
        readonly IntPtr nativePtr;
        internal NativeRenderTexture(int width, int height, IntPtr ptr, bool srgb = true)
        {
            this.width = width;
            this.height = height;
            this.sRGB = srgb;
            this.created = true;
            nativePtr = ptr;
        }
        public override IntPtr GetNativeTexturePtr() => nativePtr;
    }

    sealed class RecordingAllocator
    {
        internal int Created, Released;
        int nextHandle = 100;

        internal EyeTargetSet Create(EyeTargetSize size)
        {
            ++Created;
            var set = new EyeTargetSet();
            set.Eyes[0] = new NativeRenderTexture(size.Width, size.Height, new IntPtr(nextHandle++), srgb: true);
            set.Eyes[1] = new NativeRenderTexture(size.Width, size.Height, new IntPtr(nextHandle++), srgb: true);
            return set;
        }

        internal void Release(EyeTargetSet set)
        {
            if (!set.Eyes[0].created || !set.Eyes[1].created) throw new InvalidOperationException("Double release");
            set.Eyes[0].created = set.Eyes[1].created = false;
            ++Released;
        }
    }

    sealed class FakeSpatialUpscaler : ISpatialUpscaler
    {
        internal bool Available = true;
        internal bool Succeed = true;
        internal int Calls;
        internal float LastSharpness;
        internal RenderTexture LastLeftSrc, LastRightSrc, LastLeftDst, LastRightDst;

        public bool IsAvailable => Available;

        public bool TryUpscalePair(RenderTexture leftSource, RenderTexture rightSource,
            RenderTexture leftDestination, RenderTexture rightDestination, float sharpness)
        {
            ++Calls;
            LastSharpness = sharpness;
            LastLeftSrc = leftSource;
            LastRightSrc = rightSource;
            LastLeftDst = leftDestination;
            LastRightDst = rightDestination;
            return Available && Succeed;
        }
    }

    static string NoEnv(string key) => null;

    public static void Run(Action<bool, string> check)
    {
        var previousDevice = SystemInfo.graphicsDeviceType;
        try
        {
            CheckConfigAndSelection(check);
            CheckNativeUpscalerAdapter(check);
            CheckCasPoolAndFallback(check);
            CheckSubRectMode(check);
        }
        finally
        {
            SystemInfo.graphicsDeviceType = previousDevice;
            Graphics.OnBlit = null;
            Graphics.Source = Graphics.Destination = null;
        }
    }

    static void CheckConfigAndSelection(Action<bool, string> check)
    {
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto, NoEnv) == DynamicResolutionUpscaler.Auto,
            "Default upscaler mode is Auto");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Bilinear, NoEnv) == DynamicResolutionUpscaler.Bilinear,
            "Explicit Bilinear preserved without env override");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "cas" : null) == DynamicResolutionUpscaler.Cas,
            "UGEVR_DYNRES_UPSCALER=cas overrides configured mode");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "SubRect" : null) == DynamicResolutionUpscaler.SubRect,
            "UGEVR_DYNRES_UPSCALER=SubRect overrides configured mode");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Auto,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "sub-rect" : null) == DynamicResolutionUpscaler.SubRect,
            "UGEVR_DYNRES_UPSCALER=sub-rect alias recognized");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Cas,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "bilinear" : null) == DynamicResolutionUpscaler.Bilinear,
            "UGEVR_DYNRES_UPSCALER=bilinear forces Bilinear");
        check(DynamicResolutionUpscalerConfig.ResolveMode(DynamicResolutionUpscaler.Cas,
                key => key == DynamicResolutionUpscalerConfig.EnvUpscaler ? "unknown-mode" : null) == DynamicResolutionUpscaler.Cas,
            "Unknown env override falls back to configured mode");
        check(DynamicResolutionUpscalerConfig.ResolveMode((DynamicResolutionUpscaler)99, NoEnv) == DynamicResolutionUpscaler.Auto,
            "Out-of-range configured enum falls back to Auto");

        check(DynamicResolutionUpscalerConfig.ClampSharpness(-0.5f) == 0f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(0f) == 0f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(0.6f) == 0.6f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(1.8f) == 1f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(float.NaN) == 0.6f &&
              DynamicResolutionUpscalerConfig.ClampSharpness(float.PositiveInfinity) == 0.6f,
            "Sharpness clamps to [0, 1] with 0.6 fallback for non-finite values");

        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, true, true) == DynamicResolutionUpscaler.Cas,
            "Auto chooses Cas on D3D11 when native upscaler is available");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, true, false, true) == DynamicResolutionUpscaler.Bilinear,
            "Auto falls back to Bilinear when native CAS export is unavailable");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Auto, false, true, true) == DynamicResolutionUpscaler.Bilinear,
            "Auto falls back to Bilinear on non-D3D11 graphics devices");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Cas, true, false, true) == DynamicResolutionUpscaler.Bilinear,
            "Explicit Cas falls back to Bilinear when native export is unavailable");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.Bilinear, true, true, true) == DynamicResolutionUpscaler.Bilinear,
            "Explicit Bilinear ignores available native CAS");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, true, true, true) == DynamicResolutionUpscaler.SubRect,
            "SubRect selected when allowed");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, true, true, false) == DynamicResolutionUpscaler.Cas,
            "SubRect falls back to Cas when sub-rect is disallowed on D3D11");
        check(DynamicResolutionUpscalerConfig.SelectEffective(DynamicResolutionUpscaler.SubRect, false, false, false) == DynamicResolutionUpscaler.Bilinear,
            "SubRect falls back to Bilinear when neither sub-rect nor CAS is available");
    }

    static void CheckNativeUpscalerAdapter(Action<bool, string> check)
    {
        // Unavailable export exceptions must fail closed to null without throwing.
        var missingExport = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => throw new EntryPointNotFoundException("missing"),
            () => new IntPtr(1),
            (s, a, b, sh, f) => 1,
            () => 0,
            (cb, id) => { });
        check(missingExport == null, "Missing native export degrades cleanly to null");

        var missingDll = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => throw new DllNotFoundException("missing"),
            () => new IntPtr(1),
            (s, a, b, sh, f) => 1,
            () => 0,
            (cb, id) => { });
        check(missingDll == null, "Missing native DLL degrades cleanly to null");

        int status = 0;
        int stagedCalls = 0, issuedEvents = 0, prewarmEvents = 0;
        int lastFlags0 = -1, lastFlags1 = -1;
        float lastSharp = -1f;
        var cbPtr = new IntPtr(0x1234);
        var upscaler = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => 1,
            () => cbPtr,
            (slot, src, dst, sh, flags) =>
            {
                if (slot == 2) return 1;
                ++stagedCalls;
                lastSharp = sh;
                if (slot == 0) lastFlags0 = flags;
                else if (slot == 1) lastFlags1 = flags;
                return 1;
            },
            () => status,
            (cb, id) =>
            {
                check(cb == cbPtr && (id == 0 || id == 1 || id == 2), "Native plugin event callback and slot match");
                if (id == 2)
                {
                    ++prewarmEvents;
                    status = 2; // Prewarm transitions Idle (0) -> Ready (2) on render thread.
                    return;
                }
                ++issuedEvents;
            });
        check(upscaler != null && upscaler.IsAvailable, "Healthy native CAS adapter reports available");

        var srcL = new NativeRenderTexture(700, 700, new IntPtr(10), srgb: true);
        var srcR = new NativeRenderTexture(700, 700, new IntPtr(11), srgb: false);
        var dstL = new NativeRenderTexture(1000, 1000, new IntPtr(20), srgb: true);
        var dstR = new NativeRenderTexture(1000, 1000, new IntPtr(21), srgb: false);

        // First call while Idle (0) must prewarm on render thread and return false so Bilinear populates this pair.
        // Simulate a native drain resetting status back to Idle BEFORE managed code ever observes Ready:
        // the next pair must re-issue prewarm instead of stranding CAS on Bilinear.
        bool dropFirstPrewarm = true;
        int status2 = 0, prewarms2 = 0, staged2 = 0;
        var drainRaceUpscaler = D3D11NativeSpatialUpscaler.TryCreateCustom(
            () => 1,
            () => cbPtr,
            (slot, src, dst, sh, flags) =>
            {
                if (slot != 2) ++staged2;
                return 1;
            },
            () => status2,
            (cb, id) =>
            {
                if (id == 2)
                {
                    ++prewarms2;
                    if (dropFirstPrewarm) { dropFirstPrewarm = false; status2 = 0; }
                    else status2 = 2;
                }
            });
        check(!drainRaceUpscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && prewarms2 == 1 && staged2 == 0,
            "First prewarm issued while Idle; drain resets status to Idle before Ready is observed");
        check(!drainRaceUpscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && prewarms2 == 2 && staged2 == 0,
            "Drain before managed observes Ready re-issues prewarm instead of stranding on Bilinear");
        check(drainRaceUpscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && staged2 == 2,
            "Adapter admits CAS cleanly once post-drain prewarm reaches Ready");

        // First call while Idle (0) must prewarm on render thread and return false so Bilinear populates this pair.
        check(!upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) &&
              prewarmEvents == 1 && stagedCalls == 0 && issuedEvents == 0,
            "First CAS call prewarms pipeline and falls back to Bilinear until native status is Ready");

        // Second call sees Ready (2) and admits CAS.
        check(upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) &&
              stagedCalls == 2 && issuedEvents == 2 &&
              lastFlags0 == 3 && lastFlags1 == 0 && lastSharp == 0.75f,
            "Native adapter stages both eyes with exact sRGB flags and issues both events after prewarm");

        // Post-drain Idle (0) reset must re-prewarm cleanly rather than stranding a retained adapter on Bilinear.
        status = 0;
        check(!upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && prewarmEvents == 2,
            "Post-drain Idle status triggers a fresh prewarm before re-admitting CAS");
        check(upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && stagedCalls == 4 && issuedEvents == 4,
            "Adapter resumes CAS once post-drain prewarm completes");

        // Runtime native fault must latch unavailable and fall back cleanly.
        status = -4;
        check(!upscaler.TryUpscalePair(srcL, srcR, dstL, dstR, 0.75f) && !upscaler.IsAvailable,
            "Native render-thread fault latches adapter unavailable for seamless Bilinear fallback");
    }

    static void CheckCasPoolAndFallback(Action<bool, string> check)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        var config = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
        var basis = new EyeTargetSize(1200, 900, "1", 4096);
        var allocator = new RecordingAllocator();
        var submission = allocator.Create(basis);
        var fakeCas = new FakeSpatialUpscaler();

        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        using (var pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.65f, fakeCas, allowSubRect: true))
        {
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.Cas && pool.Sharpness == 0.65f &&
                  !pool.IsSubRectMode && !pool.IsSubRectActive,
                "Auto resolves to Cas on D3D11 when native upscaler is available");
            pool.TryWriteScale(0.75f);
            pool.BeginPair(basis, 4096);
            check(pool.Current != null && pool.Size.Width == 900 && pool.Size.Height == 676,
                "CAS mode allocates scaled eye pair");
            pool.Current.ResolveTo(submission);
            check(fakeCas.Calls == 1 && fakeCas.LastSharpness == 0.65f && blits == 0 &&
                  fakeCas.LastLeftSrc == pool.Current.Eyes[0] && fakeCas.LastRightDst == submission.Eyes[1],
                "CAS resolve invokes native upscaler with zero Graphics.Blit calls");

            // 0 B steady-state allocation verification across 1,000 CAS resolves.
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                pool.BeginPair(basis, 4096);
                pool.Current.ResolveTo(submission);
            });
            check(fakeCas.Calls == 1001 && blits == 0, "1,000 steady-state CAS resolves allocated 0 B and issued 0 blits");

            // Seamless mid-run fallback to Bilinear if CAS fails.
            fakeCas.Succeed = false;
            pool.Current.ResolveTo(submission);
            check(blits == 2, "Failed CAS call seamlessly falls back to Bilinear Graphics.Blit on the same frame");
        }

        // Non-D3D11 must fall back to Bilinear even when native upscaler mock reports available.
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Null;
        fakeCas.Succeed = true;
        using (var nonD3d11 = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.Auto, 0.6f, fakeCas, allowSubRect: true))
        {
            check(nonD3d11.EffectiveUpscaler == DynamicResolutionUpscaler.Bilinear,
                "Auto falls back to Bilinear on non-D3D11 devices");
        }
    }

    static void CheckSubRectMode(Action<bool, string> check)
    {
        SystemInfo.graphicsDeviceType = GraphicsDeviceType.Direct3D11;
        var config = VrPerformanceConfig.Resolve(true, minScale: 0.7f, maxScale: 1.2f, getEnv: NoEnv);
        var basis = new EyeTargetSize(1200, 900, "1", 4096);
        var allocator = new RecordingAllocator();
        int blits = 0;
        Graphics.OnBlit = (src, dst, scale, offset) => { ++blits; };

        using (var pool = new DynamicEyeTargets(config.Dynamic, 16, allocator.Create, allocator.Release,
            DynamicResolutionUpscaler.SubRect, 0.6f, null, allowSubRect: true))
        using (var host = new VrPerformancePresetHost(config, () => null, eyeScale: pool))
        {
            check(pool.EffectiveUpscaler == DynamicResolutionUpscaler.SubRect && pool.IsSubRectMode &&
                  !pool.IsSubRectActive, "SubRect initializes without active scaling at 1.0x");
            pool.BeginPair(basis, 4096);
            check(allocator.Created == 0 && pool.Current == null && !pool.IsSubRectActive &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "SubRect allocates zero intermediate RTs at native 1.0x");

            // Drive sustained frame pressure down to 0.70x floor.
            for (int i = 0; i < 400; ++i)
            {
                host.CompletedPair(25f);
                pool.BeginPair(basis, 4096);
            }
            check(allocator.Created == 0 && allocator.Released == 0 && pool.Current == null && blits == 0,
                "SubRect reaches 0.70x floor with zero RT allocations and zero blits");
            check(pool.IsSubRectActive && pool.ActiveSubRectWidth == 840 && pool.ActiveSubRectHeight == 630 &&
                  Math.Abs(pool.ActiveViewportRect.width - 0.7f) < 0.001f &&
                  Math.Abs(pool.ActiveViewportRect.height - 0.7f) < 0.001f &&
                  pool.ActivePixelRect.x == 0f && pool.ActivePixelRect.y == 0f &&
                  pool.ActivePixelRect.width == 840f && pool.ActivePixelRect.height == 630f,
                "SubRect computes exact [0, 0, scaledW, scaledH] pixelRect and normalized viewport bounds");

            // 0 B steady-state allocation verification across 1,000 SubRect feedback + selection ticks.
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                host.CompletedPair(i < 300 ? 25f : 4f);
                pool.BeginPair(basis, 4096);
                var vp = pool.ActiveViewportRect;
                var px = pool.ActivePixelRect;
                if (vp.width <= 0f || px.width <= 0f) throw new InvalidOperationException("Invalid sub-rect");
            });
            check(allocator.Created == 0 && blits == 0 && !pool.IsSubRectActive &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "SubRect recovers cleanly to 1.0x (clamping supersample >1.0) with 0 B allocated and 0 RTs created");

            // Verify supersampling request >1.0 never exceeds base RT dimensions.
            check(pool.TryWriteScale(1.15f), "SubRect accepts controller supersample write within configured bounds");
            pool.BeginPair(basis, 4096);
            check(!pool.IsSubRectActive && pool.Size == basis &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "SubRect clamps >1.0 scale safely to base target dimensions");

            // Verify Dispose cleanly resets SubRect state.
            check(pool.TryWriteScale(0.75f), "Stage 0.75x sub-rect");
            pool.BeginPair(basis, 4096);
            check(pool.IsSubRectActive, "SubRect active at 0.75x before dispose");
            pool.Dispose();
            check(!pool.IsSubRectActive && pool.ActiveSubRectWidth == 0 && pool.ActiveSubRectHeight == 0 &&
                  pool.ActiveViewportRect.width == 1f && pool.ActiveViewportRect.height == 1f,
                "Disposing SubRect resets viewport state cleanly to (0, 0, 1, 1)");
        }

        CheckSingleContextSubRect(check);
    }

    sealed class FakeUrpAdditionalData : Component
    {
        public enum CameraRenderType { Base, Overlay }
        public CameraRenderType renderType => CameraRenderType.Base;
        public System.Collections.Generic.List<Camera> cameraStack { get; } = new System.Collections.Generic.List<Camera>();
        public bool renderPostProcessing => false;
        public bool m_RenderShadows = true;
    }

    static void CheckSingleContextSubRect(Action<bool, string> check)
    {
        var source = new Camera
        {
            rect = new Rect(0f, 0f, 0.7f, 0.7f),
            depth = 0f,
            nearClipPlane = 0.1f,
            farClipPlane = 100f
        };
        var data = new FakeUrpAdditionalData();
        source.AttachedComponents = new Component[] { data };
        var rightTarget = new NativeRenderTexture(1000, 1000, new IntPtr(77), srgb: true);

        using (var secondary = new SrpSecondaryEyeCamera(RenderPipelineKind.Universal, typeof(FakeUrpAdditionalData)))
        {
            check(secondary.IsValid, "Secondary SRP camera initializes for SubRect single-context check");
            Camera eye1;
            check(secondary.Prepare(source, rightTarget, new Vector3(0, 0, 0), new Quaternion(0, 0, 0, 1),
                    Matrix4x4.identity, Matrix4x4.identity, requireNoPostProcessing: true,
                    disableOcclusionCulling: false, out eye1) && eye1 != null,
                "Secondary SRP camera prepares Eye 1 cleanly");
            check(UnityValue.Same(eye1.rect, source.rect),
                "Single-context Eye 1 inherits Eye 0 SubRect viewport exactly");
            secondary.ReleaseTarget();
            check(eye1.targetTexture == null &&
                  eye1.rect.x == 0f && eye1.rect.y == 0f && eye1.rect.width == 1f && eye1.rect.height == 1f,
                "Single-context ReleaseTarget resets Eye 1 viewport cleanly to (0, 0, 1, 1)");
        }
    }
}
