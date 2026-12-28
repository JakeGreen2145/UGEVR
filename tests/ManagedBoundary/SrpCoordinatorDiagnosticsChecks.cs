using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpCoordinatorDiagnosticsChecks
{
    sealed class MockVignetteVolumeComponent { public bool active = true; }
    sealed class MockMotionBlur { public bool active { get; set; } = true; }
    sealed class MockBloom { public bool active = true; }
    sealed class MockVolumeProfile { public List<object> components = new List<object>(); }
    sealed class MockVolume
    {
        public bool isActiveAndEnabled { get; set; } = true;
        public MockVolumeProfile sharedProfile { get; set; }
    }

    sealed class FullScreenPassRendererFeature
    {
        bool m_Active = true;
        public bool isActive => m_Active;
        public void SetActive(bool v) { m_Active = v; }
    }

    sealed class MockRenderer
    {
        public List<object> rendererFeatures { get; } = new List<object>();
    }

    sealed class MockUrpCameraData
    {
        public MockRenderer scriptableRenderer { get; set; }
        public bool renderShadows { get; set; } = true;
    }

    sealed class ThrowingVignetteBehaviour : MonoBehaviour
    {
        bool state = true;
        public new bool enabled
        {
            get => state;
            set
            {
                state = value;
                if (!value) throw new InvalidOperationException("Simulated diagnostic fault");
            }
        }
    }

    sealed class MockCullConsumer : ISrpRightEyeCullConsumer
    {
        public bool ConsumeCullToken(ulong cullToken) => cullToken != 0;
    }

    sealed class MockShadowHandoff : ISrpShadowMapHandoff
    {
        public bool HasCapturedShadowMaps { get; private set; }
        public bool CaptureLeftEyeShadows(int cascadeCount) { HasCapturedShadowMaps = cascadeCount > 0; return HasCapturedShadowMaps; }
        public bool BindCapturedShadowsForRightEye() => HasCapturedShadowMaps;
        public void ReleaseCapturedShadows() { HasCapturedShadowMaps = false; }
    }

    sealed class MockBuiltInCamera
    {
        public delegate void CameraCallback(Camera c);
        public static CameraCallback onPreRender;
        public static CameraCallback onPostRender;
        public static void Reset() { onPreRender = null; onPostRender = null; }
    }

    sealed class MockUniversalRenderPipelineAsset { }
    sealed class MockHDRenderPipelineAsset { }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                RenderPipelineManagerType = typeof(MockPollingOnlySrpManager),
                CameraType = typeof(MockBuiltInCamera)
            };

            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            // 1. URP full diagnostics: Volume + RendererFeature + wired cull & shadow reuse + 0 B read allocs
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            var volProfile = new MockVolumeProfile();
            volProfile.components.Add(new MockVignetteVolumeComponent());
            var volScanner = new SrpVolumePostFxScanner(
                new[] { typeof(MockVolume) },
                _ => new object[] { new MockVolume { sharedProfile = volProfile } });

            var renderer = new MockRenderer();
            renderer.rendererFeatures.Add(new FullScreenPassRendererFeature());
            var urpData = new MockUrpCameraData { scriptableRenderer = renderer };
            var urpCam = new Camera { enabled = true, useOcclusionCulling = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var featScanner = new SrpRendererFeatureScanner(typeof(MockUrpCameraData), _ => urpData);

            var shadowSink = new UnityShadowCascadeSink(typeof(MockUrpCameraData), "renderShadows");
            shadowSink.Bind(urpData, new MockShadowHandoff());
            var cullConsumer = new MockCullConsumer();

            var fullCfg = new SrpCoordinatorConfig(true, true, true, true);
            SrpCoordinatorRuntimeHost disposedHostRef;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(fullCfg, targets, null, volScanner, null, featScanner))
            {
                disposedHostRef = host;
                using (var pair = host.BeginPair(1, urpCam, leftPose, leftF, rightPose, rightF, 80f, 4, false, cullConsumer))
                {
                    using (var l = host.BeginEye(0, urpCam, 1, 80f, 4, 0xABCDUL, true, false, shadowSink))
                    {
                        MockPollingOnlySrpManager.FireCameraBegin(urpCam);
                        l.CommitLeftEyeIfAuthorized();
                        MockPollingOnlySrpManager.FireCameraEnd(urpCam);
                    }
                    using (var r = host.BeginEye(1, urpCam, 1, 80f, 4, 0xABCDUL, true, false, shadowSink))
                    {
                        MockPollingOnlySrpManager.FireCameraBegin(urpCam);
                        MockPollingOnlySrpManager.FireCameraEnd(urpCam);
                    }
                }

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag), "TryReadDiagnostics succeeds on active URP host");
                check(diag.PipelineKind == RenderPipelineKind.Universal && diag.Active && !diag.Faulted,
                    "Diagnostics reports Universal active non-faulted");
                check(diag.PairsStarted == 1 && diag.VolumesInspected == 1 && diag.VolumeProfilesScanned == 1 &&
                      diag.VolumeHazardsRegistered == 1 && diag.RendererFeaturesInspected == 1 &&
                      diag.RendererFeatureHazardsRegistered == 1 && diag.PostFxRegisteredTargets == 2,
                    "Exact Volume, RendererFeature, and Post-FX target counts reported");
                check(diag.SharedCullHits == 1 && diag.ShadowPassesSaved == 1 && diag.DispatchEventCount == 4 &&
                      diag.RollbackCount == 0 && diag.FaultCount == 0,
                    "Exact cull/shadow reuse hits, dispatch event count, and zero faults reported");

                string line = SrpCoordinatorDiagnostics.FormatLine(diag);
                check(line.StartsWith("SRP_COORDINATOR_STATS pipeline=Universal", StringComparison.Ordinal) &&
                      line.Contains("cullHits=1") && line.Contains("shadowSaved=1") &&
                      line.Contains("volHazards=1") && line.Contains("featHazards=1") &&
                      line.IndexOf('\n') < 0,
                    "FormatLine emits deterministic single-line structured telemetry");

                check(host.ShouldLogCheckpoint(1) && !host.ShouldLogCheckpoint(2) && host.ShouldLogCheckpoint(120),
                    "ShouldLogCheckpoint fires on pair 1 and interval multiples only");

                // 0 B hot-path allocation check for TryReadDiagnostics + ShouldLogCheckpoint
                for (int i = 0; i < 10; ++i)
                {
                    host.TryReadDiagnostics(out diag);
                    host.ShouldLogCheckpoint(i + 2);
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i)
                {
                    if (!host.TryReadDiagnostics(out diag)) throw new InvalidOperationException("Unexpected false");
                    if (host.ShouldLogCheckpoint(2)) throw new InvalidOperationException("Unexpected true");
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B allocated in TryReadDiagnostics + ShouldLogCheckpoint, got " + (after - before));
            }

            // Each profile is discovered once per source. With both policies enabled,
            // broad suppression owns Vignette and the comfort guard handles MotionBlur.
            var vignette = (MockVignetteVolumeComponent)volProfile.components[0];
            var blur = new MockMotionBlur();
            var bloom = new MockBloom();
            volProfile.components.AddRange(new object[] { vignette, blur, bloom });
            foreach (bool broad in new[] { false, true })
            {
                int scans = 0;
                var scanner = new SrpVolumePostFxScanner(new[] { typeof(MockVolume) }, _ =>
                {
                    ++scans;
                    return new object[] { new MockVolume { sharedProfile = volProfile } };
                });
                var config = new SrpCoordinatorConfig(true, broad, false, false, enablePostFxSafetyGuard: true);
                using var host = SrpCoordinatorRuntimeHost.CreateForTargets(config, targets, volumeScanner: scanner);
                if (broad) host.PostFx.EnabledHazards = PostFxHazardKind.Vignette;
                using (host.BeginPair(1, urpCam, leftPose, leftF, rightPose, rightF, 0, 0, false))
                {
                    for (int index = 0; index < 2; ++index)
                    {
                        using (var eye = host.BeginEye(index, urpCam, 1, 0, 0, 0, false, false))
                            check(eye.Active && !vignette.active && !blur.active && bloom.active &&
                                host.PostFxSafetyGuard.ActiveSuppressedCount == (broad ? 1 : 2) &&
                                host.HasActiveVolumeNeutralization == broad, "One owner per volume effect");
                        check(vignette.active && blur.active && host.PostFxSafetyGuard.RetainedComponentRefCount == 0,
                            "Automatic volume guard releases both eyes");
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 2; i < 102; ++i)
                using (host.BeginPair(i, urpCam, leftPose, leftF, rightPose, rightF, 0, 0, false))
                using (host.BeginEye(0, urpCam, i, 0, 0, 0, false, false)) { }
                check(GC.GetAllocatedBytesForCurrentThread() == before && scans == 1 && host.PostFxScopesApplied == 102,
                    "Cached safety profiles allocate nothing across steady pairs");
                host.InvalidatePostFxScan();
                if (broad) host.PostFx.Catalog.AllowName(nameof(MockMotionBlur));
                using (host.BeginPair(102, urpCam, leftPose, leftF, rightPose, rightF, 0, 0, false))
                using (host.BeginEye(0, urpCam, 102, 0, 0, 0, false, false))
                    check(scans == 2 && !vignette.active && blur.active == broad,
                        "Rescan respects the general policy's explicit allowlist");
            }

            // Right-eye suppression owns a snapshot even though only the left eye updates cascades.
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(fullCfg, targets))
            using (host.BeginPair(2, urpCam, leftPose, leftF, rightPose, rightF, 80f, 4, false, cullConsumer))
            {
                using (var left = host.BeginEye(0, urpCam, 2, 80f, 4, 0xABCDUL, true, false, shadowSink))
                    left.CommitLeftEyeIfAuthorized();
                using (var right = host.BeginEye(1, urpCam, 2, 80f, 4, 0xABCDUL, true, false, shadowSink))
                {
                    check(right.Active && !urpData.renderShadows, "Right eye suppresses native shadows");
                    host.Dispose();
                    check(urpData.renderShadows && !shadowSink.HasActiveSnapshot && !shadowSink.Handoff.HasCapturedShadowMaps,
                        "Disposing the host mid-eye restores camera shadows and releases the captured atlas");
                }
            }

            // Disposed host returns false from TryReadDiagnostics
            SrpCoordinatorDiagnostics afterDispose;
            check(!disposedHostRef.TryReadDiagnostics(out afterDispose) && !afterDispose.Active,
                "TryReadDiagnostics returns false after host Dispose()");

            // 2. Built-in & HDRP pipeline kind reporting + fault/rollback counter tracking
            MockBuiltInCamera.Reset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = null;
            var builtInCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            builtInCam.AttachedComponents = new Component[] { new ThrowingVignetteBehaviour() };
            var postOnlyCfg = new SrpCoordinatorConfig(true, true, false, false);

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(postOnlyCfg, targets))
            {
                using (var pair = host.BeginPair(5, builtInCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var l = host.BeginEye(0, builtInCam, 5, 80f, 4, 0UL, true, false)) { }

                SrpCoordinatorDiagnostics faultDiag;
                check(host.TryReadDiagnostics(out faultDiag), "TryReadDiagnostics remains readable after fail-closed fault");
                check(faultDiag.PipelineKind == RenderPipelineKind.BuiltIn && !faultDiag.Active && faultDiag.Faulted &&
                      faultDiag.RollbackCount == 1 && faultDiag.FaultCount == 1,
                    "Built-in faulted host accurately reports RollbackCount=1 and FaultCount=1");
            }

            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockHDRenderPipelineAsset();
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(postOnlyCfg, targets))
            {
                SrpCoordinatorDiagnostics hdrpDiag;
                check(host.TryReadDiagnostics(out hdrpDiag) && hdrpDiag.PipelineKind == RenderPipelineKind.HighDefinition,
                    "HDRP host reports PipelineKind=HighDefinition");
            }

            // 3. Built-in route (e.g. OpenXRBuiltInEyes / V5StereoCamera) drives periodic checkpoints automatically via EndPair
            MockBuiltInCamera.Reset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = null;
            var cleanBuiltInCam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var checkpointLogs = new List<string>();
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                postOnlyCfg, targets, null, null, null, null, msg => checkpointLogs.Add(msg), checkpointIntervalPairs: 3))
            {
                for (int p = 1; p <= 6; ++p)
                {
                    using (var pair = host.BeginPair(p, cleanBuiltInCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cleanBuiltInCam, p, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cleanBuiltInCam, p, 80f, 4, 0UL, true, false)) { }
                    }
                }
                check(checkpointLogs.Count == 3,
                    "Built-in route emitted exactly 3 periodic checkpoints across 6 pairs (pairs 1, 3, 6), got " + checkpointLogs.Count);
                check(checkpointLogs[0].Contains("pipeline=BuiltIn") && checkpointLogs[0].Contains("pairs=1") &&
                      checkpointLogs[1].Contains("pairs=3") && checkpointLogs[2].Contains("pairs=6"),
                    "Built-in checkpoints carry exact pair counts without duplicates");

                // Verify 0 B allocation on non-checkpoint pairs (interval=10000 so no log fires during loop)
            }

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                postOnlyCfg, targets, null, null, null, null, msg => checkpointLogs.Add(msg), checkpointIntervalPairs: 10000))
            {
                // Warm up pair 1 (logs once) + pairs 2..10
                for (int p = 1; p <= 10; ++p)
                {
                    using (var pair = host.BeginPair(p, cleanBuiltInCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cleanBuiltInCam, p, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cleanBuiltInCam, p, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int p = 11; p <= 110; ++p)
                {
                    using (var pair = host.BeginPair(p, cleanBuiltInCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cleanBuiltInCam, p, 80f, 4, 0UL, true, false)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cleanBuiltInCam, p, 80f, 4, 0UL, true, false)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B allocated on non-checkpoint Built-in pairs, got " + (after - before));
            }
        }
        finally
        {
            MockBuiltInCamera.Reset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
