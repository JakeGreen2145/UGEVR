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

    internal sealed class V5StereoCamera
    {
        readonly Thread issuer = Thread.CurrentThread;
        readonly Camera source;
        readonly Transform sourceTransform;
        readonly Func<bool> stillOwned;
        readonly IV5StereoTransport transport;
        readonly IV5StereoPacing pacing;
        readonly RenderTexture[] targets;
        readonly IntPtr[] pointers;
        readonly RigidPose[] eyePoses = new RigidPose[2];
        readonly Camera.CameraCallback observeCallback;
        readonly CameraCurrentScope currentScope = new CameraCurrentScope(null, false);
        readonly TrackingOrigin origin;
        readonly double scale;
        readonly ulong revision;
        readonly int width, height;
        readonly bool resolve4x;
        Camera eye;
        Transform eyeTransform;
        Prediction frame;
        bool busy, pending, stopping, stopped;
        RenderTexture observeTarget;
        Matrix4x4 observeProjection, observeView;
        int observeCount;
#if UGEVR_V5_MONO
        bool observePriorWinding;
#endif
        internal bool AwaitingRetirement { get { return pending && !busy && !stopping && !stopped; } }
#if UGEVR_V5_MONO
        internal SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
#endif

        internal V5StereoCamera(Camera desktop, RenderTexture left, RenderTexture right, ulong textureRevision,
                                TrackingOrigin tracking, double unitsPerMeter, IV5StereoTransport dispatch, Func<bool> ownership = null,
                                bool resolve4x = false)
        {
            if (!desktop || !left || !right || left == right || textureRevision == 0 || tracking == null ||
                dispatch == null || !(unitsPerMeter > 0) || Double.IsInfinity(unitsPerMeter))
                throw new ArgumentException("Invalid stereo binding");
            source = desktop;
            sourceTransform = desktop.transform;
            this.resolve4x = resolve4x;
            stillOwned = ownership;
            transport = dispatch;
            pacing = dispatch as IV5StereoPacing;
            targets = new[] { left, right };
            pointers = new[] { left.GetNativeTexturePtr(), right.GetNativeTexturePtr() };
            observeCallback = ObserveEye;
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

        void ObserveEye(Camera camera)
        {
#if UGEVR_V5_MONO
            if (camera == eye && GL.invertCulling == observePriorWinding) return;
            if (resolve4x && camera == eye && (!camera.allowMSAA ||
                camera.actualRenderingPath != RenderingPath.Forward)) return;
#endif
            if (camera == eye && camera.targetTexture == observeTarget &&
                UnityValue.Same(camera.projectionMatrix, observeProjection) &&
                UnityValue.Same(camera.worldToCameraMatrix, observeView))
                ++observeCount;
        }

        static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }

        static bool IsFiniteMatrix(ref Matrix4x4 m)
        {
            return Finite(m.m00) && Finite(m.m01) && Finite(m.m02) && Finite(m.m03) &&
                   Finite(m.m10) && Finite(m.m11) && Finite(m.m12) && Finite(m.m13) &&
                   Finite(m.m20) && Finite(m.m21) && Finite(m.m22) && Finite(m.m23) &&
                   Finite(m.m30) && Finite(m.m31) && Finite(m.m32) && Finite(m.m33);
        }

        void Render(OpenXRStereo pair)
        {
            var position = sourceTransform.position;
            var rotation = sourceTransform.rotation;
            var anchor = new RigidPose(new Position(position.x, position.y, position.z),
                new Orientation(rotation.x, rotation.y, rotation.z, rotation.w));
            if (!origin.Initialized) origin.Recenter("true", pair.Head);
            eyePoses[0] = pair.ComposeEye(0, anchor, origin, scale, true);
            eyePoses[1] = pair.ComposeEye(1, anchor, origin, scale, true);
            var poses = eyePoses;
            if (!eye)
            {
                var obj = new GameObject("UGEVR predicted eye");
                obj.hideFlags = HideFlags.HideAndDontSave;
                eye = obj.AddComponent<Camera>();
                eyeTransform = eye.transform;
                eye.enabled = false;
            }
            var active = RenderTexture.active;
            var desktopProjection = source.projectionMatrix;
            var desktopView = source.worldToCameraMatrix;
            var near = source.nearClipPlane;
            var far = source.farClipPlane;
            var leftFrustum = pair[0].Frustum(near, far);
            var rightFrustum = pair[1].Frustum(near, far);
            try
            {
                eye.CopyFrom(source);
                eye.enabled = false;
#if UGEVR_V5_MONO
                if (resolve4x) eye.allowMSAA = true;
#endif
                eye.stereoTargetEye = StereoTargetEyeMask.None;
                eye.rect = new Rect(0, 0, 1, 1);
                currentScope.Reset(source, true);
#if UGEVR_V5_MONO
                var host = CoordinatorHost;
                var srpPair = (host != null && host.Active)
                    ? host.BeginPair(
                        Time.frameCount, source,
                        poses[0], leftFrustum,
                        poses[1], rightFrustum,
                        QualitySettings.shadowDistance, QualitySettings.shadowCascades, false)
                    : default(SrpCoordinatorRuntimeHost.PairLease);
#endif
                using (currentScope)
#if UGEVR_V5_MONO
                using (srpPair)
#endif
                {
                    currentScope.AllowUiCamera(eye);
                    for (int i = 0; i < 2; ++i)
                    {
                        CheckLease();
                        if (targets[i].width != pair.Width || targets[i].height != pair.Height)
                            throw new InvalidOperationException("Unexpected prediction extent");
                        var p = poses[i].Position;
                        var q = poses[i].Rotation;
                        var b = i == 0 ? leftFrustum : rightFrustum;
                        // D3D12 Mono captures Unity's raw RenderTexture, without
                        // the Y compensation normally applied when sampling it.
                        // Swap the full vertical bounds (including off-axis bias)
                        // only on the hidden camera. OpenXR keeps the original FOV.
#if UGEVR_V5_MONO
                        var projection = Matrix4x4.Frustum((float)b.Left, (float)b.Right,
                            (float)b.Top, (float)b.Bottom, near, far);
#else
                        var projection = Matrix4x4.Frustum((float)b.Left, (float)b.Right,
                            (float)b.Bottom, (float)b.Top, near, far);
#endif
                        if (!IsFiniteMatrix(ref projection))
                            throw new InvalidOperationException("Nonfinite camera projection");
                        if (!(Math.Abs(p.X) <= Single.MaxValue && Math.Abs(p.Y) <= Single.MaxValue &&
                              Math.Abs(p.Z) <= Single.MaxValue)) throw new InvalidOperationException("Invalid eye position");
                        eye.targetTexture = targets[i];
                        eyeTransform.position = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                        eyeTransform.rotation = new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
                        eye.ResetWorldToCameraMatrix();
                        eye.projectionMatrix = projection;
                        eye.ResetCullingMatrix();
                        var view = eye.worldToCameraMatrix;
                        observeTarget = targets[i];
                        observeProjection = projection;
                        observeView = view;
                        observeCount = 0;
#if UGEVR_V5_MONO
                        bool priorWinding = GL.invertCulling;
                        observePriorWinding = priorWinding;
#endif
                        currentScope.MarkRender(eye);
#if UGEVR_V5_MONO
                        using (var srpEye = (srpPair.Active && host != null && host.Active)
                            ? host.BeginEye(i, eye, Time.frameCount, QualitySettings.shadowDistance, QualitySettings.shadowCascades, 0UL, QualitySettings.shadows != ShadowQuality.Disable, false)
                            : default(SrpCoordinatorRuntimeHost.EyeLease))
#endif
                        {
                            Camera.onPreRender += observeCallback;
                            try
                            {
#if UGEVR_V5_MONO
                                GL.invertCulling = !priorWinding;
#endif
                                eye.Render();
#if UGEVR_V5_MONO
                                if (GL.invertCulling == priorWinding)
                                    throw new InvalidOperationException("Eye winding changed during render");
#endif
                            }
                            finally
                            {
                                Camera.onPreRender -= observeCallback;
                                observeTarget = null;
#if UGEVR_V5_MONO
                                GL.invertCulling = priorWinding;
#endif
                            }
#if UGEVR_V5_MONO
                            if (srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
#endif
                        }
                        CheckLease();
#if UGEVR_V5_MONO
                        if (resolve4x && (!eye || !eye.allowMSAA || eye.actualRenderingPath != RenderingPath.Forward))
                            throw new InvalidOperationException("V5 camera MSAA disabled");
#endif
                        if (observeCount != 1 || !eye || eye.enabled || eye.targetTexture != targets[i] ||
                            !UnityValue.Same(eye.projectionMatrix, projection) || !UnityValue.Same(eye.worldToCameraMatrix, view) ||
                            !UnityValue.Same(sourceTransform.position, position) || !UnityValue.Same(sourceTransform.rotation, rotation) ||
                            !UnityValue.Same(source.projectionMatrix, desktopProjection) || !UnityValue.Same(source.worldToCameraMatrix, desktopView))
                            throw new InvalidOperationException("Camera changed during stereo render");
                    }
                }
                if (currentScope.Conflict) throw new InvalidOperationException("Current camera restoration failed");
            }
            finally
            {
                currentScope.ReleaseReferences();
                try { if (eye) { eye.enabled = false; eye.targetTexture = null; } }
                finally { RenderTexture.active = active; }
            }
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
                if (eye) UnityEngine.Object.Destroy(eye.gameObject);
                eye = null;
                eyeTransform = null;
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
                if (eye) UnityEngine.Object.Destroy(eye.gameObject);
                eye = null;
                eyeTransform = null;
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
