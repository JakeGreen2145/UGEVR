using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ugevr
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeFrameDiagnostics
    {
        public uint Size;
        public uint Version;
        public ulong Generation;
        public ulong Frame;
        public ulong TextureRevision;
        public ulong CompletedPoseGeneration;
        public ulong CompletedPoseFrame;
        public ulong CompletedSubmitGeneration;
        public ulong CompletedSubmitFrame;
        public ulong CompletedDrainGeneration;
        public ulong SubmittedPairs;
        public ulong RejectedEvents;
        public int Status;
        public int PoseWaitError;
        public int LeftSubmitError;
        public int RightSubmitError;
    }

    // One owner for native callback order. A submit-and-wait retains the
    // original submit deadline until the next pose has actually arrived.
    internal sealed class OpenVrFrameSchedule
    {
        enum Stage { Idle, ReadyHandoff, Pose, HandoffPose, Submit, SubmitAndWait, Mirror, Drain }
        Stage stage;
        float started;
        bool spent;
        bool firstSubmit = true;
        public ulong Generation { get; private set; } = 1;
        public ulong Frame { get; private set; }
        public long Camera { get; private set; }
        public int PoseFrame { get; private set; }
        public long HandoffAt { get; private set; }
        public bool Idle => stage == Stage.Idle || stage == Stage.ReadyHandoff;
        public bool Draining => stage == Stage.Drain;
        public bool Handoff => stage == Stage.HandoffPose;
        public bool AwaitingPose => stage == Stage.Pose || Handoff;
        public bool CanAdvanceEarly => stage == Stage.Submit || stage == Stage.SubmitAndWait;
        public bool AwaitingSubmit => CanAdvanceEarly || stage == Stage.Mirror;
        // Initial pipeline creation can keep the render thread busy for several
        // seconds before its first submit event. Keep pose, handoff and drain
        // deadlines short and never rearm this allowance on a target resize.
        public bool Expired(float now) => !Idle && now - started > (firstSubmit && AwaitingSubmit ? 30 : 5);

        public void Restart()
        {
            if (!Idle) throw new InvalidOperationException("Cannot restart with a pending callback.");
            ++Generation;
            Frame = 0;
            Camera = 0;
            stage = Stage.Idle;
        }

        public bool BeginDrain(float now)
        {
            if (Draining) return false;
            if (AwaitingSubmit) firstSubmit = false;
            ++Generation;
            ++Frame;
            stage = Stage.Drain;
            started = now;
            return true;
        }

        public bool CompleteDrain(ulong acknowledged)
        {
            if (!Draining || acknowledged != Generation) return false;
            stage = Stage.Idle;
            return true;
        }

        public void DropPose()
        {
            // A camera callback may already have disabled the session.
            if (AwaitingPose) stage = Stage.Idle;
        }

        public bool BeginPose(int unityFrame, float now)
        {
            if (!Idle) throw new InvalidOperationException("OpenVR callback still pending.");
            bool handoff = stage == Stage.ReadyHandoff;
            ++Frame;
            spent = false;
            stage = handoff ? Stage.HandoffPose : Stage.Pose;
            if (handoff) return true;
            PoseFrame = unityFrame;
            started = now;
            return false;
        }

        public bool TrySpendWait(int budgetMs, int unityFrame)
        {
            if (!AwaitingPose || spent || budgetMs <= 0 || (!Handoff && PoseFrame != unityFrame)) return false;
            spent = true;
            return true;
        }

        public bool Submit(long camera, bool steady, bool capture, int unityFrame, float now, long timestamp)
        {
            if (!AwaitingPose) throw new InvalidOperationException("No OpenVR pose for submission.");
            Camera = camera;
            started = now;
            if (!steady || capture)
            {
                stage = Stage.Submit;
                return false;
            }
            stage = Stage.SubmitAndWait;
            PoseFrame = unityFrame;
            HandoffAt = timestamp;
            return true;
        }

        public void QueueMirror()
        {
            if (stage != Stage.Submit) throw new InvalidOperationException("Mirror requires a retained submission.");
            stage = Stage.Mirror;
        }

        public void CompleteSubmit()
        {
            if (!AwaitingSubmit) throw new InvalidOperationException("No pending OpenVR submission.");
            firstSubmit = false;
            stage = stage == Stage.SubmitAndWait ? Stage.ReadyHandoff : Stage.Idle;
        }

        public void AbortSubmit()
        {
            if (!AwaitingSubmit) throw new InvalidOperationException("No pending OpenVR submission.");
            firstSubmit = false;
            stage = Stage.Idle;
        }

        static readonly uint NativeFrameDiagnosticsSize = (uint)Marshal.SizeOf(typeof(NativeFrameDiagnostics));

        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int GetNativeFrameDiagnostics(out NativeFrameDiagnostics output, uint size);
        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int WaitForPoseCompletion(ulong generation, ulong frame, int timeoutMs);
        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int ClaimNextPose(ulong generation, ulong frame, int timeoutMs);
        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] internal static extern ulong GetCompletedDrainGeneration();
        [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern void SetFrameState(ulong generation, ulong frame);

        internal void PublishIdentity() => SetFrameState(Generation, Frame);
        internal int WaitAttempts { get; private set; }
        internal int WaitHits { get; private set; }
        internal double WaitTotalMs { get; private set; }

        internal bool ReadSubmit(StereoSubmission submission, out NativeFrameDiagnostics diag)
        {
            if (GetNativeFrameDiagnostics(out diag, NativeFrameDiagnosticsSize) == 0 ||
                !submission.Matches(diag.CompletedSubmitGeneration, diag.CompletedSubmitFrame)) return false;
            if (diag.Generation != Generation || diag.Frame != Frame)
                throw new InvalidOperationException("Stale OpenVR submission.");
            return true;
        }

        bool PoseCompleted(int timeoutMs)
        {
            if (!Handoff) return WaitForPoseCompletion(Generation, Frame, timeoutMs) != 0;
            int result = ClaimNextPose(Generation, Frame, timeoutMs);
            if (result < 0) throw new InvalidOperationException("Stale OpenVR pose handoff.");
            return result != 0;
        }

        internal bool PollPose(int poseCompletionWaitMs, int unityFrame, Action flush, out NativeFrameDiagnostics poseDiag)
        {
            bool poseAcknowledged = PoseCompleted(0);
            if (!poseAcknowledged && TrySpendWait(poseCompletionWaitMs, unityFrame))
            {
                var waitStart = Stopwatch.GetTimestamp();
                if (!Handoff) flush();
                poseAcknowledged = PoseCompleted(poseCompletionWaitMs);
                WaitTotalMs += (Stopwatch.GetTimestamp() - waitStart) * 1000.0 / Stopwatch.Frequency;
                ++WaitAttempts;
                if (poseAcknowledged) ++WaitHits;
            }
            poseDiag = default;
            if (poseAcknowledged)
            {
                if (GetNativeFrameDiagnostics(out poseDiag, NativeFrameDiagnosticsSize) == 0 ||
                   poseDiag.Generation != Generation || poseDiag.Frame != Frame ||
                   poseDiag.CompletedPoseGeneration != Generation || poseDiag.CompletedPoseFrame != Frame)
                    throw new InvalidOperationException("Stale OpenVR pose completion.");
            }
            return poseAcknowledged;
        }
    }
}
