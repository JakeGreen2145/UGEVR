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

    sealed class MaskMutatingShadowSink : ISrpShadowCascadeSink
    {
        readonly Camera target;
        readonly int nextMask;

        public MaskMutatingShadowSink(Camera target, int nextMask)
        {
            this.target = target;
            this.nextMask = nextMask;
        }

        public void BeginUpdate()
        {
            target.cullingMask = nextMask;
        }

        public void SetCascadeCount(int count) { }
        public void SetCascade(int cascadeIndex, StereoShadowCascade cascade) { }
        public void Restore() { }
    }

    sealed class MockUniversalRenderPipelineAsset { }

#pragma warning disable 0649
    struct MockScriptableCullingParameters { public int Flags; }
#pragma warning restore 0649
    struct MockCullingResults { public int Id; }
    struct MockScriptableRenderContext
    {
        public MockCullingResults Cull(ref MockScriptableCullingParameters parameters)
        {
            return new MockCullingResults { Id = parameters.Flags + 1 };
        }
    }
    sealed class MockSrpCamera
    {
        public bool TryGetCullingParameters(out MockScriptableCullingParameters parameters)
        {
            parameters = default(MockScriptableCullingParameters);
            return true;
        }
    }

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

            // 4. Opt-in disabled path (UGEVR_SRP_CULL_REUSE unset / EnableCullReuse == false):
            //    CreateForUnity() & CreateForTargets() leave RightEyeCullConsumer null, 0 B across 1,000 pairs.
            var disabledCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
            check(!disabledCfg.EnableCullReuse && !disabledCfg.SharedStereoCulling,
                "Cull reuse defaults to false when UGEVR_SRP_CULL_REUSE is unset");

            bool rightEyeBoundFlag = false;
            int restoreCallbacks = 0;
            object sharedCapturedCullPayload = new object();
            var prodCullBridge = new UnitySrpCullResultsBridge(
                typeof(MockScriptableRenderContext),
                typeof(MockCullingResults),
                typeof(MockScriptableCullingParameters),
                typeof(MockSrpCamera),
                (tok, mask) => sharedCapturedCullPayload,
                (tok, payload) => { rightEyeBoundFlag = ReferenceEquals(payload, sharedCapturedCullPayload); return rightEyeBoundFlag; },
                () => { rightEyeBoundFlag = false; ++restoreCallbacks; });
            check(prodCullBridge.IsValid, "UnitySrpCullResultsBridge bound mock SRP culling APIs and capture/bind/restore callbacks cleanly");

            using (var disabledHost = SrpCoordinatorRuntimeHost.CreateForUnity(disabledCfg, null, null, 120, null, null, prodCullBridge))
            {
                check(disabledHost != null && disabledHost.RightEyeCullConsumer == null && !disabledHost.HasActiveCullReuse,
                    "CreateForUnity() leaves RightEyeCullConsumer null when EnableCullReuse is false");
                using (var p = disabledHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var l = disabledHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, true))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = disabledHost.BeginEye(1, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(!disabledHost.HasActiveCullReuse && !rightEyeBoundFlag,
                            "Disabled cull reuse never activates Right-eye cull bind");
                    }
                }
                SrpCoordinatorDiagnostics disabledDiag;
                check(disabledHost.TryReadDiagnostics(out disabledDiag) &&
                      disabledDiag.CullHandoffsCaptured == 0 &&
                      disabledDiag.CullHandoffsApplied == 0 &&
                      disabledDiag.SharedCullHits == 0 &&
                      !disabledDiag.HasActiveCullReuse,
                    "Disabled path leaves CullHandoffsCaptured/Applied/SharedCullHits all at 0");

                long beforeDis = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 2; i < 1002; ++i)
                {
                    using (var p = disabledHost.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var l = disabledHost.BeginEye(0, cam, i, 80f, 4, 0UL, true, true))
                            l.CommitLeftEyeIfAuthorized();
                        using (var r = disabledHost.BeginEye(1, cam, i, 80f, 4, 0UL, true, true)) { }
                    }
                }
                long afterDis = GC.GetAllocatedBytesForCurrentThread();
                check(afterDis == beforeDis,
                    "Expected 0 B allocated on disabled cull-reuse path across 1,000 pairs, got " + (afterDis - beforeDis));
            }

            // 5. Fail-closed checks for UnitySrpCullResultsBridge & CreateForUnity():
            //    - Missing SRP APIs -> IsValid == false
            //    - Missing bind/restore callbacks -> IsValid == false (never fakes SharedCullHits)
            //    - Missing captureCallback (even with bind & restore callbacks present) -> IsValid == false!
            var missingApiBridge = new UnitySrpCullResultsBridge(
                typeof(object), typeof(object), typeof(object), typeof(object),
                (t, m) => sharedCapturedCullPayload, (t, p) => true, () => { });
            check(!missingApiBridge.IsValid, "UnitySrpCullResultsBridge fails closed when SRP culling APIs are absent");

            var noCallbackBridge = new UnitySrpCullResultsBridge(
                typeof(MockScriptableRenderContext),
                typeof(MockCullingResults),
                typeof(MockScriptableCullingParameters),
                typeof(MockSrpCamera));
            check(!noCallbackBridge.IsValid, "UnitySrpCullResultsBridge fails closed when bind/restore callbacks are absent");

            var noCaptureBridge = new UnitySrpCullResultsBridge(
                typeof(MockScriptableRenderContext),
                typeof(MockCullingResults),
                typeof(MockScriptableCullingParameters),
                typeof(MockSrpCamera),
                null,
                (t, p) => true,
                () => { });
            check(!noCaptureBridge.IsValid,
                "UnitySrpCullResultsBridge fails closed when captureCallback is null even if bind/restore callbacks exist");

            var optInCfg = SrpCoordinatorConfig.Resolve(
                true, false, false, false,
                name => name == SrpCoordinatorConfig.EnvCullReuseAlias ? "1" : null);
            check(optInCfg.EnableCullReuse && optInCfg.SharedStereoCulling,
                "UGEVR_SRP_CULL_REUSE=1 enables EnableCullReuse");

            using (var unbackedHost = SrpCoordinatorRuntimeHost.CreateForUnity(optInCfg, null, null, 120, null, null, noCaptureBridge))
            {
                check(unbackedHost != null && unbackedHost.RightEyeCullConsumer == null && !unbackedHost.HasActiveCullReuse,
                    "CreateForUnity() fails closed (RightEyeCullConsumer == null) when captureCallback is missing");
                using (var p = unbackedHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var l = unbackedHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, true))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = unbackedHost.BeginEye(1, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(!unbackedHost.HasActiveCullReuse,
                            "Missing captureCallback never claims HasActiveCullReuse");
                    }
                }
                SrpCoordinatorDiagnostics noCapDiag;
                check(unbackedHost.TryReadDiagnostics(out noCapDiag) &&
                      noCapDiag.CullHandoffsCaptured == 0 &&
                      noCapDiag.CullHandoffsApplied == 0 &&
                      noCapDiag.SharedCullHits == 0 &&
                      !noCapDiag.HasActiveCullReuse,
                    "Bind/restore callbacks without captureCallback leave CullHandoffsCaptured/Applied/SharedCullHits at 0 and HasActiveCullReuse false");
            }

            // 6. Opt-in CreateForInjector() with valid UnitySrpCullResultsBridge:
            //    Left eye automatically captures on CommitLeftEyeIfAuthorized, Right eye binds & reports diagnostics,
            //    EndEye restores cleanly, and 1,000 steady-state pairs allocate 0 B (using a 0-alloc culling sink check).
            restoreCallbacks = 0;
            rightEyeBoundFlag = false;
            var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            using (var stock = SrpCoordinatorRuntimeHost.CreateForInjector(optInCfg))
                check(!stock.CullBridgeReady, "Stock camera events cannot bind CullingResults");
            using (var registration = new SrpRendererHooks(asset, prodCullBridge, null, null))
            using (var prodHost = SrpCoordinatorRuntimeHost.CreateForInjector(optInCfg))
            {
                using (var stacked = SrpCoordinatorRuntimeHost.CreateForInjector(optInCfg, stacked:true))
                    check(!stacked.CullBridgeReady, "Stacked URP cannot borrow the last overlay cull");
                check(prodHost != null && prodHost.RightEyeCullConsumer != null && prodHost.RightEyeCullConsumer.IsReady,
                    "CreateForUnity() activates production UnitySrpRightEyeCullConsumer when EnableCullReuse is true");

                using (var p = prodHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var l = prodHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(l.Active && !prodHost.HasActiveCullReuse,
                            "Left eye does not report HasActiveCullReuse before Right-eye bind");
                        l.CommitLeftEyeIfAuthorized();
                        check(prodHost.LastCommittedCullToken != 0UL && prodHost.RightEyeCullConsumer.HasCapturedCullResults,
                            "Host automatically captured Left-eye CullingResults on CommitLeftEyeIfAuthorized");
                    }

                    using (var r = prodHost.BeginEye(1, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(r.Active && prodHost.HasActiveCullReuse && rightEyeBoundFlag && prodCullBridge.IsRightEyeBound,
                            "Right eye activated host-wired UnitySrpRightEyeCullConsumer");
                        SrpCoordinatorDiagnostics activeDiag;
                        check(prodHost.TryReadDiagnostics(out activeDiag) &&
                              activeDiag.CullHandoffsCaptured == 1 &&
                              activeDiag.CullHandoffsApplied == 1 &&
                              activeDiag.SharedCullHits == 1 &&
                              activeDiag.HasActiveCullReuse,
                            "Diagnostics reports CullHandoffsCaptured=1, CullHandoffsApplied=1, SharedCullHits=1, HasActiveCullReuse=true");
                        string line = SrpCoordinatorDiagnostics.FormatLine(activeDiag);
                        check(line.IndexOf("cullHandoffsCaptured=1", StringComparison.Ordinal) >= 0 &&
                              line.IndexOf("cullHandoffsApplied=1", StringComparison.Ordinal) >= 0 &&
                              line.IndexOf("cullReuseActive=true", StringComparison.Ordinal) >= 0,
                            "FormatLine includes cullHandoffsCaptured, cullHandoffsApplied, and cullReuseActive");
                    }
                    check(!prodHost.HasActiveCullReuse && !rightEyeBoundFlag && restoreCallbacks == 1,
                        "Right eye EndEye restored Right-eye cull override cleanly");
                }

                // 0 B hot-path check on UnitySrpCullResultsBridge + UnitySrpRightEyeCullConsumer
                var prodConsumer = prodHost.RightEyeCullConsumer;
                long beforeProd = GC.GetAllocatedBytesForCurrentThread();
                for (ulong tok = 5000UL; tok < 6000UL; ++tok)
                {
                    if (!prodConsumer.CaptureLeftEyeCullResults(tok, -1))
                        throw new InvalidOperationException("Production bridge capture failed");
                    if (!prodConsumer.ConsumeCullToken(tok))
                        throw new InvalidOperationException("Production bridge consume failed");
                    prodConsumer.ReleaseCapturedCullResults();
                }
                long afterProd = GC.GetAllocatedBytesForCurrentThread();
                check(afterProd == beforeProd,
                    "Expected 0 B allocated across 1,000 production UnitySrpCullResultsBridge cycles, got " + (afterProd - beforeProd));
                using (var pair = prodHost.BeginPair(2, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var left = prodHost.BeginEye(0, cam, 2, 80f, 4, 0UL, true, true))
                        left.CommitLeftEyeIfAuthorized();
                    registration.Dispose();
                    using (var right = prodHost.BeginEye(1, cam, 2, 80f, 4, 0UL, true, true))
                        check(right.Active && !prodHost.CullBridgeReady && !prodHost.HasActiveCullReuse &&
                            !prodConsumer.HasCapturedCullResults, "Unregistration between eyes falls back to a normal right eye");
                }
            }

            // 7. Host-wired fault rollback: Right-eye bind refusal rolls back via restoreCallback,
            //    leaves CullHandoffsApplied == 0 and SharedCullHits == 0, and fails closed.
            bool failBound = false;
            int failRestores = 0;
            var failProdBridge = new UnitySrpCullResultsBridge(
                typeof(MockScriptableRenderContext),
                typeof(MockCullingResults),
                typeof(MockScriptableCullingParameters),
                typeof(MockSrpCamera),
                (tok, mask) => sharedCapturedCullPayload,
                (tok, payload) => { failBound = true; return false; },
                () => { failBound = false; ++failRestores; });

            using (var failHost = SrpCoordinatorRuntimeHost.CreateForUnity(optInCfg, null, null, 120, null, null, failProdBridge))
            {
                using (var p = failHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var l = failHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, true))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = failHost.BeginEye(1, cam, 1, 80f, 4, 0UL, true, true))
                    {
                        check(!r.Active && failHost.Faulted && !failHost.HasActiveCullReuse &&
                              !failBound && failRestores >= 1,
                            "Host-wired Right-eye cull bind refusal rolls back cleanly and fails closed");
                    }
                }
                SrpCoordinatorDiagnostics failDiag;
                check(failHost.TryReadDiagnostics(out failDiag) &&
                      failDiag.CullHandoffsCaptured == 1 &&
                      failDiag.CullHandoffsApplied == 0 &&
                      failDiag.SharedCullHits == 0 &&
                      !failDiag.HasActiveCullReuse,
                    "Failed Right-eye cull bind leaves CullHandoffsApplied == 0 and SharedCullHits == 0");
            }

            // 8. Regression: if a setup callback during BeginEye() mutates camera.cullingMask,
            //    CommitLeftEyeIfAuthorized() passes the post-setup mask to CaptureLeftEyeCullResults().
            int prevMask = cam.cullingMask;
            try
            {
                cam.cullingMask = 0x00FF;
                int capturedMask = 0;
                var maskCaptureBridge = new UnitySrpCullResultsBridge(
                    typeof(MockScriptableRenderContext),
                    typeof(MockCullingResults),
                    typeof(MockScriptableCullingParameters),
                    typeof(MockSrpCamera),
                    (tok, mask) => { capturedMask = mask; return sharedCapturedCullPayload; },
                    (tok, payload) => true,
                    () => { });
                var maskCfg = new SrpCoordinatorConfig(true, false, true, true);
                var mutatingSink = new MaskMutatingShadowSink(cam, 0x0F0F);
                using (var maskHost = SrpCoordinatorRuntimeHost.CreateForUnity(maskCfg, null, null, 120, null, null, maskCaptureBridge))
                {
                    using (var p = maskHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var l = maskHost.BeginEye(0, cam, 1, 80f, 4, 0x1234UL, true, true, mutatingSink))
                        {
                            l.CommitLeftEyeIfAuthorized();
                        }
                    }
                }
                check(capturedMask == 0x0F0F,
                    "CaptureLeftEyeCullResults receives post-setup camera.cullingMask when mutated during BeginEye setup (got 0x" +
                    capturedMask.ToString("X") + ")");
            }
            finally
            {
                cam.cullingMask = prevMask;
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
