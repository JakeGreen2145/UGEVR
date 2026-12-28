#if UGEVR_OPENXR_DEPTH
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;
using Frame = Ugevr.OpenXRD3D11Handoff.Frame;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    // Always verify the unadjusted source. Only the submitted depth range
    // receives the optional metric multiplier, never the camera or its pixels.
    internal sealed class DepthCorrespondence
    {
        readonly float near, far;
        readonly bool reversed;
        internal readonly float SubmittedNear, SubmittedFar;
        double boundUnits;
        ulong generation;
        IntPtr left, right, leftDepth, rightDepth;

        DepthCorrespondence(float near, float far, bool reversed, float scale)
        {
            this.near = near;
            this.far = far;
            this.reversed = reversed;
            SubmittedNear = near * scale;
            SubmittedFar = far * scale;
            if (!(SubmittedNear > 0 && SubmittedNear < SubmittedFar && SubmittedFar < Single.PositiveInfinity))
                throw new ArgumentException("Invalid scaled OpenXR depth range.");
        }

        internal static DepthCorrespondence Parse(string[] args)
        {
            const string option = "-ugevrDepthCheck";
            const string adjustment = "-ugevrDepthScale";
            int requested = 0;
            float n = 0, f = 0, scale = 1;
            bool specified = false, adjusted = false, reverse = false;
            foreach (string arg in args)
            {
                if (String.Equals(arg, "-ugevrDepth", StringComparison.OrdinalIgnoreCase)) ++requested;
                if (arg.StartsWith(adjustment, StringComparison.OrdinalIgnoreCase))
                {
                    if (adjusted || !arg.StartsWith(adjustment + "=", StringComparison.OrdinalIgnoreCase) ||
                        !Single.TryParse(arg.Substring(adjustment.Length + 1), NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out scale) || !(scale >= .5f && scale <= 2))
                        throw new ArgumentException("Expected one -ugevrDepthScale=0.5 through 2.");
                    adjusted = true;
                    continue;
                }
                if (!arg.StartsWith(option, StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = arg.Substring(option.Length).Split(',');
                if (specified || parts.Length != 3 || !parts[0].StartsWith("=", StringComparison.Ordinal) ||
                    !Single.TryParse(parts[0].Substring(1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n) ||
                    !Single.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out f) ||
                    !(n > 0 && n < f && f < Single.PositiveInfinity) ||
                    (parts[2] != "forward" && parts[2] != "reversed"))
                    throw new ArgumentException("Expected one -ugevrDepthCheck=nearMeters,farMeters,forward|reversed.");
                specified = true;
                reverse = parts[2] == "reversed";
            }
            if (requested > 1) throw new ArgumentException("Use -ugevrDepth once.");
            if (adjusted && !specified)
                throw new ArgumentException("Depth scale requires -ugevrDepthCheck for the source camera.");
            if (!specified) return null;
            if (requested != 1)
                throw new ArgumentException("The metric depth check requires exactly one -ugevrDepth.");
            return new DepthCorrespondence(n, f, reverse, scale);
        }

        internal void Bind(Frame frame, float nearMeters, float farMeters, bool reverse,
            IntPtr l, IntPtr r, IntPtr dl, IntPtr dr, double unitsPerMeter)
        {
            if (near != nearMeters || far != farMeters || reversed != reverse)
                throw new InvalidOperationException(String.Format(CultureInfo.InvariantCulture,
                    "OpenXR depth mismatch. Expected {0:R}/{1:R} m reversed={2}, observed {3:R}/{4:R} m reversed={5}.",
                    near, far, reversed, nearMeters, farMeters, reverse));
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
                generation, near, far, reversed, SubmittedNear, SubmittedFar));
        }
    }

    internal sealed partial class OpenXRD3D11Host
    {
        internal readonly DepthCorrespondence DepthCheck = DepthCorrespondence.Parse(Environment.GetCommandLineArgs());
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
            IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters, bool reversed, bool verifySrp)
        {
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
        Frame depthFrame;
        IntPtr depthLeft, depthRight, colorLeft, colorRight;
        float nearMeters, farMeters, nearUnits, farUnits;

        void BeginDepth(Prediction prediction)
        {
            depthActive = host.DepthEnabled();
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
            if (!(nearMeters > 0 && farMeters > nearMeters && farMeters < Single.PositiveInfinity))
                throw new InvalidOperationException("Invalid OpenXR depth calibration.");
            reversed = SystemInfo.usesReversedZBuffer;
            colorLeft = l.GetNativeTexturePtr();
            colorRight = r.GetNativeTexturePtr();
            depthLeft = l.GetNativeDepthBufferPtr();
            depthRight = r.GetNativeDepthBufferPtr();
            if (colorLeft == IntPtr.Zero || colorRight == IntPtr.Zero || colorLeft == colorRight ||
                depthLeft == IntPtr.Zero || depthRight == IntPtr.Zero || depthLeft == depthRight ||
                depthLeft == colorLeft || depthLeft == colorRight || depthRight == colorLeft || depthRight == colorRight)
                throw new InvalidOperationException("Missing or aliased OpenXR depth attachments.");
            if (host.DepthCheck != null)
            {
                host.DepthCheck.Bind(id, nearMeters, farMeters, reversed, colorLeft, colorRight, depthLeft, depthRight,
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

        internal void CheckDepth(RenderTexture l, RenderTexture r)
        {
            if (!depthActive) return;
            if (!depthBound || l.depth != depthBits || r.depth != depthBits || l.GetNativeDepthBufferPtr() != depthLeft || r.GetNativeDepthBufferPtr() != depthRight ||
                l.GetNativeTexturePtr() != colorLeft || r.GetNativeTexturePtr() != colorRight ||
                SystemInfo.usesReversedZBuffer != reversed)
                throw new InvalidOperationException("OpenXR eye attachments changed during render.");
        }

        bool SubmitDepth(Host.Issue issue, Frame id, IntPtr l, IntPtr r)
        {
            if (!depthBound || !id.Equals(depthFrame) || l != colorLeft || r != colorRight) return false;
            CheckDepth(left, right);
            return host.SubmitDepth(issue, id, l, r, depthLeft, depthRight, nearMeters, farMeters, reversed, verifySrp);
        }
    }
}
#endif
