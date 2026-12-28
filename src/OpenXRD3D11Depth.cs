#if UGEVR_OPENXR_DEPTH
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Host = Ugevr.OpenXRD3D11Host;
using Frame = Ugevr.OpenXRD3D11Handoff.Frame;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    // Always verify the unadjusted source. Only the submitted depth range
    // receives the optional metric multiplier, never the camera or its pixels.
    internal sealed class DepthCorrespondence
    {
        readonly DepthSettings settings;
        internal float SubmittedNear { get { return settings.SubmittedNear; } }
        internal float SubmittedFar { get { return settings.SubmittedFar; } }
        internal bool Adjusted { get { return settings.Near != settings.SubmittedNear || settings.Far != settings.SubmittedFar; } }
        double boundUnits;
        ulong generation;
        IntPtr left, right, leftDepth, rightDepth;

        DepthCorrespondence(DepthSettings settings) { this.settings = settings; }

        internal static DepthCorrespondence Parse(string[] args) { return Create(new DepthSettings(args)); }
        internal static DepthCorrespondence Create(DepthSettings settings)
        {
            return settings.Near > 0 ? new DepthCorrespondence(settings) : null;
        }

        internal void Bind(Frame frame, float nearMeters, float farMeters, bool reverse,
            IntPtr l, IntPtr r, IntPtr dl, IntPtr dr, double unitsPerMeter)
        {
            if (settings.Near != nearMeters || settings.Far != farMeters || settings.Reversed != reverse)
                throw new InvalidOperationException(String.Format(CultureInfo.InvariantCulture,
                    "OpenXR depth mismatch. Expected {0:R}/{1:R} m reversed={2}, observed {3:R}/{4:R} m reversed={5}.",
                    settings.Near, settings.Far, settings.Reversed, nearMeters, farMeters, reverse));
            if (frame.Generation == 0 || (generation != 0 && (frame.Generation != generation ||
                left != l || right != r || leftDepth != dl || rightDepth != dr)))
                throw new InvalidOperationException("OpenXR depth resource or prediction generation changed. Drain required.");
            if (generation != 0)
            {
                if (boundUnits != unitsPerMeter)
                    throw new InvalidOperationException("OpenXR depth tracking scale changed. Drain required.");
                return;
            }
            generation = frame.Generation;
            boundUnits = unitsPerMeter;
            left = l;
            right = r;
            leftDepth = dl;
            rightDepth = dr;
            Debug.Log(String.Format(CultureInfo.InvariantCulture,
                "UGEVR OpenXR D24 bound generation={0} near={1:R}m far={2:R}m reversed={3}. Submitted range {4:R}/{5:R}m.",
                generation, settings.Near, settings.Far, settings.Reversed, SubmittedNear, SubmittedFar));
        }
    }

    internal sealed partial class OpenXRD3D11Host
    {
        internal readonly DepthCorrespondence DepthCheck;
        readonly bool depthRequested;
        bool depthReported;
        bool formatReported, refusalReported;
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr UgevrXr11CreateWithDepth(string path, IntPtr texture, int linearScene);
        [DllImport(Library)] static extern int UgevrXr11DepthState(IntPtr token, out int destroyed);
        [DllImport(Library)] static extern IntPtr UgevrXr11DepthWrite(IntPtr token, out int left, out int right);
        [DllImport(Library)] static extern int UgevrXr11QueueWithDepth(IntPtr token, ref Frame id,
            IntPtr left, IntPtr right, IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters, int reversed);

        [DllImport(Library)] static extern int UgevrXr11QueueWithSrpDepth(IntPtr token, ref Frame id,
            IntPtr left, IntPtr right, IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters, int reversed);

        internal enum WarpFrameOutcome
        {
            Unavailable = -1,
            None = 0,
            Seeded = 1,
            Submitted = 2,
            Rejected = 3
        }

        readonly IntPtr warpCallback;
        int reportedWarp = -1;
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr UgevrXr11CreateWithSpaceWarp(string path, IntPtr texture, int linear, int gamma, int depth);
        [DllImport(Library)] static extern IntPtr UgevrXr11SpaceWarpEvent();
        [DllImport(Library)] static extern int UgevrXr11SpaceWarpState(IntPtr token);
        [DllImport(Library)] static extern int UgevrXr11SpaceWarpFrameState(IntPtr token, out ulong generation, out ulong frameNumber);
        [DllImport(Library)] static extern int UgevrXr11QueueWithSpaceWarp(IntPtr token, ref Frame id,
            IntPtr left, IntPtr right, IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters,
            int reversed, ref WarpSample sample);
        [DllImport(Library)] static extern int UgevrXr11QueueWithSrpSpaceWarp(IntPtr token, ref Frame id,
            IntPtr left, IntPtr right, IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters,
            int reversed, ref WarpSample sample);

        partial void MockWarpEnabled(ref bool handled, ref bool enabled);
        partial void MockWarpFrameOutcome(ref bool handled, ref bool available,
            ref WarpFrameOutcome outcome, ref ulong generation, ref ulong frameNumber);
        partial void MockSubmitDepth(ref bool handled, ref bool submitted, Issue issue, Frame id,
            IntPtr left, IntPtr right, WarpSample sample);

        internal bool WarpEnabled()
        {
            bool mockHandled = false, mockEnabled = false;
            MockWarpEnabled(ref mockHandled, ref mockEnabled);
            if (mockHandled) return mockEnabled;
            if (warpCallback == IntPtr.Zero) return false;
            int state = UgevrXr11SpaceWarpState(token);
            if (state != reportedWarp)
            {
                Debug.Log("OPENXR_SPACE_WARP " + (state == 0 ? "unavailable" :
                    state == 1 ? "ready, awaiting verified stereo motion" : "first stereo submission accepted"));
                reportedWarp = state;
            }
            return state > 0;
        }

        internal bool TryReadWarpFrameOutcome(out WarpFrameOutcome outcome, out ulong generation, out ulong frameNumber)
        {
            outcome = WarpFrameOutcome.Unavailable;
            generation = 0;
            frameNumber = 0;
            bool mockHandled = false, mockAvailable = false;
            MockWarpFrameOutcome(ref mockHandled, ref mockAvailable, ref outcome, ref generation, ref frameNumber);
            if (mockHandled) return mockAvailable;
            if (warpCallback == IntPtr.Zero) return false;
            int raw = UgevrXr11SpaceWarpFrameState(token, out generation, out frameNumber);
            if (raw < 0) return false;
            outcome = (WarpFrameOutcome)raw;
            return true;
        }

        internal IntPtr WarpCallback { get { return warpCallback; } }
        internal IntPtr WarpToken { get { return token; } }
        internal int WarpState { get { return reportedWarp; } }

        void ReportDepthWrite(Status status)
        {
            if (!depthRequested || !depthReported || refusalReported ||
                (formatReported && status.LastOutcome != Outcome.WriteFailed)) return;
            int left, right;
            IntPtr reason = UgevrXr11DepthWrite(token, out left, out right);
            if (reason == IntPtr.Zero || left == 0) return;
            formatReported = true;
            refusalReported = status.LastOutcome == Outcome.WriteFailed;
            Debug.Log("UGEVR OpenXR depth source DXGI left=" + left + " right=" + right +
                " writeRefusal=" + Marshal.PtrToStringAnsi(reason));
        }

        internal void RefuseCleanup(Status status)
        {
            int destroyed;
            UgevrXr11DepthState(token, out destroyed);
            throw new InvalidOperationException("OpenXR depth destruction unconfirmed or incomplete cleanup. Result=" +
                destroyed + " color=" + status.DestroyColor + " space=" + status.DestroySpace +
                " session=" + status.DestroySession + " instance=" + status.DestroyInstance);
        }

        internal bool DepthEnabled()
        {
            if (!depthRequested && DepthCheck != null)
                throw new InvalidOperationException("OpenXR depth check unavailable for this color format.");
            if (!depthRequested) return false;
            int destroyed;
            int active = UgevrXr11DepthState(token, out destroyed);
            if (active < 0 || destroyed != Int32.MinValue)
                throw new InvalidOperationException("OpenXR depth generation unavailable.");
            if (active != 1 && DepthCheck != null)
                throw new InvalidOperationException("OpenXR depth check unavailable. The runtime must negotiate D24 depth.");
            if (!depthReported)
            {
                Debug.Log(active == 1 ? "UGEVR OpenXR matched D24 depth enabled." :
                    "UGEVR OpenXR depth unavailable. Continuing with color only.");
                depthReported = true;
            }
            return active == 1;
        }

        internal void VerifyDepthDrain()
        {
            if (!depthRequested) return;
            int destroyed;
            int active = UgevrXr11DepthState(token, out destroyed);
            if (active < 0 || (active == 1 && destroyed != 0))
                throw new InvalidOperationException("OpenXR depth destruction unconfirmed. Result=" + destroyed);
        }

        internal bool SubmitDepth(Issue issue, Frame id, IntPtr left, IntPtr right,
            IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters, bool reversed,
            bool verifySrp, bool warpActive, WarpSample sample)
        {
            bool mockHandled = false, mockSubmitted = false;
            MockSubmitDepth(ref mockHandled, ref mockSubmitted, issue, id, left, right, sample);
            if (mockHandled) return mockSubmitted;
            if (warpActive && verifySrp)
                return Schedule(issue, UgevrXr11QueueWithSrpSpaceWarp(token, ref id, left, right,
                    depthLeft, depthRight, nearMeters, farMeters, reversed ? 1 : 0, ref sample));
            if (warpActive)
                return Schedule(issue, UgevrXr11QueueWithSpaceWarp(token, ref id, left, right,
                    depthLeft, depthRight, nearMeters, farMeters, reversed ? 1 : 0, ref sample));
            if (verifySrp)
                return Schedule(issue, UgevrXr11QueueWithSrpDepth(token, ref id, left, right,
                    depthLeft, depthRight, nearMeters, farMeters, reversed ? 1 : 0));
            return Schedule(issue, UgevrXr11QueueWithDepth(token, ref id, left, right,
                depthLeft, depthRight, nearMeters, farMeters, reversed ? 1 : 0));
        }
    }

    internal sealed partial class OpenXRD3D11Scheduler
    {
        bool depthActive, depthBound, reversed, verifySrp;
        int depthBits;
        internal bool DepthActive { get { return depthActive; } }
        Frame depthFrame;
        StereoHandles colors, depths;
        float nearMeters, farMeters, nearUnits, farUnits;

        OpenXRSpaceWarp warp;
        WarpSample sample;
        int warpFrame;
        internal bool WarpActive { get; private set; }
        internal int WarpState { get { return host.WarpState; } }

        internal void SampleWarp(RigidPose anchor, TrackingOrigin origin, double scale, bool tilt, long selection)
        {
            if (warp == null) warp = new OpenXRSpaceWarp();
            warpFrame = Time.frameCount;
            sample = warp.Sample(anchor, origin, scale, tilt, selection, warpFrame,
                Time.timeScale > 0 && Application.isFocused);
        }

        internal void RecordWarp(CommandBuffer commands, int eye)
        {
            int tick = checked((int)depthFrame.Number);
            record(commands, host.WarpCallback, eye == 0 ? tick : -tick, host.WarpToken);
        }

        internal void InvalidateWarp() { sample = default(WarpSample); }
        internal void RestartWarpHistory() { if (sample.Continuity == 2) sample.Continuity = 1; }

        void BeginDepth(Prediction prediction)
        {
            WarpActive = host.WarpEnabled();
            sample = default(WarpSample);
            depthActive = host.DepthEnabled() || WarpActive;
            depthBound = false;
            depthFrame = prediction.Id;
        }

        // The private eye render targets own both attachments through acknowledged drain.
        // Sample their identities before either draw, after each draw and again at queue time.
        internal void BindDepth(Frame id, RenderTexture l, RenderTexture r, float near, float far, double unitsPerMeter, bool srp = false)
        {
            if (!depthActive) return;
            verifySrp = srp;
            depthBits = l.depth;
            if (depthBound || !id.Equals(depthFrame) || id.Generation == 0 || id.Number == 0 || id.DisplayTime <= 0 ||
                !(unitsPerMeter > 0 && unitsPerMeter <= Double.MaxValue) || (depthBits != 24 && depthBits != 32) || r.depth != depthBits ||
                l.width != r.width || l.height != r.height || l.antiAliasing != 1 || r.antiAliasing != 1)
                throw new InvalidOperationException("Expected one matched single-sample D24/D32 stereo pair for this OpenXR prediction.");
            nearMeters = (float)(near / unitsPerMeter);
            farMeters = (float)(far / unitsPerMeter);
            // With optional SRP warp the native host can still submit color
            // if conversion to metres overflowed. Explicit checks stay strict.
            if (!(nearMeters > 0 && farMeters > nearMeters && farMeters < Single.PositiveInfinity) &&
                !(srp && WarpActive && host.DepthCheck == null))
                throw new InvalidOperationException("Invalid OpenXR depth calibration.");
            reversed = SystemInfo.usesReversedZBuffer;
            colors = new StereoHandles(l, r);
            depths = new StereoHandles(l.GetNativeDepthBufferPtr(), r.GetNativeDepthBufferPtr());
            if (!colors.Valid || !depths.Valid || depths.Left == colors.Left || depths.Left == colors.Right ||
                depths.Right == colors.Left || depths.Right == colors.Right)
                throw new InvalidOperationException("Missing or aliased OpenXR depth attachments.");
            if (host.DepthCheck != null)
            {
                host.DepthCheck.Bind(id, nearMeters, farMeters, reversed, colors.Left, colors.Right, depths.Left, depths.Right,
                    unitsPerMeter);
                nearMeters = host.DepthCheck.SubmittedNear;
                farMeters = host.DepthCheck.SubmittedFar;
            }
            nearUnits = near;
            farUnits = far;
            depthBound = true;
        }

        // An explicit projection can remain identical while callbacks change
        // the camera's scalar clip planes. Compare the original Unity floats
        // directly, without rounding the composition metadata back to units.
        internal bool DepthClipsMatch(Camera camera)
        {
            return !depthActive || (depthBound && camera.nearClipPlane == nearUnits && camera.farClipPlane == farUnits);
        }

        // SRP may resolve only color. Invalidate the previous contents before
        // each camera pass. The render thread inspects both actual DSV resources
        // after the draw, before authorizing the projection chain.
        internal void PrepareSrpDepth(RenderTexture target)
        {
            if (!depthActive) return;
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                GL.Clear(true, false, Color.clear, 1f);
            }
            finally { RenderTexture.active = previous; }
        }

        internal void CheckDepth(RenderTexture l, RenderTexture r, StereoHandles currentColors)
        {
            if (!depthActive) return;
            if (!depthBound || l.depth != depthBits || r.depth != depthBits ||
                !depths.Matches(l.GetNativeDepthBufferPtr(), r.GetNativeDepthBufferPtr()) ||
                !colors.Matches(currentColors.Left, currentColors.Right) ||
                SystemInfo.usesReversedZBuffer != reversed)
                throw new InvalidOperationException("OpenXR eye attachments changed during render.");
        }

        bool SubmitDepth(Host.Issue issue, Frame id, IntPtr l, IntPtr r)
        {
            if (!depthBound || !id.Equals(depthFrame) || !colors.Matches(l, r)) return false;
            CheckDepth(left, right, new StereoHandles(left, right));
            if (WarpActive)
            {
                bool pausedOrUnfocused = !(Time.timeScale > 0) || !Application.isFocused;
                if (WarpEngaged && (warpFrame != Time.frameCount || pausedOrUnfocused))
                    InvalidateWarpFrame(pausedOrUnfocused ? "vr_paused" : "motion_vector_invalid");
                else if (!WarpEngaged || warpFrame != Time.frameCount || pausedOrUnfocused)
                    InvalidateWarp();
            }
            return host.SubmitDepth(issue, id, l, r, depths.Left, depths.Right, nearMeters, farMeters, reversed, verifySrp, WarpActive, sample);
        }
    }
}
#endif
