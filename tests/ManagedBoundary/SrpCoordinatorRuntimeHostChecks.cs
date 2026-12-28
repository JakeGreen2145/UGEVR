using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpCoordinatorRuntimeHostChecks
{
    struct CameraEyes : IStereoEyePass, IStereoCameraDraw<RenderTexture>
    {
        internal Camera camera;
        internal int draws;
        internal Action<int> afterDraw;
        public bool Render(int index, RenderTexture target, SrpCoordinatorRuntimeHost.EyeLease lease) =>
            lease.Active && target.IsCreated();
        public bool Current => camera;
        public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            if (index != (draws++ & 1)) return false;
            if (!frame.RenderCamera(ref this, target, index, camera)) return false;
            afterDraw?.Invoke(index);
            return true;
        }
    }

    sealed class VignetteFixture : MonoBehaviour
    {
        public bool ThrowOnDisable;
        public Action OnDisableCallback;
        bool state = true;
        public new bool enabled
        {
            get => state;
            set
            {
                state = value;
                if (!value)
                {
                    if (OnDisableCallback != null) OnDisableCallback();
                    if (ThrowOnDisable)
                        throw new InvalidOperationException("Simulated Post-FX disable failure");
                }
            }
        }
    }

    sealed class SafePostFxFixture : MonoBehaviour
    {
        public new bool enabled { get; set; } = true;
    }

    static class MockSrpManager
    {
        public struct Context { }
        public static event Action<Context, Camera> beginCameraRendering;
        public static event Action<Context, Camera> endCameraRendering;
        public static event Action activeRenderPipelineTypeChanged;

        public static void FireCameraBegin(Camera cam) => beginCameraRendering?.Invoke(default(Context), cam);
        public static void FireCameraEnd(Camera cam) => endCameraRendering?.Invoke(default(Context), cam);
        public static void FireTypeChanged() => activeRenderPipelineTypeChanged?.Invoke();
    }

    sealed class MockShadowSink : ISrpShadowCascadeSink
    {
        public int CascadeCount = 1;
        public int Writes;
        public int Restores;
        int savedCount;

        public void BeginUpdate() { savedCount = CascadeCount; }
        public void SetCascadeCount(int count) { CascadeCount = count; }
        public void SetCascade(int cascadeIndex, StereoShadowCascade cascade) { ++Writes; }
        public void Restore() { CascadeCount = savedCount; ++Restores; }
    }

    sealed class MockRightEyeCullConsumer : ISrpRightEyeCullConsumer
    {
        public int ConsumedCount;
        public ulong LastToken;
        public bool RejectAll;
        public bool ThrowOnConsume;

        public bool ConsumeCullToken(ulong cullToken)
        {
            if (ThrowOnConsume) throw new InvalidOperationException("Simulated cull consumer failure");
            if (RejectAll || cullToken == 0) return false;
            LastToken = cullToken;
            ++ConsumedCount;
            return true;
        }
    }

    sealed class MockUrpAsset { }
    class MockUniversalRenderPipelineAsset
    {
        public int msaaSampleCount => 1;
        public bool supportsHDR => false;
    }
    sealed class MockHDRenderPipelineAsset : MockUniversalRenderPipelineAsset { }

    static SrpBindingTargets CreateTargets()
    {
        return new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            RenderPipelineManagerType = typeof(MockSrpManager),
            CameraType = typeof(Camera)
        };
    }

    internal static void CheckOptIn(Action<bool, string> check, string key,
        Func<SrpCoordinatorConfig, bool> enabled,
        out SrpCoordinatorConfig defaults, out SrpCoordinatorConfig optedIn)
    {
        string Read(string name) => name == key ? "1" : null;
        defaults = new SrpCoordinatorConfig(true, false, false, false);
        optedIn = new SrpCoordinatorConfig(true, false, false, false, environment: new SrpEnvironment(Read));
        var disabled = new SrpCoordinatorConfig(false, false, false, false, environment: new SrpEnvironment(Read));
        check(defaults.Enabled && !enabled(defaults), key + " defaults off");
        check(optedIn.Enabled && enabled(optedIn), key + "=1 enables the feature");
        check(!disabled.Enabled && !enabled(disabled), key + " requires the coordinator");
    }

    sealed class ProbeList { public List<int> m_VisibleProbes = new List<int>(); }
    sealed class PooledLists
    {
        public int cullingResults = 0;
        public List<int> visibleLights;
        public ProbeList hdProbeCullingResults;
    }

    static void CheckPooledLists(Action<bool, string> check)
    {
        var copy = (HdrpCopyResults<PooledLists>)HdrpCullResultsBridge.CompileCullResultsCopier(typeof(PooledLists));
        var src = new PooledLists { visibleLights = new List<int> { 1 }, hdProbeCullingResults = new ProbeList() };
        src.hdProbeCullingResults.m_VisibleProbes.Add(2);
        var dst = new PooledLists { visibleLights = src.visibleLights, hdProbeCullingResults = src.hdProbeCullingResults };
        copy(src, ref dst);
        src.visibleLights.Clear();
        src.hdProbeCullingResults.m_VisibleProbes.Clear();
        check(dst.visibleLights[0] == 1 && dst.hdProbeCullingResults.m_VisibleProbes[0] == 2, "Releasing one eye preserves the other eye's pooled lists");
        var retained = dst.hdProbeCullingResults;
        copy(new PooledLists(), ref dst);
        check(dst.visibleLights.Count == 0 && dst.hdProbeCullingResults == retained && retained.m_VisibleProbes.Count == 0,
            "Absent cull lists clear stale results and retain independent pooled storage");
    }

    static void CheckCullHandleLifetime(Action<bool, string> check)
    {
        var sceneGuard = new SrpCullContext<int> { HasParameterGuard = true };
        try
        {
            int scans = 0;
            bool hint = true;
            Func<bool> probe = () => { ++scans; return hint; };
            check(!sceneGuard.CanRemoveOcclusion(probe) && sceneGuard.OcclusionReason == "occlusion_scene_hint_refused",
                "An authored occlusion volume preserves per-eye culling");
            hint = false;
            check(!sceneGuard.CanRemoveOcclusion(probe) && scans == 1, "The scene hint is cached across pairs");
            UnityEngine.SceneManagement.SceneManager.Unload(default);
            check(sceneGuard.CanRemoveOcclusion(probe) && scans == 2, "An unload invalidates the cost hint");
            hint = true;
            for (int i = 1; i < SrpOcclusionAdmission.RefreshInterval; ++i) sceneGuard.CanRemoveOcclusion(probe);
            check(!sceneGuard.CanRemoveOcclusion(probe) && scans == 3,
                "A portal activated in the same scene invalidates negative evidence at bounded cost");
            UnityEngine.SceneManagement.SceneManager.ChangeActive(default, default);
            hint = false;
            check(sceneGuard.CanRemoveOcclusion(probe), "New scene admitted before arming");
            UnityEngine.SceneManagement.SceneManager.Load(default);
            check(!sceneGuard.ArmUnion(new Camera { useOcclusionCulling = true }, true) &&
                sceneGuard.OcclusionReason == "occlusion_scene_changed", "Scene transition prevents rearming stale approval");
            check(!sceneGuard.CanRemoveOcclusion(() => throw new InvalidOperationException()),
                "Probe failure preserves native occlusion");
        }
        finally { sceneGuard.Close(); }

        var first = new SrpCullContext<int>();
        var second = new SrpCullContext<int>();
        object handle = null;
        first.BeginRender();
        first.Record(41);
        check(first.Capture(7, ref handle), "Live left eye produces a cull handle");
        second.BeginRender();
        second.Record(42);
        check(!second.Bind(7, handle), "Matching token and generation cannot cross pipelines");
        first.BeginRender();
        check(!first.Bind(7, handle) && !first.TryReuse(out _),
            "Nested render cannot bind or consume the outer cull context");
        first.EndRender();
        first.Record(41);
        check(first.Capture(7, ref handle) && first.Bind(7, handle) && first.TryReuse(out var value) && value == 41 && !first.RightEyeBound,
            "Outer render consumes its bound cull handle once");
        first.EndRender();
        first.BeginRender();
        first.Record(43);
        check(!first.Bind(7, handle), "Reusing a token cannot revive an earlier render's handle");
        first.Release(ref handle);
        first.Close();
        second.Close();
    }

    public static void Run(Action<bool, string> check)
    {
        CheckCullHandleLifetime(check);
        CheckPooledLists(check);
        CheckReusePolicy(check);
        // One flag must enable exactly its own service. Check the real host factory
        // as well as the configuration so a swapped constructor argument fails CI.
        var features = new (string Key, Func<SrpCoordinatorRuntimeHost, bool> Active)[]
        {
            (SrpCoordinatorConfig.EnvEnableMsaaGuard, h => h.MsaaAndHdrTargetGuard != null),
            (SrpCoordinatorConfig.EnvEnableOverlayStereo, h => h.OverlayStackStereoCoordinator != null),
            (SrpCoordinatorConfig.EnvEnablePostFxGuard, h => h.PostFxSafetyGuard != null),
            (SrpCoordinatorConfig.EnvEnableRenderScaleGuard, h => h.RenderScaleGuard != null),
            (SrpCoordinatorConfig.EnvEnableShaderStateGuard, h => h.ShaderGlobalStateGuard != null),
            (SrpCoordinatorConfig.EnvEnableSpiProbe, h => h.SinglePassStereoDetector != null),
            (SrpCoordinatorConfig.EnvEnableTelemetry, h => h.TelemetryExporter != null),
            (SrpCoordinatorConfig.EnvEnableProjectionParityGuard, h => h.ProjectionParityGuard != null),
            (SrpCoordinatorConfig.EnvEnableQualityPreset, h => h.QualityPresetController != null)
        };
        // The Unity stand-in lacks the static Shader API. Inject an inert guard
        // to test host selection without simulating a graphics device.
        var shaderGuard = new SrpShaderKeywordAndGlobalStateGuard(new SrpShaderStateGuardConfig(true), null);
        for (int selected = -1; selected < features.Length; ++selected)
        {
            string key = selected < 0 ? null : features[selected].Key;
            var config = new SrpCoordinatorConfig(true, false, false, false, environment: new SrpEnvironment(k => k == key ? "1" : null));
            using var host = SrpCoordinatorRuntimeHost.CreateForTargets(config, CreateTargets(), shaderGlobalStateGuard: shaderGuard);
            foreach (var feature in features)
                check(feature.Active(host) == (key == feature.Key),
                    (key ?? "Defaults") + " unexpected service state for " + feature.Key);
        }

        // 1. Strictly opt-in by default (disabled config returns null host)
        var disabledCfg = new SrpCoordinatorConfig(false, true, false, false);
        check(!disabledCfg.Enabled && !disabledCfg.NeutralizePostFx && !disabledCfg.SharedStereoCulling && !disabledCfg.StereoShadowReuse,
            "SrpCoordinatorConfig defaults strictly disabled");
        check(SrpCoordinatorRuntimeHost.CreateForTargets(disabledCfg, CreateTargets()) == null,
            "Disabled config creates null runtime host (zero overhead)");

        Func<string, string> preset = key => key == SrpCoordinatorConfig.EnvStereoReuse ? "1" : null;
        var reuse = new SrpCoordinatorConfig(true, false, false, false, environment: new SrpEnvironment(preset));
        check(reuse.SharedStereoCulling && reuse.StereoShadowReuse &&
            !new SrpCoordinatorConfig(false, false, false, false, environment: new SrpEnvironment(preset)).Enabled,
            "Stereo reuse preset requires explicit coordinator activation");
        var partial = new SrpCoordinatorConfig(true, false, false, false, environment: new SrpEnvironment(key => key == SrpCoordinatorConfig.EnvSharedStereoCulling ? "0" : preset(key)));
        check(!partial.SharedStereoCulling && partial.StereoShadowReuse, "Individual override wins over preset");

        // 2. Environment variable opt-in override
        var envMap = new Dictionary<string, string>
        {
            { SrpCoordinatorConfig.EnvEnableCoordinator, "1" },
            { SrpCoordinatorConfig.EnvNeutralizePostFx, "true" },
            { SrpCoordinatorConfig.EnvSharedStereoCulling, "1" },
            { SrpCoordinatorConfig.EnvStereoShadowReuse, "1" }
        };
        var envCfg = new SrpCoordinatorConfig(false, false, false, false, environment: new SrpEnvironment(k => envMap.TryGetValue(k, out var v) ? v : null));
        check(envCfg.Enabled && envCfg.NeutralizePostFx && envCfg.SharedStereoCulling && envCfg.StereoShadowReuse,
            "Env vars enable opt-in coordinator flags");

        // 3. Full Left -> Right stereo pair with Post-FX neutralization + transactional UnityCameraCullingSink
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            var cam = new Camera { enabled = true, useOcclusionCulling = false, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var vignette = new VignetteFixture();
            var safe = new SafePostFxFixture();
            cam.AttachedComponents = new Component[] { vignette, safe };

            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            var scaleConfig = new SrpCoordinatorConfig(true, false, false, false, enableRenderScaleGuard: true,
                enableProjectionParityGuard: true, enableMsaaAndHdrGuard: true);
            var scaleGuard = new SrpRenderScaleAndViewportGuard(new SrpRenderScaleGuardConfig(true), () => null);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(scaleConfig, CreateTargets(), renderScaleGuard: scaleGuard))
            {
                var reused = new Camera { enabled = true, rect = new Rect(0, 0, 1, 1), pixelWidth = 64, pixelHeight = 64 };
                var view = new Matrix4x4();
                for (int i = 0; i < 4; ++i) view[i, i] = 1;
                reused.worldToCameraMatrix = view;
                reused.projectionMatrix = Matrix4x4.Frustum(-1, 1, -1, 1, .1f, 100);
                reused.nearClipPlane = .1f;
                reused.farClipPlane = 100;
                using (var frame = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                {
                    using (frame.BeginEye(0, reused)) { }
                    reused.pixelWidth = 32;
                    reused.farClipPlane = 80;
                    using (var eye = frame.BeginEye(1, reused))
                        check(eye.Active, "Opt-in viewport diagnostics leave the right eye active");
                }
                check(host.LastProjectionParityStatus == SrpStereoProjectionParityStatus.ClipPlaneMismatch &&
                    host.LastProjectionParityResult.LeftFarClip == 100 && host.LastProjectionParityResult.RightFarClip == 80,
                    "Sequential views retain independent clip planes");
                var result = host.LastRenderScaleResult;
                check(host.RenderScaleChecks == 1 && result.Status == SrpRenderScaleStatus.EyeDimensionMismatch &&
                    result.LeftWidth == 64 && result.RightWidth == 32, "Reused camera retains both eye dimensions");
                using (var skipped = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                    using (skipped.BeginEye(0, reused)) { }
                check(host.RenderScaleChecks == 1 && host.ProjectionParityChecks == 1,
                    "An interrupted pair does not publish either comparison");

                var pass = new CameraEyes { camera = reused };
                var left = new RenderTexture { width = 32, height = 64 };
                var right = new RenderTexture { width = 64, height = 64 };
                using (var bad = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                    check(!bad.Execute(ref pass, left, right) && pass.draws == 0 &&
                        host.LastMsaaHdrStatus == SrpMsaaHdrStatus.EyePairAsymmetry, "Reject mismatched targets before drawing");
                right.width = left.width;
                right.depth = 16;
                using (var depth = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                    check(!depth.Execute(ref pass, left, right) && pass.draws == 0 &&
                        host.LastEyeTargetParityStatus == SrpEyeTargetParityIssue.DepthMismatch &&
                        host.LastMsaaHdrResult.IsOk, "Matching color targets must still agree on depth");
                right.depth = left.depth;
                using (var next = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                    check(next.Execute(ref pass, left, right) && pass.draws == 2 && host.LastMsaaHdrResult.IsOk,
                        "A later pair can render with matching targets");
                check(host.RenderScaleChecks == 2 && host.LastRenderScaleResult.IsOk &&
                    host.ProjectionParityChecks == 2 && host.LastProjectionParityResult.IsOk,
                    "Fresh pair replaces both measurements");
                var second = new Camera { nearClipPlane = .1f, farClipPlane = 80, projectionMatrix = reused.projectionMatrix,
                    worldToCameraMatrix = view };
                second.transform.position = new Vector3(6, 0, 0);
                var guard = host.ProjectionParityGuard;
                var baseline = guard.ValidateCameras(reused, second, 100);
                check(baseline.IsOk && baseline.BaselineChecked && Math.Abs(baseline.BaselineMeters - .06f) < 1e-6f &&
                    guard.ValidateCameras(reused, second, 0).Status == SrpStereoProjectionParityStatus.BaselineInvalid,
                    "Explicit camera pairs convert world units and reject invalid scales");
                view[2, 1] = float.NaN;
                var invalid = guard.ValidateMatrices(reused.projectionMatrix, second.projectionMatrix,
                    view, second.worldToCameraMatrix, .1f, 80, .1f, 80);
                check(invalid.Status == SrpStereoProjectionParityStatus.InvalidMatrix &&
                    invalid.Flags == SrpStereoProjectionParityFlags.NonFiniteViewMatrix, "Matrix inputs use the same parity checks");

                var stale = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF);
                var copy = stale;
                stale.Dispose();
                using (var current = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                using (var nested = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                    check(!copy.Execute(ref pass, left, right) && !nested.Execute(ref pass, left, right) &&
                        current.Execute(ref pass, left, right) && pass.draws == 4,
                        "Neither a copied nor a nested frame can draw against the active pair");

                var fallback = new CameraEyes { camera = reused, draws = 1 };
                using (var frame = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF))
                {
                    using (frame.BeginEye(0, reused)) { }
                    check(frame.Execute(ref fallback, left, right, StereoPairProgress.Left) && fallback.draws == 2,
                        "A left-only single-context fallback renders only the missing eye");
                    check(frame.Execute(ref fallback, left, right, StereoPairProgress.Both) && fallback.draws == 2,
                        "A paired camera draw never replays either eye");
                    check(!frame.Execute(ref fallback, left, right, StereoPairProgress.Failed) && fallback.draws == 2,
                        "A failed pair cannot be replayed");
                }
                check(!copy.Execute(ref fallback, left, right, StereoPairProgress.Both) &&
                    !copy.Execute(ref fallback, left, right, StereoPairProgress.Left) && fallback.draws == 2,
                    "Expired paired cameras cannot continue or submit");

                // A Unity callback may end the current pair and open another on the same host.
                for (int interrupt = 0; interrupt < 2; interrupt++)
                {
                    var original = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF);
                    StereoFrameExecutor replacement = default;
                    pass = new CameraEyes { camera = reused, afterDraw = index =>
                    {
                        if (index != interrupt) return;
                        original.Dispose();
                        replacement = new StereoFrameExecutor(host, reused, leftPose, leftF, rightPose, rightF);
                    }};
                    try
                    {
                        var borrowed = original;
                        check(!borrowed.Execute(ref pass, left, right) && pass.draws == interrupt + 1,
                            "Revoking a frame after either eye prevents further draws and submission");
                        using (var revoked = borrowed.BeginEye(0, reused))
                            check(!revoked.Active, "A stale executor cannot borrow its replacement's eye");
                        pass = new CameraEyes { camera = reused };
                        check(replacement.Execute(ref pass, left, right) && pass.draws == 2,
                            "A replacement pair still owns both eyes");
                    }
                    finally { replacement.Dispose(); original.Dispose(); }
                }
            }

            StereoFrameExecutor interrupted = default;
            var reentrant = new SrpMsaaAndHdrTargetGuard(new SrpMsaaAndHdrTargetGuardConfig(true), () =>
            {
                interrupted.Dispose();
                return UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            });
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(scaleConfig, CreateTargets(), msaaAndHdrTargetGuard: reentrant))
            {
                var pass = new CameraEyes { camera = cam };
                interrupted = new StereoFrameExecutor(host, cam, leftPose, leftF, rightPose, rightF);
                check(!interrupted.Execute(ref pass, new RenderTexture { width = 16, height = 16 },
                    new RenderTexture { width = 16, height = 16 }) && pass.draws == 0 &&
                    host.LastMsaaHdrStatus == SrpMsaaHdrStatus.Disabled && !host.Coordinator.IsFrameActive,
                    "Ending a pair inside the asset getter cancels both draws and does not publish a stale target result");
            }

            var mockShadowSink = new MockShadowSink();
            var mockCullConsumer = new MockRightEyeCullConsumer();
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(envCfg, CreateTargets()))
            {
                check(host != null && host.Active && !host.Faulted, "Host active when opted in");
                check(!host.HasVerifiedUrpPostFxNeutralization,
                    "Camera MonoBehaviour scan alone does not claim verified URP Volume post-FX neutralization");

                // 3a. Without a wired shadow sink or right-eye cull consumer, neither reuse counter may increment
                check(!host.CullBridgeReady && !host.ShadowBridgeReady, "Requests alone do not install bridges");
                using (var empty = host.BeginPair(8, cam, leftPose, default(EyeFrustum),
                    rightPose, default(EyeFrustum), 0, 0, false))
                    check(empty.Active && host.Coordinator.PlannedCascadeCount == 0,
                        "Unwired host needs no frustum or cascade inputs");
                int cullWritesBeforeUnwired = cam.CullingWrites;
                using (var pair = host.BeginPair(9, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, null))
                {
                    using (var left = host.BeginEye(0, cam, 9, 80f, 4, 0UL, true, false, null))
                    {
                        left.CommitLeftEyeIfAuthorized();
                    }
                    using (var right = host.BeginEye(1, cam, 9, 80f, 4, 0UL, true, false, null)) { }
                }
                check(host.Coordinator.ShadowController.ShadowPassesSaved == 0,
                    "No false shadow-reuse receipt when no shadow sink is wired");
                check(host.Coordinator.CullSession.SharedCullHits == 0 && cam.CullingWrites == cullWritesBeforeUnwired,
                    "No false shared-cull receipt or cullingMatrix write when no right-eye cull consumer is wired");

                // 3b. With an explicit wired right-eye cull consumer + shadow sink + non-zero light hash, both reuse paths credit accurately
                using (var pair = host.BeginPair(10, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, mockCullConsumer))
                {
                    check(pair.Active, "Pair lease active");
                    check(cam.AutomaticCulling, "Camera starts with automatic culling");

                    using (var left = host.BeginEye(0, cam, 10, 80f, 4, 0x1234UL, true, false, mockShadowSink))
                    {
                        check(left.Active, "Left eye lease active");
                        check(!vignette.enabled && safe.enabled, "VR-breaking Vignette suppressed during Left eye while safe component untouched");
                        check(!cam.AutomaticCulling, "Union culling matrix written to Camera.cullingMatrix on Left eye");
                        check(mockShadowSink.CascadeCount == 4 && mockShadowSink.Writes == 4, "Shadow sink received 4 union cascades");
                        MockSrpManager.FireCameraBegin(cam);
                        left.CommitLeftEyeIfAuthorized();
                        MockSrpManager.FireCameraEnd(cam);
                    }
                    check(vignette.enabled, "Vignette restored after Left eye");
                    check(cam.AutomaticCulling, "Camera culling restored to automatic after Left eye");
                    check(mockShadowSink.CascadeCount == 1 && mockShadowSink.Restores == 1, "Shadow sink restored after Left eye");

                    using (var right = host.BeginEye(1, cam, 10, 80f, 4, 0x1234UL, true, false, mockShadowSink))
                    {
                        check(right.Active, "Right eye lease active");
                        check(!vignette.enabled, "Vignette suppressed during Right eye");
                        check(cam.AutomaticCulling, "Right eye reuses Left eye cull without overwriting Camera.cullingMatrix");
                        check(mockCullConsumer.ConsumedCount == 1 && mockCullConsumer.LastToken != 0,
                            "Right-eye cull consumer received Left eye's shared cull token");
                        MockSrpManager.FireCameraBegin(cam);
                        MockSrpManager.FireCameraEnd(cam);
                    }
                    check(vignette.enabled, "Vignette restored after Right eye");
                }
                check(host.Coordinator.CullSession.SharedCullHits == 1 && host.Coordinator.ShadowController.ShadowPassesSaved == 1,
                    "Shared stereo cull and wired shadow pass reuse credited strictly when consumers are wired");

                // 4. Occlusion culling active -> per-eye cull fallback (does NOT touch Camera.cullingMatrix), Post-FX still protected
                cam.useOcclusionCulling = true;
                int writesBefore = cam.CullingWrites;
                using (var pair = host.BeginPair(11, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, mockCullConsumer))
                using (var left = host.BeginEye(0, cam, 11, 80f, 4, 0x1234UL, true, false, mockShadowSink))
                {
                    check(cam.CullingWrites == writesBefore, "Occlusion culling active skips union Camera.cullingMatrix override");
                    check(!vignette.enabled, "Post-FX neutralization still active when occlusion culling falls back");
                }
                check(vignette.enabled, "Vignette restored after occlusion-fallback eye");
                cam.useOcclusionCulling = false;

                // 5. Zero-allocation hot path across 1,000 stereo pairs
                //    (Use SharedStereoCulling=false in ManagedBoundary because CameraFixture.Matrix4x4
                //     clones a heap float[16] on every indexer write; real Unity Matrix4x4 is a value struct.)
                var zeroAllocCfg = new SrpCoordinatorConfig(true, true, false, true);
                using (var zeroAllocHost = SrpCoordinatorRuntimeHost.CreateForTargets(zeroAllocCfg, CreateTargets()))
                {
                    for (int i = 20; i < 30; ++i)
                    {
                        using (var pair = zeroAllocHost.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                        {
                            using (var l = zeroAllocHost.BeginEye(0, cam, i, 80f, 4, 0xCAFEUL, true, false, mockShadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                            using (var r = zeroAllocHost.BeginEye(1, cam, i, 80f, 4, 0xCAFEUL, true, false, mockShadowSink)) { }
                        }
                    }
                    NoAllocations.OnCurrentThread(check, 1000, i =>
                    {
                        using (var pair = zeroAllocHost.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                        {
                            using (var l = zeroAllocHost.BeginEye(0, cam, i, 80f, 4, 0xCAFEUL, true, false, mockShadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                            using (var r = zeroAllocHost.BeginEye(1, cam, i, 80f, 4, 0xCAFEUL, true, false, mockShadowSink)) { }
                        }
                    }, start: 30);
                }
            }

            // 6. Fail-closed rollback on exception: throwing Post-FX setter rolls back Camera.cullingMatrix and trips Faulted cleanly
            var warnings = new List<string>();
            var customMatrix = new Matrix4x4 { Marker = 77 };
            cam.cullingMatrix = customMatrix; // Non-automatic override
            vignette.ThrowOnDisable = true;

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(envCfg, CreateTargets(), msg => warnings.Add(msg)))
            {
                using (var pair = host.BeginPair(50, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, mockCullConsumer))
                using (var left = host.BeginEye(0, cam, 50, 80f, 4, 0x1234UL, true, false, mockShadowSink))
                {
                    check(!left.Active, "BeginEye failed closed and returned inactive EyeLease");
                }
                check(host.Faulted && !host.Active, "Host tripped fail-closed after BeginEye exception");
                check(warnings.Count == 1 && warnings[0].Contains("SRP_COORDINATOR_FAIL_CLOSED"), "Logged one fail-closed warning");
                check(!cam.AutomaticCulling && cam.cullingMatrix.Marker == 77, "Camera's prior non-automatic cullingMatrix restored after rollback");
                check(vignette.enabled, "Vignette rolled back after throwing setter");
            }

            // 7. Consumer returning false or throwing MUST leave SharedCullHits == 0 and restore Post-FX cleanly
            vignette.ThrowOnDisable = false;
            cam.ResetCullingMatrix();
            var rejectingConsumer = new MockRightEyeCullConsumer { RejectAll = true };
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(envCfg, CreateTargets()))
            {
                using (var pair = host.BeginPair(60, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, rejectingConsumer))
                {
                    using (var l = host.BeginEye(0, cam, 60, 80f, 4, 0x1234UL, true, false, mockShadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    using (var r = host.BeginEye(1, cam, 60, 80f, 4, 0x1234UL, true, false, mockShadowSink))
                    {
                        check(!r.Active, "Rejected right-eye consumer returns inactive EyeLease");
                    }
                }
                check(host.Faulted && host.Coordinator.CullSession.SharedCullHits == 0 && vignette.enabled,
                    "Consumer returning false leaves SharedCullHits == 0 and restores Post-FX");
            }

            var throwingConsumer = new MockRightEyeCullConsumer { ThrowOnConsume = true };
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(envCfg, CreateTargets()))
            {
                using (var pair = host.BeginPair(61, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, throwingConsumer))
                {
                    using (var l = host.BeginEye(0, cam, 61, 80f, 4, 0x1234UL, true, false, mockShadowSink)) { l.CommitLeftEyeIfAuthorized(); }
                    using (var r = host.BeginEye(1, cam, 61, 80f, 4, 0x1234UL, true, false, mockShadowSink))
                    {
                        check(!r.Active, "Throwing right-eye consumer returns inactive EyeLease");
                    }
                }
                check(host.Faulted && host.Coordinator.CullSession.SharedCullHits == 0 && vignette.enabled,
                    "Consumer throwing exception leaves SharedCullHits == 0 and restores Post-FX");
            }

            // 8. Polling-only Unity (no activeRenderPipelineTypeChanged event): a Post-FX callback
            //    that swaps the active pipeline during BeginEye() must still be observed by the
            //    returned EyeScope.PipelineKind instead of reporting the stale pre-callback kind.
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            var pollingTargets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                RenderPipelineManagerType = typeof(MockPollingOnlySrpManager),
                CameraType = typeof(Camera)
            };
            var pollingChokepoint = new SrpDispatchChokepoint(pollingTargets);
            var swapPostFx = new PostFxNeutralizer(SrpRendererFeatureScanner.DefaultRendererFeatureHazards);
            swapPostFx.RegisterTarget(vignette);
            var swapOpts = new SrpStereoCoordinatorOptions
            {
                EnablePostFxNeutralization = true,
                EnableSharedStereoCulling = true,
                EnableStereoShadowReuse = true
            };
            vignette.OnDisableCallback = () =>
            {
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockHDRenderPipelineAsset();
            };
            try
            {
                using (var coord = new SrpStereoPipelineCoordinator(pollingChokepoint, swapPostFx, null, null, swapOpts))
                {
                    coord.Attach();
                    check(!coord.Chokepoint.HasPipelineTypeChangedEvent,
                        "Polling-only SRP manager has no activeRenderPipelineTypeChanged event");
                    var frame = new StereoFrameDescriptor(70, -1, false, leftPose, leftF, rightPose, rightF, 80f, 4);
                    var plan = coord.BeginStereoFrame(frame);
                    check(plan.PipelineKind == RenderPipelineKind.Universal,
                        "BeginStereoFrame observes initial Universal pipeline");
                    var shadowState = new ShadowStateFingerprint(70, -1, 4, 80f, 3UL, true);
                    using (var scope = coord.BeginEye(0, cam, 70, -1, false, shadowState))
                    {
                        check(scope.PipelineSwappedMidFrame && scope.CullDecision.Action == StereoCullAction.FallbackPerEyeCull &&
                            scope.ShadowDecision.Action == ShadowEyeAction.FallbackRenderPerEye,
                            "Callback-driven pipeline changes revoke cull and shadow decisions before they are bound");
                        check(scope.PipelineKind == RenderPipelineKind.HighDefinition,
                            "BeginEye observes callback-driven pipeline swap on polling-only Unity instead of stale pre-callback kind");
                    }
                    coord.EndStereoFrame();
                }
            }
            finally
            {
                vignette.OnDisableCallback = null;
            }

            // 9. Lifecycle hardening: 0 B disabled CreateForUnity, one-shot diagnostics on pipeline swap,
            //    one-shot diagnostics on fault teardown, idempotent Dispose(), and 0 B steady-state pairs.
            NoAllocations.OnCurrentThread(check, 1000, i =>
            {
                if (SrpCoordinatorRuntimeHost.CreateForUnity(SrpCoordinatorConfig.Disabled) != null)
                    throw new InvalidOperationException("Disabled CreateForUnity must return null");
            });

            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            var swapInfos = new List<string>();
            var swapWarnings = new List<string>();
            var swapOnlyCfg = new SrpCoordinatorConfig(true, true, false, false, enableMsaaAndHdrGuard: true,
                enableProjectionParityGuard: true, enableRenderScaleGuard: true);
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                swapOnlyCfg, CreateTargets(), msg => swapWarnings.Add(msg), logInfo: msg => swapInfos.Add(msg), checkpointIntervalPairs: 100000))
            {
                // Pair 1 logs initial checkpoint (pair 1)
                using (var p1 = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var e0 = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false)) { }
                int countAfterPair1 = swapInfos.Count;

                // Swap active pipeline URP -> HDRP -> must emit exactly ONE one-shot SRP_COORDINATOR_STATS line!
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockHDRenderPipelineAsset();
                using (var p2 = host.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var e0 = host.BeginEye(0, cam, 2, 80f, 4, 0UL, true, false)) { }
                check(swapInfos.Count == countAfterPair1 + 1 &&
                      swapInfos[swapInfos.Count - 1].IndexOf("SRP_COORDINATOR_STATS", StringComparison.Ordinal) == 0 &&
                      swapInfos[swapInfos.Count - 1].IndexOf("pipeline=HighDefinition", StringComparison.Ordinal) >= 0 &&
                      swapInfos[swapInfos.Count - 1].IndexOf("pipelineChanges=1", StringComparison.Ordinal) >= 0,
                    "Pipeline swap emits one-shot SRP_COORDINATOR_STATS line with updated pipeline=HighDefinition and pipelineChanges=1");

                // Steady-state pairs after swap allocate 0 B and emit 0 extra lines
                int countBeforeSteady = swapInfos.Count;
                var pass = new CameraEyes { camera = cam };
                var leftTarget = new RenderTexture { width = 64, height = 64 };
                var rightTarget = new RenderTexture { width = 64, height = 64 };
                using (var warm = new StereoFrameExecutor(host, cam, leftPose, leftF, rightPose, rightF))
                    check(warm.Execute(ref pass, leftTarget, rightTarget), "Warm both eye leases");
                int completed = 0;
                long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 1000; ++f)
                    using (var frame = new StereoFrameExecutor(host, cam, leftPose, leftF, rightPose, rightF))
                        if (frame.Execute(ref pass, leftTarget, rightTarget)) ++completed;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - beforeSteady;
                check(completed == 1000 && pass.draws == 2002 && bytes == 0 && swapInfos.Count == countBeforeSteady &&
                    host.ProjectionParityChecks == 1001 && host.RenderScaleChecks == 1001 &&
                    host.EyeTargetParityValidator.TotalChecks == 1001 &&
                    host.MsaaAndHdrTargetGuard.ReadDiagnostics().TotalChecks == 1001,
                    "Steady pairs draw both eyes with no extra logs or allocations, bytes=" + bytes);

                // Fault teardown emits one-shot SRP_COORDINATOR_STATS line with faulted=true alongside SRP_COORDINATOR_FAIL_CLOSED warning
                vignette.ThrowOnDisable = true;
                using (var pf = host.BeginPair(1003, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var ef = host.BeginEye(0, cam, 1003, 80f, 4, 0UL, true, false)) { }
                vignette.ThrowOnDisable = false;
                check(host.Faulted &&
                      swapWarnings.Count == 1 && swapWarnings[0].IndexOf("SRP_COORDINATOR_FAIL_CLOSED", StringComparison.Ordinal) >= 0 &&
                      swapInfos.Count == countBeforeSteady + 1 &&
                      swapInfos[swapInfos.Count - 1].IndexOf("faulted=true", StringComparison.Ordinal) >= 0 &&
                      swapInfos[swapInfos.Count - 1].IndexOf("faults=1", StringComparison.Ordinal) >= 0,
                    "Fault teardown emits one-shot SRP_COORDINATOR_STATS line with faulted=true alongside fail-closed warning");

                // Idempotent Dispose() does not throw or emit extra diagnostics
                int countBeforeDispose = swapInfos.Count;
                host.Dispose();
                host.Dispose();
                SrpCoordinatorDiagnostics afterDisposeDiag;
                check(!host.Active && !host.TryReadDiagnostics(out afterDisposeDiag) && swapInfos.Count == countBeforeDispose,
                    "Idempotent Dispose() leaves host inactive, TryReadDiagnostics=false, and emits no extra logs");
            }

            using (var closing = SrpCoordinatorRuntimeHost.CreateForTargets(envCfg, CreateTargets()))
            using (var pair = closing.BeginPair(72, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                vignette.OnDisableCallback = closing.Dispose;
                var eye = closing.BeginEye(0, cam, 72, 80f, 4, 0, false, false);
                vignette.OnDisableCallback = null;
                check(!eye.Active && !closing.Active && !closing.PostFx.IsInScope && vignette.enabled,
                    "Disposal inside a post-processing setter must restore the unpublished scope");
            }

            // 9b. Regression: re-entrant logInfo callback that disposes the host during BeginPair()
            //     pipeline-swap logging MUST return an inactive PairLease (never an active lease on a disposed host!).
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            SrpCoordinatorRuntimeHost reentrantHost = null;
            bool disposeOnSwapLog = false;
            reentrantHost = SrpCoordinatorRuntimeHost.CreateForTargets(
                swapOnlyCfg,
                CreateTargets(),
                null,
                logInfo: _ =>
                {
                    if (disposeOnSwapLog && reentrantHost != null)
                        reentrantHost.Dispose();
                },
                checkpointIntervalPairs: 100000);
            try
            {
                using (var p1 = reentrantHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(p1.Active, "Initial pair active before re-entrant pipeline-swap dispose test");
                }
                disposeOnSwapLog = true;
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockHDRenderPipelineAsset();
                using (var p2 = reentrantHost.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    check(!p2.Active && !reentrantHost.Active,
                        "Re-entrant logInfo Dispose() during BeginPair pipeline-swap logging returns inactive PairLease");
                }
            }
            finally
            {
                if (reentrantHost != null)
                    reentrantHost.Dispose();
            }

            // 10. Regression: EyeNearClipScope effective near plane keeps union culling aligned with near-field eyes.
            var clipCam = new Camera { nearClipPlane = 0.3f, farClipPlane = 100f };
            using (var nearScope = new EyeNearClipScope(clipCam, 0.05, 1.0))
            {
                check(Math.Abs(nearScope.EffectiveNear - 0.05f) < 1e-5f,
                    "EyeNearClipScope exposes effective clamped near plane before Apply()");
                var nearLeft = new EyeFrustum(-0.05, 0.05, -0.05, 0.05, nearScope.EffectiveNear, clipCam.farClipPlane);
                var nearRight = new EyeFrustum(-0.05, 0.05, -0.05, 0.05, nearScope.EffectiveNear, clipCam.farClipPlane);
                var union = StereoUnionFrustumBuilder.Build(leftPose, nearLeft, rightPose, nearRight);
                var nearPoint = new Position(0, 0, 0.1);
                check(union.NearPlane.SignedDistance(nearPoint) >= 0.0,
                    "Union frustum built from EyeNearClipScope.EffectiveNear encloses near-field geometry at z=0.1");
            }

            // 11. Regression: Throwing external renderer hooks never throw out of readiness getters or abort Dispose().
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
            var throwingSuppressor = new ThrowingShadowSuppressor();
            var throwingHost = SrpCoordinatorRuntimeHost.CreateForTargets(
                new SrpCoordinatorConfig(true, false, false, true),
                CreateTargets(),
                null,
                shadowPassSuppressor: throwingSuppressor);
            check(!throwingHost.ShadowBridgeReady,
                "ShadowBridgeReady catches external suppressor IsReady exceptions and returns false");
            bool disposeThrew = false;
            try { throwingHost.Dispose(); }
            catch { disposeThrew = true; }
            check(!disposeThrew && !throwingHost.Active,
                "Dispose isolates throwing renderer hooks and still completes coordinator teardown");

            var lateThrowingSuppressor = new ThrowingShadowSuppressor { ThrowOnReady = false, ThrowOnSuppressed = true };
            var lateThrowingHost = SrpCoordinatorRuntimeHost.CreateForTargets(
                new SrpCoordinatorConfig(true, false, false, true),
                CreateTargets(),
                null,
                shadowPassSuppressor: lateThrowingSuppressor);
            bool lateDisposeThrew = false;
            try { lateThrowingHost.Dispose(); }
            catch { lateDisposeThrew = true; }
            check(!lateDisposeThrew && !lateThrowingHost.Active && lateThrowingSuppressor.RestoreCalls == 1,
                "Dispose isolates throwing IsSuppressed getter, still attempts RestoreRightEyeShadows, and completes teardown");

            // 12. Regression: Throwing external shadow bridge during CreateForUnity and left-eye capture fails closed without escaping.
            var initThrowingBridge = new ThrowingShadowGlobalBridge { ThrowOnPropertyToId = true };
            var okSuppressor = new ThrowingShadowSuppressor { ThrowOnReady = false, ThrowOnSuppressed = false, ThrowOnRestore = false };
            bool createThrew = false;
            SrpStereoReuse safeInitHost = null;
            try
            {
                safeInitHost = SrpStereoReuse.ForUnity(
                    new SrpCoordinatorConfig(true, false, false, true),
                    SrpDispatchChokepoint.CreateForUnity(), initThrowingBridge, okSuppressor, null);
            }
            catch { createThrew = true; }
            check(!createThrew && safeInitHost != null && !safeInitHost.ShadowReady,
                "Reuse initialization catches throwing shadow bridge constructor and fails closed");
            if (safeInitHost != null) safeInitHost.Dispose();

            var lateBridge = new ThrowingShadowGlobalBridge();
            var lateHandoff = new UnitySrpShadowMapHandoff(lateBridge, SrpShadowPropertyProfile.Urp);
            lateBridge.ThrowOnIsValid = true;
            bool captureThrew = false;
            bool captured = false;
            try { captured = lateHandoff.CaptureLeftEyeShadows(4); }
            catch { captureThrew = true; }
            check(!captureThrew && !captured && !lateHandoff.IsReady,
                "UnitySrpShadowMapHandoff catches late throwing bridge.IsValid during IsReady and CaptureLeftEyeShadows");
            lateHandoff.Dispose();
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }

    sealed class ThrowingShadowSuppressor : ISrpShadowPassSuppressor
    {
        public bool ThrowOnReady = true;
        public bool ThrowOnSuppressed = true;
        public bool ThrowOnRestore = true;
        public int RestoreCalls;
        public bool IsReady { get { if (ThrowOnReady) throw new InvalidOperationException("hook IsReady boom"); return true; } }
        public bool IsSuppressed { get { if (ThrowOnSuppressed) throw new InvalidOperationException("hook IsSuppressed boom"); return true; } }
        public bool SuppressRightEyeShadows(UnityEngine.Camera rightEyeCamera) { return true; }
        public void RestoreRightEyeShadows()
        {
            ++RestoreCalls;
            if (ThrowOnRestore) throw new InvalidOperationException("hook Restore boom");
        }
    }

    sealed class ThrowingShadowGlobalBridge : ISrpShadowGlobalBridge
    {
        public bool ThrowOnIsValid;
        public bool ThrowOnPropertyToId;
        public bool IsValid { get { if (ThrowOnIsValid) throw new InvalidOperationException("bridge IsValid boom"); return true; } }
        public int PropertyToId(string name) { if (ThrowOnPropertyToId) throw new InvalidOperationException("bridge PropertyToId boom"); return 1; }
        public object GetGlobalTexture(int propertyId) => null;
        public void SetGlobalTexture(int propertyId, object texture) { }
        public bool CopyShadowTexture(object sourceTexture, ref object capturedTarget) => false;
        public void ReleaseShadowTexture(ref object capturedTarget) { capturedTarget = null; }
        public bool TryReadGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] destination, out int count) { count = 0; return false; }
        public void SetGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] matrices, int count) { }
        public ShadowVector4 GetGlobalVector(int propertyId) => default(ShadowVector4);
        public void SetGlobalVector(int propertyId, ShadowVector4 value) { }
    }

    static void CheckReusePolicy(Action<bool, string> check)
    {
        foreach (var (configured, value, expected) in new[]
        {
            (false, (string)null, false), (true, null, true),
            (false, "1", true), (true, "0", false)
        })
        {
            string Read(string key) => key == SrpCoordinatorConfig.EnvStereoReuse ? value : null;
            string inputs = $"configured={configured}, env={value ?? "unset"}";
            var cfg = new SrpCoordinatorConfig(true, true, configured, configured, environment: new SrpEnvironment(Read));
            check(cfg.SharedStereoCulling == expected && cfg.StereoShadowReuse == expected,
                "Reuse preset with " + inputs);
        }

        var killedCfg = new SrpCoordinatorConfig(true, true, true, true, environment: new SrpEnvironment(k => k == SrpCoordinatorConfig.EnvStereoReuse ? "0" : null));
        check(killedCfg.Enabled && !killedCfg.SharedStereoCulling && !killedCfg.StereoShadowReuse,
            "UGEVR_SRP_STEREO_REUSE=0 globally disables individual shared culling and shadow reuse settings");

        int masterReads = 0;
        string BothOff(string key)
        {
            if (key == SrpCoordinatorConfig.EnvStereoReuse) { ++masterReads; return "yes"; }
            return key == SrpCoordinatorConfig.EnvSharedStereoCulling || key == SrpCoordinatorConfig.EnvStereoShadowReuse
                ? "0" : null;
        }
        var resolved = new SrpCoordinatorConfig(true, false, true, true, environment: new SrpEnvironment(BothOff));
        check(!resolved.SharedStereoCulling && !resolved.StereoShadowReuse && masterReads == 1,
            "Explicit culling and shadow refusals survive the reuse preset without re-reading it");
        foreach (var config in new[] { resolved, killedCfg, SrpCoordinatorConfig.Disabled })
        {
            bool inspected = false;
            using var hooks = SrpStereoReuseInstaller.TryInstall(config, stacked: false,
                getPipelineOverride: () => { inspected = true; return null; });
            check(hooks == null && !inspected && masterReads == 1,
                "Disabled reuse never re-reads switches, inspects the renderer or installs patches");
        }
    }
}
