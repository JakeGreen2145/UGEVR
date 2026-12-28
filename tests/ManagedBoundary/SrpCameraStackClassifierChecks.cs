using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpCameraStackClassifierChecks
{
    sealed class MotionBlur { public bool active = true; }

    enum MockCameraRenderType
    {
        Base = 0,
        Overlay = 1
    }

    sealed class MockUniversalAdditionalCameraData : Component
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

        var automatic = new SrpCameraStackClassifier(typeof(MockUniversalAdditionalCameraData));
        var first = new Camera { enabled = true, InstanceIdOverride = 7, AttachedComponents = new Component[] { baseData } };
        var temporary = new MockUniversalAdditionalCameraData { renderType = MockCameraRenderType.Overlay };
        var second = new Camera { enabled = true, InstanceIdOverride = 7, AttachedComponents = new Component[] { temporary } };
        check(automatic.Classify(first, RenderPipelineKind.Universal).IsBaseWithStack &&
            automatic.Classify(second, RenderPipelineKind.Universal).Role == SrpCameraRole.Overlay,
            "A reused camera ID never inherits the previous camera's component");
        temporary.Destroyed = true;
        second.AttachedComponents = new Component[0];
        check(!automatic.Classify(second, RenderPipelineKind.Universal).HasUrpCameraData,
            "A destroyed component is evicted");
        second.AttachedComponents = new Component[] { baseData };
        check(automatic.Classify(second, RenderPipelineKind.Universal).IsBaseWithStack,
            "Missing data is resolved when a component appears");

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

        NoAllocations.OnCurrentThread(check, 1000, i =>
        {
            var rBase = urpClassifier.Classify(baseCam, RenderPipelineKind.Universal);
            var rOver = urpClassifier.Classify(overlayHud, RenderPipelineKind.Universal, baseCam);
            int sc;
            bool ok = urpClassifier.TryReadOverlayStack(baseCam, stackBuf, out sc);
            if (rBase.Role != SrpCameraRole.WorldBase || rOver.Role != SrpCameraRole.Overlay || !ok || sc != 2)
                throw new InvalidOperationException("Unexpected classification in 0-alloc steady-state loop");
        });
        check(lookupCalls == lookupsBefore && urpClassifier.CacheMisses == 0 && urpClassifier.TotalClassifications == 2000,
            "100% cache hit rate with zero GetComponent lookups in steady state");

        // 6. SrpCoordinatorRuntimeHost integration: BeginPair camera classification, TryReadOverlayStack
        //    overflow refusal + diagnostics counters, and 0 B steady-state allocations.
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                CameraType = typeof(Camera)
            };
            var cfg = new SrpCoordinatorConfig(true, false, false, false);
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            // Disabled host returns null (zero cost)
            check(SrpCoordinatorRuntimeHost.CreateForTargets(SrpCoordinatorConfig.Disabled, targets) == null,
                "Disabled host CreateForTargets returns null");

            SrpCoordinatorRuntimeHost hostRef;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                cfg, targets, null, null, null, null, null, 120, null, null, null, null, null, urpClassifier))
            {
                hostRef = host;
                using (var pair = host.BeginPair(1, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(pair.Active &&
                          host.LastCameraClassification.Role == SrpCameraRole.WorldBase &&
                          host.LastCameraClassification.IsBaseWithStack &&
                          host.LastCameraClassification.OverlayCount == 2 &&
                          host.OverlayCamerasObserved == 2 &&
                          host.CameraStackOverflows == 0,
                        "Host BeginPair classifies URP Base camera and records OverlayCamerasObserved=2");

                    var hostHudClass = host.ClassifyCamera(overlayHud, baseCam);
                    check(hostHudClass.Role == SrpCameraRole.Overlay && hostHudClass.StackIndex == 1,
                        "Host ClassifyCamera resolves URP Overlay role and StackIndex=1");

                    // Overflow refusal via host TryReadOverlayStack increments CameraStackOverflows
                    baseData.cameraStack.Add(overlayThird);
                    int hw, hr;
                    bool ht;
                    bool hostOverflow = host.TryReadOverlayStack(baseCam, smallBuf, out hw, out hr, out ht);
                    check(!hostOverflow && ht && hw == 2 && hr == 3 && host.CameraStackOverflows == 1,
                        "Host TryReadOverlayStack preserves overflow refusal and increments CameraStackOverflows");
                    baseData.cameraStack.Remove(overlayThird);
                }

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag) &&
                      diag.OverlayCamerasObserved == 2 &&
                      diag.CameraStackOverflows == 1,
                    "Host diagnostics reports exact OverlayCamerasObserved=2 and CameraStackOverflows=1");
                string line = SrpCoordinatorDiagnostics.FormatLine(diag);
                check(line.IndexOf("overlaysObserved=2", StringComparison.Ordinal) >= 0 &&
                      line.IndexOf("cameraStackOverflows=1", StringComparison.Ordinal) >= 0,
                    "FormatLine includes overlaysObserved=2 and cameraStackOverflows=1");

                // 0 B steady-state allocation across 1,000 host BeginPair + TryReadOverlayStack cycles
                NoAllocations.OnCurrentThread(check, 1000, i =>
                {
                    using (var pair = host.BeginPair(i, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        int lw, lr;
                        bool lt;
                        if (!pair.Active || !host.TryReadOverlayStack(baseCam, stackBuf, out lw, out lr, out lt) || lt || lw != 2)
                            throw new InvalidOperationException("Unexpected host camera-stack state in 0-alloc loop");
                    }
                }, start: 2);
            }

            var features = new SrpCoordinatorConfig(true, false, false, true, enableOverlayStackStereo: true,
                enableDynamicResolutionGuard: true, enablePostFxSafetyGuard: true);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(features, targets, cameraStackClassifier: urpClassifier))
            {
                baseCam.allowDynamicResolution = true;
                var blur = new MotionBlur();
                var components = new object[] { blur };
                bool Overlay() => host.TryBeginEyeOverlayStereo(baseCam, default, new Quaternion(0, 0, 0, 1),
                    new Matrix4x4 { Marker = 101 }, SrpOverlayMatrixRestoreMode.RestoreCapturedMatrix);

                // Optional scopes can start in either order. The overlay setter observes which
                // features are still applied when the saved projection is restored.
                using (var pair = host.BeginPair(1, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    for (int i = 0; i < 2; ++i)
                    {
                        bool overlayFirst = i == 0;
                        bool restored = false;
                        overlayHud.ProjectionSetter = value =>
                        {
                            if (value.Marker != 101)
                                restored = host.Coordinator.IsEyeActive && !baseCam.allowDynamicResolution && blur.active == overlayFirst;
                        };
                        using (var eye = host.BeginEye(i, baseCam, 1, 80f, 4, 0, false, false))
                        {
                            if (overlayFirst) check(Overlay(), "Overlay before Post-FX");
                            check(host.TryBeginEyePostFxSafetyScope(baseCam, components, 1), "Post-FX active");
                            if (!overlayFirst) check(Overlay(), "Overlay after Post-FX");
                        }
                        check(restored && baseCam.allowDynamicResolution && blur.active,
                            "Eye features restore in reverse acquisition order");
                    }
                }
                overlayHud.ProjectionSetter = null;
                // Reuse the same slots as optional effects come and go. Duplicate requests
                // must not push a second copy or lose the next scope during restoration.
                NoAllocations.OnCurrentThread(check, 1000, frame =>
                {
                    using var pair = host.BeginPair(frame, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                    for (int i = 0; i < 2; ++i)
                    {
                        using (var eye = host.BeginEye(i, baseCam, frame, 80f, 4, 0, false, false))
                        {
                            if (!eye.Active || baseCam.allowDynamicResolution ||
                                ((frame & 1) != 0 && (!Overlay() || Overlay())) ||
                                (i == 1 && (!host.TryBeginEyePostFxSafetyScope(baseCam, components, 1) ||
                                    host.TryBeginEyePostFxSafetyScope(baseCam, components, 1))))
                                throw new InvalidOperationException("Invalid stereo feature admission");
                        }
                        if (!baseCam.allowDynamicResolution || !blur.active || overlayHud.projectionMatrix.Marker == 101)
                            throw new InvalidOperationException("Stereo feature leaked across eyes");
                    }
                }, start: 10);
                using (var pair = host.BeginPair(2, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    var eye = host.BeginEye(0, baseCam, 2, 80f, 4, 0, false, false);
                    overlayHud.ProjectionSetter = value => eye.Dispose();
                    check(!Overlay() && !host.HasActiveOverlayStackStereo && overlayHud.projectionMatrix.Marker != 101,
                        "Eye ending during overlay setup immediately restores the unpublished scope");
                    overlayHud.ProjectionSetter = null;
                }
                var interrupted = host.BeginPair(3, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                baseCam.AfterDynResWrite = enabled => { if (!enabled) interrupted.Dispose(); };
                var rejected = host.BeginEye(0, baseCam, 3, 80f, 4, 0, false, false);
                check(!rejected.Active && host.Active && baseCam.allowDynamicResolution,
                    "Pair ending during resolution setup restores the camera and leaves the host reusable");
                baseCam.AfterDynResWrite = null;

                var early = host.BeginPair(4, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                var stale = host.BeginEye(0, baseCam, 4, 80f, 4, 0, false, false);
                check(stale.Active && Overlay() && host.TryBeginEyePostFxSafetyScope(baseCam, components, 1),
                    "Early pair exit begins with all eye features active");
                early.Dispose();
                check(host.Active && !host.Coordinator.IsFrameActive && !host.Coordinator.IsEyeActive &&
                    baseCam.allowDynamicResolution && blur.active && overlayHud.projectionMatrix.Marker != 101,
                    "Ending a pair first unwinds the eye, its pipeline and camera state");
                using (var next = host.BeginPair(5, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var eye = host.BeginEye(0, baseCam, 5, 80f, 4, 0, false, false))
                {
                    stale.CommitLeftEyeIfAuthorized();
                    stale.Dispose();
                    check(next.Active && eye.Active && host.Coordinator.IsEyeActive && !baseCam.allowDynamicResolution,
                        "A revoked eye cannot commit or release the next pair");
                }

                using (var pair = host.BeginPair(6, baseCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var eye = host.BeginEye(0, baseCam, 6, 80f, 4, 1, true, false,
                    new SrpDynamicResolutionGuardChecks.ThrowingRestoreShadowSink()))
                {
                    check(eye.Active && Overlay(), "Shadow and overlay scopes active");
                    overlayHud.ProjectionSetter = _ => throw new InvalidOperationException("overlay restore");
                }
                overlayHud.ProjectionSetter = null;
                var fault = host.LastFaultException as SrpOverlayStereoRollbackException;
                check(host.Faulted && baseCam.allowDynamicResolution &&
                    fault?.PrimaryException.Message.Contains("shadow sink restore fault") == true &&
                    fault.RollbackException.Message == "overlay restore",
                    "An earlier overlay rollback failure preserves the primary shadow failure");
            }

            // Disposed host fails closed with zero cost
            int dw, dr;
            bool dt;
            check(!hostRef.TryReadOverlayStack(baseCam, stackBuf, out dw, out dr, out dt) &&
                  dw == 0 && dr == 0 && !dt &&
                  hostRef.ClassifyCamera(baseCam).Role == SrpCameraRole.Inactive &&
                  hostRef.ClassifyCamera(baseCam).OverlayCount == 0,
                "Disposed host returns false/Inactive without throwing or mutating counters");
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }

    sealed class MockUniversalRenderPipelineAsset { }
}
