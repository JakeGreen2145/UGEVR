using System;
using System.Runtime.InteropServices;
using UnityEngine.Rendering;

namespace Ugevr
{
    internal static partial class UnityD3D12Scheduler
    {
        internal enum XRStep { Start, Predict, Finish, Fence, Stop, StartSteam, ProduceSteam, SubmitSteam, ExitSteam, PollSteamExit, StartSteamSrp, PrepareSteamSrp, AdoptSteamSrp, PredictSteamSrpAhead, Skip }
        internal enum XRPhase { Idle, Waiting, Ready, Predicted, Copying, Closing, Closed, Producing, Exiting, RenderingSrp }
        internal enum XROutcome
        {
            Inactive, Stale, WaitFailed, BeginFailed, Skipped, ViewsUnavailable,
            AcquireFailed, ImageWaitFailed, Timeout, WriteFailed, ReleaseFailed,
            EndFailed, LossPending, Submitted, Predicted
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XRFrame
        {
            internal ulong Generation, Number;
            internal long DisplayTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XRView
        {
            internal float Qx, Qy, Qz, Qw, X, Y, Z, Left, Right, Up, Down;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XRSpaceWarpFrame
        {
            internal XRFrame Frame;
            internal IntPtr DepthLeft, DepthRight, MotionLeft, MotionRight;
            internal float NearMeters, FarMeters;
            internal uint Reversed, LeftDraws, RightDraws, Encoding, VerifiedHistory;
            internal float Qx, Qy, Qz, Qw, X, Y, Z;
            internal uint FrameSkip;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct XRStatus
        {
            internal XRFrame Frame;
            internal XRView Left, Right;
            internal uint Width, Height;
            internal XRPhase Phase;
            internal XROutcome Outcome;
            internal Result Transfer;
            internal int Release, End, DestroyColor, DestroySpace, DestroySession, DestroyInstance, Failure;
        }

        [DllImport(Library, ExactSpelling = true)]
        internal static extern XRStatus UgevrD3D12XRStatus();
        [DllImport(Library, ExactSpelling = true)]
        static extern Request UgevrD3D12XR(ulong generation, XRStep step, ref XRFrame frame,
            ref Stereo eyes, IntPtr host);

        [DllImport(Library, ExactSpelling = true)]
        static extern Request UgevrD3D12StartXRWithGaze(ulong generation, XRStep step, IntPtr host);

        [DllImport(Library, ExactSpelling = true)]
        static extern Request UgevrD3D12XRFinishWarp(ulong generation, ref XRFrame frame,
            ref Stereo eyes, ref XRSpaceWarpFrame snapshots);

        // One session lease covers dispatch, callback context and both eye textures
        // through final drain. Do not overwrite eyes until Ready after a fence event.
        internal static bool StartXR(ulong generation, IntPtr host, IDisposable value, bool steamFixture = false, bool steamSrp = false,
            bool eyeTracked = false)
        {
            RequireIssuer();
            var resources = Resources.Claim(value);
            if (resources == null) return false;
            try { Enter(); }
            catch
            {
                resources.Dispose();
                throw;
            }
            try
            {
                if (stopping || lease != null || generation == 0 || host == IntPtr.Zero) return false;
                Bind();
                using (var commands = new CommandBuffer())
                {
                    var frame = new XRFrame();
                    var eyes = new Stereo();
                    var start = steamSrp ? XRStep.StartSteamSrp : steamFixture ? XRStep.StartSteam : XRStep.Start;
                    Request request;
                    try
                    {
                        request = eyeTracked ? UgevrD3D12StartXRWithGaze(generation, start, host)
                            : UgevrD3D12XR(generation, start, ref frame, ref eyes, host);
                    }
                    catch (EntryPointNotFoundException)
                    {
                        request = UgevrD3D12XR(generation, start, ref frame, ref eyes, host);
                    }
                    if (request.Callback == IntPtr.Zero) return false;
                    lease = resources;
                    resources = null;
                    ownerGeneration = generation;
                    xrActive = true;
                    return Schedule(commands, request);
                }
            }
            finally
            {
                try { if (resources != null) resources.Dispose(); }
                finally { busy = false; }
            }
        }

        internal static bool AdvanceXR(XRStep step, XRFrame frame = default(XRFrame),
            Texture left = default(Texture), Texture right = default(Texture), XRSpaceWarpFrame? warp = null)
        {
            Enter();
            try
            {
                if (!xrActive || step == XRStep.Start || step == XRStep.StartSteam || step == XRStep.StartSteamSrp ||
                    (stopping && step != XRStep.Stop)) return false;
                if ((step == XRStep.Finish || step == XRStep.AdoptSteamSrp) &&
                    (!left.Present || !right.Present || left.Pointer == right.Pointer)) return false;
                Bind();
                using (var commands = new CommandBuffer())
                {
                    var eyes = new Stereo { Left = left, Right = right };
                    if (warp.HasValue && step != XRStep.Finish) return false;
                    var snapshots = warp.GetValueOrDefault();
                    var request = warp.HasValue
                        ? UgevrD3D12XRFinishWarp(ownerGeneration, ref frame, ref eyes, ref snapshots)
                        : UgevrD3D12XR(ownerGeneration, step, ref frame, ref eyes, IntPtr.Zero);
                    return request.Callback != IntPtr.Zero && Schedule(commands, request);
                }
            }
            finally { busy = false; }
        }
    }
}
