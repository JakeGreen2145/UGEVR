using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpCombinedPostFxRescanChecks
{
    sealed class MockVignetteComponent { public bool active = true; }
    sealed class MockMotionBlurComponent { public bool active = true; }
    sealed class MockVolumeProfile { public List<object> components = new List<object>(); }
    sealed class MockVolume
    {
        public bool isActiveAndEnabled { get; set; } = true;
        public MockVolumeProfile sharedProfile { get; set; }
    }

    class MockRendererFeature
    {
        bool m_Active = true;
        public bool ThrowOnDisable;
        public bool isActive => m_Active;
        public void SetActive(bool v)
        {
            m_Active = v;
            if (!v && ThrowOnDisable)
                throw new InvalidOperationException("Simulated RendererFeature disable fault");
        }
    }

    sealed class FullScreenPassRendererFeature : MockRendererFeature { }
    sealed class ScreenSpaceAmbientOcclusion : MockRendererFeature { }
    sealed class SafeDecalRendererFeature : MockRendererFeature { }

    sealed class MockUniversalRenderer
    {
        public List<object> rendererFeatures { get; } = new List<object>();
    }

    sealed class MockUniversalAdditionalCameraData
    {
        public MockUniversalRenderer scriptableRenderer { get; set; }
    }

    sealed class MockUniversalRenderPipelineAsset { }

    static class MockSrpManager
    {
        public struct Context { }
        public static event Action<Context, Camera> beginCameraRendering;
        public static event Action<Context, Camera> endCameraRendering;
        public static void FireBegin(Camera c) => beginCameraRendering?.Invoke(default(Context), c);
        public static void FireEnd(Camera c) => endCameraRendering?.Invoke(default(Context), c);
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            // 1. UGEVR_SRP_POSTFX=1 shorthand alias enables NeutralizePostFx; UGEVR_SRP_NEUTRALIZE_POSTFX takes precedence
            var aliasEnv = new Dictionary<string, string>
            {
                { SrpCoordinatorConfig.EnvEnableCoordinator, "1" },
                { SrpCoordinatorConfig.EnvPostFxAlias, "1" }
            };
            var aliasCfg = SrpCoordinatorConfig.Resolve(false, false, false, false, k => aliasEnv.TryGetValue(k, out var v) ? v : null);
            check(aliasCfg.Enabled && aliasCfg.NeutralizePostFx, "UGEVR_SRP_POSTFX=1 enables NeutralizePostFx");

            aliasEnv[SrpCoordinatorConfig.EnvNeutralizePostFx] = "0";
            var precedenceCfg = SrpCoordinatorConfig.Resolve(false, true, false, false, k => aliasEnv.TryGetValue(k, out var v) ? v : null);
            check(precedenceCfg.Enabled && !precedenceCfg.NeutralizePostFx,
                "Explicit UGEVR_SRP_NEUTRALIZE_POSTFX=0 takes precedence over UGEVR_SRP_POSTFX=1");

            // 2. Combined Volume + ScriptableRendererFeature scan, neutralization, diagnostics, and 0 B hot-path allocs
            var assetA = new MockUniversalRenderPipelineAsset();
            var assetB = new MockUniversalRenderPipelineAsset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = assetA;

            var volVignette = new MockVignetteComponent();
            var volMotionBlur = new MockMotionBlurComponent();
            var volProfile = new MockVolumeProfile();
            volProfile.components.Add(volVignette);
            volProfile.components.Add(volMotionBlur);
            var volScanner = new SrpVolumePostFxScanner(
                new[] { typeof(MockVolume) },
                _ => new object[] { new MockVolume { sharedProfile = volProfile } });

            var fullScreenA = new FullScreenPassRendererFeature();
            var safeDecalA = new SafeDecalRendererFeature();
            var rendererA = new MockUniversalRenderer();
            rendererA.rendererFeatures.Add(fullScreenA);
            rendererA.rendererFeatures.Add(safeDecalA);

            var ssaoB = new ScreenSpaceAmbientOcclusion();
            var rendererB = new MockUniversalRenderer();
            rendererB.rendererFeatures.Add(ssaoB);

            var camData = new MockUniversalAdditionalCameraData { scriptableRenderer = rendererA };
            var cam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var featScanner = new SrpRendererFeatureScanner(typeof(MockUniversalAdditionalCameraData), _ => camData);

            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                RenderPipelineManagerType = typeof(MockSrpManager),
                CameraType = typeof(Camera)
            };

            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
            var logs = new List<string>();

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                aliasCfg, targets, null, volScanner, null, featScanner, msg => logs.Add(msg), checkpointIntervalPairs: 10000))
            {
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false))
                    {
                        check(host.HasActiveVolumeNeutralization && host.HasActiveRendererFeatureNeutralization,
                            "Both Volume and RendererFeature neutralization active inside eye scope");
                        check(!host.HasVerifiedUrpPostFxNeutralization,
                            "HasVerifiedUrpPostFxNeutralization remains conservatively fail-closed");
                        check(!volVignette.active && !volMotionBlur.active && !fullScreenA.isActive && safeDecalA.isActive,
                            "Combined Volume + RendererFeature hazards suppressed while safe decal untouched");
                        l.CommitLeftEyeIfAuthorized();
                    }
                    check(volVignette.active && volMotionBlur.active && fullScreenA.isActive,
                        "Combined Volume + RendererFeature hazards restored after Left eye");
                    using (var r = host.BeginEye(1, cam, 1, 80f, 4, 0UL, true, false)) { }
                }

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag), "Diagnostics readable after combined pair");
                check(diag.VolumeProfilesScanned == 1 && diag.VolumeHazardsRegistered == 2 &&
                      diag.RendererFeaturesScanned == 2 && diag.RendererFeatureHazardsRegistered == 1 &&
                      diag.PostFxRegisteredTargets == 3,
                    "Exact combined Volume + RendererFeature diagnostic counts reported");
                check(logs.Count == 1 && logs[0].Contains("features=2") && logs[0].Contains("featHazards=1") &&
                      logs[0].Contains("volHazards=2"),
                    "SRP_COORDINATOR_STATS checkpoint reports exact combined counts");

                // 3. Quality-tier / URP asset swap with SAME Camera instance ID automatically rescans Renderer B!
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = assetB;
                camData.scriptableRenderer = rendererB;
                using (var pair = host.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 2, 80f, 4, 0UL, true, false))
                    {
                        check(!ssaoB.isActive && fullScreenA.isActive,
                            "Pipeline asset swap auto-rescanned Renderer B and neutralized SSAO while leaving old Renderer A untouched");
                        l.CommitLeftEyeIfAuthorized();
                    }
                    check(ssaoB.isActive, "Renderer B SSAO restored after eye");
                    using (var r = host.BeginEye(1, cam, 2, 80f, 4, 0UL, true, false)) { }
                }

                // 4. Zero-allocation hot path across 1,000 combined Volume + RendererFeature stereo pairs
                for (int i = 3; i < 13; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 13; i < 1013; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B allocated across 1,000 combined Volume+RendererFeature pairs, got " + (after - before));
            }

            // 5. Combined Volume + RendererFeature fault rollback: Volume suppresses first, then RendererFeature throws
            ssaoB.ThrowOnDisable = true;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(aliasCfg, targets, null, volScanner, null, featScanner))
            {
                using (var pair = host.BeginPair(99, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, cam, 99, 80f, 4, 0UL, true, false))
                {
                    check(!l.Active && !host.HasActiveVolumeNeutralization && !host.HasActiveRendererFeatureNeutralization,
                        "Combined fault fails closed and clears active flags");
                }
                SrpCoordinatorDiagnostics faultDiag;
                check(host.Faulted && volVignette.active && volMotionBlur.active && ssaoB.isActive &&
                      host.TryReadDiagnostics(out faultDiag) && faultDiag.RollbackCount == 1 && faultDiag.FaultCount == 1,
                    "Combined Volume + RendererFeature fault rolls back both VolumeComponents and RendererFeature cleanly");
            }

            // 6. Already-disabled RendererFeature (even with active VolumeComponent) MUST report HasActiveRendererFeatureNeutralization == false
            ssaoB.ThrowOnDisable = false;
            ssaoB.SetActive(false);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(aliasCfg, targets, null, volScanner, null, featScanner))
            {
                using (var pair = host.BeginPair(100, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, cam, 100, 80f, 4, 0UL, true, false))
                {
                    check(host.HasActiveVolumeNeutralization,
                        "Active VolumeComponent still reports HasActiveVolumeNeutralization == true");
                    check(!host.HasActiveRendererFeatureNeutralization,
                        "Already-disabled RendererFeature reports HasActiveRendererFeatureNeutralization == false");
                }
                check(!ssaoB.isActive, "Already-disabled RendererFeature remains disabled after eye dispose");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
