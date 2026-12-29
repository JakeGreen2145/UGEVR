using System;
using UnityEngine;
using Ugevr;
using S = Ugevr.UnityD3D12Scheduler;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace AOT
{
    public sealed class MonoPInvokeCallbackAttribute : Attribute
    {
        public MonoPInvokeCallbackAttribute(Type type) {}
    }
}
namespace Valve.VR { public struct HmdMatrix34_t {} }
namespace Ugevr
{
    struct StereoOptics
    {
        internal struct Eye
        {
            internal RigidPose EyeToHead;
            internal EyeFrustum Frustum(double near, double far) { return new EyeFrustum(-1, 1, -.8, .9, near, far); }
        }
    }
}

static partial class Contract
{
    sealed class MockD3D12VrsBracket : ID3D12VrsEyeBracket
    {
        internal int Pairs, BuiltInBegins, BuiltInEnds, SrpEyeBegins, SrpEyeEnds, SrpPairBegins, SrpPairEnds;
        internal bool Disposed;
        internal int LastEyeIndex = -1;

        public void PreparePair(OpenXRStereo pair) { ++Pairs; }
        public void BeginBuiltInEye(Camera camera, int index, Matrix4x4 projection) { ++BuiltInBegins; LastEyeIndex = index; }
        public void EndBuiltInEye() { ++BuiltInEnds; }
        public void BeginSrpEye(int index, RenderTexture target, Matrix4x4 projection) { ++SrpEyeBegins; LastEyeIndex = index; }
        public void EndSrpEye() { ++SrpEyeEnds; }
        public void BeginSrpPair(RenderTexture leftTarget, Matrix4x4 leftProjection,
            RenderTexture rightTarget, Matrix4x4 rightProjection) { ++SrpPairBegins; }
        public void EndSrpPair() { ++SrpPairEnds; }
        public void Dispose() { Disposed = true; }
    }

    static void MonoAdaptiveSpaceWarpAndVrs(Camera source, Xr.Prediction p)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        p.Id.Generation = 1;
        p.Id.Number = 1;
        p.Id.DisplayTime = 1000000000L;

        foreach (var kind in new[] { RenderPipelineKind.BuiltIn, RenderPipelineKind.Universal, RenderPipelineKind.HighDefinition })
        {
            int start = RenderTexture.allocated.Count;
            var pipeline = kind == RenderPipelineKind.BuiltIn ? null : new SrpEyes { Current = true, Kind = kind };
            var vrs = new MockD3D12VrsBracket();
            var coordinator = kind == RenderPipelineKind.BuiltIn ? null : new SrpCoordinatorRuntimeHost { SingleContextStereoReady = true };
            int scaleSelections = 0;

            using (var producer = new UnityD3D12Eyes(new CameraLifetime(new RenderActivity()), new TrackingOrigin(), () => true))
            {
                producer.Pipeline = pipeline;
                producer.VrsCamera = vrs;
                producer.CoordinatorHost = coordinator;
                producer.SelectTargets = delegate(int w, int h) { ++scaleSelections; return null; };
                producer.ConfigureSpaceWarp(OpenXrSpaceWarpMode.Auto, null);

                // 1. Runtime without XR_FB_space_warp stays Unavailable with zero motion allocations.
                ++Time.frameCount;
                ++p.Id.Number;
                p.Id.DisplayTime += 11111111L;
                Check(producer.Draw(source, p, 1, true, false), kind + " unavailable draw");
                Check(!producer.SpaceWarpEngaged && !producer.MotionTargetsAllocated &&
                    producer.ReadSpaceWarpDiagnostics().State == OpenXrSpaceWarpState.Unavailable &&
                    scaleSelections == 1 && producer.Input.DepthLeft == IntPtr.Zero,
                    kind + " unavailable runtime stays Dormant/Unavailable with CanScale and 0 motion textures");

                // Reconfigure for runtime WITH XR_FB_space_warp support.
                producer.ConfigureSpaceWarp(OpenXrSpaceWarpMode.Auto, null);
                if (pipeline != null) pipeline.Outcome = SrpSingleContextOutcome.CompletedBothEyes;

                string drawMsg = kind + " adaptive draw";
                Action<double> step = delegate(double frameMs) {
                    ++Time.frameCount;
                    ++p.Id.Number;
                    p.Id.DisplayTime += 11111111L;
                    Check(producer.Draw(source, p, 1, true, true), drawMsg);
                    producer.ObserveSpaceWarpFrameTimingMs(frameMs, period90);
                };

                // 2. Warmup + healthy 90 FPS stays Dormant: 0 motion RTs, CanScale active, SingleContext active for SRP, VRS balanced.
                int scalesBefore = scaleSelections;
                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames + 15; ++i)
                {
                    step(6.0);
                    Check(!producer.SpaceWarpEngaged && !producer.MotionTargetsAllocated &&
                        producer.Input.DepthLeft == IntPtr.Zero,
                        kind + " healthy 90 FPS must stay Dormant with 0 motion allocations");
                }
                Check(scaleSelections > scalesBefore, kind + " CanScale remains active while Dormant");
                if (kind == RenderPipelineKind.BuiltIn)
                {
                    Check(vrs.BuiltInBegins == vrs.BuiltInEnds && vrs.BuiltInBegins > 0,
                        "Built-in D3D12 VRS brackets every eye cleanly");
                }
                else
                {
                    Check(vrs.SrpPairBegins == vrs.SrpPairEnds && vrs.SrpPairBegins > 0 && pipeline.Attempts > 0,
                        kind + " D3D12 SRP Single-Context runs alongside VRS while Dormant");
                }

                // 3. 0 B steady-state allocations while Dormant (detach mock coordinator whose test Trace appends strings).
                producer.CoordinatorHost = null;
                long dormantStart = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 500; ++i)
                {
                    step(6.0);
                    if (producer.SpaceWarpEngaged || producer.Input.DepthLeft != IntPtr.Zero)
                        throw new Exception("Dormant engaged unexpectedly");
                }
                long dormantBytes = GC.GetAllocatedBytesForCurrentThread() - dormantStart;
                producer.CoordinatorHost = coordinator;
                Check(dormantBytes == 0, kind + " D3D12 Auto Dormant allocated " + dormantBytes + " B");

                // 4. Sustained GPU pressure engages Auto SpaceWarp, lazily allocates motion targets ONCE, disables CanScale & SingleContext.
                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                    step(11.0);
                Check(producer.SpaceWarpEngaged && producer.ReadSpaceWarpDiagnostics().State == OpenXrSpaceWarpState.Active,
                    kind + " sustained pressure engages D3D12 Auto SpaceWarp");

                int scalesAtEngage = scaleSelections;
                int attemptsAtEngage = pipeline != null ? pipeline.Attempts : 0;
                // First engaged frame seeds (Input.History == 0, Snapshot == null) and lazily allocates motion RTs.
                step(11.0);
                Check(producer.MotionTargetsAllocated && producer.Input.History == 0 &&
                    producer.Input.DepthLeft != IntPtr.Zero && scaleSelections == scalesAtEngage,
                    kind + " first engaged frame lazily allocates motion targets, disables CanScale, and seeds");
                if (pipeline != null)
                    Check(pipeline.Attempts == attemptsAtEngage && vrs.SrpEyeBegins == vrs.SrpEyeEnds && vrs.SrpEyeBegins > 0,
                        kind + " engaged SpaceWarp switches SRP to isolated per-eye motion path with VRS");
                var seedSnap = producer.Snapshot(new S.XRFrame { Number = p.Id.Number },
                    new S.MonoOutput { DepthLeft = new IntPtr(1), DepthRight = new IntPtr(2),
                        MotionLeft = new IntPtr(3), MotionRight = new IntPtr(4) });
                Check(!seedSnap.HasValue && !producer.SpaceWarpExpectsSnapshot, kind + " seed frame must not submit SpaceWarp");

                // Second engaged frame sustains continuous motion (Input.History == 1, valid Snapshot!).
                step(11.0);
                Check(producer.Input.History == 1 && producer.SpaceWarpExpectsSnapshot,
                    kind + " second engaged frame achieves verified continuous history");
                var activeSnap = producer.Snapshot(new S.XRFrame { Number = p.Id.Number },
                    new S.MonoOutput { DepthLeft = new IntPtr(1), DepthRight = new IntPtr(2),
                        MotionLeft = new IntPtr(3), MotionRight = new IntPtr(4) });
                Check(activeSnap.HasValue && activeSnap.Value.Encoding == 4 &&
                    activeSnap.Value.LeftDraws >= 2 && activeSnap.Value.RightDraws >= 2,
                    kind + " second engaged frame produces valid D3D12 SpaceWarp snapshot");

                // 5. 0 B steady-state allocations while Active.
                producer.CoordinatorHost = null;
                int rtCountActive = RenderTexture.allocated.Count;
                long activeStart = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 500; ++i)
                {
                    step(11.0);
                    var snap = producer.Snapshot(new S.XRFrame { Number = p.Id.Number },
                        new S.MonoOutput { DepthLeft = new IntPtr(1), DepthRight = new IntPtr(2),
                            MotionLeft = new IntPtr(3), MotionRight = new IntPtr(4) });
                    if (!snap.HasValue || producer.Input.History != 1)
                        throw new Exception("Active SpaceWarp lost continuity");
                }
                long activeBytes = GC.GetAllocatedBytesForCurrentThread() - activeStart;
                producer.CoordinatorHost = coordinator;
                Check(activeBytes == 0 && RenderTexture.allocated.Count == rtCountActive,
                    kind + " D3D12 Auto Active allocated " + activeBytes + " B");

                // 6. Sustained headroom recovery disengages back to Dormant, resumes CanScale, and re-engages with 0 new RTs!
                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultMinDwellFrames; ++i)
                    step(5.0);
                Check(!producer.SpaceWarpEngaged && producer.ReadSpaceWarpDiagnostics().State == OpenXrSpaceWarpState.Dormant,
                    kind + " sustained headroom disengages D3D12 Auto back to Dormant");
                int scalesAfterRecover = scaleSelections;
                for (int i = 0; i < 200; ++i) step(5.0);
                Check(scaleSelections > scalesAfterRecover && !producer.SpaceWarpEngaged,
                    kind + " CanScale resumes cleanly during 200 recovered Dormant frames");

                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                    step(11.0);
                Check(producer.SpaceWarpEngaged, kind + " re-engages cleanly after headroom recovery");
                step(11.0);
                Check(producer.SpaceWarpEngaged && producer.Input.History == 0 && RenderTexture.allocated.Count == rtCountActive,
                    kind + " re-engagement seeds without frame_gap and allocates 0 new RenderTextures");
                step(11.0);
                Check(producer.SpaceWarpEngaged && producer.Input.History == 1,
                    kind + " second re-engaged frame sustains continuous motion");

                // 7. Fail-closed checks: native_motion_rejected, teleport, and target resize immediately disengage Auto.
                long fallbacksBefore = producer.ReadSpaceWarpDiagnostics().FallbackFrames;
                producer.NotifySpaceWarpFault("native_motion_rejected");
                Check(!producer.SpaceWarpEngaged &&
                    producer.ReadSpaceWarpDiagnostics().Reason == "native_motion_rejected" &&
                    producer.ReadSpaceWarpDiagnostics().FallbackFrames == fallbacksBefore + 1,
                    kind + " native_motion_rejected disengages Auto and increments fallbackFrames");

                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                    step(11.0);
                step(11.0); // seed
                var origPos = source.transform.position;
                source.transform.position = new Vector3(origPos.x + 50f, origPos.y, origPos.z);
                step(11.0);
                source.transform.position = origPos;
                Check(!producer.SpaceWarpEngaged && producer.Input.DepthLeft == IntPtr.Zero &&
                    producer.ReadSpaceWarpDiagnostics().Reason == "camera_teleport",
                    kind + " camera teleport immediately disengages D3D12 Auto SpaceWarp");

                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                    step(11.0);
                Check(producer.SpaceWarpEngaged, kind + " re-engaged before resize");
                ++p.Width;
                step(11.0);
                --p.Width;
                Check(!producer.SpaceWarpEngaged && producer.ReadSpaceWarpDiagnostics().Reason == "target_resize",
                    kind + " target resize immediately disengages D3D12 Auto SpaceWarp");

                if (pipeline != null)
                {
                    // Verify LeftEyeOnlyFallback brackets both pair and fallback right eye cleanly with VRS.
                    pipeline.Outcome = SrpSingleContextOutcome.LeftEyeOnlyFallback;
                    int eyeBeginsBefore = vrs.SrpEyeBegins;
                    int pairBeginsBefore = vrs.SrpPairBegins;
                    step(5.0);
                    Check(vrs.SrpPairBegins == pairBeginsBefore + 1 && vrs.SrpPairEnds == vrs.SrpPairBegins &&
                        vrs.SrpEyeBegins == eyeBeginsBefore + 1 && vrs.SrpEyeEnds == vrs.SrpEyeBegins,
                        kind + " LeftEyeOnlyFallback brackets single-context pair + fallback right eye cleanly");
                }

                Check(vrs.BuiltInBegins == vrs.BuiltInEnds &&
                    vrs.SrpEyeBegins == vrs.SrpEyeEnds &&
                    vrs.SrpPairBegins == vrs.SrpPairEnds,
                    kind + " D3D12 VRS begin/end balanced across all transitions");
            }
            for (int i = start; i < RenderTexture.allocated.Count; ++i)
                Check(!RenderTexture.allocated[i].created, kind + " D3D12 adaptive target leak");
            Console.WriteLine(kind + " D3D12 adaptive SpaceWarp + VRS + Single-Context contract passed (0 B Dormant & Active)");
        }
    }

    static void MonoEyes(Camera source, Xr.Prediction p)
    {
        var head = new RigidPose(new Position(0, 1, 2), Orientation.Identity);
        var optics = new StereoOptics.Eye { EyeToHead = new RigidPose(new Position(-.032, 0, 0), Orientation.Identity) };
        p.Left = UnityD3D12Eyes.View(head, optics);
        p.Right = UnityD3D12Eyes.View(new S.XRView { X = .032f, Y = 1, Z = -2, Qw = 1,
            Left = -.7f, Right = .8f, Down = -.6f, Up = .7f });
        Near(p.Left.X, -.032);
        Near(p.Left.Z, -2);
        Near(p.Left.AngleDown, Math.Atan(-.8));
        Camera.during = delegate {};
        Camera.CameraCallback listener = delegate {};
        Camera.onPreRender += listener;
        foreach (var kind in new[] { RenderPipelineKind.BuiltIn, RenderPipelineKind.Universal, RenderPipelineKind.HighDefinition })
        {
            int start = RenderTexture.allocated.Count;
            var pipeline = kind == RenderPipelineKind.BuiltIn ? null : new SrpEyes { Current = true, Kind = kind };
            using (var producer = new UnityD3D12Eyes(new CameraLifetime(new RenderActivity()), new TrackingOrigin(), () => true))
            {
                producer.Pipeline = pipeline;
                for (int i = 0; i < 20; ++i)
                {
                    ++Time.frameCount;
                    Check(producer.Draw(source, p, 1, true, true), "D3D12 warmup");
                    Check(producer.Input.History == (i == 0 ? 0u : 1u), "D3D12 history");
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i)
                {
                    ++Time.frameCount;
                    Check(producer.Draw(source, p, 1, true, true), "D3D12 draw");
                    var snapshot = producer.Snapshot(new S.XRFrame { Number = (ulong)i + 1 },
                        new S.MonoOutput { DepthLeft = new IntPtr(1), DepthRight = new IntPtr(2),
                            MotionLeft = new IntPtr(3), MotionRight = new IntPtr(4) });
                    Check(snapshot.HasValue && snapshot.Value.Encoding == 4 && snapshot.Value.Frame.Number == (ulong)i + 1,
                        "D3D12 snapshot");
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Check(bytes == 0, "D3D12 allocation " + bytes);
                Console.WriteLine(kind + " D3D12 1000 eye pairs allocated " + bytes + " B");
                if (pipeline != null)
                {
                    pipeline.missing = true;
                    ++Time.frameCount;
                    Check(producer.Draw(source, p, 1, true, true) && producer.Input.DepthLeft == IntPtr.Zero,
                        "missing motion must preserve color only");
                }
                var first = producer.Input.Left;
                ++p.Width;
                Check(producer.Draw(source, p, 1, true, false) && producer.Input.Left != first &&
                    !RenderTexture.allocated[start].created, "D3D12 resize");
                --p.Width;
                Check(source.enabled && !source.targetTexture && source.transform.position.x == 10, "desktop state");
            }
            Check(Camera.onPreRender == listener, "D3D12 callback leak");
            for (int i = start; i < RenderTexture.allocated.Count; ++i)
                Check(!RenderTexture.allocated[i].created, "D3D12 target leak");
        }
        MonoAdaptiveSpaceWarpAndVrs(source, p);
        MonoSpaceWarpCircuitBreakerContract(source, p);
        Camera.onPreRender -= listener;
    }

    static void MonoSpaceWarpCircuitBreakerContract(Camera source, Xr.Prediction p)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        p.Id.Generation = 1;
        p.Id.Number = 1;
        p.Id.DisplayTime = 2000000000L;

        // 1. Built-in D3D12: Frame 1 seed must NOT trigger native_motion_rejected;
        //    3 consecutive Frame 2 native_motion_rejected engagements latch off with 0 B latched overhead.
        int startBuiltIn = RenderTexture.allocated.Count;
        using (var producer = new UnityD3D12Eyes(new CameraLifetime(new RenderActivity()), new TrackingOrigin(), () => true))
        {
            int scaleSelections = 0;
            producer.SelectTargets = delegate(int w, int h) { ++scaleSelections; return null; };
            producer.ConfigureSpaceWarp(OpenXrSpaceWarpMode.Auto, null);

            Action<double, bool> pumpBuiltIn = delegate(double frameMs, bool nativeOutputReady) {
                ++Time.frameCount;
                ++p.Id.Number;
                p.Id.DisplayTime += 11111111L;
                Check(producer.Draw(source, p, 1, true, true), "Built-in breaker draw");
                var output = nativeOutputReady
                    ? new S.MonoOutput { DepthLeft = new IntPtr(1), DepthRight = new IntPtr(2),
                        MotionLeft = new IntPtr(3), MotionRight = new IntPtr(4) }
                    : default(S.MonoOutput);
                var snap = producer.Snapshot(new S.XRFrame { Number = p.Id.Number }, output);
                if (producer.SpaceWarpExpectsSnapshot && !snap.HasValue)
                    producer.NotifySpaceWarpFault("native_motion_rejected");
                producer.ObserveSpaceWarpFrameTimingMs(frameMs, period90);
            };

            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames; ++i)
                pumpBuiltIn(6.0, false);

            for (int attempt = 1; attempt <= OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults; ++attempt)
            {
                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                    pumpBuiltIn(13.0, false);
                Check(producer.SpaceWarpEngaged, "Built-in engaged on attempt " + attempt);
                // Frame 1 (seed): SpaceWarpExpectsSnapshot MUST be false -> stays engaged!
                pumpBuiltIn(13.0, false);
                Check(producer.SpaceWarpEngaged && !producer.SpaceWarpExpectsSnapshot && producer.Input.History == 0,
                    "Built-in seed frame must NOT false-fault on attempt " + attempt);
                // Frame 2 (native output zero handles -> native_motion_rejected): disengages!
                pumpBuiltIn(13.0, false);
                Check(!producer.SpaceWarpEngaged, "Built-in Frame 2 rejected native handles disengaged on attempt " + attempt);
            }

            var diag = producer.ReadSpaceWarpDiagnostics();
            Check(diag.FaultLatched && diag.Reason == "native_motion_fault_latched" &&
                diag.Engagements == 3 && diag.Disengagements == 3 && diag.FallbackFrames == 3,
                "Built-in D3D12 latched after 3 native_motion_rejected engagements: " + diag.FormatSummary());

            int scalesBeforeLatched = scaleSelections;
            long allocStart = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; ++i)
            {
                pumpBuiltIn(15.0, false);
                if (producer.SpaceWarpEngaged) throw new Exception("Latched Built-in re-engaged");
            }
            long latchedBytes = GC.GetAllocatedBytesForCurrentThread() - allocStart;
            Check(latchedBytes == 0 && scaleSelections == scalesBeforeLatched + 200 &&
                producer.ReadSpaceWarpDiagnostics().Engagements == 3,
                "Latched Built-in D3D12 stays Dormant with CanScale active and 0 B allocated (" + latchedBytes + " B)");

            // Camera switch resets circuit breaker cleanly so new camera can run healthy SpaceWarp.
            var newCam = new GameObject("gameplay").AddComponent<Camera>();
            newCam.transform.position = new Vector3(10, 0, 0);
            ++Time.frameCount;
            ++p.Id.Number;
            p.Id.DisplayTime += 11111111L;
            Check(producer.Draw(newCam, p, 1, true, true), "New camera draw");
            producer.ObserveSpaceWarpFrameTimingMs(13.0, period90);
            Check(!producer.ReadSpaceWarpDiagnostics().FaultLatched,
                "Camera switch resets D3D12 fault circuit breaker");
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                ++Time.frameCount;
                ++p.Id.Number;
                p.Id.DisplayTime += 11111111L;
                Check(producer.Draw(newCam, p, 1, true, true), "New camera engage draw");
                producer.ObserveSpaceWarpFrameTimingMs(13.0, period90);
            }
            Check(producer.SpaceWarpEngaged, "New camera re-engages after circuit breaker reset");
            UnityEngine.Object.Destroy(newCam.gameObject);
        }
        for (int i = startBuiltIn; i < RenderTexture.allocated.Count; ++i)
            Check(!RenderTexture.allocated[i].created, "Built-in breaker target leak");

        // 2. HDRP D3D12: persistent missing motion vectors (motion_vector_invalid) latches after 3 engagements,
        //    restores Single-Context stereo + CanScale, and resets cleanly on OpenXR generation change.
        int startHdrp = RenderTexture.allocated.Count;
        var hdrp = new SrpEyes { Current = true, Kind = RenderPipelineKind.HighDefinition, missing = true,
            Outcome = SrpSingleContextOutcome.CompletedBothEyes };
        var coordinator = new SrpCoordinatorRuntimeHost { SingleContextStereoReady = true };
        using (var producer = new UnityD3D12Eyes(new CameraLifetime(new RenderActivity()), new TrackingOrigin(), () => true))
        {
            producer.Pipeline = hdrp;
            producer.CoordinatorHost = coordinator;
            producer.ConfigureSpaceWarp(OpenXrSpaceWarpMode.Auto, null);

            Action<double> pumpHdrp = delegate(double frameMs) {
                ++Time.frameCount;
                ++p.Id.Number;
                p.Id.DisplayTime += 11111111L;
                Check(producer.Draw(source, p, 1, true, true), "HDRP breaker draw");
                producer.ObserveSpaceWarpFrameTimingMs(frameMs, period90);
            };

            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames; ++i)
                pumpHdrp(6.0);

            for (int attempt = 1; attempt <= OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults; ++attempt)
            {
                for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
                    pumpHdrp(25.0);
                Check(producer.SpaceWarpEngaged, "HDRP engaged on attempt " + attempt);
                // First engaged draw fails FreshVectors -> motion_vector_invalid immediately disengages.
                pumpHdrp(25.0);
                Check(!producer.SpaceWarpEngaged && producer.Input.DepthLeft == IntPtr.Zero &&
                    !producer.SpaceWarpExpectsSnapshot,
                    "HDRP missing motion vectors disengages cleanly without false snapshot expectation");
            }

            var diag = producer.ReadSpaceWarpDiagnostics();
            Check(diag.FaultLatched && diag.Reason == "motion_vector_fault_latched" &&
                diag.Engagements == 3 && diag.Disengagements == 3 && diag.FallbackFrames == 3,
                "HDRP D3D12 latched after 3 motion_vector_invalid engagements: " + diag.FormatSummary());

            int singleContextBefore = hdrp.Attempts;
            for (int i = 0; i < 100; ++i)
            {
                pumpHdrp(25.0);
                Check(!producer.SpaceWarpEngaged, "Latched HDRP stays Dormant under sustained pressure");
            }
            Check(hdrp.Attempts == singleContextBefore + 100 && producer.ReadSpaceWarpDiagnostics().Engagements == 3,
                "Latched HDRP restores Single-Context stereo with zero thrashing");

            // OpenXR session generation change resets circuit breaker.
            hdrp.missing = false;
            ++p.Id.Generation;
            pumpHdrp(6.0);
            Check(!producer.ReadSpaceWarpDiagnostics().FaultLatched,
                "OpenXR generation change resets HDRP fault circuit breaker");
        }
        for (int i = startHdrp; i < RenderTexture.allocated.Count; ++i)
            Check(!RenderTexture.allocated[i].created, "HDRP breaker target leak");
        Console.WriteLine("D3D12 SpaceWarp seed-frame and fault circuit breaker contract passed");
    }
}
