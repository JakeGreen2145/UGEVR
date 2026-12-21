using System;
using Ugevr;
using UnityEngine;

static class SrpLightFingerprintAndShadowSinkChecks
{
    enum MockLightType { Spot = 0, Directional = 1, Point = 2 }
    enum MockLightShadows { None = 0, Hard = 1, Soft = 2 }

    sealed class MockDirectionalLight
    {
        public bool isActiveAndEnabled { get; set; } = true;
        public MockLightType type { get; set; } = MockLightType.Directional;
        public MockLightShadows shadows { get; set; } = MockLightShadows.Soft;
        public float intensity { get; set; } = 1.25f;
        public float shadowStrength { get; set; } = 0.85f;
        public float shadowBias { get; set; } = 0.05f;
        public float shadowNormalBias { get; set; } = 0.4f;
        public Transform transform { get; } = new Transform
        {
            position = new Vector3(0, 10, 0),
            rotation = new Quaternion(0.25f, 0.35f, 0.1f, 0.896f)
        };
    }

    sealed class MockUrpCameraData
    {
        bool state = true;
        public bool ThrowOnSetFalse;
        public bool renderShadows
        {
            get => state;
            set
            {
                state = value;
                if (!value && ThrowOnSetFalse)
                    throw new InvalidOperationException("Simulated renderShadows setter throw");
            }
        }
    }

    sealed class MockShadowHandoff : ISrpShadowMapHandoff
    {
        public bool Captured;
        public bool RejectRightBind;
        public bool ThrowOnRightBind;
        public int CaptureCalls;
        public int RightBindCalls;
        public int ReleaseCalls;

        public bool HasCapturedShadowMaps => Captured;

        public bool CaptureLeftEyeShadows(int cascadeCount)
        {
            ++CaptureCalls;
            Captured = cascadeCount > 0;
            return Captured;
        }

        public bool BindCapturedShadowsForRightEye()
        {
            ++RightBindCalls;
            if (ThrowOnRightBind) throw new InvalidOperationException("Simulated shadow handoff throw");
            return Captured && !RejectRightBind;
        }

        public void ReleaseCapturedShadows()
        {
            Captured = false;
            ++ReleaseCalls;
        }
    }

    static class MockSrpManager
    {
        public struct Context { }
        public static event Action<Context, Camera> beginCameraRendering;
        public static event Action<Context, Camera> endCameraRendering;
        public static void FireBegin(Camera c) => beginCameraRendering?.Invoke(default(Context), c);
        public static void FireEnd(Camera c) => endCameraRendering?.Invoke(default(Context), c);
    }

    sealed class MockUrpAsset { }

    static SrpBindingTargets CreateTargets()
    {
        return new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            RenderPipelineManagerType = typeof(MockSrpManager),
            CameraType = typeof(Camera)
        };
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUrpAsset();

            // 1. SrpLightFingerprintProvider fail-closed, deterministic mutation sensitivity, and RenderSettings.sun switch
            var sun = new MockDirectionalLight();
            var secondIdenticalSun = new MockDirectionalLight();
            object currentSun = sun;
            var lights = new object[] { sun, secondIdenticalSun };
            var provider = new SrpLightFingerprintProvider(
                typeof(MockDirectionalLight),
                _ => lights,
                () => currentSun);

            check(provider.IsBindingValid, "SrpLightFingerprintProvider bound all light properties");
            ulong h0 = provider.ComputeFingerprint(80f, 4);
            ulong h0Again = provider.ComputeFingerprint(80f, 4);
            check(h0 != 0UL && h0 == h0Again, "Deterministic non-zero fingerprint for steady directional light");

            // Switching RenderSettings.sun to a different identically-configured light MUST change the fingerprint
            currentSun = secondIdenticalSun;
            ulong hSwitchedSun = provider.ComputeFingerprint(80f, 4);
            check(hSwitchedSun != 0UL && hSwitchedSun != h0,
                "RenderSettings.sun switch to a different light immediately changes fingerprint");
            currentSun = sun;

            // Any transform, intensity, bias, distance, or cascade change MUST alter the fingerprint
            sun.transform.rotation = new Quaternion(0.30f, 0.35f, 0.1f, 0.88f);
            ulong hRot = provider.ComputeFingerprint(80f, 4);
            check(hRot != 0UL && hRot != h0, "Light rotation mutates fingerprint");

            sun.intensity = 2.0f;
            ulong hInt = provider.ComputeFingerprint(80f, 4);
            check(hInt != 0UL && hInt != hRot, "Light intensity mutates fingerprint");

            sun.shadowBias = 0.08f;
            ulong hBias = provider.ComputeFingerprint(80f, 4);
            check(hBias != 0UL && hBias != hInt, "Shadow bias mutates fingerprint");

            ulong hDist = provider.ComputeFingerprint(60f, 4);
            check(hDist != 0UL && hDist != hBias, "Shadow distance mutates fingerprint");

            ulong hCasc = provider.ComputeFingerprint(80f, 2);
            check(hCasc != 0UL && hCasc != hBias, "Cascade count mutates fingerprint");

            // Fail-closed: disabled light or LightShadows.None or non-directional returns 0UL
            sun.isActiveAndEnabled = false;
            check(provider.ComputeFingerprint(80f, 4) == 0UL, "Disabled directional light returns 0UL (fail-closed)");
            sun.isActiveAndEnabled = true;

            sun.shadows = MockLightShadows.None;
            check(provider.ComputeFingerprint(80f, 4) == 0UL, "Shadowless directional light returns 0UL (fail-closed)");
            sun.shadows = MockLightShadows.Soft;

            sun.type = MockLightType.Point;
            check(provider.ComputeFingerprint(80f, 4) == 0UL, "Non-directional light returns 0UL (fail-closed)");
            sun.type = MockLightType.Directional;

            // 2. UnityShadowCascadeSink unwired vs wired + steady reuse + mid-pair light mutation fallback
            var camData = new MockUrpCameraData();
            var handoff = new MockShadowHandoff();
            var shadowSink = new UnityShadowCascadeSink(typeof(MockUrpCameraData), "renderShadows");
            check(shadowSink.IsBindingValid && !shadowSink.IsWiredForReuse,
                "Unbound UnityShadowCascadeSink is not wired for reuse");

            var cam = new Camera { enabled = true, useOcclusionCulling = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
            var cfg = new SrpCoordinatorConfig(true, false, false, true);

            // 2a. Unwired handoff (null) -> never claims ShadowPassesSaved
            shadowSink.Bind(camData, null);
            check(!shadowSink.IsWiredForReuse, "Null handoff keeps IsWiredForReuse false");
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    using (var r = host.BeginEye(1, cam, 1, 80f, 4, 0UL, true, false, shadowSink)) { }
                }
                check(host.Coordinator.ShadowController.ShadowPassesSaved == 0 && camData.renderShadows,
                    "Unwired handoff produces 0 ShadowPassesSaved and leaves renderShadows untouched");
            }

            // 2b. Wired handoff + steady light -> Left captures, Right suppresses renderShadows & restores after Dispose
            shadowSink.Bind(camData, handoff);
            check(shadowSink.IsWiredForReuse, "Wired handoff activates IsWiredForReuse");
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                using (var pair = host.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 2, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(l.Active && camData.renderShadows, "Left eye renders shadows normally");
                        l.CommitLeftEyeIfAuthorized();
                    }
                    check(handoff.CaptureCalls == 1 && handoff.HasCapturedShadowMaps, "Left eye captured shadow maps via handoff");

                    using (var r = host.BeginEye(1, cam, 2, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(r.Active && !camData.renderShadows, "Right eye suppressed redundant renderShadows via wired handoff");
                    }
                    check(camData.renderShadows, "Right eye restored renderShadows=true on Dispose");
                    check(!handoff.HasCapturedShadowMaps && handoff.ReleaseCalls == 1,
                        "Captured shadow maps released on Right eye scope Dispose");
                }
                check(host.Coordinator.ShadowController.ShadowPassesSaved == 1 && handoff.RightBindCalls == 1,
                    "Steady light credited 1 real shadow pass reuse");

                // 2c. Mid-pair light mutation -> fingerprint changes between Left & Right eye -> automatic fallback!
                using (var pair = host.BeginPair(3, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 3, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        l.CommitLeftEyeIfAuthorized();
                    }
                    // Mutate directional light rotation between Left and Right eye!
                    sun.transform.rotation = new Quaternion(0.45f, 0.25f, 0.1f, 0.85f);
                    using (var r = host.BeginEye(1, cam, 3, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(r.Active && camData.renderShadows, "Mid-pair light mutation keeps renderShadows=true (fallback)");
                    }
                }
                check(host.Coordinator.ShadowController.ShadowPassesSaved == 1 &&
                      host.Coordinator.ShadowController.LastFallbackReason == "lights_mutated_mid_pair",
                    "Light mutation invalidated fingerprint and forced per-eye shadow fallback");

                // 2d. Zero-allocation hot path across 1,000 stereo pairs!
                for (int i = 10; i < 20; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0UL, true, false, shadowSink)) { }
                    }
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 20; i < 1020; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0UL, true, false, shadowSink)) { }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before, "Expected 0 B hot-path allocations across 1,000 light-fingerprint + shadow-sink pairs, got " + (after - before));
            }

            // 3. Handoff rejection & setter throw revert ShadowPassesSaved to 0, restore renderShadows, and release captured shadows
            handoff.RejectRightBind = true;
            int releasesBeforeReject = handoff.ReleaseCalls;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                using (var pair = host.BeginPair(50, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 50, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    using (var r = host.BeginEye(1, cam, 50, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(!r.Active && camData.renderShadows, "Rejected shadow handoff fails closed with renderShadows=true");
                    }
                }
                check(host.Faulted && host.Coordinator.ShadowController.ShadowPassesSaved == 0 &&
                      !handoff.HasCapturedShadowMaps && handoff.ReleaseCalls > releasesBeforeReject,
                    "Rejected shadow handoff reverts ShadowPassesSaved to 0 and releases captured shadows");
            }
            handoff.RejectRightBind = false;

            handoff.ThrowOnRightBind = true;
            int releasesBeforeThrow = handoff.ReleaseCalls;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                using (var pair = host.BeginPair(52, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 52, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    using (var r = host.BeginEye(1, cam, 52, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(!r.Active && camData.renderShadows, "Throwing shadow handoff fails closed with renderShadows=true");
                    }
                }
                check(host.Faulted && host.Coordinator.ShadowController.ShadowPassesSaved == 0 &&
                      !handoff.HasCapturedShadowMaps && handoff.ReleaseCalls > releasesBeforeThrow,
                    "Throwing shadow handoff reverts ShadowPassesSaved to 0 and releases captured shadows");
            }
            handoff.ThrowOnRightBind = false;

            // 4. Host Dispose() while a Left eye capture is still held releases captured shadows cleanly
            int releasesBeforeDispose = handoff.ReleaseCalls;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                var pair = host.BeginPair(53, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                using (var l = host.BeginEye(0, cam, 53, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                check(handoff.HasCapturedShadowMaps, "Left eye capture held before host Dispose");
            }
            check(!handoff.HasCapturedShadowMaps && handoff.ReleaseCalls > releasesBeforeDispose,
                "Host Dispose() releases held captured shadow maps");

            // 5. Stale copied right-eye EyeLease.Dispose() MUST NOT release a later pair's captured shadows
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                SrpCoordinatorRuntimeHost.EyeLease staleRightCopy;
                using (var pair1 = host.BeginPair(54, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 54, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    var r = host.BeginEye(1, cam, 54, 80f, 4, 0UL, true, false, shadowSink);
                    staleRightCopy = r; // Copy holding earlier right-eye lease generation
                    r.Dispose();
                }

                int releasesBeforeStale = handoff.ReleaseCalls;
                using (var pair2 = host.BeginPair(55, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 55, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    check(handoff.HasCapturedShadowMaps, "Pair 2 Left eye capture active");
                    // Disposing stale right-eye copy from Pair 1 MUST be a complete no-op!
                    staleRightCopy.Dispose();
                    check(handoff.HasCapturedShadowMaps && handoff.ReleaseCalls == releasesBeforeStale,
                        "Stale copied right-eye EyeLease.Dispose() did not release Pair 2's captured shadow maps");
                    using (var r = host.BeginEye(1, cam, 55, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(r.Active && !camData.renderShadows, "Pair 2 Right eye still reuses captured shadows cleanly");
                    }
                }
            }

            camData.ThrowOnSetFalse = true;
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, CreateTargets(), null, null, provider))
            {
                using (var pair = host.BeginPair(51, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 51, 80f, 4, 0UL, true, false, shadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    using (var r = host.BeginEye(1, cam, 51, 80f, 4, 0UL, true, false, shadowSink))
                    {
                        check(!r.Active, "Throwing renderShadows setter fails closed");
                    }
                }
                check(host.Faulted && host.Coordinator.ShadowController.ShadowPassesSaved == 0 && camData.renderShadows,
                    "Throwing renderShadows setter reverts ShadowPassesSaved to 0 and restores renderShadows=true");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
