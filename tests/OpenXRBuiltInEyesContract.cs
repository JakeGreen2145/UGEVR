using System;
using UnityEngine;
using Ugevr;
using Host = Ugevr.OpenXRD3D11Host;
using Xr = Ugevr.OpenXRD3D11Handoff;
using Pass = Ugevr.OpenXRD3D11Scheduler.Pass;

namespace Ugevr
{
    internal sealed partial class OpenXRBuiltInEyes
    {
        internal bool RejectNextRestoreHud;
        internal bool ThrowOnBeginHud;
        internal bool ThrowOnBeforeHudEye;
        internal int RestoreHudCalls;

        partial void BeginHud(OpenXRStereo pair)
        {
            if (ThrowOnBeginHud)
            {
                ThrowOnBeginHud = false;
                throw new ScreenUiChangedException();
            }
        }

        partial void BeforeHudEye(int index)
        {
            if (ThrowOnBeforeHudEye)
            {
                ThrowOnBeforeHudEye = false;
                throw new ScreenUiChangedException();
            }
        }

        partial void RestoreHud(ref bool rejected)
        {
            ++RestoreHudCalls;
            if (RejectNextRestoreHud)
            {
                RejectNextRestoreHud = false;
                rejected = true;
            }
        }
    }
}

static partial class Contract
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static void Near(float actual, double expected)
    { Check(Math.Abs(actual - expected) < .00001, "expected " + expected + " got " + actual); }

    static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    struct InterruptedEyes : IStereoEyePass
    {
        public int draws;
        public bool stopAfterLeft;
        public bool Current { get { return !stopAfterLeft || draws == 0; } }
        public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            Check(index == draws++, "wrong eye order");
            using (frame.BeginEye(index, null))
            {
                if (index == 1) throw new InvalidOperationException("right eye failed");
                return true;
            }
        }
    }

    static void InterruptedPair(Camera source, RenderTexture left, RenderTexture right)
    {
        var host = new SrpCoordinatorRuntimeHost();
        var pass = new InterruptedEyes { stopAfterLeft = true };
        using (var frame = new StereoFrameExecutor(host, source, default(RigidPose), default(EyeFrustum),
            default(RigidPose), default(EyeFrustum)))
        {
            Check(!frame.Execute(ref pass, left, left) && pass.draws == 0, "aliased pair drew");
            Check(!frame.Execute(ref pass, left, right) && pass.draws == 1, "stale pair advanced");
            Check(!frame.Execute(ref pass, left, right) && pass.draws == 1, "stale pair drew before admission");
        }
        Check(host.Trace == "[(0)]", "stale pair leaked");
        Reject<InvalidOperationException>(delegate {
            var failing = new InterruptedEyes();
            using (var frame = new StereoFrameExecutor(host, source, default(RigidPose), default(EyeFrustum),
                default(RigidPose), default(EyeFrustum)))
                frame.Execute(ref failing, left, right);
        });
        Check(host.Trace == "[(0)][(0)(1)]", "interrupted pair leaked");
    }

    sealed class SrpEyes : IOpenXRSingleContextEyes
    {
        public bool Current { get; set; }
        public RenderPipelineKind Kind { get; set; }
        public int Draws, Attempts;
        public SrpSingleContextOutcome Outcome { get; set; }
        public bool Swap;
        public bool Released;
        internal RenderTexture left, right;
        public void BeginPair(RenderTexture l, RenderTexture r) { left = l; right = r; Draws = 0; }
#if UGEVR_SRP_WARP_CONTRACT
        internal readonly RenderTexture vectors = new RenderTexture { format = RenderTextureFormat.RGHalf };
        internal readonly Camera[] cameras = new Camera[2];
        internal bool missing, swapped, borrowed;
#endif
        public Camera Draw(Camera source, Camera view, int index, StereoDrawFeatures features, StereoFrameExecutor frame,
            bool requestMotion)
        {
            Check(index == Draws++ && source != view && view.targetTexture == (index == 0 ? left : right),
                "SRP draws a single ordered pair");
            if (Swap) Current = false;
#if UGEVR_SRP_WARP_CONTRACT
            if (requestMotion)
            {
                Check(!Shader.GetGlobalTexture(0) && !Shader.GetGlobalTexture(1), "stale globals at render");
                if (!cameras[index]) cameras[index] = view;
                Check(cameras[index] == view && cameras[1-index] != view, "persistent isolated cameras");
                view.depthTextureMode = DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                view.nonJitteredProjectionMatrix = view.projectionMatrix;
                if (!missing || index == 0)
                    Shader.SetGlobalTexture(Kind == RenderPipelineKind.Universal ? 0 : 1, vectors);
                if (swapped) return cameras[1-index];
                if (borrowed) return source;
            }
#endif
            return view;
        }
        public SrpSingleContextOutcome TryRenderSingleContextPair(Camera source, Camera first, Camera second,
            StereoDrawFeatures features, StereoFrameExecutor frame)
        {
            ++Attempts;
            Check(frame.SingleContextReady && source != first && source != second && first != second &&
                first.targetTexture == left && second.targetTexture == right &&
                first.transform.position.x != second.transform.position.x,
                "single-context receives both predicted cameras and admitted targets");
            Draws = Outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback ? 1 : 0;
            return Outcome;
        }
        public void Dispose() { Released = true; }
    }

    sealed class ShadowReuseStub : IOpenXrBuiltInShadowReuse
    {
        public bool Enabled = true;
        public bool RefuseEye0;
        public bool FailEye0Complete;
        public bool FailEye1Complete;
        public bool WidenCullingMatrix = true;
        public int PairBegins, PairEnds, ActivePairs;
        public int Eye0Begins, Eye0Completes, Eye0Ends;
        public int Eye1Begins, Eye1Completes, Eye1Ends;
        public int ActiveEyes;
        public Camera LastPairCamera, LastEye0Camera, LastEye1Camera;

        long nextPairToken = 1L;
        long nextEyeToken = 1L;
        long activePairToken;
        long activeEyeToken;
        int activeEyeIndex = -1;
        bool eye0Verified;

        public bool IsEnabled { get { return Enabled; } }

        public bool BeginOpenXrPair(Camera camera, RigidPose leftPose, EyeFrustum leftFrustum,
            RigidPose rightPose, EyeFrustum rightFrustum, bool allowUnionCulling, out long pairToken)
        {
            if (!Enabled || !allowUnionCulling || camera == null)
            {
                pairToken = 0L;
                return false;
            }
            Check(ActivePairs == 0 && ActiveEyes == 0, "nested shadow pair");
            Check(!camera.enabled, "OpenXR predicted camera should stay disabled");
            ++PairBegins;
            ++ActivePairs;
            LastPairCamera = camera;
            eye0Verified = false;
            activePairToken = nextPairToken++;
            pairToken = activePairToken;
            return true;
        }

        public void EndOpenXrPair(long pairToken)
        {
            if (pairToken == 0L || pairToken != activePairToken) return;
            Check(ActiveEyes == 0, "shadow eye leaked past pair end");
            activePairToken = 0L;
            eye0Verified = false;
            --ActivePairs;
            ++PairEnds;
        }

        public bool BeginOpenXrEye(int eyeIndex, Camera camera, out long eyeToken, out bool isEye1Reuse)
        {
            eyeToken = 0L;
            isEye1Reuse = false;
            if (!Enabled || activePairToken == 0L || camera == null || !ReferenceEquals(camera, LastPairCamera))
                return false;
            Check(ActiveEyes == 0, "nested shadow eye");
            if (eyeIndex == 0)
            {
                if (RefuseEye0) return false;
                ++Eye0Begins;
                ++ActiveEyes;
                LastEye0Camera = camera;
                activeEyeIndex = 0;
                activeEyeToken = nextEyeToken++;
                if (WidenCullingMatrix) camera.cullingMatrix.m01 = 1f;
                eyeToken = activeEyeToken;
                return true;
            }
            if (eyeIndex == 1)
            {
                if (!eye0Verified) return false;
                ++Eye1Begins;
                ++ActiveEyes;
                LastEye1Camera = camera;
                activeEyeIndex = 1;
                activeEyeToken = nextEyeToken++;
                eyeToken = activeEyeToken;
                isEye1Reuse = true;
                return true;
            }
            return false;
        }

        public bool CompleteOpenXrEye(long eyeToken)
        {
            if (eyeToken == 0L || eyeToken != activeEyeToken) return false;
            if (activeEyeIndex == 0)
            {
                if (FailEye0Complete)
                {
                    eye0Verified = false;
                    return false;
                }
                ++Eye0Completes;
                eye0Verified = true;
                return true;
            }
            if (activeEyeIndex == 1)
            {
                if (FailEye1Complete) return false;
                ++Eye1Completes;
                return true;
            }
            return false;
        }

        public void EndOpenXrEye(long eyeToken)
        {
            if (eyeToken == 0L || eyeToken != activeEyeToken) return;
            int ended = activeEyeIndex;
            activeEyeToken = 0L;
            activeEyeIndex = -1;
            --ActiveEyes;
            if (ended == 0)
            {
                ++Eye0Ends;
                if (WidenCullingMatrix && LastEye0Camera != null) LastEye0Camera.ResetCullingMatrix();
            }
            else if (ended == 1)
            {
                ++Eye1Ends;
                eye0Verified = false;
            }
        }
    }

    static void BuiltInShadowReuseContract(Camera source)
    {
        var selection = new CameraLifetime(new RenderActivity());
        long token = selection.Select(source);
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var scheduler = new OpenXRD3D11Scheduler("test", new Texture(), 28);
        var origin = new TrackingOrigin();
        origin.RecenterPosition(new Position(1, 0, 0));
        var producer = new OpenXRBuiltInEyes(scheduler, selection, origin, 2, true, left, right);
        var shadows = new ShadowReuseStub();
        producer.BuiltInShadows = shadows;

        // 1. Eye 0 capture -> Eye 1 reuse lifecycle (with widened Eye 0 cullingMatrix restored cleanly).
        Host.available = true;
        Host.drained = false;
        int eyeDraws = 0;
        Camera eyeCam = null;
        Camera.during = delegate(Camera c) {
            eyeCam = c;
            if (eyeDraws == 0)
                Check(c.cullingMatrix.m01 == 1f && shadows.ActivePairs == 1 && shadows.ActiveEyes == 1,
                    "Eye 0 render should observe widened union cullingMatrix");
            else
                Check(c.cullingMatrix.m01 == 0f && shadows.ActivePairs == 1 && shadows.ActiveEyes == 1,
                    "Eye 1 reuse should observe restored automatic cullingMatrix");
            ++eyeDraws;
        };
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Submitted && Graphics.trace == "LR13" && eyeDraws == 2,
            "Built-in shadow reuse pair submission");
        Check(shadows.PairBegins == 1 && shadows.PairEnds == 1 && shadows.ActivePairs == 0 && shadows.ActiveEyes == 0 &&
            shadows.Eye0Begins == 1 && shadows.Eye0Completes == 1 && shadows.Eye0Ends == 1 &&
            shadows.Eye1Begins == 1 && shadows.Eye1Completes == 1 && shadows.Eye1Ends == 1 &&
            ReferenceEquals(shadows.LastPairCamera, shadows.LastEye0Camera) &&
            ReferenceEquals(shadows.LastPairCamera, shadows.LastEye1Camera) &&
            eyeCam != null && eyeCam.cullingMatrix.m01 == 0f,
            "Eye 0 capture -> Eye 1 reuse lifecycle balanced and restored");

        // 2. Eye 0 verification failure falls back to normal Eye 1 render without arming Eye 1 reuse.
        shadows.FailEye0Complete = true;
        eyeDraws = 0;
        Camera.during = delegate(Camera c) { ++eyeDraws; };
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Submitted && Graphics.trace == "LR13" && eyeDraws == 2,
            "Eye 0 verification failure falls back cleanly");
        Check(shadows.Eye0Begins == 2 && shadows.Eye0Completes == 1 && shadows.Eye0Ends == 2 &&
            shadows.Eye1Begins == 1 && shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Eye 1 refused reuse after unverified Eye 0");
        shadows.FailEye0Complete = false;

        // 3. Eye 1 replacement failure unwinds shadow mutations BEFORE normal Eye 1 re-render.
        shadows.FailEye1Complete = true;
        eyeDraws = 0;
        Camera.during = delegate(Camera c) {
            if (eyeDraws == 2)
                Check(shadows.ActiveEyes == 0, "Eye 1 fallback re-render must run after shadow unwind");
            ++eyeDraws;
        };
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Submitted && Graphics.trace == "LRR13" && eyeDraws == 3,
            "Unverified Eye 1 re-renders normally");
        Check(shadows.Eye1Begins == 2 && shadows.Eye1Completes == 1 && shadows.Eye1Ends == 2 &&
            shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Eye 1 failure unwound cleanly before re-render");

        // 3b. W6 R1 P1 #3: When Eye 1 replacement verification fails AND the pair or target
        // became invalid during Eye 1's first render, abort without issuing an ordinary fallback render.
        eyeDraws = 0;
        Camera.during = delegate(Camera c) {
            ++eyeDraws;
            if (c.targetTexture == right)
                selection.Select(new GameObject("invalidated").AddComponent<Camera>());
        };
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Skipped && Graphics.trace == "LR23" && eyeDraws == 2 &&
            shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Invalidated selection during unverified Eye 1 aborts without extra fallback render");
        token = selection.Select(source);

        eyeDraws = 0;
        Camera.during = delegate(Camera c) {
            ++eyeDraws;
            if (c.targetTexture == right)
                right.pointer = new IntPtr(99);
        };
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Skipped && Graphics.trace == "LR23" && eyeDraws == 2 &&
            shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Recreated target during unverified Eye 1 aborts without extra fallback render");
        right.pointer = new IntPtr(2);
        shadows.FailEye1Complete = false;

        // 4. Fail-closed on mid-pair camera change.
        int eye1BeginsBefore = shadows.Eye1Begins;
        Camera.during = delegate(Camera c) {
            if (c.targetTexture == left) selection.Select(new GameObject("other").AddComponent<Camera>());
        };
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Skipped && Graphics.trace == "L23" &&
            shadows.Eye1Begins == eye1BeginsBefore && shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Mid-pair camera change aborts before Eye 1 and cleans up pair");
        token = selection.Select(source);

        // 5. Eye 0 refusal falls through cleanly to normal per-eye rendering.
        shadows.RefuseEye0 = true;
        int eye0BeginsBefore = shadows.Eye0Begins;
        eye1BeginsBefore = shadows.Eye1Begins;
        Camera.during = delegate {};
        Graphics.trace = "";
        Check(producer.Pump(token) == Pass.Submitted && Graphics.trace == "LR13" &&
            shadows.Eye0Begins == eye0BeginsBefore && shadows.Eye1Begins == eye1BeginsBefore &&
            shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Refused Eye 0 falls through cleanly to normal rendering");
        shadows.RefuseEye0 = false;

        // 6. Disabled shadow reuse never activates.
        shadows.Enabled = false;
        int pairsBefore = shadows.PairBegins;
        Camera.during = delegate {};
        Check(producer.Pump(token) == Pass.Submitted && shadows.PairBegins == pairsBefore,
            "Disabled shadow reuse does not begin pair");
        shadows.Enabled = true;

        // 7. Fail-closed cleanup on Eye 0 exception (cullingMatrix + eye + pair leases unwound).
        int eye0EndsBefore = shadows.Eye0Ends;
        int pairEndsBefore = shadows.PairEnds;
        eye1BeginsBefore = shadows.Eye1Begins;
        Camera.during = delegate(Camera c) {
            if (c.targetTexture == left) throw new ApplicationException("eye0_fault");
        };
        Reject<ApplicationException>(delegate { producer.Pump(token); });
        Check(shadows.ActivePairs == 0 && shadows.ActiveEyes == 0 &&
            shadows.Eye0Ends == eye0EndsBefore + 1 && shadows.PairEnds == pairEndsBefore + 1 &&
            shadows.Eye1Begins == eye1BeginsBefore && eyeCam.cullingMatrix.m01 == 0f,
            "Eye 0 exception unwound cullingMatrix and shadow leases");
        Host.drained = true;
        Check(producer.TryDrain(), "Shadow reuse producer drain after Eye 0 exception");

        // 8. Fail-closed cleanup on Eye 1 exception (fresh scheduler since unhandled Pump fault stops scheduler).
        Host.drained = false;
        var faultProducer = new OpenXRBuiltInEyes(new OpenXRD3D11Scheduler("test", new Texture(), 28),
            selection, origin, 2, true, left, right);
        faultProducer.BuiltInShadows = shadows;
        int eye1EndsBefore = shadows.Eye1Ends;
        pairEndsBefore = shadows.PairEnds;
        Camera.during = delegate(Camera c) {
            if (c.targetTexture == right) throw new ApplicationException("eye1_fault");
        };
        Reject<ApplicationException>(delegate { faultProducer.Pump(token); });
        Check(shadows.ActivePairs == 0 && shadows.ActiveEyes == 0 &&
            shadows.Eye1Ends == eye1EndsBefore + 1 && shadows.PairEnds == pairEndsBefore + 1,
            "Eye 1 exception unwound shadow leases");
        Host.drained = true;
        Check(faultProducer.TryDrain(), "Shadow reuse producer drain after Eye 1 exception");
        selection.Dispose();
    }

#if UGEVR_SRP_WARP_CONTRACT
    static void SrpWarp(RenderPipelineKind kind, Camera source, Xr.Prediction prediction)
    {
        var pipeline = new SrpEyes { Current = true };
        Check(!OpenXRBuiltInOwner.SupportsWarp(pipeline), "unknown SRP admitted");
        pipeline.Kind = kind;
        Check(OpenXRBuiltInOwner.SupportsWarp(pipeline), "known SRP rejected");
        var selection = new CameraLifetime(new RenderActivity());
        var token = selection.Select(source);
        var scheduler = new OpenXRD3D11Scheduler("test", new Texture(), 28, spaceWarp: true);
        var origin = new TrackingOrigin();
        origin.RecenterPosition(new Position(1,0,0));
        var producer = new OpenXRBuiltInEyes(scheduler, selection, origin, 1, true,
            new RenderTexture { pointer = new IntPtr(1) }, new RenderTexture { pointer = new IntPtr(2) });
        producer.Pipeline = pipeline;
        var stale = new RenderTexture { format = RenderTextureFormat.RGFloat };
        Shader.SetGlobalTexture(0, stale);
        Shader.SetGlobalTexture(1, stale);
        Action<int, uint> render = delegate(int captures, uint continuity) {
            prediction.Id.Number = (ulong)++Time.frameCount;
            scheduler.BeginWarpFixture(prediction.Id);
            Check(producer.Render(token, prediction, new OpenXRStereo(prediction)) && pipeline.Draws == 2,
                "optional motion failure dropped color");
            Check(Graphics.captures == captures && scheduler.Continuity == continuity, "motion admission");
            Check(Shader.GetGlobalTexture(0) == stale && Shader.GetGlobalTexture(1) == stale, "global restore");
        };
        render(2, 1);
        for (int i = 0; i < 20; ++i) render(2, 2);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i) render(2, 2);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(bytes == 0, "SRP eye allocations " + bytes);
        pipeline.missing = true;
        render(1, 0);
        pipeline.missing = false;
        pipeline.swapped = true;
        render(0, 0);
        pipeline.swapped = false;
        pipeline.borrowed = true;
        render(0, 0);
        pipeline.borrowed = false;
        pipeline.vectors.antiAliasing = 4;
        render(0, 0);
        pipeline.vectors.antiAliasing = 1;
        pipeline.vectors.width++;
        render(0, 0);
        pipeline.vectors.width--;
        pipeline.vectors.format = RenderTextureFormat.ARGB32;
        render(0, 0);
        pipeline.vectors.format = RenderTextureFormat.RGFloat;
        Time.timeScale = 0;
        render(2, 0);
        Time.timeScale = 1;
        render(2, 1);
        ++Time.frameCount;
        render(2, 1);
        Host.drained = true;
        Check(producer.TryDrain(), "SRP drain");
        selection.Dispose();
        Console.WriteLine(kind + " SpaceWarp 1000 steady-state eye pairs allocated " + bytes + " B");
    }

    static void BuiltInShadowReuseZeroAlloc(Camera source, Xr.Prediction prediction)
    {
        var selection = new CameraLifetime(new RenderActivity());
        var token = selection.Select(source);
        var origin = new TrackingOrigin();
        origin.RecenterPosition(new Position(1, 0, 0));
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };

        // 1. Steady-state 0 B allocations across 1,000 Built-in stereo pairs (SpaceWarp Dormant).
        var dormantScheduler = new OpenXRD3D11Scheduler("test", new Texture(), 28, false, null,
            OpenXrSpaceWarpMode.Auto, null);
        var producer = new OpenXRBuiltInEyes(dormantScheduler, selection, origin, 1, true, left, right);
        var shadows = new ShadowReuseStub();
        producer.BuiltInShadows = shadows;
        Camera.during = delegate {};

        Action renderPair = delegate {
            prediction.Id.Number = (ulong)++Time.frameCount;
            dormantScheduler.BeginWarpFixture(prediction.Id, true);
            Check(producer.Render(token, prediction, new OpenXRStereo(prediction)), "Built-in shadow pair failed");
        };

        for (int i = 0; i < 20; ++i) renderPair();
        Check(shadows.Eye0Completes == 20 && shadows.Eye1Completes == 20 &&
            shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "Built-in shadow warmup completed Eye 0 -> Eye 1 reuse");

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i) renderPair();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(bytes == 0, "Built-in OpenXR shadow reuse 1000 eye pairs allocated " + bytes + " B");
        Check(shadows.Eye0Completes == 1020 && shadows.Eye1Completes == 1020 &&
            shadows.ActivePairs == 0 && shadows.ActiveEyes == 0,
            "All 1,000 Built-in OpenXR pairs completed shadow reuse");

        Host.drained = true;
        Check(producer.TryDrain(), "Built-in shadow zero-alloc drain");

        // 2. When SpaceWarp is actively engaged (SeparateEyes == true), Built-in shadow reuse must stay inactive.
        Host.drained = false;
        var activeWarpScheduler = new OpenXRD3D11Scheduler("test", new Texture(), 28, spaceWarp: true);
        var warpProducer = new OpenXRBuiltInEyes(activeWarpScheduler, selection, origin, 1, true, left, right);
        var warpShadows = new ShadowReuseStub();
        warpProducer.BuiltInShadows = warpShadows;
        prediction.Id.Number = (ulong)++Time.frameCount;
        activeWarpScheduler.BeginWarpFixture(prediction.Id, true);
        Check(warpProducer.Render(token, prediction, new OpenXRStereo(prediction)) &&
            warpShadows.PairBegins == 0 && Graphics.captures == 2,
            "Built-in shadow reuse stays inactive while SpaceWarp captures motion vectors");
        Host.drained = true;
        Check(warpProducer.TryDrain(), "Built-in SpaceWarp shadow drain");
        selection.Dispose();
        Console.WriteLine("BuiltIn OpenXR shadow reuse 1000 steady-state eye pairs allocated " + bytes + " B");
    }
#endif

#if UGEVR_V5_MONO
    sealed class V5Transport : IV5StereoTransport
    {
        internal bool Staged;
        public Xr.Prediction Predict(IntPtr left, IntPtr right, ulong revision) { return Host.sample; }
        public void Stage(IntPtr left, IntPtr right, ulong revision, Xr.Prediction frame)
        {
            Check(left == new IntPtr(1) && right == new IntPtr(2) && revision == 9 &&
                Graphics.Blits == 2, "V5 stages the original pointers after both blits");
            Staged = true;
        }
        public bool Retired(ulong revision, Xr.Prediction frame) { return Staged; }
        public bool Stop() { return true; }
    }
#endif

    static void Scaling(Camera source, OpenXRBuiltInEyes producer, long token, RenderTexture left, RenderTexture right)
    {
        var config = new SrpStereoDynamicResolutionConfig { Enabled = true, MinScale = .8f, MaxScale = 1 };
        using (var pool = new DynamicEyeTargets(config, 16, size => {
            var set = new EyeTargetSet();
            for (int i = 0; i < 2; ++i)
                set.Eyes[i] = new RenderTexture { width = size.Width, height = size.Height, pointer = new IntPtr(10+i) };
            return set;
        }, set => { foreach (var t in set.Eyes) UnityEngine.Object.Destroy(t); }))
        {
            int selections = 0, draws = 0;
            producer.SelectTargets = (w, h) => {
                ++selections;
                Check(w == 100 && h == 80, "scaled the base twice");
                return pool.BeginPair(w, h, 8192);
            };
            pool.TryWriteScale(.8f);
            var active = RenderTexture.active;
            GL.sRGBWrite = true;
            Camera.during = eye => {
                Check(eye.targetTexture == pool.Current.Eyes[draws++] && eye.targetTexture.width == 80 &&
                    eye.targetTexture.height == 64, "both views use the frozen level");
                pool.TryWriteScale(1);
            };
            Graphics.OnBlit = (src, dst) => {
                int i = Graphics.Blits % 2;
                Check(draws == 2 && src == pool.Current.Eyes[i] && dst == (i == 0 ? left : right),
                    "resolve order or lease changed");
            };
            Check(producer.Pump(token) == Pass.Submitted && selections == 1 && Graphics.Blits == 2 &&
                RenderTexture.active == active && GL.sRGBWrite, "scaled pair restores graphics state");
            Camera.during = eye => Check(eye.targetTexture == left || eye.targetTexture == right, "base restored");
            Check(producer.Pump(token) == Pass.Submitted && selections == 2 && Graphics.Blits == 2, "no base blit");
            pool.TryWriteScale(.8f);
            Camera.during = eye => right.pointer = left.pointer;
            Check(producer.Pump(token) == Pass.Skipped && Graphics.Blits == 2, "mutated lease resolved");
            right.pointer = new IntPtr(2);
            var pipeline = new SrpEyes { Current = true };
            producer.Pipeline = pipeline;
            Check(producer.Pump(token) == Pass.Submitted && pipeline.Draws == 2 && Graphics.Blits == 4 &&
                pipeline.left == pool.Current.Eyes[0] && pipeline.right == pool.Current.Eyes[1], "scaled SRP pair");
            producer.CoordinatorHost = new SrpCoordinatorRuntimeHost { SingleContextStereoReady = true };
            pipeline.Outcome = SrpSingleContextOutcome.CompletedBothEyes;
            Check(producer.Pump(token) == Pass.Submitted && pipeline.Attempts == 1 && pipeline.Draws == 0 &&
                Graphics.Blits == 6, "one scaled SRP render resolves both eyes");
            pipeline.Outcome = SrpSingleContextOutcome.LeftEyeOnlyFallback;
            Check(producer.Pump(token) == Pass.Submitted && pipeline.Attempts == 2 && pipeline.Draws == 2 &&
                Graphics.Blits == 8, "scaled SRP fallback draws only the missing right eye");
            pipeline.Outcome = SrpSingleContextOutcome.FailedMidPair;
            Check(producer.Pump(token) == Pass.Skipped && pipeline.Attempts == 3 && pipeline.Draws == 0 &&
                Graphics.Blits == 8, "failed SRP pair cannot resolve or submit stale eyes");
            producer.CoordinatorHost = null;
            producer.Pipeline = null;

#if UGEVR_V5_MONO
            var transport = new V5Transport();
            var v5 = new V5StereoCamera(source, left, right, 9, new TrackingOrigin(), 1, transport);
            v5.SelectTargets = producer.SelectTargets;
            draws = Graphics.Blits = 0;
            Camera.during = eye => Check(GL.invertCulling && eye.targetTexture == pool.Current.Eyes[draws++],
                "V5 scaled pair preserves winding");
            Check(!v5.Tick() && transport.Staged && v5.Tick() && v5.Stop() && !GL.invertCulling, "V5 retirement");
            left.antiAliasing = right.antiAliasing = 4;
            left.bindTextureMS = right.bindTextureMS = true;
            v5 = new V5StereoCamera(source, left, right, 9, new TrackingOrigin(), 1, transport, resolve4x: true);
            v5.SelectTargets = delegate { throw new Exception("V5 4x attempted color scaling"); };
            Camera.during = eye => Check(eye.targetTexture.bindTextureMS, "V5 4x lost multisample source");
            Check(!v5.Tick() && v5.Tick() && v5.Stop() && Graphics.Blits == 2, "V5 4x changed base pair");
            left.antiAliasing = right.antiAliasing = 1;
            left.bindTextureMS = right.bindTextureMS = false;
#endif
            producer.SelectTargets = null;
            Graphics.OnBlit = delegate {};
            GL.sRGBWrite = false;
        }

        // Zero-copy SubRect mode: renders directly into scaled viewport on base targets with 0 RT allocations and 0 blits.
        int subAllocations = 0;
        using (var subPool = new DynamicEyeTargets(config, 16, size => { ++subAllocations; return new EyeTargetSet(); },
            set => {}, DynamicResolutionUpscaler.SubRect, 0.6f, null, allowSubRect: true))
        {
            subPool.TryWriteScale(.8f);
            producer.SelectTargets = (w, h) => subPool.BeginPair(w, h, 8192);
            producer.SelectSubRect = () => subPool.IsSubRectActive ? subPool.Size : null;
            int blitsBefore = Graphics.Blits;
            int subDraws = 0;
            Camera subCam = null;
            Camera.during = eye => {
                subCam = eye;
                ++subDraws;
                Check((eye.targetTexture == left || eye.targetTexture == right) &&
                    Math.Abs(eye.rect.width - .8f) < .001f && Math.Abs(eye.rect.height - .8f) < .001f &&
                    eye.rect.x == 0f && eye.rect.y == 0f,
                    "SubRect renders onto base target with exact scaled viewport rect");
            };
            Check(producer.Pump(token) == Pass.Submitted && subDraws == 2 && subAllocations == 0 &&
                Graphics.Blits == blitsBefore && Host.lastSubWidth == 80 && Host.lastSubHeight == 64 &&
                subCam.rect.x == 0f && subCam.rect.y == 0f && subCam.rect.width == 1f && subCam.rect.height == 1f,
                "SubRect submits scaled subImage extent with zero RT allocations, zero blits, and resets camera.rect to (0,0,1,1)");
            subPool.TryWriteScale(1f);
            Camera.during = eye => Check(eye.rect.width == 1f && eye.rect.height == 1f, "SubRect 1.0x restores full viewport");
            Check(producer.Pump(token) == Pass.Submitted && Host.lastSubWidth == 0 && Host.lastSubHeight == 0,
                "SubRect 1.0x submits full extent");
            producer.SelectTargets = null;
            producer.SelectSubRect = null;
        }
    }

    static void OwnerChecks(Camera source)
    {
        const string loader = @"C:\trusted\openxr_loader.dll";
#if !UGEVR_V5_MONO
        const string option = "-ugevrOpenXR";
        Check(OpenXRStartup.Loader(new[] { "player", "-force-d3d11" }) == null, "default changed");
        Check(OpenXRStartup.Loader(new[] { "player", option, loader }) == loader, "explicit route refused");
        var args = new[] { "player", "-ugevrDepthScale=2", "-ugevrPairedActions", option, loader,
            "-ugevrDepth", "-ugevrDepthCheck=0.25,12,reversed" };
        var launch = new SessionRoute(args);
        args[2] = args[4] = "";
        Check(launch.Name == SessionRoute.OpenXr && launch.PathToLoader == loader && launch.PairedActions &&
            launch.Depth.Requested && launch.Depth.Reversed && launch.Depth.Near == .25f && launch.Depth.Far == 12 &&
            launch.Depth.SubmittedNear == .5f && launch.Depth.SubmittedFar == 24, "session options changed after resolution");
        foreach (var invalid in new[] {
            new[] { "player", option }, new[] { "player", option + "=" + loader },
            new[] { "player", option, loader, "-ugevrPairedActions", "-ugevrPairedActions" },
            new[] { "player", option, loader, "-ugevrDepth=false" },
            new[] { "player", option, loader, "-ugevrDepth", "-ugevrDepthScale=1" },
            new[] { "player", option, loader, option, loader },
            new[] { "player", option, "openxr_loader.dll" },
            new[] { "player", option, @"\\host\share\openxr_loader.dll" },
            new[] { "player", option, @"C:\other.dll" },
            new[] { "player", option, @"C:\a\..\openxr_loader.dll" } })
            Reject<ArgumentException>(() => OpenXRStartup.Loader(invalid));
#endif
        var textures = RenderTexture.allocated;
        bool exclusive = false;
        Func<OpenXRBuiltInOwner> start = () => new OpenXRBuiltInOwner(loader, () => exclusive, 2, true);
        Reject<ArgumentException>(() => new OpenXRBuiltInOwner("openxr_loader.dll", () => true, 2, true));
        Reject<InvalidOperationException>(() => start());
        Check(textures.Count == 0, "allocated before route admission");
        exclusive = true;
        RenderTexture.failAt = 1;
        Reject<InvalidOperationException>(() => start());
        Check(!textures[0] && UnityEngine.SceneManagement.SceneManager.activeSceneChanged == null,
            "bootstrap failure leaked resources");
        textures.Clear();
        RenderTexture.failAt = 0;
        Host.available = Host.drained = false;
        var route = start();
        Check(Host.loaderPath == loader && textures.Count == 1 && textures[0].width == 1, "startup");
        var injector = new EngineCallbacks();
        Reject<InvalidOperationException>(() => start());
        Check(!injector.StartInjector() && textures.Count == 1, "second route admitted during ownership");
        int initial = Host.takes;
        bool rejected = false;
        var worker = new System.Threading.Thread(new System.Threading.ThreadStart(delegate {
            try { route.Pump(source); }
            catch (InvalidOperationException) { rejected = true; }
        }));
        worker.Start();
        worker.Join();
        Check(rejected && !route.Stopping && Host.takes == initial, "wrong thread");
        Graphics.trace = "";
        Check(route.Pump(source) == Pass.Tick && !route.Calibrated, "premature calibration");
        Host.available = true;
        Host.sample.Right.AngleUp = float.NaN;
        Check(route.Pump(source) == Pass.Skipped && !route.Calibrated, "invalid sample calibrated");
        Host.sample.Right.AngleUp = .9f;
        Check(route.Pump(null) == Pass.Skipped && route.Calibrated && textures.Count == 1, "camera gap");
        Host.sample.Left.X += 1;
        Host.sample.Right.X += 1;
        Camera.during = c => {
            Near(c.transform.position.x, c.targetTexture == textures[1] ? 11.94 : 12.06);
            Reject<InvalidOperationException>(() => route.TryDrain());
        };
        Check(route.Pump(source) == Pass.Submitted && textures.Count == 3 &&
            textures[1].width == 100 && textures[2].height == 80, "leased pair");
        var replacement = new GameObject("replacement").AddComponent<Camera>();
        replacement.transform.position = source.transform.position;
        Host.sample.Id.Generation++;
        Camera.during = c => Near(c.transform.position.x, c.targetTexture == textures[1] ? 9.94 : 10.06);
        Check(route.Pump(replacement) == Pass.Submitted && textures.Count == 3,
            "new tracking generation recalibrates without reallocating eyes");
        Camera.during = c => UnityEngine.SceneManagement.SceneManager.activeSceneChanged(null, null);
        Check(route.Pump(replacement) == Pass.Skipped && route.Skipped == 3 && route.Submitted == 2 &&
            route.LastScheduled.Number == 7 && route.LastScheduled.DisplayTime == 32 &&
            route.LastPass == Pass.Skipped && Host.takes == initial + 6 &&
            Graphics.trace == "32323LR13LR13L23", "prediction ownership " + Graphics.trace);
        Host.sample.Width++;
        Reject<InvalidOperationException>(() => route.Pump(source));
        Host.sample.Width--;
        Check(route.Stopping && route.Failure != null && textures.Count == 3, "resize");
        Reject<InvalidOperationException>(() => route.Pump(source));
        Graphics.interrupt = true;
        Reject<ApplicationException>(() => route.TryDrain());
        Graphics.interrupt = false;
        Check(!route.TryDrain() && !route.Drained, "dropped stop");
        Host.drained = Host.refuseRelease = true;
        Check(!route.TryDrain() && textures.TrueForAll(t => t && t.IsCreated()), "released before retirement");
        Check(!injector.StartInjector(), "OpenVR admitted before verified release");
        Host.refuseRelease = false;
        Host.Status status;
        Check(route.TryDrain() && route.TryDrain() && route.Read(out status) && status.State == Host.Phase.Drained &&
            textures.TrueForAll(t => !t && !t.IsCreated()) &&
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged == null, "verified drain");

        textures.Clear();
        Host.drained = false;
        RenderTexture.failAt = 3;
        route = start();
        Graphics.trace = "";
        Reject<InvalidOperationException>(() => route.Pump(source));
        Check(route.Stopping && Graphics.trace == "23" && !route.TryDrain() && textures[1].IsCreated(),
            "partial allocation");
        Host.drained = true;
        Check(route.TryDrain() && textures.TrueForAll(t => !t), "partial cleanup");
        RenderTexture.failAt = 0;

        textures.Clear();
        Host.drained = false;
        route = start();
        Camera.during = delegate {};
        Check(route.Pump(source) == Pass.Submitted, "first prediction");
        textures[1].pointer = new IntPtr(41);
        Graphics.trace = "";
        Reject<InvalidOperationException>(() => route.Pump(source));
        Check(Graphics.trace == "23" && !route.TryDrain(), "replaced texture");
        Host.drained = true;
        Check(route.TryDrain(), "replacement cleanup");

        textures.Clear();
        Host.drained = false;
        route = start();
        exclusive = false;
        initial = Host.takes;
        Reject<InvalidOperationException>(() => route.Pump(source));
        Check(Host.takes == initial && !route.TryDrain(), "lost route");
        Host.drained = true;
        Check(route.TryDrain(), "route shutdown");

        textures.Clear();
        exclusive = true;
        Host.drained = false;
        Host.failed = true;
        route = start();
        Reject<InvalidOperationException>(() => route.Pump(source));
        Check(route.Read(out status) && status.State == Host.Phase.Failed && !route.TryDrain(), "host failure");
        Host.drained = true;
        Check(route.TryDrain(), "failed host shutdown");
        textures.Clear();
        Host.failed = Host.drained = false;
        ViewmodelPass.BuiltIn = false;
        var srpShadows = new ShadowReuseStub();
        var pipeline = new SrpEyes { Current = true };
        route = new OpenXRBuiltInOwner(loader, () => true, 1, true, pipeline) { BuiltInShadows = srpShadows };
        Camera.during = c => { throw new Exception("Built-in draw on SRP"); };
        Check(route.Pump(source) == Pass.Submitted && pipeline.Draws == 2 &&
            srpShadows.PairBegins == 0 && srpShadows.Eye0Begins == 0,
            "SRP eye dispatch never activates Built-in shadow reuse");
        pipeline.Swap = true;
        Reject<InvalidOperationException>(() => route.Pump(source));
        Check(pipeline.Draws == 1 && route.Submitted == 1 && !route.TryDrain(), "SRP swap aborts both-eye submission");
        Host.drained = true;
        Check(route.TryDrain() && pipeline.Released, "SRP release on drain");
        ViewmodelPass.BuiltIn = true;

        // OpenXRBuiltInOwner forwards BuiltInShadows to eyes and preserves it across Replace().
        textures.Clear();
        Host.drained = false;
        var ownerShadows = new ShadowReuseStub();
        route = start();
        route.BuiltInShadows = ownerShadows;
        Camera.during = delegate {};
        Check(route.Pump(source) == Pass.Submitted && ownerShadows.Eye0Completes == 1 &&
            ownerShadows.Eye1Completes == 1 && ownerShadows.ActivePairs == 0 && ownerShadows.ActiveEyes == 0,
            "OpenXRBuiltInOwner BuiltInShadows lifecycle");
        Host.sample.Width++;
        Reject<OpenXRBuiltInOwner.ResizeRequired>(() => route.Pump(source));
        Host.drained = true;
        var replaced = route.Replace(delegate {}, delegate {});
        Host.drained = false;
        Check(ReferenceEquals(replaced.BuiltInShadows, ownerShadows), "Replace preserves BuiltInShadows");
        Check(replaced.Pump(source) == Pass.Submitted && ownerShadows.Eye0Completes == 2 &&
            ownerShadows.Eye1Completes == 2 && ownerShadows.ActivePairs == 0 && ownerShadows.ActiveEyes == 0,
            "Replaced OpenXRBuiltInOwner continues BuiltInShadows reuse");
        Host.sample.Width--;
        Host.drained = true;
        Check(replaced.TryDrain(), "Replaced BuiltInShadows owner drain");

#if UGEVR_SRP_WARP_CONTRACT
        // D3D11 OpenXRBuiltInOwner resets a latched SpaceWarp fault circuit breaker on valid camera switches,
        // including while Dormant, without resetting on repeated same-camera or null pumps.
        textures.Clear();
        Host.drained = false;
        Host.mockWarpEnabled = true;
        try
        {
            var warpOwner = new OpenXRBuiltInOwner(loader, () => true, 1, true, null, null, null, OpenXrSpaceWarpMode.Auto, null);
            var schedulerField = typeof(OpenXRBuiltInOwner).GetField("scheduler",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var ownerScheduler = (OpenXRD3D11Scheduler)schedulerField.GetValue(warpOwner);
            var ownerCtrl = ownerScheduler.SpaceWarpController;
            var camA = new Camera();
            var camB = new Camera();
            Check(warpOwner.Pump(camA) == Pass.Submitted, "D3D11 SpaceWarp camera A initial pump");
            // Drive 3 consecutive engagement faults on camA to latch the breaker Dormant.
            ownerCtrl.SetRuntimeAvailability(true);
            for (int w = 0; w < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames; ++w)
            {
                ownerCtrl.BeginFrame();
                ownerCtrl.EvaluateFrame(5.0, 11.111);
            }
            for (int attempt = 0; attempt < OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults; ++attempt)
            {
                for (int f = 0; f < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++f)
                {
                    ownerCtrl.BeginFrame();
                    ownerCtrl.EvaluateFrame(14.0, 11.111);
                }
                Check(ownerCtrl.IsEngaged, "D3D11 SpaceWarp engaged before fault " + attempt);
                ownerCtrl.BeginFrame();
                ownerCtrl.FailClosed("motion_vector_invalid", true);
            }
            Check(warpOwner.ReadSpaceWarpDiagnostics().FaultLatched &&
                warpOwner.ReadSpaceWarpDiagnostics().State == OpenXrSpaceWarpState.Dormant,
                "D3D11 SpaceWarp circuit breaker latched Dormant on camA");
            // Same camera and null camera must keep the circuit breaker latched.
            Check(warpOwner.Pump(camA) == Pass.Submitted && warpOwner.ReadSpaceWarpDiagnostics().FaultLatched,
                "Same camera pump preserves D3D11 SpaceWarp fault latch");
            Check(warpOwner.Pump(null) == Pass.Skipped && warpOwner.ReadSpaceWarpDiagnostics().FaultLatched,
                "Invalid/null camera pump preserves D3D11 SpaceWarp fault latch");
            // Switching to a distinct valid camera while Dormant must reset the circuit breaker.
            Check(warpOwner.Pump(camB) == Pass.Submitted &&
                !warpOwner.ReadSpaceWarpDiagnostics().FaultLatched &&
                warpOwner.ReadSpaceWarpDiagnostics().ConsecutiveFaults == 0,
                "Valid camera change while Dormant resets D3D11 SpaceWarp fault circuit breaker");
            Host.drained = true;
            Check(warpOwner.TryDrain(), "D3D11 SpaceWarp camera-reset owner drain");
        }
        finally { Host.mockWarpEnabled = false; }
#endif

        Check(injector.StartInjector() && injector.Stop(), "domain reservation leaked after drain");
        textures.Clear();
        Reject<InvalidOperationException>(() => start());
        Check(textures.Count == 0, "OpenXR admitted after permanent OpenVR startup");
    }

    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "destroy-failure")
        {
            const string path = @"C:\trusted\openxr_loader.dll";
            var owner = new OpenXRBuiltInOwner(path, () => true, 1, true);
            Host.drained = true;
            Host.destroyInstance = -2;
            Reject<InvalidOperationException>(() => owner.TryDrain());
            Check(!owner.Drained && !new EngineCallbacks().StartInjector(), "failed instance released domain");
            Reject<InvalidOperationException>(() => new OpenXRBuiltInOwner(path, () => true, 1, true));
            return;
        }
        Host.sample = new Xr.Prediction {
            Id = new Xr.Frame { Number=7, Generation=4, DisplayTime=32 }, Width=100, Height=80,
            Left = new Xr.Eye { X=.97f, Qy=.6f, Qw=.8f, AngleLeft=-.7f, AngleRight=.4f, AngleDown=-.6f, AngleUp=.5f },
            Right = new Xr.Eye { X=1.03f, Qy=-.6f, Qw=.8f, AngleLeft=-.3f, AngleRight=.8f, AngleDown=-.5f, AngleUp=.9f }
        };
        var source = new GameObject("game").AddComponent<Camera>();
        source.transform.position = new Vector3(10,0,0);
        source.projectionMatrix.l = 9;
        source.cullingMask = 23;
#if UGEVR_SRP_WARP_CONTRACT
        if (args.Length == 1 && args[0] == "srp-warp")
        {
#if UGEVR_MONO_D3D12
            MonoEyes(source, Host.sample);
#endif
            SrpWarp(RenderPipelineKind.Universal, source, Host.sample);
            SrpWarp(RenderPipelineKind.HighDefinition, source, Host.sample);
            BuiltInShadowReuseZeroAlloc(source, Host.sample);
            return;
        }
#endif
        var selection = new CameraLifetime(new RenderActivity());
        long token = selection.Select(source);
        var active = RenderTexture.active = new RenderTexture();
        var left = new RenderTexture { pointer = new IntPtr(1) };
        var right = new RenderTexture { pointer = new IntPtr(2) };
        var scheduler = new OpenXRD3D11Scheduler("test", new Texture(), 28);
        var origin = new TrackingOrigin();
        var producer = new OpenXRBuiltInEyes(scheduler, selection, origin, 2, true, left, right);
        Camera scratch = null;
        Action restored = delegate {
            Check(Camera.onPreRender == null && RenderTexture.active == active, "global state leaked");
            Check(source.enabled && source.targetTexture == null && source.transform.position.x == 10 &&
                source.projectionMatrix.l == 9, "desktop changed");
            if (scratch) Check(!scratch.enabled && scratch.targetTexture == null, "scratch still bound");
        };
        Action<Pass,string> pump = delegate(Pass expected, string trace) {
            Graphics.trace = "";
            int takes = Host.takes;
            Check(producer.Pump(token) == expected && Host.takes == takes+1 && Graphics.trace == trace,
                "expected " + trace + " got " + Graphics.trace);
            restored();
        };
        pump(Pass.Tick,"3");
        Host.available = true;
        pump(Pass.Skipped,"23");
        origin.RecenterPosition(new Position(1,0,0));
        right.width++;
        pump(Pass.Skipped,"23");
        right.width--;
        right.sRGB = true;
        pump(Pass.Skipped,"23");
        right.sRGB = false;
        right.pointer = left.pointer;
        pump(Pass.Skipped,"23");
        right.pointer = new IntPtr(2);
        source.orthographic = true;
        pump(Pass.Skipped,"23");
        source.orthographic = false;
        ViewmodelPass.BuiltIn = false;
        pump(Pass.Skipped,"23");
        ViewmodelPass.BuiltIn = true;
        Host.sample.Right.AngleUp = float.NaN;
        pump(Pass.Skipped,"23");
        Host.sample.Right.AngleUp = .9f;
        Camera.during = delegate(Camera c) {
            scratch = c;
            Check(c != source && !c.enabled && c.cullingMask == 23 &&
                c.stereoTargetEye == StereoTargetEyeMask.None, "wrong camera");
            bool first = c.targetTexture == left;
            Near(c.transform.position.x, first ? 9.94 : 10.06);
            Near(c.transform.rotation.y, first ? -.6 : .6);
            var m = c.projectionMatrix;
            Near(m.l,.2*Math.Tan(first ? -.7 : -.3));
            Near(m.r,.2*Math.Tan(first ? .4 : .8));
            Near(m.b,.2*Math.Tan(first ? -.6 : -.5));
            Near(m.t,.2*Math.Tan(first ? .5 : .9));
            Near(m.n,.2);
            Near(m.f,200);
            origin.Center = new Position(20,0,0);
        };
        pump(Pass.Submitted,"LR13");
        Scaling(source, producer, token, left, right);
        restored();
        InterruptedPair(source, left, right);
        var preparedHost = new SrpCoordinatorRuntimeHost();
        using (var frame = new StereoFrameExecutor(preparedHost, source, default(RigidPose), default(EyeFrustum),
            default(RigidPose), default(EyeFrustum), true, true))
        {
            using (frame.BeginEye(0, source)) Check(preparedHost.DisableOcclusion, "source camera lost occlusion override");
            using (frame.BeginEye(1, scratch, true)) Check(!preparedHost.DisableOcclusion, "prepared camera inherited source override");
        }
        Check(preparedHost.Trace == "[(0)(1)]", "prepared camera escaped the source pair");
        var originalHost = producer.CoordinatorHost = new SrpCoordinatorRuntimeHost();
        var replacement = new SrpCoordinatorRuntimeHost();
        Camera.during = c => producer.CoordinatorHost = replacement;
        pump(Pass.Submitted,"LR13");
        Check(originalHost.Trace == "[(0+)(1+)]" && replacement.Trace == "", "pair changed coordinator mid-render");
        Camera.during = c => Camera.onPreRender(c);
        pump(Pass.Skipped,"L23");
        Check(replacement.Trace == "[(0)]", "duplicate render callback committed or leaked a lease");
        replacement.Trace = "";
        Camera.during = delegate {};
        Camera.afterPreRender = c => c.projectionMatrix.l = 0;
        pump(Pass.Skipped,"L23");
        Camera.afterPreRender = null;
        Check(replacement.Trace == "[(0)]", "a changed projection committed left-eye reuse");
        producer.CoordinatorHost = null;
        source.nearClipPlane = 1e-12f;
        pump(Pass.Skipped,"23");
        source.nearClipPlane = .2f;
        producer.ClipLimits = new EyeClipLimits(.05f, 25);
        Camera.during = c => {
            Near(c.projectionMatrix.n, .1);
            Near(c.projectionMatrix.f, 50);
            Near(c.nearClipPlane, .1);
            Near(c.farClipPlane, 50);
        };
        pump(Pass.Submitted,"LR13");
        Check(source.nearClipPlane == .2f && source.farClipPlane == 200, "eye caps leave desktop clips untouched");
        Camera.during = c => c.farClipPlane++;
        pump(Pass.Skipped,"L23");
        producer.ClipLimits = new EyeClipLimits(0, float.MaxValue);
        pump(Pass.Skipped,"23"); // Scaled limit cannot be represented by a Unity camera.
        producer.ClipLimits = default(EyeClipLimits);
        // A callback rebinds the right target to the just-written left resource.
        // Never issue the second draw into the aliased texture.
        Camera.during = c => right.pointer = left.pointer;
        pump(Pass.Skipped,"L23");
        right.pointer = new IntPtr(2);
        Camera.during = c => { if (c.targetTexture == right) left.pointer = new IntPtr(3); };
        pump(Pass.Skipped,"LR23");
        left.pointer = new IntPtr(1);
        Camera.during = c => source.nearClipPlane++;
        pump(Pass.Skipped,"L23");
        Camera.during = c => selection.Select(new GameObject("replacement").AddComponent<Camera>());
        pump(Pass.Skipped,"L23");
        pump(Pass.Skipped,"23");
        token = selection.Select(source);
        Camera.during = delegate {};
        int restoresBefore = producer.RestoreHudCalls;
        producer.RejectNextRestoreHud = true;
        pump(Pass.Skipped, "LR23");
        Check(producer.RestoreHudCalls == restoresBefore + 1, "RestoreHud rejection skips pair submission");
        producer.ThrowOnBeginHud = true;
        pump(Pass.Skipped, "23");
        Check(producer.RestoreHudCalls == restoresBefore + 2, "BeginHud refusal runs RestoreHud and skips pair");
        producer.ThrowOnBeforeHudEye = true;
        pump(Pass.Skipped, "23");
        Check(producer.RestoreHudCalls == restoresBefore + 3, "BeforeHudEye refusal runs RestoreHud and skips pair");
        Camera.during = c => { if (c.targetTexture == right) throw new ApplicationException("right"); };
        Graphics.trace = "";
        try { producer.Pump(token); throw new Exception("failure swallowed"); }
        catch (ApplicationException ex) { Check(ex.Message == "right" && Graphics.trace == "LR23", "failure order"); }
        restored();
        Check(!producer.TryDrain() && scratch.gameObject && Graphics.trace == "LR230", "premature cleanup");
        Host.drained = true;
        Check(producer.TryDrain() && !scratch.gameObject && left && right, "drain ownership");
        selection.Dispose();
        BuiltInShadowReuseContract(source);
        OwnerChecks(source);
        Console.WriteLine("OpenXR Built-in eye producer checks passed");
    }
}
