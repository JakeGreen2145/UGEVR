using System;
using Ugevr;
using UnityEngine;

static class SrpRightEyeCullConsumerChecks
{
    sealed class MockCullHandle
    {
        public ulong Token;
        public int Mask;
        public bool Released;
    }

    sealed class MockCullResultsBridge : ISrpCullResultsBridge
    {
        public bool IsValid { get; set; } = true;
        public bool FailCapture { get; set; }
        public bool FailBind { get; set; }
        public bool MutateBeforeFailBind { get; set; }
        public bool ThrowOnBind { get; set; }
        public bool RightEyeBound { get; private set; }
        public ulong BoundToken { get; private set; }
        public int RestoreCount { get; private set; }
        public int ReleaseHandleCount { get; private set; }

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
        {
            if (FailCapture) return false;
            var h = capturedHandle as MockCullHandle;
            if (h == null)
            {
                h = new MockCullHandle();
                capturedHandle = h;
            }
            h.Token = cullToken;
            h.Mask = cullingMask;
            h.Released = false;
            return true;
        }

        public bool TryBindRightEyeCull(ulong cullToken, object capturedHandle)
        {
            if (ThrowOnBind)
                throw new InvalidOperationException("Simulated TryBindRightEyeCull fault");
            if (FailBind)
            {
                if (MutateBeforeFailBind)
                {
                    RightEyeBound = true;
                    BoundToken = cullToken;
                }
                return false;
            }
            var h = capturedHandle as MockCullHandle;
            if (h == null || h.Token != cullToken) return false;
            RightEyeBound = true;
            BoundToken = cullToken;
            return true;
        }

        public void RestoreRightEyeCull()
        {
            RightEyeBound = false;
            BoundToken = 0UL;
            ++RestoreCount;
        }

        public void ReleaseCullHandle(ref object capturedHandle)
        {
            var h = capturedHandle as MockCullHandle;
            if (h != null)
            {
                h.Released = true;
                ++ReleaseHandleCount;
            }
            capturedHandle = null;
        }
    }

    sealed class MockUniversalRenderPipelineAsset { }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();

            var bridge = new MockCullResultsBridge();
            var cam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f, useOcclusionCulling = false };
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                CameraType = typeof(Camera)
            };
            var cfg = new SrpCoordinatorConfig(true, false, true, false);

            // 1. Standalone token validation, stale-token rejection, bind fault rollback, and Dispose cleanup
            using (var consumer = new UnitySrpRightEyeCullConsumer(bridge))
            {
                check(consumer.IsReady && !consumer.HasCapturedCullResults,
                    "UnitySrpRightEyeCullConsumer starts ready with no captured cull results");
                check(!consumer.ConsumeCullToken(123UL) && consumer.RejectCount == 1,
                    "ConsumeCullToken rejects when nothing is captured");
                check(!consumer.CaptureLeftEyeCullResults(0UL, -1),
                    "CaptureLeftEyeCullResults rejects zero cullToken");

                check(consumer.CaptureLeftEyeCullResults(777UL, -1) &&
                      consumer.HasCapturedCullResults &&
                      consumer.CapturedCullToken == 777UL,
                    "CaptureLeftEyeCullResults captures valid token and mask");

                // Mismatched token rejected without binding
                check(!consumer.ConsumeCullToken(888UL) && !consumer.HasBoundRightEye && !bridge.RightEyeBound,
                    "Mismatched cullToken is rejected cleanly");

                // Mid-bind exception rolls back and returns false
                bridge.ThrowOnBind = true;
                check(!consumer.ConsumeCullToken(777UL) && !consumer.HasBoundRightEye &&
                      consumer.FaultCount == 1 && bridge.RestoreCount == 1,
                    "Throwing TryBindRightEyeCull rolls back via RestoreRightEyeCull and returns false");
                bridge.ThrowOnBind = false;

                // Mutate-then-false bind ALSO rolls back via RestoreRightEyeCull and returns false
                bridge.FailBind = true;
                bridge.MutateBeforeFailBind = true;
                check(!consumer.ConsumeCullToken(777UL) && !consumer.HasBoundRightEye &&
                      !bridge.RightEyeBound && bridge.BoundToken == 0UL && bridge.RestoreCount == 2,
                    "Mutate-then-false TryBindRightEyeCull rolls back via RestoreRightEyeCull and returns false");
                bridge.FailBind = false;
                bridge.MutateBeforeFailBind = false;

                // Valid token consumes and binds
                check(consumer.ConsumeCullToken(777UL) && consumer.HasBoundRightEye &&
                      bridge.RightEyeBound && bridge.BoundToken == 777UL,
                    "Matching cullToken binds captured Left-eye CullingResults for Right eye");

                // Release restores right-eye cull and invalidates token
                consumer.ReleaseCapturedCullResults();
                check(!consumer.HasBoundRightEye && !consumer.HasCapturedCullResults &&
                      !bridge.RightEyeBound && bridge.RestoreCount == 3,
                    "ReleaseCapturedCullResults restores Right-eye cull and clears captured state");

                // Stale token rejected after release
                check(!consumer.ConsumeCullToken(777UL),
                    "Previously released cullToken cannot be reused");
            }
            check(bridge.ReleaseHandleCount == 1,
                "Dispose releases the owned CullingResults handle cleanly");

            // 2. End-to-end integration with SrpCoordinatorRuntimeHost: SharedCullHits == 1 ONLY on real consume
            var intBridge = new MockCullResultsBridge();
            using (var consumer = new UnitySrpRightEyeCullConsumer(intBridge))
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets))
            {
                // Pair 1: Left eye commits union cull -> captures CullingResults -> Right eye consumes -> SharedCullHits == 1
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true, consumer))
                {
                    using (var left = host.BeginEye(0, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(left.Active, "Left eye started for shared stereo cull");
                        left.CommitLeftEyeIfAuthorized();
                        check(host.LastCommittedCullToken != 0UL,
                            "Left eye committed shared cull with non-zero CullToken");
                        check(consumer.CaptureLeftEyeCullResults(host.LastCommittedCullToken, cam.cullingMask),
                            "Left eye captured widened-frustum CullingResults");
                    }

                    using (var right = host.BeginEye(1, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(right.Active && right.CullToken == host.LastCommittedCullToken &&
                              consumer.HasBoundRightEye && intBridge.RightEyeBound,
                            "Right eye consumed Left-eye CullToken and bound captured CullingResults");
                    }
                }
                check(!intBridge.RightEyeBound && !consumer.HasCapturedCullResults,
                    "Pair end automatically restored Right-eye cull override and released captured state");

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag) && diag.SharedCullHits == 1,
                    "Diagnostics records SharedCullHits == 1 after verified Right-eye cull consumption");

                // Pair 2: Occlusion culling active -> refuses shared culling even with consumer wired
                cam.useOcclusionCulling = true;
                using (var pair = host.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false, consumer))
                {
                    using (var left = host.BeginEye(0, cam, 2, 80f, 4, 0UL, true, false))
                    {
                        left.CommitLeftEyeIfAuthorized();
                        check(host.LastCommittedCullToken == 0UL,
                            "Occlusion culling active refuses shared cull token");
                    }
                    using (var right = host.BeginEye(1, cam, 2, 80f, 4, 0UL, true, false))
                    {
                        check(!consumer.HasBoundRightEye, "Occlusion culling active prevents Right-eye shared cull bind");
                    }
                }
                cam.useOcclusionCulling = false;
                check(host.TryReadDiagnostics(out diag) && diag.SharedCullHits == 1,
                    "Occlusion culling fallback does not increment SharedCullHits");

                // Pair 3: Consumer bind fails -> RevertRightEyeReuse + fail-closed host keeps SharedCullHits == 1 (no false hit!)
                intBridge.FailBind = true;
                using (var pair = host.BeginPair(3, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true, consumer))
                {
                    using (var left = host.BeginEye(0, cam, 3, 80f, 4, 0UL, true, true))
                    {
                        left.CommitLeftEyeIfAuthorized();
                        consumer.CaptureLeftEyeCullResults(host.LastCommittedCullToken, cam.cullingMask);
                    }
                    using (var right = host.BeginEye(1, cam, 3, 80f, 4, 0UL, true, true))
                    {
                        check(!right.Active && host.Faulted && !consumer.HasBoundRightEye,
                            "Rejected bind trips fail-closed host fault and leaves HasBoundRightEye false");
                    }
                }
                intBridge.FailBind = false;
                check(host.TryReadDiagnostics(out diag) && diag.SharedCullHits == 1,
                    "Failed Right-eye bind does NOT falsely increment SharedCullHits");

                // 3. Zero-alloc hot path across 1,000 stereo pairs (consumer capture/consume/release itself = 0 B)
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (ulong tok = 1000UL; tok < 2000UL; ++tok)
                {
                    if (!consumer.CaptureLeftEyeCullResults(tok, -1))
                        throw new InvalidOperationException("Capture failed in hot-path loop");
                    if (!consumer.ConsumeCullToken(tok))
                        throw new InvalidOperationException("Consume failed in hot-path loop");
                    consumer.ReleaseCapturedCullResults();
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before,
                    "Expected 0 B allocated across 1,000 UnitySrpRightEyeCullConsumer capture/consume/release cycles, got " + (after - before));
                check(consumer.ConsumeCount == 1001,
                    "Exact ConsumeCount tracked across 1,001 verified consumptions");
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
