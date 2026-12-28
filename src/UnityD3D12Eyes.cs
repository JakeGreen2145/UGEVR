#if UGEVR_MONO_D3D12
using System;
using UnityEngine;
using UnityEngine.Rendering;
using S = Ugevr.UnityD3D12Scheduler;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace Ugevr
{
    // Both runtimes feed the same predicted camera and SRP coordinator. Only
    // value types cross this boundary, never a D3D11 scheduler or texture.
    internal sealed class UnityD3D12Eyes : OpenXRPredictedCamera, IDisposable
    {
        readonly CameraLifetime selection;
        readonly TrackingOrigin origin;
        readonly Func<bool> running;
        readonly RenderTexture[] vectors = new RenderTexture[2];
        readonly Camera[] previous = new Camera[2];
        readonly uint[] draws = new uint[2];
        readonly OpenXRSrpMotion motion = new OpenXRSrpMotion();
        readonly OpenXRSpaceWarp history = new OpenXRSpaceWarp();
        internal IOpenXRSrpEyes Pipeline;
        internal UnityD3D12VrsCamera VrsCamera { get; set; }
        internal S.MonoInput Input;
        RenderTexture left, right;
        internal RenderTexture Left { get { return left; } }
        internal RenderTexture Right { get { return right; } }
        internal RigidPose Head { get; private set; }
        internal Func<Camera, RigidPose, IDisposable> Editor { get; set; }
        StereoHandles handles;
        ulong generation;
        long token;
        double scale;
        bool tilt, warp, captured;
        float near, far;
        WarpSample delta;
        CommandBuffer capture;

        internal UnityD3D12Eyes(CameraLifetime cameras, TrackingOrigin tracking, Func<bool> active)
        {
            selection = cameras;
            origin = tracking;
            running = active;
        }

        internal static Xr.Eye View(S.XRView v)
        {
            return new Xr.Eye {
                Qx = v.Qx, Qy = v.Qy, Qz = v.Qz, Qw = v.Qw, X = v.X, Y = v.Y, Z = v.Z,
                AngleLeft = v.Left, AngleRight = v.Right, AngleUp = v.Up, AngleDown = v.Down
            };
        }

        internal static Xr.Eye View(RigidPose head, StereoOptics.Eye eye)
        {
            var q = head.Rotation * eye.EyeToHead.Rotation;
            var p = head.Position + head.Rotation.Rotate(eye.EyeToHead.Position);
            var f = eye.Frustum(1, 2);
            return new Xr.Eye {
                Qx = (float)-q.X, Qy = (float)-q.Y, Qz = (float)q.Z, Qw = (float)q.W,
                X = (float)p.X, Y = (float)p.Y, Z = (float)-p.Z,
                AngleLeft = (float)Math.Atan(f.Left), AngleRight = (float)Math.Atan(f.Right),
                AngleUp = (float)Math.Atan(f.Top), AngleDown = (float)Math.Atan(f.Bottom)
            };
        }

        // Caller has retired the previous Unity producer, copy and runtime lease.
        internal bool Draw(Camera source, Xr.Prediction prediction, double units, bool retainTilt, bool enableWarp)
        {
            token = selection.Select(CameraLifetime.DesktopCandidate(source) ? source : null);
            if (!selection.Valid(token)) return false;
            var pair = new OpenXRStereo(prediction);
            scale = units;
            tilt = retainTilt;
            int w = checked((int)prediction.Width), h = checked((int)prediction.Height);
            if (generation != pair.Id.Generation || warp != enableWarp ||
                !OpenXREyeTarget.Current(left, right, handles, w, h, false))
            {
                ReleaseTargets();
                if (!origin.Initialized || generation != pair.Id.Generation) origin.Recenter("true", pair.Head);
                generation = pair.Id.Generation;
                warp = enableWarp;
                IntPtr l, r;
                left = OpenXREyeTarget.Create(w, h, out l);
                right = OpenXREyeTarget.Create(w, h, out r);
                handles = new StereoHandles(l, r);
                if (warp)
                {
                    if (capture == null) capture = new CommandBuffer { name = "UGEVR D3D12 motion" };
                    for (int i = 0; i < 2; ++i)
                    {
                        vectors[i] = new RenderTexture(w, h, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear)
                            { hideFlags = HideFlags.HideAndDontSave, useMipMap = false, antiAliasing = 1 };
                        if (!vectors[i].Create()) throw new InvalidOperationException("D3D12 motion target unavailable.");
                    }
                }
            }
            Input = new S.MonoInput { Left = handles.Left, Right = handles.Right, Width = prediction.Width, Height = prediction.Height };
            captured = warp;
            Head = pair.Head;
            using (Editor == null ? null : Editor(source, pair.Head))
            {
                if (!PairCurrent(source) || !RenderPair(source, pair, origin, scale, tilt, left, right, false) ||
                    !PairCurrent(source)) { ResetHistory(); return false; }
            }
            if (captured)
            {
                Input.DepthLeft = left.GetNativeDepthBufferPtr();
                Input.DepthRight = right.GetNativeDepthBufferPtr();
                Input.MotionLeft = vectors[0].GetNativeTexturePtr();
                Input.MotionRight = vectors[1].GetNativeTexturePtr();
                if (Input.DepthLeft == IntPtr.Zero || Input.DepthRight == IntPtr.Zero ||
                    Input.MotionLeft == IntPtr.Zero || Input.MotionRight == IntPtr.Zero)
                    throw new InvalidOperationException("D3D12 snapshot handles unavailable.");
            }
            else if (warp) ResetHistory();
            return true;
        }

        internal S.XRSpaceWarpFrame? Snapshot(S.XRFrame frame, S.MonoOutput output)
        {
            if (!captured || Input.History == 0 || output.DepthLeft == IntPtr.Zero ||
                output.DepthRight == IntPtr.Zero || output.MotionLeft == IntPtr.Zero ||
                output.MotionRight == IntPtr.Zero || !(Time.timeScale > 0) || !Application.isFocused) return null;
            return new S.XRSpaceWarpFrame {
                Frame = frame, DepthLeft = output.DepthLeft, DepthRight = output.DepthRight,
                MotionLeft = output.MotionLeft, MotionRight = output.MotionRight,
                NearMeters = (float)(near / scale), FarMeters = (float)(far / scale),
                Reversed = SystemInfo.usesReversedZBuffer ? 1u : 0u, Encoding = 4, VerifiedHistory = 1,
                LeftDraws = draws[0], RightDraws = draws[1], Qx = delta.Qx, Qy = delta.Qy, Qz = delta.Qz, Qw = delta.Qw,
                X = delta.X, Y = delta.Y, Z = delta.Z
            };
        }

        internal void ResetHistory()
        {
            previous[0] = previous[1] = null;
            draws[0] = draws[1] = 0;
            history.Sample(default(RigidPose), origin, 1, false, 0, 0, false);
        }

        protected override bool SeparateEyes { get { return warp; } }
        protected override bool CanScale { get { return !warp; } }
        protected override bool PairCurrent(Camera source)
        {
            return running() && selection.Valid(token) &&
                ReferenceEquals(selection.Current, source) && CameraLifetime.DesktopCandidate(source) &&
                (source.clearFlags == CameraClearFlags.Skybox || source.clearFlags == CameraClearFlags.SolidColor) &&
                (Pipeline == null ? ViewmodelPass.BuiltIn : Pipeline.Current) &&
                OpenXREyeTarget.Current(left, right, handles, (int)Input.Width, (int)Input.Height, false);
        }

        protected override void PreparePair(OpenXRStereo pair, float n, float f, RenderTexture l, RenderTexture r)
        {
            if (VrsCamera != null) VrsCamera.PrepareOpenXrPair(pair);
            if (warp)
            {
                delta = history.Sample(AppAnchor, origin, scale, tilt, token, Time.frameCount, Time.timeScale > 0 && Application.isFocused);
                if (delta.Continuity == 2 && near == n && far == f) Input.History = 1;
                near = n;
                far = f;
            }
            if (Pipeline != null) Pipeline.BeginPair(l, r);
            else ObserveDraws();
        }

        void Observe(int i, Camera rendered, Matrix4x4 projection)
        {
            const DepthTextureMode flags = DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
            if (!rendered || rendered == selection.Current || rendered == previous[1-i] ||
                rendered.enabled || rendered.nearClipPlane != near || rendered.farClipPlane != far ||
                (rendered.depthTextureMode & flags) != flags ||
                !UnityValue.Same(rendered.nonJitteredProjectionMatrix, projection)) captured = false;
            // Count consecutive verified camera renders for this eye.
            if (previous[i] != rendered || delta.Continuity != 2)
            {
                Input.History = 0;
                draws[i] = 0;
            }
            if (draws[i] < uint.MaxValue) ++draws[i];
            previous[i] = rendered;
        }

        protected override bool TryRenderCustomEye(int i, RenderTexture target, StereoFrameExecutor frame)
        {
            if (Pipeline == null) return false;
            var projection = eye.projectionMatrix;
            if (warp)
            {
                var active = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    GL.Clear(true, false, Color.clear, 1f);
                }
                finally { RenderTexture.active = active; }
            }
            bool armed = warp && motion.Begin();
            try
            {
                Camera rendered;
                using (VrsCamera != null ? VrsCamera.BeginSrpEye(null, target, i, projection) : default(UnityD3D12VrsCamera.SrpEyeLease))
                {
                    rendered = Pipeline.Draw(selection.Current, eye, i, default(StereoDrawFeatures), frame, armed);
                }
                if (warp)
                {
                    Observe(i, rendered, projection);
                    var fresh = armed ? OpenXRSrpMotion.FreshVectors(target) : null;
                    if (fresh) Graphics.Blit(fresh, vectors[i]);
                    else captured = false;
                }
            }
            finally { if (warp) motion.Restore(); }
            return true;
        }

        protected override void RenderEye(int i, RenderTexture target, Matrix4x4 projection)
        {
            if (!warp)
            {
                if (VrsCamera != null) VrsCamera.Render(eye, i);
                else eye.Render();
                return;
            }
            eye.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
            eye.nonJitteredProjectionMatrix = projection;
            capture.Clear();
            capture.Blit(BuiltinRenderTextureType.MotionVectors, vectors[i]);
            capture.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            eye.AddCommandBuffer(CameraEvent.BeforeImageEffects, capture);
            try
            {
                if (VrsCamera != null) VrsCamera.Render(eye, i);
                else eye.Render();
            }
            finally { eye.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, capture); }
            Observe(i, eye, projection);
        }

        void ReleaseTargets()
        {
            ResetHistory();
            OpenXREyeTarget.Retire(left);
            OpenXREyeTarget.Retire(right);
            for (int i = 0; i < 2; ++i) { OpenXREyeTarget.Retire(vectors[i]); vectors[i] = null; }
            left = right = null;
        }

        public void Dispose()
        {
            DestroyEye();
            ReleaseTargets();
            if (capture != null) capture.Dispose();
            selection.Dispose();
            if (Pipeline != null) Pipeline.Dispose();
        }
    }
}
#endif
