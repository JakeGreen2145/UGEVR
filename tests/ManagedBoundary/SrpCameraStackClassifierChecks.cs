using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpCameraStackClassifierChecks
{
    enum MockCameraRenderType
    {
        Base = 0,
        Overlay = 1
    }

    sealed class MockUniversalAdditionalCameraData
    {
        public MockCameraRenderType renderType { get; set; }
        public List<Camera> cameraStack { get; } = new List<Camera>();
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Fail-closed when URP assembly is absent (Built-in / HDRP fallback works cleanly)
        var noUrpClassifier = new SrpCameraStackClassifier(null);
        check(!noUrpClassifier.IsUrpBound, "Classifier reports IsUrpBound == false when URP type is absent");

        var builtInCam = new Camera { enabled = true, depth = 0f };
        var builtInRes = noUrpClassifier.Classify(builtInCam, RenderPipelineKind.BuiltIn);
        check(builtInRes.Role == SrpCameraRole.WorldBase &&
              builtInRes.IsActiveWorldCamera &&
              !builtInRes.HasUrpCameraData &&
              builtInRes.OverlayCount == 0,
            "Built-in active screen camera classified as WorldBase");

        var hdrpOffscreen = new Camera
        {
            enabled = true,
            depth = -1f,
            targetTexture = new RenderTexture { width = 512, height = 512 }
        };
        var offscreenRes = noUrpClassifier.Classify(hdrpOffscreen, RenderPipelineKind.HighDefinition);
        check(offscreenRes.Role == SrpCameraRole.OffscreenTarget && !offscreenRes.IsActiveWorldCamera,
            "Camera with non-null targetTexture classified as OffscreenTarget");

        // 2. Null & disabled camera rejection
        var nullRes = noUrpClassifier.Classify(null, RenderPipelineKind.Universal);
        check(nullRes.Role == SrpCameraRole.Inactive && nullRes.CameraInstanceId == 0,
            "Null camera classified as Inactive");

        var disabledCam = new Camera { enabled = false, depth = 1f };
        var disabledRes = noUrpClassifier.Classify(disabledCam, RenderPipelineKind.Universal);
        check(disabledRes.Role == SrpCameraRole.Inactive,
            "Disabled camera classified as Inactive");

        // 3. URP Base + Overlay stack classification & stack order extraction
        var baseCam = new Camera { enabled = true, depth = 0f };
        var overlayHud = new Camera { enabled = true, depth = 1f };
        var overlayWeapon = new Camera { enabled = true, depth = 2f };
        var overlayDisabled = new Camera { enabled = false, depth = 3f };

        var baseData = new MockUniversalAdditionalCameraData { renderType = MockCameraRenderType.Base };
        baseData.cameraStack.Add(overlayDisabled); // disabled overlay skipped
        baseData.cameraStack.Add(overlayWeapon);
        baseData.cameraStack.Add(overlayHud);

        var weaponData = new MockUniversalAdditionalCameraData { renderType = MockCameraRenderType.Overlay };
        var hudData = new MockUniversalAdditionalCameraData { renderType = MockCameraRenderType.Overlay };

        int lookupCalls = 0;
        var urpClassifier = new SrpCameraStackClassifier(
            typeof(MockUniversalAdditionalCameraData),
            c =>
            {
                ++lookupCalls;
                if (ReferenceEquals(c, baseCam)) return baseData;
                if (ReferenceEquals(c, overlayWeapon)) return weaponData;
                if (ReferenceEquals(c, overlayHud)) return hudData;
                return null;
            });
        check(urpClassifier.IsUrpBound, "SrpCameraStackClassifier bound MockUniversalAdditionalCameraData cleanly");

        var baseClass = urpClassifier.Classify(baseCam, RenderPipelineKind.Universal);
        check(baseClass.Role == SrpCameraRole.WorldBase &&
              baseClass.IsBaseWithStack &&
              baseClass.OverlayCount == 2 &&
              baseClass.HasUrpCameraData &&
              baseClass.StackIndex == -1,
            "URP Base camera classified as WorldBase with OverlayCount == 2 (skipping disabled overlay)");

        var weaponClass = urpClassifier.Classify(overlayWeapon, RenderPipelineKind.Universal, baseCam);
        var hudClass = urpClassifier.Classify(overlayHud, RenderPipelineKind.Universal, baseCam);
        check(weaponClass.Role == SrpCameraRole.Overlay && weaponClass.StackIndex == 0 && weaponClass.HasUrpCameraData,
            "First active URP Overlay camera classified as Overlay with StackIndex == 0");
        check(hudClass.Role == SrpCameraRole.Overlay && hudClass.StackIndex == 1 && hudClass.HasUrpCameraData,
            "Second active URP Overlay camera classified as Overlay with StackIndex == 1");

        var stackBuf = new Camera[4];
        int stackCount;
        check(urpClassifier.TryReadOverlayStack(baseCam, stackBuf, out stackCount) &&
              stackCount == 2 &&
              ReferenceEquals(stackBuf[0], overlayWeapon) &&
              ReferenceEquals(stackBuf[1], overlayHud),
            "TryReadOverlayStack returns active overlays in exact URP cameraStack order");

        // Regression: insufficient destination capacity must return false with truncated=true and requiredCount
        var overlayThird = new Camera { enabled = true, depth = 4f };
        baseData.cameraStack.Add(overlayThird);
        var smallBuf = new Camera[2];
        int written;
        int required;
        bool truncated;
        bool overflowOk = urpClassifier.TryReadOverlayStack(baseCam, smallBuf, out written, out required, out truncated);
        check(!overflowOk && truncated && written == 2 && required == 3,
            "TryReadOverlayStack returns false with truncated=true and requiredCount=3 when destination has only 2 slots");
        int shortCount;
        check(!urpClassifier.TryReadOverlayStack(baseCam, smallBuf, out shortCount) && shortCount == 3,
            "3-arg TryReadOverlayStack also returns false with requiredCount=3 on overflow");
        var exactBuf = new Camera[3];
        check(urpClassifier.TryReadOverlayStack(baseCam, exactBuf, out written, out required, out truncated) &&
              !truncated && written == 3 && required == 3 &&
              ReferenceEquals(exactBuf[0], overlayWeapon) &&
              ReferenceEquals(exactBuf[1], overlayHud) &&
              ReferenceEquals(exactBuf[2], overlayThird),
            "TryReadOverlayStack succeeds with truncated=false when destination has exact required capacity");
        baseData.cameraStack.Remove(overlayThird);

        // Dynamic renderType flip (Overlay -> Base) takes effect immediately without clearing cache
        hudData.renderType = MockCameraRenderType.Base;
        var flippedHud = urpClassifier.Classify(overlayHud, RenderPipelineKind.Universal, baseCam);
        check(flippedHud.Role == SrpCameraRole.WorldBase && flippedHud.StackIndex == -1,
            "Live renderType toggle Overlay -> Base reflected immediately on cached camera");
        hudData.renderType = MockCameraRenderType.Overlay;

        // 4. Bounded 16-slot inline cache eviction handles > MaxCachedCameras without crashing or unbounded growth
        for (int i = 0; i < SrpCameraStackClassifier.MaxCachedCameras + 8; ++i)
        {
            var extraCam = new Camera { enabled = true, depth = i };
            var extraRes = urpClassifier.Classify(extraCam, RenderPipelineKind.Universal);
            check(extraRes.Role == SrpCameraRole.WorldBase, "Extra camera classified cleanly past cache capacity");
        }
        urpClassifier.ClearCache();

        // 5. Zero-alloc steady-state verification across 2,000 classifications + stack reads
        // Warm cache for baseCam, overlayWeapon, overlayHud
        urpClassifier.Classify(baseCam, RenderPipelineKind.Universal);
        urpClassifier.Classify(overlayWeapon, RenderPipelineKind.Universal, baseCam);
        urpClassifier.Classify(overlayHud, RenderPipelineKind.Universal, baseCam);
        urpClassifier.ResetStats();
        int lookupsBefore = lookupCalls;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            var rBase = urpClassifier.Classify(baseCam, RenderPipelineKind.Universal);
            var rOver = urpClassifier.Classify(overlayHud, RenderPipelineKind.Universal, baseCam);
            int sc;
            bool ok = urpClassifier.TryReadOverlayStack(baseCam, stackBuf, out sc);
            if (rBase.Role != SrpCameraRole.WorldBase || rOver.Role != SrpCameraRole.Overlay || !ok || sc != 2)
                throw new InvalidOperationException("Unexpected classification in 0-alloc steady-state loop");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 2,000 SrpCameraStackClassifier classifications + 1,000 stack reads, got " + (after - before));
        check(lookupCalls == lookupsBefore && urpClassifier.CacheMisses == 0 && urpClassifier.TotalClassifications == 2000,
            "100% cache hit rate with zero GetComponent lookups in steady state");
    }
}
