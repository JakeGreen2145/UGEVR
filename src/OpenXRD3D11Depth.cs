#if UGEVR_OPENXR_DEPTH
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using Host = Ugevr.OpenXRD3D11Host;
using Frame = Ugevr.OpenXRD3D11Handoff.Frame;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    internal sealed partial class OpenXRD3D11Host
    {
        readonly bool depthRequested;
        bool depthReported;
        bool formatReported, refusalReported;
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr UgevrXr11CreateWithDepth(string path, IntPtr texture, int linearScene);
        [DllImport(Library)] static extern int UgevrXr11DepthState(IntPtr token, out int destroyed);
        [DllImport(Library)] static extern IntPtr UgevrXr11DepthWrite(IntPtr token, out int left, out int right);
        [DllImport(Library)] static extern int UgevrXr11QueueWithDepth(IntPtr token, ref Frame id,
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
            if (!depthRequested) return false;
            int destroyed;
            int active = UgevrXr11DepthState(token, out destroyed);
            if (active < 0 || destroyed != Int32.MinValue)
                throw new InvalidOperationException("OpenXR depth generation unavailable.");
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
            IntPtr depthLeft, IntPtr depthRight, float nearMeters, float farMeters, bool reversed)
        {
            return Schedule(issue, UgevrXr11QueueWithDepth(token, ref id, left, right,
                depthLeft, depthRight, nearMeters, farMeters, reversed ? 1 : 0));
        }
    }

    internal sealed partial class OpenXRD3D11Scheduler
    {
        bool depthActive, depthBound, reversed;
        Frame depthFrame;
        IntPtr depthLeft, depthRight, colorLeft, colorRight;
        float nearMeters, farMeters;

        void BeginDepth(Prediction prediction)
        {
            depthActive = host.DepthEnabled();
            depthBound = false;
            depthFrame = prediction.Id;
        }

        // The private eye render targets own both attachments through acknowledged drain.
        // Sample their identities before either draw, after each draw and again at queue time.
        internal void BindDepth(Frame id, RenderTexture l, RenderTexture r, float near, float far, double unitsPerMeter)
        {
            if (!depthActive) return;
            if (depthBound || !id.Equals(depthFrame) || l.depth != 24 || r.depth != 24)
                throw new InvalidOperationException("Expected one D24 stereo pair for this OpenXR prediction.");
            nearMeters = (float)(near / unitsPerMeter);
            farMeters = (float)(far / unitsPerMeter);
            if (!(nearMeters > 0 && farMeters > nearMeters && farMeters < Single.PositiveInfinity))
                throw new InvalidOperationException("Invalid OpenXR depth calibration.");
            reversed = SystemInfo.usesReversedZBuffer;
            colorLeft = l.GetNativeTexturePtr();
            colorRight = r.GetNativeTexturePtr();
            depthLeft = l.GetNativeDepthBufferPtr();
            depthRight = r.GetNativeDepthBufferPtr();
            if (depthLeft == IntPtr.Zero || depthRight == IntPtr.Zero || depthLeft == depthRight ||
                depthLeft == colorLeft || depthLeft == colorRight || depthRight == colorLeft || depthRight == colorRight)
                throw new InvalidOperationException("Missing or aliased OpenXR depth attachments.");
            depthBound = true;
        }

        internal void CheckDepth(RenderTexture l, RenderTexture r)
        {
            if (!depthActive) return;
            if (!depthBound || l.GetNativeDepthBufferPtr() != depthLeft || r.GetNativeDepthBufferPtr() != depthRight ||
                l.GetNativeTexturePtr() != colorLeft || r.GetNativeTexturePtr() != colorRight ||
                SystemInfo.usesReversedZBuffer != reversed)
                throw new InvalidOperationException("OpenXR eye attachments changed during render.");
        }

        bool SubmitDepth(Host.Issue issue, Frame id, IntPtr l, IntPtr r)
        {
            if (!depthBound || !id.Equals(depthFrame) || l != colorLeft || r != colorRight) return false;
            CheckDepth(left, right);
            return host.SubmitDepth(issue, id, l, r, depthLeft, depthRight, nearMeters, farMeters, reversed);
        }
    }
}
#endif
