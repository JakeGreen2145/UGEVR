using System;
using System.Runtime.InteropServices;
using Handoff = Ugevr.OpenXRD3D11Handoff;

namespace Ugevr
{
    // Bind Issue to CommandBuffer.IssuePluginEventAndData. Use a single producer.
    internal sealed partial class OpenXRD3D11Host
    {
        internal delegate void Issue(IntPtr callback, int eventId, IntPtr data);
        internal enum Phase { Created, Waiting, Running, Failed, Stopping, Drained
#if UGEVR_OPENXR_DEPTH
            , CleanupFailed
#endif
        }
        internal enum Restart { None, Session, Device, Instance, Exit }
        internal enum Outcome { Inactive, Stale, WaitFailed, BeginFailed, Skipped, ViewsUnavailable,
            AcquireFailed, ImageWaitFailed, Timeout, WriteFailed, ReleaseFailed,
            EndFailed, LossPending, Submitted, Predicted }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Status
        {
            internal ulong Generation, Finished, Abandoned;
            internal Phase State;
            internal int Tick, SessionState;
            internal Restart RequiredRestart;
            internal int Stage;
            internal Outcome LastOutcome;
            internal uint LoaderError;
            internal int Failure, DestroyColor, DestroySpace, DestroySession, DestroyInstance;
            internal IntPtr FailedCall;

            public override string ToString()
            {
                return "phase=" + State + " tick=" + Tick + " failedCall=" +
                    (FailedCall == IntPtr.Zero ? "none" : Marshal.PtrToStringAnsi(FailedCall)) +
                    " loaderError=" + LoaderError + " failure=" + Failure + " restart=" + RequiredRestart +
                    " reason=" + Stage + " outcome=" + LastOutcome + " finished=" + Finished;
            }
        }

        const string Library = "UGEVR.OpenXR.dll";
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr UgevrXr11Create(string path, IntPtr texture, int format);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr UgevrXr11CreateLinearScene(string path, IntPtr texture);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr UgevrXr11CreateGammaScene(string path, IntPtr texture, int depth);
        [DllImport(Library)] static extern IntPtr UgevrXr11Event();
        [DllImport(Library)] static extern int UgevrXr11Tick(IntPtr token);
        [DllImport(Library)] static extern int UgevrXr11Take(IntPtr token, out Handoff.Prediction prediction);
        [DllImport(Library)] static extern int UgevrXr11Queue(IntPtr token, ref Handoff.Frame id, IntPtr left, IntPtr right);
        [DllImport(Library)] static extern int UgevrXr11QueueLinearRGBA8(IntPtr token, ref Handoff.Frame id, IntPtr left, IntPtr right);
        [DllImport(Library)] static extern int UgevrXr11QueueSubRect(IntPtr token, ref Handoff.Frame id, IntPtr left, IntPtr right, int linearRGBA8, int subWidth, int subHeight);
        [DllImport(Library)] static extern int UgevrXr11Stop(IntPtr token);
        [DllImport(Library)] static extern void UgevrXr11WaitTick(IntPtr token, int tick);
        internal void WaitTick(int tick) { UgevrXr11WaitTick(token, tick); }
        [DllImport(Library)] static extern int UgevrXr11Read(IntPtr token, out Status status);
        [DllImport(Library)] static extern int UgevrXr11Release(IntPtr token);

        readonly IntPtr token;
        readonly IntPtr callback;

        internal OpenXRD3D11Host(string trustedLoader, IntPtr deviceTexture, int dxgiFormat, bool linearScene = false, bool gammaScene = false
#if UGEVR_OPENXR_DEPTH
            , DepthSettings? settings = null
#endif
            , bool spaceWarp = false)
        {
            if (String.IsNullOrEmpty(trustedLoader) || trustedLoader.IndexOf('\0') >= 0)
                throw new ArgumentException("Expected a trusted loader path");
            if (gammaScene && (linearScene || dxgiFormat != 28)) throw new ArgumentException("Invalid Gamma source");
            callback = UgevrXr11Event();
            int depth = 0;
#if UGEVR_OPENXR_DEPTH
            // Standalone callers can construct a host without the injector.
            var request = settings ?? new DepthSettings(Environment.GetCommandLineArgs());
            DepthCheck = DepthCorrespondence.Create(request);
            depthRequested = dxgiFormat == 28 && request.Requested;
            if (depthRequested) depth = 1;
            if (spaceWarp && DepthCheck != null && DepthCheck.Adjusted)
            {
                UnityEngine.Debug.Log("OPENXR_SPACE_WARP disabled for adjusted depth range");
                spaceWarp = false;
            }
            if (spaceWarp && dxgiFormat == 28)
            {
                warpCallback = UgevrXr11SpaceWarpEvent();
                token = UgevrXr11CreateWithSpaceWarp(trustedLoader, deviceTexture,
                    linearScene ? 1 : 0, gammaScene ? 1 : 0, depth);
            }
            else
#endif
            if (gammaScene)
                token = UgevrXr11CreateGammaScene(trustedLoader, deviceTexture, depth);
#if UGEVR_OPENXR_DEPTH
            else if (depthRequested)
                token = UgevrXr11CreateWithDepth(trustedLoader, deviceTexture, linearScene ? 1 : 0);
#endif
            else token = linearScene && dxgiFormat == 28 ? UgevrXr11CreateLinearScene(trustedLoader, deviceTexture)
                                                   : UgevrXr11Create(trustedLoader, deviceTexture, dxgiFormat);
            if (token == IntPtr.Zero) throw new InvalidOperationException("D3D11 host creation refused");
        }

        bool Schedule(Issue issue, int ticket)
        {
            if (ticket == 0) return false;
            issue(callback, ticket, token);
            return true;
        }

        internal bool Tick(Issue issue) { return Schedule(issue, UgevrXr11Tick(token)); }
        internal bool Take(out Handoff.Prediction prediction) { return UgevrXr11Take(token, out prediction) != 0; }
        internal bool Submit(Issue issue, Handoff.Frame id, IntPtr left, IntPtr right, bool linearRGBA8 = false,
            int subWidth = 0, int subHeight = 0)
        {
            if (left == IntPtr.Zero || right == IntPtr.Zero) return false;
            if (subWidth > 0 && subHeight > 0)
                return Schedule(issue, UgevrXr11QueueSubRect(token, ref id, left, right,
                    linearRGBA8 ? 1 : 0, subWidth, subHeight));
            return Schedule(issue, linearRGBA8 ? UgevrXr11QueueLinearRGBA8(token, ref id, left, right)
                                               : UgevrXr11Queue(token, ref id, left, right));
        }
        internal bool Skip(Issue issue, Handoff.Frame id)
        {
            return Schedule(issue, UgevrXr11Queue(token, ref id, IntPtr.Zero, IntPtr.Zero));
        }
        internal bool Read(out Status status)
        {
#if UGEVR_OPENXR_DEPTH
            if (UgevrXr11Read(token, out status) == 0) return false;
            ReportDepthWrite(status);
            return true;
#else
            return UgevrXr11Read(token, out status) != 0;
#endif
        }
        internal bool Stop(Issue issue)
        {
            if (UgevrXr11Stop(token) == 0) return false;
            issue(callback, 0, token);
            return true;
        }
        internal bool Release() { return UgevrXr11Release(token) != 0; }
    }
}
