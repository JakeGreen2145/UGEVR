#if UGEVR_MONO_D3D12
using System;
using UnityEngine;
using UnityEngine.Rendering;
using S = Ugevr.UnityD3D12Scheduler;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace Ugevr
{
    // Zero-allocation D3D12 VRS bracketing contract implemented by UnityD3D12VrsCamera
    // and mockable in standalone C# 5 eye-producer contract tests.
    internal interface ID3D12VrsEyeBracket : IDisposable
    {
        void PreparePair(OpenXRStereo pair);
        void BeginBuiltInEye(Camera camera, int index, Matrix4x4 projection);
        void EndBuiltInEye();
        void BeginSrpEye(int index, RenderTexture target, Matrix4x4 projection);
        void EndSrpEye();
        void BeginSrpPair(RenderTexture leftTarget, Matrix4x4 leftProjection,
            RenderTexture rightTarget, Matrix4x4 rightProjection);
        void EndSrpPair();
    }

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
        readonly CommandBuffer[] hamCommands = new CommandBuffer[2];
        readonly OpenXRSrpMotion motion = new OpenXRSrpMotion();
        readonly OpenXRSpaceWarp history = new OpenXRSpaceWarp();
        internal IOpenXRSrpEyes Pipeline;
        internal ID3D12VrsEyeBracket VrsCamera;
        internal HiddenAreaMeshPass HiddenArea;
        internal bool NativeHam;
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

        OpenXrSpaceWarpAdaptiveController warpController;
        Xr.Frame lastPredictedFrame;
        long lastSubmittedTimestamp;
        long lastCameraToken;
        int loggedWarpVersion = -1;

        internal UnityD3D12Eyes(CameraLifetime cameras, TrackingOrigin tracking, Func<bool> active)
        {
            selection = cameras;
            origin = tracking;
            running = active;
        }

        internal OpenXrSpaceWarpAdaptiveController SpaceWarpController { get { return warpController; } }
        internal bool SpaceWarpEngaged { get { return warpController != null ? warpController.IsEngaged : warp; } }
        internal bool MotionTargetsAllocated { get { return vectors[0] != null && vectors[1] != null; } }
        internal bool SpaceWarpExpectsSnapshot
        {
            get
            {
                return warp && captured &&
                    (warpController == null || warpController.IsEngaged) &&
                    Input.History != 0 &&
                    Input.DepthLeft != IntPtr.Zero && Input.DepthRight != IntPtr.Zero &&
                    Input.MotionLeft != IntPtr.Zero && Input.MotionRight != IntPtr.Zero &&
                    draws[0] >= 2 && draws[1] >= 2 &&
                    Time.timeScale > 0 && Application.isFocused;
            }
        }

        internal void ConfigureSpaceWarp(OpenXrSpaceWarpMode mode, string unavailableReason = null)
        {
            warpController = new OpenXrSpaceWarpAdaptiveController(mode, unavailableReason);
            lastPredictedFrame = default(Xr.Frame);
            lastSubmittedTimestamp = 0;
            lastCameraToken = 0;
            loggedWarpVersion = -1;
        }

        internal OpenXrSpaceWarpDiagnostics ReadSpaceWarpDiagnostics()
        {
            return warpController != null ? warpController.ReadDiagnostics() : default(OpenXrSpaceWarpDiagnostics);
        }

        void LogSpaceWarpTransitionIfChanged()
        {
            if (warpController == null || warpController.StateVersion == loggedWarpVersion) return;
            loggedWarpVersion = warpController.StateVersion;
            Debug.Log("OPENXR_SPACE_WARP_ADAPTIVE route=d3d12 " + warpController.ReadDiagnostics().FormatSummary());
        }

        void BeginAdaptiveWarp(Xr.Prediction prediction, bool runtimeAvailable)
        {
            if (warpController == null) return;
            warpController.BeginFrame();
            bool wasActive = warpController.State == OpenXrSpaceWarpState.Active;
            warpController.SetRuntimeAvailability(runtimeAvailable,
                runtimeAvailable ? null : "runtime_extension_unavailable");
            if (wasActive && warpController.State != OpenXrSpaceWarpState.Active)
            {
                warp = false;
                captured = false;
                ResetHistory();
            }
            if (lastPredictedFrame.Generation != 0 && lastPredictedFrame.Generation != prediction.Id.Generation)
                warpController.ResetObservedRefreshPeriod();
            double periodMs;
            if (Xr.TryComputeDisplayPeriodMs(lastPredictedFrame, prediction.Id, out periodMs))
                warpController.ObserveDisplayPeriodMs(periodMs);
            lastPredictedFrame = prediction.Id;
            if (warpController.Mode == OpenXrSpaceWarpMode.Auto &&
                (!(Time.timeScale > 0f) || !Application.isFocused))
                NotifySpaceWarpPaused("vr_paused");
            LogSpaceWarpTransitionIfChanged();
        }

        internal void InvalidateWarpFrame(string reason)
        {
            captured = false;
            Input.History = 0;
            if (warpController == null)
            {
                ResetHistory();
                return;
            }
            warpController.FailClosed(reason, true);
            if (!warpController.IsEngaged)
            {
                warp = false;
                ResetHistory();
            }
            LogSpaceWarpTransitionIfChanged();
        }

        internal void NotifySpaceWarpPaused(string reason)
        {
            lastSubmittedTimestamp = 0;
            if (warpController == null || warpController.Mode != OpenXrSpaceWarpMode.Auto) return;
            bool wasActive = warpController.State == OpenXrSpaceWarpState.Active;
            warpController.FailClosed(reason ?? "vr_paused", wasActive);
            if (wasActive)
            {
                warp = false;
                captured = false;
                ResetHistory();
            }
            LogSpaceWarpTransitionIfChanged();
        }

        internal void NotifySpaceWarpFault(string reason)
        {
            lastSubmittedTimestamp = 0;
            InvalidateWarpFrame(reason ?? "submission_fault");
        }

        internal void ObserveSpaceWarpFrameTiming(long renderStartTicks, long nowTicks)
        {
            if (warpController == null) return;
            double ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            double activeMs = renderStartTicks > 0 && nowTicks > renderStartTicks ? (nowTicks - renderStartTicks) * ticksToMs : 0.0;
            double pairMs = lastSubmittedTimestamp > 0 && nowTicks > lastSubmittedTimestamp ? (nowTicks - lastSubmittedTimestamp) * ticksToMs : 0.0;
            lastSubmittedTimestamp = nowTicks;
            double effectiveMs = OpenXrSpaceWarpAdaptiveController.CombineFrameTimingMs(
                activeMs, pairMs, warpController.RefreshPeriodMs);
            ObserveSpaceWarpFrameTimingMs(effectiveMs);
        }

        internal void ObserveSpaceWarpFrameTimingMs(double frameDurationMs, double refreshPeriodMs = 0.0)
        {
            if (warpController == null) return;
            bool wasActive = warpController.State == OpenXrSpaceWarpState.Active;
            var nextState = warpController.EvaluateFrame(frameDurationMs, refreshPeriodMs);
            if (wasActive && nextState != OpenXrSpaceWarpState.Active)
            {
                warp = false;
                captured = false;
                ResetHistory();
            }
            LogSpaceWarpTransitionIfChanged();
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

        bool MotionTargetsCurrent(int width, int height)
        {
            for (int i = 0; i < 2; ++i)
            {
                var v = vectors[i];
                if (!v || !v.IsCreated() || v.width != width || v.height != height) return false;
            }
            return true;
        }

        void EnsureMotionTargets(int width, int height)
        {
            if (MotionTargetsCurrent(width, height))
            {
                if (capture == null) capture = new CommandBuffer { name = "UGEVR D3D12 motion" };
                return;
            }
            for (int i = 0; i < 2; ++i) { OpenXREyeTarget.Retire(vectors[i]); vectors[i] = null; }
            if (capture == null) capture = new CommandBuffer { name = "UGEVR D3D12 motion" };
            for (int i = 0; i < 2; ++i)
            {
                vectors[i] = new RenderTexture(width, height, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear)
                    { hideFlags = HideFlags.HideAndDontSave, useMipMap = false, antiAliasing = 1 };
                if (!vectors[i].Create()) throw new InvalidOperationException("D3D12 motion target unavailable.");
            }
        }

        // Caller has retired the previous Unity producer, copy and runtime lease.
        internal bool Draw(Camera source, Xr.Prediction prediction, double units, bool retainTilt, bool enableWarp)
        {
            token = selection.Select(CameraLifetime.DesktopCandidate(source) ? source : null);
            if (!selection.Valid(token)) return false;
            if (lastCameraToken != 0 && lastCameraToken != token && warpController != null)
                warpController.ResetFaultCircuitBreaker();
            lastCameraToken = token;
            var pair = new OpenXRStereo(prediction);
            scale = units;
            tilt = retainTilt;
            int w = checked((int)prediction.Width), h = checked((int)prediction.Height);
            BeginAdaptiveWarp(prediction, enableWarp);
            bool activeWarp = warpController != null ? warpController.IsEngaged : enableWarp;
            if (generation != pair.Id.Generation || !OpenXREyeTarget.Current(left, right, handles, w, h, false))
            {
                if (warpController != null && left != null)
                {
                    NotifySpaceWarpFault("target_resize");
                    activeWarp = warpController.IsEngaged;
                }
                ReleaseTargets();
                if (!origin.Initialized || generation != pair.Id.Generation) origin.Recenter("true", pair.Head);
                generation = pair.Id.Generation;
                IntPtr l, r;
                left = OpenXREyeTarget.Create(w, h, out l);
                right = OpenXREyeTarget.Create(w, h, out r);
                handles = new StereoHandles(l, r);
            }
            if (warp != activeWarp)
            {
                warp = activeWarp;
                ResetHistory();
            }
            if (warp) EnsureMotionTargets(w, h);
            Input = new S.MonoInput { Left = handles.Left, Right = handles.Right, Width = prediction.Width, Height = prediction.Height };
            captured = warp;
            Head = pair.Head;
            using (Editor == null ? null : Editor(source, pair.Head))
            {
                if (!PairCurrent(source) || !RenderPair(source, pair, origin, scale, tilt, left, right, false) ||
                    !PairCurrent(source))
                {
                    NotifySpaceWarpPaused("frame_skipped");
                    ResetHistory();
                    return false;
                }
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
            if (!warp || !captured || Input.History == 0 || draws[0] < 2 || draws[1] < 2 ||
                output.DepthLeft == IntPtr.Zero || output.DepthRight == IntPtr.Zero ||
                output.MotionLeft == IntPtr.Zero || output.MotionRight == IntPtr.Zero ||
                !(Time.timeScale > 0) || !Application.isFocused) return null;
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
            history.ResetHistory();
        }

        protected override bool SeparateEyes { get { return warp; } }
        protected override bool CanScale { get { return !warp; } }
        protected override bool CanRenderSingleContext
        {
            get { return !SeparateEyes && Pipeline is IOpenXRSingleContextEyes; }
        }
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
            if (VrsCamera != null) VrsCamera.PreparePair(pair);
            if (warp)
            {
                delta = history.Sample(AppAnchor, origin, scale, tilt, token, Time.frameCount, Time.timeScale > 0 && Application.isFocused);
                if (warpController != null)
                {
                    if (delta.Continuity == 0)
                    {
                        string failReason = history.LastDiscontinuityReason ?? "vr_paused";
                        if (warpController.Mode == OpenXrSpaceWarpMode.Auto)
                            InvalidateWarpFrame(failReason);
                        else
                            warpController.RecordFallbackOnly(failReason);
                        captured = false;
                    }
                    else if (history.LastSampleWasDiscontinuity && warpController.Mode == OpenXrSpaceWarpMode.Auto)
                    {
                        InvalidateWarpFrame(history.LastDiscontinuityReason ?? "camera_cut");
                        captured = false;
                    }
                }
                if (warp && captured && delta.Continuity == 2 && near == n && far == f) Input.History = 1;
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
                !UnityValue.Same(rendered.nonJitteredProjectionMatrix, projection))
            {
                captured = false;
                if (warpController != null) InvalidateWarpFrame("motion_vector_invalid");
                Input.History = 0;
                draws[i] = 0;
                previous[i] = null;
                return;
            }
            if (!captured)
            {
                Input.History = 0;
                draws[i] = 0;
                previous[i] = null;
                return;
            }
            // Count consecutive verified camera renders for this eye.
            if (previous[i] != rendered || delta.Continuity != 2)
            {
                Input.History = 0;
                draws[i] = 0;
            }
            if (draws[i] < uint.MaxValue) ++draws[i];
            previous[i] = rendered;
        }

        protected override SrpSingleContextOutcome TryRenderSingleContextPair(Camera source,
            Camera leftView, Camera rightView, StereoFrameExecutor frame)
        {
            var single = Pipeline as IOpenXRSingleContextEyes;
            if (single == null || SeparateEyes) return SrpSingleContextOutcome.NotAttempted;
            var vrs = VrsCamera;
            if (vrs != null)
                vrs.BeginSrpPair(leftView.targetTexture, leftView.projectionMatrix,
                    rightView.targetTexture, rightView.projectionMatrix);
            try
            {
                return single.TryRenderSingleContextPair(source, leftView, rightView,
                    new StereoDrawFeatures(HiddenArea, null), frame);
            }
            finally
            {
                if (vrs != null) vrs.EndSrpPair();
            }
        }

        protected override CustomEyeResult TryRenderCustomEye(int i, RenderTexture target, StereoFrameExecutor frame)
        {
            if (Pipeline == null) return CustomEyeResult.Unhandled;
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
            var vrs = VrsCamera;
            if (vrs != null) vrs.BeginSrpEye(i, target, projection);
            try
            {
                var rendered = Pipeline.Draw(selection.Current, eye, i,
                    new StereoDrawFeatures(HiddenArea, null), frame, armed);
                if (warp)
                {
                    Observe(i, rendered, projection);
                    if (captured)
                    {
                        var fresh = armed ? OpenXRSrpMotion.FreshVectors(target) : null;
                        if (fresh) Graphics.Blit(fresh, vectors[i]);
                        else
                        {
                            captured = false;
                            if (warpController != null) InvalidateWarpFrame("motion_vector_invalid");
                            else ResetHistory();
                        }
                    }
                }
            }
            finally
            {
                try { if (vrs != null) vrs.EndSrpEye(); }
                finally { if (armed) motion.Restore(); }
            }
            return CustomEyeResult.Rendered;
        }

        void RenderBuiltInEye(int i, RenderTexture target, Matrix4x4 projection, ID3D12VrsEyeBracket vrs, bool attachMotion)
        {
            IntPtr hamTicket = IntPtr.Zero;
            CameraEvent hamEvent = eye.actualRenderingPath == RenderingPath.DeferredShading
                ? CameraEvent.BeforeGBuffer
                : CameraEvent.BeforeForwardOpaque;
            bool hamAttached = false;
            bool vrsActive = false;
            bool motionAttached = false;
            bool rendered = false;
            try
            {
                // Attach native HAM BEFORE VRS on the same CameraEvent so HAM runs
                // while VRS is unbound, then VRS binds right before opaque geometry draws.
                if (NativeHam && target)
                {
                    IntPtr depth = target.GetNativeDepthBufferPtr();
                    if (depth != IntPtr.Zero)
                    {
                        if (hamCommands[i] == null)
                            hamCommands[i] = new CommandBuffer { name = "UGEVR D3D12 HAM" };
                        if (S.HamQueue(hamCommands[i], (uint)i, depth, SystemInfo.usesReversedZBuffer, out hamTicket))
                        {
                            eye.AddCommandBuffer(hamEvent, hamCommands[i]);
                            hamAttached = true;
                        }
                    }
                }
                if (vrs != null)
                {
                    vrs.BeginBuiltInEye(eye, i, projection);
                    vrsActive = true;
                }
                if (attachMotion)
                {
                    eye.AddCommandBuffer(CameraEvent.BeforeImageEffects, capture);
                    motionAttached = true;
                }
                eye.Render();
                rendered = true;
            }
            finally
            {
                if (motionAttached) eye.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, capture);
                if (vrsActive) vrs.EndBuiltInEye();
                if (hamAttached) eye.RemoveCommandBuffer(hamEvent, hamCommands[i]);
                if (!rendered && hamTicket != IntPtr.Zero) S.CancelPass(hamTicket);
            }
        }

        protected override void RenderEye(int i, RenderTexture target, Matrix4x4 projection)
        {
            var vrs = VrsCamera;
            if (!warp)
            {
                RenderBuiltInEye(i, target, projection, vrs, false);
                return;
            }
            eye.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
            eye.nonJitteredProjectionMatrix = projection;
            capture.Clear();
            capture.Blit(BuiltinRenderTextureType.MotionVectors, vectors[i]);
            capture.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            RenderBuiltInEye(i, target, projection, vrs, true);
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
            VrsCamera = null;
            HiddenArea = null;
            NativeHam = false;
            for (int i = 0; i < 2; ++i)
            {
                if (hamCommands[i] != null) hamCommands[i].Dispose();
                hamCommands[i] = null;
            }
            DestroyEye();
            ReleaseTargets();
            if (capture != null) capture.Dispose();
            selection.Dispose();
            if (Pipeline != null) Pipeline.Dispose();
        }
    }
}
#endif
