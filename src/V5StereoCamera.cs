using System;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

namespace Ugevr
{
    // All calls are serialized on the Unity issuer. The host retains both
    // targets until Stop confirms producer, consumer and callback retirement.
    internal interface IV5StereoTransport
    {
        Prediction Predict(IntPtr left, IntPtr right, ulong revision);
        void Stage(IntPtr left, IntPtr right, ulong revision, Prediction frame);
        bool Retired(ulong revision, Prediction frame);
        bool Stop();
    }

    // Optional pacing for session startup and balanced no-render frames.
    internal interface IV5StereoPacing { bool AwaitingFrame { get; } }

    internal sealed class V5StereoCamera : OpenXRPredictedCamera
    {
        readonly Thread issuer = Thread.CurrentThread;
        readonly Camera source;
        readonly Func<bool> stillOwned;
        readonly IV5StereoTransport transport;
        readonly IV5StereoPacing pacing;
        readonly RenderTexture[] targets;
        readonly IntPtr[] pointers;
        readonly CameraCurrentScope currentScope = new CameraCurrentScope(null, false);
        readonly TrackingOrigin origin;
        readonly double scale;
        readonly ulong revision;
        readonly int width, height;
        readonly bool resolve4x;
        Prediction frame;
        bool busy, pending, stopping, stopped;
        internal bool AwaitingRetirement { get { return pending && !busy && !stopping && !stopped; } }

        internal V5StereoCamera(Camera desktop, RenderTexture left, RenderTexture right, ulong textureRevision,
                                TrackingOrigin tracking, double unitsPerMeter, IV5StereoTransport dispatch, Func<bool> ownership = null,
                                bool resolve4x = false)
        {
            if (!desktop || !left || !right || left == right || textureRevision == 0 || tracking == null ||
                dispatch == null || !(unitsPerMeter > 0) || Double.IsInfinity(unitsPerMeter))
                throw new ArgumentException("Invalid stereo binding");
            source = desktop;
            this.resolve4x = resolve4x;
            stillOwned = ownership;
            transport = dispatch;
            pacing = dispatch as IV5StereoPacing;
            targets = new[] { left, right };
            pointers = new[] { left.GetNativeTexturePtr(), right.GetNativeTexturePtr() };
            revision = textureRevision;
            width = left.width;
            height = left.height;
            origin = tracking;
            scale = unitsPerMeter;
            CheckLease();
        }

        void CheckLease()
        {
            if ((stillOwned != null && !stillOwned()) || !source || !source.enabled || source.targetTexture || source.orthographic ||
                (source.clearFlags != CameraClearFlags.SolidColor && source.clearFlags != CameraClearFlags.Skybox) ||
                GraphicsSettings.renderPipelineAsset != null || pointers[0] == pointers[1])
                throw new InvalidOperationException("Desktop camera or eye binding changed");
            if (!TargetsCurrent()) throw new InvalidOperationException("Eye resource changed");
#if UGEVR_V5_MONO
            if (resolve4x && source.actualRenderingPath != RenderingPath.Forward)
                throw new InvalidOperationException("V5 4x MSAA requires a forward camera");
#endif
        }

        // Unity can expose a typeless native resource. Neither its address
        // nor the linear flag identifies the color view used for rendering.
        internal static bool MatchesEye(RenderTexture target, bool resolve4x)
        {
            if (!target || !target.IsCreated() || target.depth <= 0 || target.sRGB ||
                target.format != RenderTextureFormat.ARGB32 || target.dimension != TextureDimension.Tex2D ||
                target.useMipMap || target.antiAliasing != (resolve4x ? 4 : 1)) return false;
#if UGEVR_V5_MONO
            return target.bindTextureMS == resolve4x &&
                target.graphicsFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm;
#else
            return !resolve4x;
#endif
        }

        internal bool TargetsCurrent()
        {
            for (int i = 0; i < 2; ++i)
            {
                var t = targets[i];
                if (!MatchesEye(t, resolve4x) || t.width != width || t.height != height || pointers[i] == IntPtr.Zero ||
                    t.GetNativeTexturePtr() != pointers[i]) return false;
            }
            return true;
        }

        void Enter()
        {
            if (Thread.CurrentThread != issuer || busy) throw new InvalidOperationException("Wrong stereo owner");
            busy = true;
        }

        // Report the prior pair even if the next prediction has no views.
        // Only the issuer can opt into immediate reuse after fence retirement.
        internal bool Tick(bool continueAfterRetirement = false)
        {
            Enter();
            try
            {
                if (stopping) throw new InvalidOperationException("Stereo owner is stopping");
                bool retired = pending;
                if (pending)
                {
                    CheckLease();
                    if (!transport.Retired(revision, frame)) return false;
                    CheckLease();
                    pending = false;
                    if (!continueAfterRetirement) return true;
                }
                else CheckLease();
                var next = transport.Predict(pointers[0], pointers[1], revision);
                if (pacing != null && pacing.AwaitingFrame) return retired;
                if (next.Id.Generation == 0 || next.Id.Number <= frame.Id.Number || next.Id.DisplayTime <= frame.Id.DisplayTime ||
                    (frame.Id.Generation != 0 && next.Id.Generation != frame.Id.Generation))
                    throw new InvalidOperationException("Stale stereo prediction");
                frame = next;
                pending = true;
                Render(new OpenXRStereo(frame));
                // Render callbacks and camera restoration can re-enter Unity.
                CheckLease();
                transport.Stage(pointers[0], pointers[1], revision, frame);
                return retired;
            }
            catch { stopping = true; throw; }
            finally { busy = false; }
        }

        void Render(OpenXRStereo pair)
        {
            if (width != pair.Width || height != pair.Height)
                throw new InvalidOperationException("Unexpected prediction extent");
            if (!origin.Initialized) origin.Recenter("true", pair.Head);
            // D3D12 Mono submits a raw texture. Flip the hidden camera's vertical
            // bounds (including off-axis bias) and winding, never the runtime FOV.
#if UGEVR_V5_MONO
            const bool flipY = true;
#else
            const bool flipY = false;
#endif
            currentScope.Reset(source, true);
            try
            {
                using (currentScope)
                    if (!RenderPair(source, pair, origin, scale, true, targets[0], targets[1], flipY))
                        throw new InvalidOperationException("Camera changed during stereo render");
                if (currentScope.Conflict) throw new InvalidOperationException("Current camera restoration failed");
            }
            finally { currentScope.ReleaseReferences(); }
        }

        // V5Copy owns the explicit resolve of bindTextureMS sources.
        protected override bool CanScale { get { return !resolve4x; } }

        protected override void PreparePair(OpenXRStereo pair, float near, float far,
            RenderTexture drawLeft, RenderTexture drawRight)
        {
#if UGEVR_V5_MONO
            if (resolve4x) eye.allowMSAA = true;
#endif
            currentScope.AllowUiCamera(eye);
        }

        protected override void PrepareEye(int index, RenderTexture target, OpenXRStereo pair)
        {
            CheckLease();
            currentScope.MarkRender(eye);
        }

        protected override bool PairCurrent(Camera desktop)
        {
            CheckLease();
            return true;
        }

#if UGEVR_V5_MONO
        bool rendering, priorWinding;
        bool MsaaAvailable { get { return !resolve4x || (eye.allowMSAA && eye.actualRenderingPath == RenderingPath.Forward); } }

        protected override bool ViewCurrent()
        {
            return (!rendering || GL.invertCulling != priorWinding) && MsaaAvailable;
        }
#endif

        protected override void RenderEye(int index, RenderTexture target, Matrix4x4 projection)
        {
#if UGEVR_V5_MONO
            priorWinding = GL.invertCulling;
            rendering = true;
            try
            {
                GL.invertCulling = !priorWinding;
                eye.Render();
                if (GL.invertCulling == priorWinding)
                    throw new InvalidOperationException("Eye winding changed during render");
                if (!MsaaAvailable)
                    throw new InvalidOperationException("V5 camera MSAA disabled during render");
            }
            finally
            {
                rendering = false;
                GL.invertCulling = priorWinding;
            }
#else
            eye.Render();
#endif
        }

        // Only after native detachment has retired both queues. This leaves
        // the transport alive for a new session, without reusing the old pose.
        internal void Detached()
        {
            Enter();
            try
            {
                stopping = stopped = true;
#if UGEVR_V5_MONO
                CoordinatorHost = null;
#endif
                DestroyEye();
            }
            finally { busy = false; }
        }

        internal bool Stop()
        {
            Enter();
            try
            {
                if (stopped) return true;
                stopping = true;
                if (!transport.Stop()) return false;
                DestroyEye();
#if UGEVR_V5_MONO
                CoordinatorHost = null;
#endif
                stopped = true;
                return true;
            }
            finally { busy = false; }
        }
    }
}
