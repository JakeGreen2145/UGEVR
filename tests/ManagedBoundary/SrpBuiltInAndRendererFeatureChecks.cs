using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpBuiltInAndRendererFeatureChecks
{
    class MockRendererFeature
    {
        bool m_Active = true;
        public bool ThrowOnDisable;
        public bool isActive => m_Active;
        public void SetActive(bool active)
        {
            m_Active = active;
            if (!active && ThrowOnDisable)
                throw new InvalidOperationException("Simulated ScriptableRendererFeature SetActive throw");
        }
    }

    sealed class FullScreenPassRendererFeature : MockRendererFeature { }
    sealed class ScreenSpaceAmbientOcclusion : MockRendererFeature { }
    sealed class CustomMotionBlurFeature : MockRendererFeature { }
    sealed class CustomVignetteFeature : MockRendererFeature { }
    sealed class CustomBloomFeature : MockRendererFeature { }
    sealed class DecalRendererFeature : MockRendererFeature { } // Safe feature: untouched

    class MockBaseScriptableRenderer
    {
        // Mirrors Unity URP's protected/private List<ScriptableRendererFeature> m_RendererFeatures
        protected List<object> m_RendererFeatures = new List<object>();
        public void AddFeature(object feature) => m_RendererFeatures.Add(feature);
    }

    sealed class MockUniversalRenderer : MockBaseScriptableRenderer { }

    sealed class MockUniversalAdditionalCameraData
    {
        public MockUniversalRenderer scriptableRenderer { get; set; }
    }

    sealed class BuiltInCameraMock
    {
        public delegate void CameraCallback(Camera cam);
        public static CameraCallback onPreRender;
        public static CameraCallback onPostRender;
        public static void Reset() { onPreRender = null; onPostRender = null; }
    }

    sealed class BuiltInVignetteBehaviour : MonoBehaviour
    {
        public new bool enabled { get; set; } = true;
    }

    static class MockUrpManager
    {
        public struct Context { }
        public static event Action<Context, Camera> beginCameraRendering;
        public static event Action<Context, Camera> endCameraRendering;
        public static void FireBegin(Camera c) => beginCameraRendering?.Invoke(default(Context), c);
        public static void FireEnd(Camera c) => endCameraRendering?.Invoke(default(Context), c);
    }

    sealed class MockUrpAsset { }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            // 1. Built-in RP stereo camera path (currentRenderPipeline == null)
            BuiltInCameraMock.Reset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = null;
            var builtInTargets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                RenderPipelineManagerType = typeof(MockUrpManager),
                CameraType = typeof(BuiltInCameraMock)
            };

            var builtInSourceCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var builtInVignette = new BuiltInVignetteBehaviour();
            builtInSourceCam.AttachedComponents = new Component[] { builtInVignette };
            var builtInHiddenEye = new Camera { enabled = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };

            var cfg = new SrpCoordinatorConfig(true, true, false, false);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, builtInTargets))
            {
                check(host.Coordinator.Chokepoint.Descriptor.Kind == RenderPipelineKind.BuiltIn,
                    "Built-in RP classified as RenderPipelineKind.BuiltIn");
                check(BuiltInCameraMock.onPreRender != null && BuiltInCameraMock.onPostRender != null,
                    "Built-in RP attached Camera.onPreRender/onPostRender hooks");

                using (var pair = host.BeginPair(1, builtInSourceCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, builtInHiddenEye, 1, 80f, 4, 0UL, true, false))
                    {
                        check(l.Active && !builtInVignette.enabled, "Built-in Left eye neutralized camera vignette");
                        BuiltInCameraMock.onPreRender(builtInHiddenEye);
                        l.CommitLeftEyeIfAuthorized();
                        BuiltInCameraMock.onPostRender(builtInHiddenEye);
                    }
                    check(builtInVignette.enabled, "Built-in vignette restored after Left eye");
                    check(host.Coordinator.LastEyeSummary.CameraBeginCallbacks == 1 &&
                          host.Coordinator.LastEyeSummary.CameraEndCallbacks == 1,
                        "Built-in Camera.onPreRender/onPostRender callbacks observed");

                    using (var r = host.BeginEye(1, builtInHiddenEye, 1, 80f, 4, 0UL, true, false))
                    {
                        check(r.Active && !builtInVignette.enabled, "Built-in Right eye neutralized camera vignette");
                        BuiltInCameraMock.onPreRender(builtInHiddenEye);
                        BuiltInCameraMock.onPostRender(builtInHiddenEye);
                    }
                    check(builtInVignette.enabled, "Built-in vignette restored after Right eye");
                }
                check(host.Coordinator.CullSession.SharedCullHits == 0 &&
                      host.Coordinator.ShadowController.ShadowPassesSaved == 0,
                    "Built-in path emits zero false cull/shadow reuse receipts");
                check(host.Coordinator.Chokepoint.EventCount == 4,
                    "Enabled Built-in stereo render entered BeginPair and BeginEye for both Left and Right eyes (4 camera callbacks)");
            }
            check(BuiltInCameraMock.onPreRender == null && BuiltInCameraMock.onPostRender == null,
                "Built-in hooks cleanly detached on host Dispose");

            // 1b. Disabled opt-in config produces null host -> Built-in path skips BeginPair/BeginEye completely
            var disabledHost = SrpCoordinatorRuntimeHost.CreateForTargets(SrpCoordinatorConfig.Disabled, builtInTargets);
            check(disabledHost == null && BuiltInCameraMock.onPreRender == null && builtInVignette.enabled,
                "Disabled opt-in config skips Built-in BeginPair/BeginEye and leaves hooks & vignette untouched");

            // 2. URP ScriptableRendererFeature scanner + per-eye suppression/restore + 0 B hot-path allocs
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUrpAsset();
            var fullScreenPass = new FullScreenPassRendererFeature();
            var ssao = new ScreenSpaceAmbientOcclusion();
            var motionBlur = new CustomMotionBlurFeature();
            var vignette = new CustomVignetteFeature();
            var bloom = new CustomBloomFeature();
            var decal = new DecalRendererFeature();

            var renderer = new MockUniversalRenderer();
            renderer.AddFeature(fullScreenPass);
            renderer.AddFeature(ssao);
            renderer.AddFeature(motionBlur);
            renderer.AddFeature(vignette);
            renderer.AddFeature(bloom);
            renderer.AddFeature(decal);

            var urpCamData = new MockUniversalAdditionalCameraData { scriptableRenderer = renderer };
            var urpCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var featureScanner = new SrpRendererFeatureScanner(
                typeof(MockUniversalAdditionalCameraData),
                c => ReferenceEquals(c, urpCam) ? urpCamData : null);

            check(featureScanner.IsBindingValid, "SrpRendererFeatureScanner bound scriptableRenderer");

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, builtInTargets, null, null, null, featureScanner))
            {
                using (var pair = host.BeginPair(10, urpCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(host.LastRendererFeatureScan.Succeeded &&
                          host.LastRendererFeatureScan.RenderersInspected == 1 &&
                          host.LastRendererFeatureScan.FeaturesInspected == 6 &&
                          host.LastRendererFeatureScan.HazardsRegistered == 5,
                        "Scanned 6 ScriptableRendererFeatures and registered 5 VR hazards (skipping DecalRendererFeature)");

                    SrpCoordinatorRuntimeHost.EyeLease staleCopy;
                    using (var l = host.BeginEye(0, urpCam, 10, 80f, 4, 0UL, true, false))
                    {
                        staleCopy = l;
                        check(!fullScreenPass.isActive && !ssao.isActive && !motionBlur.isActive &&
                              !vignette.isActive && !bloom.isActive,
                            "All 5 VR-hazardous ScriptableRendererFeatures deactivated during Left eye");
                        check(decal.isActive, "Safe DecalRendererFeature untouched");
                        MockUrpManager.FireBegin(urpCam);
                        l.CommitLeftEyeIfAuthorized();
                        MockUrpManager.FireEnd(urpCam);
                    }
                    check(fullScreenPass.isActive && ssao.isActive && motionBlur.isActive &&
                          vignette.isActive && bloom.isActive && decal.isActive,
                        "All 5 ScriptableRendererFeatures restored after Left eye");

                    // Stale copied EyeLease.Dispose() during Right eye must be a complete no-op!
                    using (var r = host.BeginEye(1, urpCam, 10, 80f, 4, 0UL, true, false))
                    {
                        staleCopy.Dispose();
                        check(!fullScreenPass.isActive && !ssao.isActive,
                            "Stale copied EyeLease.Dispose() ignored while Right eye renderer features are suppressed");
                    }
                    check(fullScreenPass.isActive && ssao.isActive, "Renderer features restored after Right eye");
                }

                // Zero-allocation hot path across 1,000 stereo pairs with 5 live ScriptableRendererFeatures!
                for (int i = 20; i < 30; ++i)
                {
                    using (var pair = host.BeginPair(i, urpCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, urpCam, i, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, urpCam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 30; i < 1030; ++i)
                {
                    using (var pair = host.BeginPair(i, urpCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, urpCam, i, 80f, 4, 0UL, true, false))
                        {
                            if (fullScreenPass.isActive || ssao.isActive || bloom.isActive)
                                throw new InvalidOperationException("RendererFeature not suppressed");
                            l.CommitLeftEyeIfAuthorized();
                        }
                        using (var r = host.BeginEye(1, urpCam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B hot-path allocations across 1,000 RendererFeature stereo pairs, got " + (after - before));
            }

            // 3. Fault rollback: throwing ScriptableRendererFeature rolls back prior features cleanly
            ssao.ThrowOnDisable = true;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, builtInTargets, null, null, null, featureScanner))
            {
                using (var pair = host.BeginPair(99, urpCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, urpCam, 99, 80f, 4, 0UL, true, false))
                {
                    check(!l.Active, "Throwing RendererFeature fails closed");
                }
                check(host.Faulted && fullScreenPass.isActive && ssao.isActive,
                    "All ScriptableRendererFeatures rolled back cleanly after fault");
            }
        }
        finally
        {
            BuiltInCameraMock.Reset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
