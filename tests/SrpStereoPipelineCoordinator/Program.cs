using System;
using System.Collections.Generic;
using Ugevr;

namespace UnityEngine.Rendering.Universal
{
    sealed class UniversalRenderPipelineAsset { }
    sealed class Vignette { public bool active = true; }
    sealed class LensDistortion { public bool active = true; }
}

namespace PineDraw
{
    sealed class PineRenderPipelineAsset { }
    sealed class PineSSRFeature
    {
        bool m_Active = true;
        public bool isActive => m_Active;
        public void SetActive(bool v) { m_Active = v; }
    }
}

static class Program
{
    struct FakeSrc { public IntPtr Ptr; }

    sealed class FakeCamera
    {
        public string Name;
        public delegate void CameraCallback(FakeCamera cam);
        public static CameraCallback onPreRender;
        public static CameraCallback onPostRender;
        public static void Reset() { onPreRender = null; onPostRender = null; }
    }

    static class FakeGraphicsSettings
    {
        static object pipeline;
        public static bool ThrowOnRead;
        public static object currentRenderPipeline
        {
            get => ThrowOnRead ? throw new InvalidOperationException("pipeline getter") : pipeline;
            set => pipeline = value;
        }
    }

    static class FakeRenderPipelineManager
    {
        public static event Action<FakeSrc, List<FakeCamera>> beginContextRendering;
        public static event Action<FakeSrc, List<FakeCamera>> endContextRendering;
        public static event Action<FakeSrc, FakeCamera> beginCameraRendering;
        public static event Action<FakeSrc, FakeCamera> endCameraRendering;
        public static event Action activeRenderPipelineTypeChanged;

        public static void FireContextBegin(FakeSrc c, List<FakeCamera> cams) => beginContextRendering?.Invoke(c, cams);
        public static void FireContextEnd(FakeSrc c, List<FakeCamera> cams) => endContextRendering?.Invoke(c, cams);
        public static void FireCameraBegin(FakeSrc c, FakeCamera cam) => beginCameraRendering?.Invoke(c, cam);
        public static void FireCameraEnd(FakeSrc c, FakeCamera cam) => endCameraRendering?.Invoke(c, cam);
        public static void FireTypeChanged() => activeRenderPipelineTypeChanged?.Invoke();
    }

    sealed class FakeCullingSink : ISrpCullingParametersSink
    {
        public int PlaneCount = 4;
        public int MatrixWrites;
        public int RestoreCount;
        public float MatrixSentinel = 99f;

        int savedPlaneCount;
        float savedMatrixSentinel;

        public void BeginUpdate()
        {
            savedPlaneCount = PlaneCount;
            savedMatrixSentinel = MatrixSentinel;
        }

        public void SetCullingPlaneCount(int count) { PlaneCount = count; }
        public void SetCullingPlane(int index, CullingPlane plane) { }
        public void SetCullingMatrix(float[] columnMajor16)
        {
            MatrixSentinel = columnMajor16[0];
            ++MatrixWrites;
        }

        public void Restore()
        {
            PlaneCount = savedPlaneCount;
            MatrixSentinel = savedMatrixSentinel;
            ++RestoreCount;
        }
    }

    sealed class FakeShadowSink : ISrpShadowCascadeSink
    {
        public int CascadeCount = 1;
        public int CascadeWrites;
        public int RestoreCount;
        public double Cascade0Radius = 12.5;
        public int ThrowOnCascadeIndex = -1;

        int savedCascadeCount;
        double savedCascade0Radius;

        public void BeginUpdate()
        {
            savedCascadeCount = CascadeCount;
            savedCascade0Radius = Cascade0Radius;
        }

        public void SetCascadeCount(int count)
        {
            CascadeCount = count;
        }

        public void SetCascade(int cascadeIndex, StereoShadowCascade cascade)
        {
            if (cascadeIndex == 0) Cascade0Radius = cascade.CullingSphere.Radius;
            ++CascadeWrites;
            if (cascadeIndex == ThrowOnCascadeIndex)
                throw new InvalidOperationException("Simulated partial shadow sink failure at cascade " + cascadeIndex);
        }

        public void Restore()
        {
            CascadeCount = savedCascadeCount;
            Cascade0Radius = savedCascade0Radius;
            ++RestoreCount;
        }
    }

    sealed class ThrowingPostFxVignette
    {
        bool state = true;
        public bool ThrowOnDisable;
        public bool enabled
        {
            get => state;
            set
            {
                state = value;
                if (!value && ThrowOnDisable)
                    throw new InvalidOperationException("Simulated Post-FX disable failure");
            }
        }
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    static SrpDispatchChokepoint CreateChokepoint()
    {
        return new SrpDispatchChokepoint(new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(FakeGraphicsSettings),
            RenderPipelineManagerType = typeof(FakeRenderPipelineManager),
            CameraType = typeof(FakeCamera)
        });
    }

    static void TestFullUrpStereoFrameLifecycle()
    {
        FakeCamera.Reset();
        FakeGraphicsSettings.currentRenderPipeline = new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset();

        var vignette = new UnityEngine.Rendering.Universal.Vignette { active = true };
        var distortion = new UnityEngine.Rendering.Universal.LensDistortion { active = true };
        var postFx = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        postFx.RegisterTarget(vignette);
        postFx.RegisterTarget(distortion);

        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
        var cam = new FakeCamera { Name = "Main" };
        var cullSink = new FakeCullingSink();
        var shadowSink = new FakeShadowSink();
        var ctx = new FakeSrc { Ptr = new IntPtr(0x1010) };

        var frameDesc = new StereoFrameDescriptor(10, -1, false, leftPose, leftF, rightPose, rightF, 80.0, 4);
        var shadowState = new ShadowStateFingerprint(10, -1, 4, 80f, 0xABCDUL, true);

        using (var coord = new SrpStereoPipelineCoordinator(CreateChokepoint(), postFx))
        {
            coord.Attach();
            var plan = coord.BeginStereoFrame(frameDesc);
            Assert(plan.PipelineKind == RenderPipelineKind.Universal && plan.PlannedCascadeCount == 4, "URP plan with 4 union cascades");

            ulong cullToken, shadowToken;
            using (var left = coord.BeginEye(0, cam, 10, -1, false, shadowState, cullSink, shadowSink))
            {
                Assert(left.CullDecision.Action == StereoCullAction.ExecuteUnionCull, "Left executes union cull");
                Assert(left.ShadowDecision.Action == ShadowEyeAction.RenderAndCapture, "Left renders & captures union shadows");
                Assert(cullSink.PlaneCount == 6 && cullSink.MatrixWrites == 1, "6 union planes + matrix applied");
                Assert(shadowSink.CascadeCount == 4 && shadowSink.CascadeWrites == 4, "4 union cascades applied");
                Assert(!vignette.active && !distortion.active, "Post-FX neutralized during Left eye");

                FakeRenderPipelineManager.FireCameraBegin(ctx, cam);
                cullToken = coord.CommitLeftEyeUnionCull();
                shadowToken = coord.CommitLeftEyeShadowCapture();
                FakeRenderPipelineManager.FireCameraEnd(ctx, cam);
            }

            Assert(vignette.active && distortion.active, "Post-FX restored after Left eye");
            Assert(cullSink.PlaneCount == 4 && cullSink.MatrixSentinel == 99f && cullSink.RestoreCount == 1,
                "Culling sink restored to prior state on Left EyeScope.Dispose()");
            Assert(shadowSink.CascadeCount == 1 && shadowSink.Cascade0Radius == 12.5 && shadowSink.RestoreCount == 1,
                "Shadow sink restored to prior state on Left EyeScope.Dispose()");
            Assert(coord.LastEyeSummary.CameraBeginCallbacks == 1 && coord.LastEyeSummary.CameraEndCallbacks == 1, "Left callbacks recorded");

            using (var right = coord.BeginEye(1, cam, 10, -1, false, shadowState, cullSink, shadowSink))
            {
                Assert(right.CullDecision.Action == StereoCullAction.ReuseLeftEyeCull &&
                       right.CullDecision.CullToken == cullToken, "Right reuses Left union cull");
                Assert(right.ShadowDecision.Action == ShadowEyeAction.ReuseCapturedShadows &&
                       right.ShadowDecision.ShadowMapToken == shadowToken, "Right reuses Left shadow maps");
                Assert(cullSink.MatrixWrites == 1 && shadowSink.CascadeWrites == 4, "Right eye did not re-upload cull or shadow cascades");
                Assert(!vignette.active && !distortion.active, "Post-FX neutralized during Right eye");

                FakeRenderPipelineManager.FireCameraBegin(ctx, cam);
                FakeRenderPipelineManager.FireCameraEnd(ctx, cam);
            }

            Assert(vignette.active && distortion.active, "Post-FX restored after Right eye");
            coord.EndStereoFrame();
            Assert(coord.CullSession.SharedCullHits == 1 && coord.ShadowController.ShadowPassesSaved == 1,
                "Both shared cull and shadow pass reuse credited");
        }
    }

    static void TestCustomSrpPipelineSwitchRecoveryAndOcclusionFallback()
    {
        FakeCamera.Reset();
        FakeGraphicsSettings.currentRenderPipeline = new PineDraw.PineRenderPipelineAsset();

        var ssr = new PineDraw.PineSSRFeature();
        var postFx = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        postFx.RegisterTarget(ssr);

        var leftPose = new RigidPose(new Position(-0.032, 0, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 0, 0), Orientation.Identity);
        var f = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.1, 100.0);
        var cam = new FakeCamera { Name = "PineCam" };
        var camList = new List<FakeCamera> { cam };
        var ctx = new FakeSrc();

        using (var coord = new SrpStereoPipelineCoordinator(CreateChokepoint(), postFx))
        {
            coord.Attach();

            // 1. Occlusion culling active -> cull falls back with OcclusionCullingActive, while shadows & Post-FX still run
            var occFrame = new StereoFrameDescriptor(20, -1, true, leftPose, f, rightPose, f, 60.0, 2);
            var occShadow = new ShadowStateFingerprint(20, -1, 2, 60f, 0x1234UL, true);
            coord.BeginStereoFrame(occFrame);
            using (var left = coord.BeginEye(0, cam, 20, -1, true, occShadow))
            {
                Assert(left.CullDecision.Action == StereoCullAction.FallbackPerEyeCull &&
                       left.CullDecision.FallbackReason == SharedStereoCullSession.OcclusionCullingActiveReason,
                    "Occlusion culling forces per-eye cull fallback");
                Assert(left.ShadowDecision.Action == ShadowEyeAction.RenderAndCapture, "Shadow reuse still works when occlusion active");
                Assert(!ssr.isActive, "Custom SRP SSR still suppressed");
                FakeRenderPipelineManager.FireContextBegin(ctx, camList);
                coord.CommitLeftEyeShadowCapture();
                FakeRenderPipelineManager.FireContextEnd(ctx, camList);
            }
            Assert(coord.LastEyeSummary.UsedFrameFallbackOnly, "Custom SRP frame-only fallback observed");
            Assert(ssr.isActive, "SSR restored");

            // 2. Mid-frame pipeline switch (PineDraw -> Built-in via activeRenderPipelineTypeChanged)
            FakeGraphicsSettings.currentRenderPipeline = null;
            FakeRenderPipelineManager.FireTypeChanged();

            using (var right = coord.BeginEye(1, cam, 20, -1, true, occShadow))
            {
                Assert(right.PipelineKind == RenderPipelineKind.BuiltIn && right.PipelineSwappedMidFrame,
                    "Recovered Built-in pipeline automatically mid-frame");
                Assert(right.CullDecision.Action == StereoCullAction.FallbackPerEyeCull &&
                       right.ShadowDecision.Action == ShadowEyeAction.FallbackRenderPerEye,
                    "Mid-frame pipeline swap forces safe fallback for both cull and shadows");
                FakeCamera.onPreRender(cam);
                FakeCamera.onPostRender(cam);
            }
            Assert(coord.LastEyeSummary.CameraBeginCallbacks == 1 && coord.LastEyeSummary.CameraEndCallbacks == 1,
                "Built-in callbacks observed after hot-swap");
            coord.EndStereoFrame();
        }
    }

    static void TestBeginEyeExceptionRollbackAndStaleScope()
    {
        FakeCamera.Reset();
        FakeGraphicsSettings.currentRenderPipeline = new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset();

        var vignette = new ThrowingPostFxVignette();
        var postFx = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        postFx.RegisterTarget(vignette);

        var leftPose = new RigidPose(new Position(-0.032, 0, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 0, 0), Orientation.Identity);
        var f = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.1, 100.0);
        var cam = new FakeCamera { Name = "Cam" };
        var cullSink = new FakeCullingSink();
        var partialShadowSink = new FakeShadowSink { ThrowOnCascadeIndex = 1 };
        var frameDesc = new StereoFrameDescriptor(30, -1, false, leftPose, f, rightPose, f, 50.0, 4);
        var shadowState = new ShadowStateFingerprint(30, -1, 4, 50f, 0x5555UL, true);

        using (var coord = new SrpStereoPipelineCoordinator(CreateChokepoint(), postFx))
        {
            coord.Attach();
            coord.BeginStereoFrame(frameDesc);

            // 1. Partial shadowSink failure (mutates CascadeCount & Cascade0Radius, then throws on cascade 1):
            //    must restore BOTH shadowSink AND already-written cullSink to their exact prior states!
            bool threw = false;
            try
            {
                using (coord.BeginEye(0, cam, 30, -1, false, shadowState, cullSink, partialShadowSink)) { }
            }
            catch (InvalidOperationException ex)
            {
                threw = ex.Message.Contains("partial shadow sink");
            }
            Assert(threw, "Partial shadowSink exception propagated");
            Assert(!coord.IsEyeActive && !coord.ShadowController.IsEyeScopeActive && vignette.enabled,
                "All acquired scopes rolled back cleanly after partial shadowSink failure");
            Assert(cullSink.PlaneCount == 4 && cullSink.MatrixSentinel == 99f && cullSink.RestoreCount == 1,
                "Culling sink rolled back to exact prior state after partial shadowSink failure");
            Assert(partialShadowSink.CascadeCount == 1 && partialShadowSink.Cascade0Radius == 12.5 && partialShadowSink.RestoreCount == 1,
                "Shadow sink rolled back to exact prior state after partial write failure");
            coord.EndStereoFrame();

            // 2. Downstream Post-FX failure after BOTH cullSink and shadowSink succeeded:
            //    must restore BOTH shadowSink AND cullSink (and vignette) cleanly!
            var healthyShadowSink = new FakeShadowSink();
            vignette.ThrowOnDisable = true;
            var frame1b = new StereoFrameDescriptor(31, -1, false, leftPose, f, rightPose, f, 50.0, 4);
            var shadow1b = new ShadowStateFingerprint(31, -1, 4, 50f, 0x5555UL, true);
            coord.BeginStereoFrame(frame1b);

            bool postFxThrew = false;
            try
            {
                using (coord.BeginEye(0, cam, 31, -1, false, shadow1b, cullSink, healthyShadowSink)) { }
            }
            catch (InvalidOperationException ex)
            {
                postFxThrew = ex.Message.Contains("Post-FX disable failure");
            }
            Assert(postFxThrew, "Post-FX failure propagated");
            Assert(!coord.IsEyeActive && !coord.ShadowController.IsEyeScopeActive && vignette.enabled,
                "Scopes and throwing Post-FX rolled back cleanly");
            Assert(cullSink.PlaneCount == 4 && cullSink.MatrixSentinel == 99f && cullSink.RestoreCount == 2,
                "Culling sink restored after downstream Post-FX failure");
            Assert(healthyShadowSink.CascadeCount == 1 && healthyShadowSink.Cascade0Radius == 12.5 && healthyShadowSink.RestoreCount == 1,
                "Shadow sink restored after downstream Post-FX failure");
            coord.EndStereoFrame();
            vignette.ThrowOnDisable = false;

            // 3. Stale copied EyeScope cannot terminate a later eye scope
            var frame2 = new StereoFrameDescriptor(32, -1, false, leftPose, f, rightPose, f, 50.0, 2);
            var shadow2 = new ShadowStateFingerprint(32, -1, 2, 50f, 0x5555UL, true);
            coord.BeginStereoFrame(frame2);
            var scope1 = coord.BeginEye(0, cam, 32, -1, false, shadow2);
            var staleCopy = scope1;
            coord.CommitLeftEyeUnionCull();
            coord.CommitLeftEyeShadowCapture();
            scope1.Dispose();
            using (var scope2 = coord.BeginEye(1, cam, 32, -1, false, shadow2))
            {
                staleCopy.Dispose();
                Assert(coord.IsEyeActive && !vignette.enabled && coord.ShadowController.IsEyeScopeActive,
                    "Stale copied EyeScope.Dispose() ignored during later eye");
            }
            coord.EndStereoFrame();

            coord.BeginStereoFrame(frameDesc);
            var interrupted = coord.BeginEye(0, cam, 30, -1, false, shadowState, cullSink, healthyShadowSink);
            FakeGraphicsSettings.ThrowOnRead = true;
            bool reported = false;
            try { interrupted.Dispose(); }
            catch (InvalidOperationException error) { reported = error.Message == "pipeline getter"; }
            finally { FakeGraphicsSettings.ThrowOnRead = false; }
            Assert(reported && vignette.enabled && !postFx.IsInScope && !coord.ShadowController.IsEyeScopeActive &&
                healthyShadowSink.RestoreCount == 2 && cullSink.RestoreCount == 3,
                "A failed pipeline poll reports the fault after every eye mutation has been restored");
            coord.EndStereoFrame();
        }
    }

    static void TestZeroAllocationHotPath()
    {
        FakeCamera.Reset();
        FakeGraphicsSettings.currentRenderPipeline = new UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset();

        var vignette = new UnityEngine.Rendering.Universal.Vignette { active = true };
        var postFx = new PostFxNeutralizer(PostFxHazardKind.DefaultVrBreaking);
        postFx.RegisterTarget(vignette);

        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
        var cam = new FakeCamera { Name = "Eye" };
        var cullSink = new FakeCullingSink();
        var shadowSink = new FakeShadowSink();
        var ctx = new FakeSrc();

        using (var coord = new SrpStereoPipelineCoordinator(CreateChokepoint(), postFx))
        {
            coord.Attach();

            // JIT warmup
            for (int i = 0; i < 10; ++i)
            {
                var fd = new StereoFrameDescriptor(i, -1, false, leftPose, leftF, rightPose, rightF, 80.0, 4);
                var ss = new ShadowStateFingerprint(i, -1, 4, 80f, 0xCAFEUL, true);
                coord.BeginStereoFrame(fd);
                using (coord.BeginEye(0, cam, i, -1, false, ss, cullSink, shadowSink))
                {
                    FakeRenderPipelineManager.FireCameraBegin(ctx, cam);
                    coord.CommitLeftEyeUnionCull();
                    coord.CommitLeftEyeShadowCapture();
                    FakeRenderPipelineManager.FireCameraEnd(ctx, cam);
                }
                using (coord.BeginEye(1, cam, i, -1, false, ss, cullSink, shadowSink))
                {
                    FakeRenderPipelineManager.FireCameraBegin(ctx, cam);
                    FakeRenderPipelineManager.FireCameraEnd(ctx, cam);
                }
                coord.EndStereoFrame();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 10; i < 1010; ++i)
            {
                var fd = new StereoFrameDescriptor(i, -1, false, leftPose, leftF, rightPose, rightF, 80.0, 4);
                var ss = new ShadowStateFingerprint(i, -1, 4, 80f, 0xCAFEUL, true);
                coord.BeginStereoFrame(fd);
                using (var l = coord.BeginEye(0, cam, i, -1, false, ss, cullSink, shadowSink))
                {
                    FakeRenderPipelineManager.FireCameraBegin(ctx, cam);
                    coord.CommitLeftEyeUnionCull();
                    coord.CommitLeftEyeShadowCapture();
                    FakeRenderPipelineManager.FireCameraEnd(ctx, cam);
                }
                using (var r = coord.BeginEye(1, cam, i, -1, false, ss, cullSink, shadowSink))
                {
                    if (r.CullDecision.Action != StereoCullAction.ReuseLeftEyeCull ||
                        r.ShadowDecision.Action != ShadowEyeAction.ReuseCapturedShadows)
                        throw new InvalidOperationException("Expected full stereo reuse on Right eye");
                    FakeRenderPipelineManager.FireCameraBegin(ctx, cam);
                    FakeRenderPipelineManager.FireCameraEnd(ctx, cam);
                }
                coord.EndStereoFrame();
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert(after == before, "Expected 0 B hot-path allocations across 1,000 full stereo frames, got " + (after - before));
        }
    }

    static int Main()
    {
        TestFullUrpStereoFrameLifecycle();
        TestCustomSrpPipelineSwitchRecoveryAndOcclusionFallback();
        TestBeginEyeExceptionRollbackAndStaleScope();
        TestZeroAllocationHotPath();
        Console.WriteLine("SrpStereoPipelineCoordinator tests passed (full 4-pillar integration + hot-swap + rollback + 0 B hot-path allocations).");
        return 0;
    }
}
