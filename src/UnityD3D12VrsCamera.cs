using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Optional companion to the copy transport. Unity must load the recording
    // plugin itself so that it receives the graphics registry and device events.
    public sealed class UnityD3D12VrsCamera : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct EyeGaze
        {
            internal D3D12VrsSceneEye Base;
            internal float CenterX, CenterY, DirtyThreshold;
            internal uint GazeValid, EyeGazeActive, Reserved;
        }

        const string Library = "UgevrUnityD3D12.dll";
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12VrsAvailable();
        [DllImport(Library, ExactSpelling = true)]
        static extern UnityD3D12Scheduler.Request UgevrD3D12VrsQueue(ref D3D12VrsSceneEye eye);
        [DllImport(Library, ExactSpelling = true)]
        static extern UnityD3D12Scheduler.Request UgevrD3D12VrsQueueGaze(ref EyeGaze eye);
        [DllImport(Library, ExactSpelling = true)]
        static extern int UgevrD3D12VrsStatus(out uint tileSize, out uint etfrActive);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        static extern int UgevrOpenXrGazeAvailable();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        static extern int UgevrReadOpenXrGaze(out OpenXrGazeSample sample);

        readonly FoveatedRenderingPreset presetValue;
        readonly uint preset;
        readonly uint initialTileSize;
        readonly ID3D11VrsSrpDraws draws;
        D3D12FoveatedVrsRuntimeHost hook;
        UnityD3D12Scheduler.Request hookedEvent;
        bool rendering, disposed;
        bool openXrConfigured, eyeTrackedRequested, gazeProbed, gazeAvailable, gazeReadFailed, legacyQueueOnly, reportedEtfr;
        ulong probedGeneration;
        float dirtyThreshold = FoveatedRenderingConfig.DefaultDirtyThreshold;
        Action<string> logInfo;
        EyeGazeFoveation leftGaze, rightGaze;
        readonly CommandBuffer begin = new CommandBuffer { name = "UGEVR D3D12 VRS opaque" };
        readonly CommandBuffer restore = new CommandBuffer { name = "UGEVR D3D12 VRS restore" };
        readonly CommandBuffer finish = new CommandBuffer { name = "UGEVR D3D12 VRS eye end" };

        UnityD3D12VrsCamera(FoveatedRenderingPreset value, ID3D11VrsSrpDraws srp, uint tileSize = 0)
        {
            presetValue = value;
            preset = (uint)value;
            draws = srp;
            initialTileSize = tileSize;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static ID3D11VrsSrpDraws CreateSrpDraws(bool extended = false) => new D3D11VrsSrpDraws(extended);

        public static UnityD3D12VrsCamera TryCreate(FoveatedRenderingPreset configured)
        {
            return TryCreate(configured, !ViewmodelPass.BuiltIn, false, null);
        }

        internal static UnityD3D12VrsCamera TryCreate(FoveatedRenderingPreset configured,
            bool useSrp, bool extendedPasses, Action<string> logWarning)
        {
            var value = FoveatedRenderingConfig.Resolve(configured, true);
            if (value == FoveatedRenderingPreset.Off || IntPtr.Size != 8 ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return null;
            ID3D11VrsSrpDraws srp = null;
            try
            {
                if (!UgevrD3D12VrsAvailable())
                {
                    if (logWarning != null) logWarning("D3D12_VRS_UNAVAILABLE reason=tier2_unsupported");
                    return null;
                }
                if (useSrp) srp = CreateSrpDraws(extendedPasses);
                uint tileSize = 0;
                try
                {
                    uint unusedEtfr;
                    if (UgevrD3D12VrsStatus(out tileSize, out unusedEtfr) == 0) tileSize = 0;
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { tileSize = 0; }
                return new UnityD3D12VrsCamera(value, srp, tileSize);
            }
            catch (Exception)
            {
                if (srp != null) srp.Dispose();
                if (logWarning != null) logWarning("D3D12_VRS_UNAVAILABLE reason=tier2_unsupported");
                return null;
            }
        }

        internal static UnityD3D12VrsCamera TryCreateHook(D3D12FoveatedVrsRuntimeHost host,
            ref D3D12VrsUnityBinding binding)
        {
            if (host == null || !host.Active || IntPtr.Size != 8 ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return null;
            ID3D11VrsSrpDraws srp = null;
            try
            {
                if (!host.TryEnableSceneHook(ref binding, out var callback)) return null;
                if (!ViewmodelPass.BuiltIn) srp = CreateSrpDraws();
                return new UnityD3D12VrsCamera((FoveatedRenderingPreset)host.ActivePolicyPreset, srp)
                {
                    hook = host,
                    hookedEvent = new UnityD3D12Scheduler.Request { Callback = callback, EventId = binding.EventId }
                };
            }
            catch
            {
                srp?.Dispose();
                throw;
            }
        }

        internal bool EyeTrackingActive => !disposed && openXrConfigured && eyeTrackedRequested &&
            gazeAvailable && !gazeReadFailed && !legacyQueueOnly && (leftGaze.Tracking || rightGaze.Tracking);

        internal void ConfigureOpenXrEyeGaze(bool eyeTracked, float threshold, Action<string> log)
        {
            openXrConfigured = true;
            eyeTrackedRequested = eyeTracked;
            dirtyThreshold = FoveatedRenderingConfig.Threshold(threshold);
            logInfo = log;
            gazeProbed = false;
            probedGeneration = 0;
            gazeAvailable = false;
            gazeReadFailed = false;
            reportedEtfr = false;
            leftGaze = default(EyeGazeFoveation);
            rightGaze = default(EyeGazeFoveation);
        }

        internal bool TryReadStatus(out uint tileSize, out bool etfrActive)
        {
            tileSize = 0;
            etfrActive = false;
            if (disposed) return false;
            try
            {
                uint etfr;
                int ok = UgevrD3D12VrsStatus(out tileSize, out etfr);
                etfrActive = ok != 0 && etfr != 0;
                return ok != 0;
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error))
            {
                return false;
            }
        }

        internal void PrepareOpenXrPair(OpenXRStereo pair)
        {
            if (disposed || !openXrConfigured) return;
            if (gazeProbed && pair.Id.Generation != probedGeneration)
            {
                gazeProbed = false;
                gazeAvailable = false;
                gazeReadFailed = false;
                reportedEtfr = false;
                leftGaze = default(EyeGazeFoveation);
                rightGaze = default(EyeGazeFoveation);
            }
            if (!gazeProbed)
            {
                probedGeneration = pair.Id.Generation;
                gazeProbed = true;
                if (eyeTrackedRequested)
                {
                    try { gazeAvailable = UgevrOpenXrGazeAvailable() != 0; }
                    catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { gazeAvailable = false; }
                }
                uint tileSize = initialTileSize;
                uint liveTileSize;
                bool unusedEtfr;
                if (TryReadStatus(out liveTileSize, out unusedEtfr) && liveTileSize > 0) tileSize = liveTileSize;
                if (logInfo != null)
                {
                    logInfo("D3D12_OPENXR_VRS preset=" + presetValue +
                        " tileSize=" + tileSize +
                        " eyeTracked=" + (eyeTrackedRequested ? "true" : "false") +
                        " gazeAvailable=" + (gazeAvailable ? "true" : "false") +
                        " dirtyThreshold=" + dirtyThreshold.ToString(CultureInfo.InvariantCulture) +
                        " mode=FFR");
                }
            }
            if (!eyeTrackedRequested || !gazeAvailable || gazeReadFailed) return;
            OpenXrGazeSample sample;
            try { UgevrReadOpenXrGaze(out sample); }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error))
            {
                gazeReadFailed = true;
                return;
            }
            var id = pair.Id;
            leftGaze.Update(true, sample, id.Generation, id.Number, id.DisplayTime,
                pair.Left.Frustum(1, 2), pair.Left.EyeToHead.Rotation);
            rightGaze.Update(true, sample, id.Generation, id.Number, id.DisplayTime,
                pair.Right.Frustum(1, 2), pair.Right.EyeToHead.Rotation);
        }

        UnityD3D12Scheduler.Request QueueEye(int index, uint width, uint height, Matrix4x4 projection)
        {
            // Some D3D12 cameras flip vertical bounds before Camera.Render.
            float a = Mathf.Atan((projection.m12 + 1) / projection.m11);
            float b = Mathf.Atan((projection.m12 - 1) / projection.m11);
            var eye = new D3D12VrsSceneEye
            {
                Index = (uint)index,
                Width = width,
                Height = height,
                Preset = preset,
                Left = Mathf.Atan((projection.m02 - 1) / projection.m00),
                Right = Mathf.Atan((projection.m02 + 1) / projection.m00),
                Up = Mathf.Max(a, b),
                Down = Mathf.Min(a, b)
            };
            if (hook != null)
            {
                try
                {
                    var req = hookedEvent;
                    req.Token = hook.QueueSceneEye(ref eye);
                    return req;
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return default; }
            }
            bool useGaze = openXrConfigured && eyeTrackedRequested && gazeAvailable && !gazeReadFailed && !legacyQueueOnly;
            if (useGaze)
            {
                var filter = index == 0 ? leftGaze : rightGaze;
                var gazeEye = new EyeGaze
                {
                    Base = eye,
                    CenterX = filter.X,
                    CenterY = filter.Y,
                    DirtyThreshold = dirtyThreshold,
                    GazeValid = filter.Tracking ? 1u : 0u,
                    EyeGazeActive = 1u
                };
                try
                {
                    var req = UgevrD3D12VrsQueueGaze(ref gazeEye);
                    if (req.Callback != IntPtr.Zero && req.Token != IntPtr.Zero && !reportedEtfr && filter.Tracking)
                    {
                        reportedEtfr = true;
                        if (logInfo != null) logInfo("D3D12_OPENXR_VRS mode=ETFR firstValidSample=true fallback=FFR");
                    }
                    return req;
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error))
                {
                    legacyQueueOnly = true;
                }
            }
            try { return UgevrD3D12VrsQueue(ref eye); }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return default; }
        }

        internal readonly struct SrpEyeLease : IDisposable
        {
            readonly UnityD3D12VrsCamera owner;
            internal SrpEyeLease(UnityD3D12VrsCamera value) { owner = value; }
            public void Dispose() { if (owner != null) owner.EndSrpEye(); }
        }

        // Wraps an SRP eye draw (URP or HDRP). Passing a null expectedCamera lets
        // D3D11VrsSrpDraws lock onto whichever camera SRP renders into target (including
        // HDRP private history cameras), while preserving 1x1 shading on UI/post-FX.
        internal SrpEyeLease BeginSrpEye(Camera expectedCamera, RenderTexture target, int index, Matrix4x4 projection)
        {
            if (disposed || rendering || draws == null || (uint)index > 1 ||
                !target || !target.IsCreated() || (hook != null && target.antiAliasing != 1) ||
                projection.m00 <= 0 || projection.m11 == 0)
                return default;
            var request = QueueEye(index, (uint)target.width, (uint)target.height, projection);
            if (request.Callback == IntPtr.Zero || request.Token == IntPtr.Zero) return default;

            long token = request.Token.ToInt64();
            rendering = true;
            bool finishArmed = false;
            try
            {
                finish.Clear();
                finish.IssuePluginEventAndData(request.Callback, request.EventId, new IntPtr(token + 2));
                finishArmed = true;
                restore.Clear();
                restore.IssuePluginEventAndData(request.Callback, request.EventId, new IntPtr(token + 1));
                begin.Clear();
                begin.IssuePluginEventAndData(request.Callback, request.EventId, request.Token);
                draws.Begin(expectedCamera, target, begin, restore, request.Callback, request.EventId, data: request.Token);
                return new SrpEyeLease(this);
            }
            catch
            {
                try { draws.End(); }
                finally
                {
                    try { if (finishArmed) Graphics.ExecuteCommandBuffer(finish); }
                    finally { rendering = false; }
                }
                throw;
            }
        }

        void EndSrpEye()
        {
            try { if (draws != null) draws.End(); }
            finally
            {
                try { Graphics.ExecuteCommandBuffer(finish); }
                finally { rendering = false; }
            }
        }

        // The host supplies its already configured scene eye. UI cameras
        // and submission run after this synchronous call returns.
        public void Render(Camera camera, int index)
        {
            if (disposed) throw new ObjectDisposedException(nameof(UnityD3D12VrsCamera));
            if (rendering) throw new InvalidOperationException("Reentrant D3D12 scene render.");
            if (!camera || (uint)index > 1) throw new ArgumentException("Invalid scene eye.");
            rendering = true;
            try { RenderEye(camera, index); }
            finally { rendering = false; }
        }

        void RenderEye(Camera camera, int index)
        {
            var target = camera.targetTexture;
            var projection = camera.projectionMatrix;
            if (!target || !target.IsCreated() || (hook != null && target.antiAliasing != 1) ||
                camera.orthographic || projection.m00 <= 0 || projection.m11 == 0 ||
                ViewmodelPass.BuiltIn != (draws == null))
            {
                camera.Render();
                return;
            }
            var deferred = draws == null && camera.actualRenderingPath == RenderingPath.DeferredShading;
            var request = QueueEye(index, (uint)target.width, (uint)target.height, projection);
            if (request.Callback == IntPtr.Zero || request.Token == IntPtr.Zero) { camera.Render(); return; }

            var before = deferred ? CameraEvent.BeforeGBuffer : CameraEvent.BeforeForwardOpaque;
            var after = deferred ? CameraEvent.AfterGBuffer : CameraEvent.AfterForwardOpaque;
            long token = request.Token.ToInt64();
            bool finishArmed = false;
            try
            {
                finish.Clear();
                finish.IssuePluginEventAndData(request.Callback, request.EventId, new IntPtr(token + 2));
                finishArmed = true;
                restore.Clear();
                restore.IssuePluginEventAndData(request.Callback, request.EventId, new IntPtr(token + 1));
                begin.Clear();
                begin.IssuePluginEventAndData(request.Callback, request.EventId, request.Token);
                if (draws != null)
                {
                    try
                    {
                        draws.Begin(camera, target, begin, restore, request.Callback, request.EventId, data: request.Token);
                        camera.Render();
                    }
                    finally { draws.End(); }
                    return;
                }
                try
                {
                    camera.AddCommandBuffer(after, restore);
                    if (deferred) camera.AddCommandBuffer(CameraEvent.AfterLighting, restore);
                    camera.AddCommandBuffer(before, begin);
                    if (deferred) camera.AddCommandBuffer(CameraEvent.BeforeLighting, begin);
                    camera.Render();
                }
                finally
                {
                    try { camera.RemoveCommandBuffer(before, begin); }
                    finally
                    {
                        try { if (deferred) camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, begin); }
                        finally
                        {
                            try { camera.RemoveCommandBuffer(after, restore); }
                            finally { if (deferred) camera.RemoveCommandBuffer(CameraEvent.AfterLighting, restore); }
                        }
                    }
                }
            }
            finally
            {
                if (finishArmed) Graphics.ExecuteCommandBuffer(finish);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            if (rendering) throw new InvalidOperationException("Cannot dispose during an eye render.");
            disposed = true;
            try
            {
                if (draws != null) draws.Dispose();
                begin.Release();
                restore.Release();
                finish.Release();
            }
            finally { hook?.TryShutdown("camera_disposed"); }
        }
    }
}
