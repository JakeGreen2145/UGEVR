using System;
using Ugevr;
using UnityEngine;

// Same asymmetric stereo views for the host, guard, camera stack and diagnostics suites.
static class SrpPairFixture
{
    internal sealed class MockUniversalRenderPipelineAsset { }
    internal sealed class MockHDRenderPipelineAsset { }

    internal static readonly RigidPose LeftPose = new(new Position(-0.032, 1.6, 0), Orientation.Identity);
    internal static readonly RigidPose RightPose = new(new Position(+0.032, 1.6, 0), Orientation.Identity);
    internal static readonly EyeFrustum LeftFrustum = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
    internal static readonly EyeFrustum RightFrustum = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

    internal static SrpBindingTargets Bindings(Type manager = null, Type camera = null) => new()
    {
        GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
        RenderPipelineManagerType = manager,
        CameraType = camera ?? typeof(Camera)
    };

    internal static StereoFrameExecutor BeginFrame(SrpCoordinatorRuntimeHost host, Camera camera) =>
        new(host, camera, LeftPose, LeftFrustum, RightPose, RightFrustum);

    internal static SrpCoordinatorRuntimeHost.PairLease BeginPair(SrpCoordinatorRuntimeHost host, int frame,
        Camera camera, ISrpRightEyeCullConsumer consumer = null, bool shadows = true) =>
        host.BeginPair(frame, camera, LeftPose, LeftFrustum, RightPose, RightFrustum,
            shadows ? 80f : 0, shadows ? 4 : 0, false, consumer);

    internal static void RenderPair(SrpCoordinatorRuntimeHost host, Camera camera, int frame,
        ulong lightHash = 0, ISrpShadowCascadeSink shadows = null)
    {
        using var pair = BeginPair(host, frame, camera);
        using (var left = host.BeginEye(0, camera, frame, 80f, 4, lightHash, true, false, shadows))
        {
            if (!pair.Active || !left.Active) throw new InvalidOperationException("Left eye inactive");
            left.CommitLeftEyeIfAuthorized();
        }
        using var right = host.BeginEye(1, camera, frame, 80f, 4, lightHash, true, false, shadows);
        if (!right.Active) throw new InvalidOperationException("Right eye inactive");
    }

    internal static void CheckSteadyPairs(Action<bool, string> check, SrpCoordinatorRuntimeHost host,
        Camera camera, int start, int count, ulong lightHash = 0, ISrpShadowCascadeSink shadows = null)
    {
        void Tick(int frame) => RenderPair(host, camera, frame, lightHash, shadows);
        for (int i = 0; i < 10; ++i) Tick(start + i);
        NoAllocations.OnCurrentThread(check, count, Tick, start: start + 10);
    }

    internal sealed class MockRightEyeCullConsumer : ISrpRightEyeCullConsumer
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

    internal sealed class ThrowingRestoreShadowSink : ISrpShadowCascadeSink
    {
        public void BeginUpdate() { }
        public void SetShadowDistance(float shadowDistance) { }
        public void SetCascadeCount(int cascadeCount) { }
        public void SetCascade(int index, StereoShadowCascade cascade) { }
        public void Restore() => throw new InvalidOperationException("Simulated shadow sink restore fault");
    }
}
