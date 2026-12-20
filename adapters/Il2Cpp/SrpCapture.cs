using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Ugevr.Il2Cpp
{
    // The native registration owner retains both allocations until Retired.
    // Current must include resource replacement, device loss and epoch changes.
    internal interface ISrpRegistration
    {
        bool Current { get; }
        bool Matches(RenderTexture texture, IntPtr identity);
        // CPU ownership ended. Wait for the original Unity frame fence before
        // acknowledging retirement, even if no eye reached End.
        void Aborted(SrpPair pair);
        void Retired();
    }

    internal interface ISrpSink { void Submit(SrpPair pair); }

    // Optional, synchronous observation only. Does not transfer texture ownership.
    internal interface ISrpEyeObserver
    {
        void EndEye(Camera camera, int frame, int eye, long generation);
    }

    internal sealed class SrpPair
    {
        readonly SrpCapture owner;
        internal readonly long Epoch, Generation, Revision, PredictedTime;
        internal readonly int Frame, Width, Height;
        internal readonly string PipelineIdentity;
        internal readonly IntPtr Left, Right;
        internal readonly RenderTexture LeftTarget, RightTarget;
        internal readonly ISrpRegistration Registration;

        internal SrpPair(SrpCapture owner, long epoch, long generation, long revision,
            long time, int frame, ISrpRegistration registration, RenderTexture left,
            RenderTexture right, IntPtr leftId, IntPtr rightId)
        {
            this.owner = owner;
            Epoch = epoch;
            Generation = generation;
            Revision = revision;
            PredictedTime = time;
            Frame = frame;
            PipelineIdentity = owner.PipelineIdentity;
            LeftTarget = left;
            RightTarget = right;
            Left = leftId;
            Right = rightId;
            Width = left.width;
            Height = left.height;
            Registration = registration;
        }

        internal bool Valid { get { return owner.Valid(this); } }
        // Called by the sink only on positive retirement or confirmed discard.
        internal void Retire() { owner.Retire(this); }
    }

    // Explicit cooperative player only. Supply two dedicated, disabled cameras
    // with the correct eye poses and render order already authored by the host.
    internal sealed class SrpCapture : IDisposable
    {
        static SrpCapture active;
        readonly RetainedApi api;
        readonly Thread thread;
        readonly Camera left, right;
        readonly RenderPipelineAsset asset;
        readonly RenderPipeline pipeline;
        readonly ISrpSink sink;
        readonly ISrpEyeObserver observer;
        readonly long epoch, revision;
        internal readonly string PipelineIdentity;
        SrpPair pair;
        int step, lastFrame = -1;
        long lastTime;
        volatile bool failed;
        bool armed, submitted, aborted, disposed, beginAttached, endAttached, busy;
        bool registrationCallback, retirementAttempted, registrationFault;
        readonly RenderingThreadingMode threadingMode;
        readonly bool graphicsMultiThreaded;

        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        internal static string Identify(RetainedApi api)
        {
            api.RequireCameraPass();
            var current = RenderPipelineManager.currentPipeline;
            var selected = GraphicsSettings.currentRenderPipeline;
            Require(selected != null && current != null, "No active SRP. Inspect Built-in separately.");
            var type = current.GetType();
            string mode;
            if (type.FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipeline" &&
                selected.GetType().FullName == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset")
                mode = "URP";
            else if (type.FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipeline" &&
                     selected.GetType().FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
                mode = "HDRP";
            else throw new NotSupportedException("Unsupported live SRP type or asset: " + type.FullName);
            Require(type.Assembly == selected.GetType().Assembly, "Pipeline assembly mismatch");
            string unity = Application.unityVersion;
            Require(unity.StartsWith("2020.3.", StringComparison.Ordinal) || unity.StartsWith("2021.", StringComparison.Ordinal)
                || unity.StartsWith("2022.", StringComparison.Ordinal) || unity.StartsWith("2023.", StringComparison.Ordinal)
                || unity.StartsWith("6000.", StringComparison.Ordinal), "Unsupported Unity family");
            Require(SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12, "Requires live D3D12");
            return mode + "|" + unity + "|D3D12|" + SystemInfo.renderingThreadingMode + "|" +
                SystemInfo.graphicsMultiThreaded + "|" + type.AssemblyQualifiedName + "|" + selected.GetType().FullName;
        }

        internal SrpCapture(RetainedApi api, string approvedIdentity, long epoch, long revision,
            Camera left, Camera right, ISrpSink sink, ISrpEyeObserver observer = null)
        {
            this.api = api;
            thread = Thread.CurrentThread;
            PipelineIdentity = Identify(api);
            Require(PipelineIdentity == approvedIdentity && epoch > 0 && revision > 0 && sink != null,
                "Verify the exact live pipeline and registration");
            Require(active == null && left != null && right != null && left != right, "Duplicate owner or invalid cameras");
            this.epoch = epoch;
            this.revision = revision;
            this.left = left;
            this.right = right;
            this.sink = sink;
            this.observer = observer;
            asset = GraphicsSettings.currentRenderPipeline;
            pipeline = RenderPipelineManager.currentPipeline;
            threadingMode = SystemInfo.renderingThreadingMode;
            graphicsMultiThreaded = SystemInfo.graphicsMultiThreaded;
            active = this;
            try
            {
                beginAttached = true;
                RenderPipelineManager.beginCameraRendering += Begin;
                endAttached = true;
                RenderPipelineManager.endCameraRendering += End;
            }
            catch { Dispose(); throw; }
        }

        void Owner() { Require(Thread.CurrentThread == thread, "Unity owner thread required"); }

        bool Live()
        {
            api.Check();
            return !disposed && !failed && active == this && asset != null &&
                GraphicsSettings.currentRenderPipeline == asset &&
                ReferenceEquals(RenderPipelineManager.currentPipeline, pipeline) &&
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 &&
                threadingMode == SystemInfo.renderingThreadingMode &&
                graphicsMultiThreaded == SystemInfo.graphicsMultiThreaded && left != null && right != null;
        }

        static bool Target(SrpPair p, RenderTexture target, IntPtr id)
        {
            return target != null && target.IsCreated() && target.antiAliasing == 1 &&
                target.dimension == TextureDimension.Tex2D && target.volumeDepth == 1 &&
                target.mipmapCount == 1 && !target.useDynamicScale &&
                target.graphicsFormat == GraphicsFormat.R8G8B8A8_UNorm &&
                target.width == p.Width && target.height == p.Height && p.Registration.Matches(target, id);
        }

        bool Intact(SrpPair p)
        {
            return Live() && p.Registration.Current && Target(p, p.LeftTarget, p.Left)
                && Target(p, p.RightTarget, p.Right);
        }

        internal bool Valid(SrpPair p)
        {
            Owner();
            if (!submitted || p != pair || disposed || failed || retirementAttempted) return false;
            try { if (Intact(p)) return true; }
            catch (Exception) { }
            failed = true;
            return false;
        }

        internal void Arm(long predictedTime, ISrpRegistration registration,
            RenderTexture a, RenderTexture b, IntPtr leftId, IntPtr rightId, Action beforeAttach = null)
        {
            Owner();
            Require(!busy && !registrationCallback && Live() && pair == null && predictedTime > lastTime && Time.frameCount > lastFrame,
                "Stale frame, lost owner or pending retirement");
            Require(!left.enabled && !right.enabled && ReferenceEquals(left.targetTexture, null) &&
                ReferenceEquals(right.targetTexture, null), "Require idle authored cameras");
            Require(registration != null && a != null && b != null && a != b && leftId != rightId &&
                leftId != IntPtr.Zero && rightId != IntPtr.Zero, "Require two registered targets");
            var next = new SrpPair(this, epoch, api.Generation, revision, predictedTime, Time.frameCount,
                registration, a, b, leftId, rightId);
            Require(next.Width > 0 && next.Height > 0 && Intact(next),
                "Require live registered equal-size, fixed-size 2D linear RGBA8 targets with one sample, slice and mip");
            // The native owner can commit the validated reserve before
            // either Unity camera sees a target. After it commits, any
            // ambiguous failure must follow the normal retirement path.
            if (beforeAttach != null)
            {
                registrationCallback = true;
                try { beforeAttach(); }
                finally { registrationCallback = false; }
            }
            pair = next;
            retirementAttempted = false;
            step = 0;
            lastFrame = next.Frame;
            lastTime = predictedTime;
            armed = true;
            try
            {
                left.targetTexture = a;
                right.targetTexture = b;
                left.enabled = true;
                right.enabled = true;
            }
            catch { failed = true; Dispose(); throw; }
        }

        void Begin(ScriptableRenderContext context, Camera camera) { Observe(camera, false); }
        void End(ScriptableRenderContext context, Camera camera) { Observe(camera, true); }

        bool FrameIntact()
        {
            return Time.frameCount == pair.Frame && Intact(pair) && left.enabled && right.enabled &&
                left.targetTexture == pair.LeftTarget && right.targetTexture == pair.RightTarget;
        }

        void Observe(Camera camera, bool end)
        {
            if (Thread.CurrentThread != thread) { failed = true; return; }
            if (!armed || failed || disposed) return;
            try
            {
                if (camera != left && camera != right) return;
                if (busy || step >= 4 || (step % 2 == 1) != end || camera != (step < 2 ? left : right) || !FrameIntact())
                    failed = true;
                else
                {
                    int eye = step++ / 2;
                    if (end && observer != null)
                    {
                        busy = true;
                        try { observer.EndEye(camera, pair.Frame, eye, pair.Generation); }
                        finally { busy = false; }
                    }
                }
            }
            catch (Exception) { failed = true; }
        }

        static void Restore(Camera camera, RenderTexture expected)
        {
            if (camera == null) return;
            try { camera.enabled = false; }
            finally { if (ReferenceEquals(camera.targetTexture, expected)) camera.targetTexture = null; }
        }

        void RestoreBoth()
        {
            if (!armed) return;
            try { Restore(left, pair.LeftTarget); }
            finally { Restore(right, pair.RightTarget); }
            armed = false;
        }

        // Owner calls exactly once after the last camera event for this frame.
        internal void Finish()
        {
            Owner();
            Require(armed && !busy && !disposed, "No pending stereo frame");
            try
            {
                Require(step == 4 && FrameIntact(), "Incomplete or invalid stereo sequence");
                RestoreBoth();
                Require(Intact(pair) && !left.enabled && !right.enabled &&
                    left.targetTexture == null && right.targetTexture == null, "Camera restoration failed");
                submitted = true;
                busy = true;
                try { sink.Submit(pair); }
                finally { busy = false; }
            }
            catch { failed = true; Dispose(); throw; }
        }

        internal void Retire(SrpPair p)
        {
            Owner();
            Require((submitted || aborted) && pair == p && !registrationCallback &&
                !retirementAttempted && !registrationFault, "No eligible outstanding retirement");
            retirementAttempted = true;
            NotifyRegistration(p.Registration.Retired);
            pair = null;
            submitted = false;
            aborted = false;
            ClearOwnerIfDrained();
        }

        void NotifyRegistration(Action notification)
        {
            registrationCallback = true;
            try { notification(); }
            catch
            {
                registrationFault = true;
                failed = true;
                throw;
            }
            finally { registrationCallback = false; }
        }

        void ClearOwnerIfDrained()
        {
            if (disposed && pair == null && !beginAttached && !endAttached && active == this) active = null;
        }

        public void Dispose()
        {
            Owner();
            Require(!registrationCallback, "Registration callback in progress");
            disposed = true;
            try { RestoreBoth(); }
            finally
            {
                try
                {
                    if (beginAttached) RenderPipelineManager.beginCameraRendering -= Begin;
                    beginAttached = false;
                }
                finally
                {
                    if (endAttached) RenderPipelineManager.endCameraRendering -= End;
                    endAttached = false;
                }
            }
            if (pair != null && !submitted && !aborted)
            {
                aborted = true;
                var pending = pair;
                NotifyRegistration(() => pending.Registration.Aborted(pending));
            }
            ClearOwnerIfDrained();
        }
    }
}
