using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Optional companion to the copy transport. Unity must load the recording
    // plugin itself so that it receives the graphics registry and device events.
    public sealed class UnityD3D12VrsCamera : IDisposable
#if UGEVR_MONO_D3D12
        , ID3D12VrsEyeBracket
#endif
    {
        const string Library = "UgevrUnityD3D12.dll";
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12VrsAvailable();
        [DllImport(Library, ExactSpelling = true)]
        static extern UnityD3D12Scheduler.Request UgevrD3D12VrsQueue(ref D3D12VrsSceneEye eye);
        [DllImport(Library, ExactSpelling = true)]
        static extern UnityD3D12Scheduler.Request UgevrD3D12VrsQueueGaze(
            ref D3D12VrsSceneEye eye, float centerX, float centerY, float dirtyThreshold,
            [MarshalAs(UnmanagedType.I1)] bool tracked);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        static extern int UgevrReadOpenXrGaze(out OpenXrGazeSample sample);

        // Keep SRP type resolution off the Built-in path on older Unity versions.
        sealed class SrpBridge : IDisposable
        {
            readonly UnityD3D12VrsCamera owner;
            readonly ID3D11VrsSrpDraws draws;
            bool disposed;

            internal SrpBridge(UnityD3D12VrsCamera owner, FoveatedVrsPassScope scope)
            {
                this.owner = owner;
                // Subscribe beginCameraRendering BEFORE D3D11VrsSrpDraws so we bind the
                // concrete SRP rendering camera (URP source/motion or HDRP history camera)
                // before D3D11VrsSrpDraws.CameraBegin validates the active camera identity.
                RenderPipelineManager.beginCameraRendering += OnBegin;
                try
                {
                    draws = new D3D11VrsSrpDraws(scope);
                    RenderPipelineManager.endCameraRendering += OnEnd;
                }
                catch
                {
                    RenderPipelineManager.beginCameraRendering -= OnBegin;
                    draws?.Dispose();
                    throw;
                }
            }

            internal ID3D11VrsSrpDraws Draws => draws;

            void OnBegin(ScriptableRenderContext context, Camera camera) => owner.OnSrpCameraBegin(camera);
            void OnEnd(ScriptableRenderContext context, Camera camera) => owner.OnSrpCameraEnd(camera);

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                RenderPipelineManager.beginCameraRendering -= OnBegin;
                RenderPipelineManager.endCameraRendering -= OnEnd;
                draws?.Dispose();
            }
        }

        readonly uint preset;
        readonly FoveatedVrsPassScope passScope;
        IDisposable srpBridge;
        ID3D11VrsSrpDraws draws;
        D3D12FoveatedVrsRuntimeHost hook;
        UnityD3D12Scheduler.Request hookedEvent;
        bool rendering, disposed;
        readonly CommandBuffer[] beginBuffers = {
            new CommandBuffer { name = "UGEVR D3D12 VRS opaque L" },
            new CommandBuffer { name = "UGEVR D3D12 VRS opaque R" }
        };
        readonly CommandBuffer[] restoreBuffers = {
            new CommandBuffer { name = "UGEVR D3D12 VRS restore L" },
            new CommandBuffer { name = "UGEVR D3D12 VRS restore R" }
        };
        readonly CommandBuffer[] finishBuffers = {
            new CommandBuffer { name = "UGEVR D3D12 VRS eye end L" },
            new CommandBuffer { name = "UGEVR D3D12 VRS eye end R" }
        };
        readonly bool[] finishArmed = new bool[2];

        // Built-in eye bracket state.
        Camera builtInCamera;
        int builtInEye;
        bool builtInDeferred;
        FoveatedVrsPassScope builtInAttachedScope;

        // SRP single-eye / single-context-pair bracket state (0 B per frame).
        readonly RenderTexture[] srpArmedTargets = new RenderTexture[2];
        readonly int[] srpArmedEyes = new int[2];
        readonly Matrix4x4[] srpArmedProjections = new Matrix4x4[2];
        readonly bool[] srpSlotUsed = new bool[2];
        int srpArmedCount;
        Camera activeSrpCamera;

        // OpenXR eye-gaze tracking state (ETFR with automatic FFR fallback).
        bool eyeGazeEnabled, gazeUnavailable, reportedTracking;
        float gazeThreshold = FoveatedRenderingConfig.DefaultDirtyThreshold;
        EyeGazeFoveation leftGaze, rightGaze;
        Action<string> gazeLog;

        internal FoveatedRenderingPreset Preset => (FoveatedRenderingPreset)preset;
        internal FoveatedVrsPassScope PassScope => passScope;
        internal bool EyeTrackingActive => !disposed && eyeGazeEnabled && (leftGaze.Tracking || rightGaze.Tracking);
        internal EyeGazeFoveation LeftGaze => leftGaze;
        internal EyeGazeFoveation RightGaze => rightGaze;
        internal float GazeDirtyThreshold => gazeThreshold;

        UnityD3D12VrsCamera(FoveatedRenderingPreset value, FoveatedVrsPassScope scope, bool useSrp)
        {
            preset = (uint)value;
            passScope = (uint)scope <= (uint)FoveatedVrsPassScope.FullExtended
                ? scope
                : FoveatedVrsPassScope.OpaqueOnly;
            if (useSrp)
            {
                try
                {
                    InitSrpBridge(passScope);
                }
                catch
                {
                    ReleaseCommandBuffers();
                    throw;
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitSrpBridge(FoveatedVrsPassScope scope)
        {
            var bridge = new SrpBridge(this, scope);
            srpBridge = bridge;
            draws = bridge.Draws;
        }

        public static UnityD3D12VrsCamera TryCreate(FoveatedRenderingPreset configured)
        {
            return TryCreate(configured, FoveatedRenderingConfig.ResolveCameraPassScope(false));
        }

        public static UnityD3D12VrsCamera TryCreate(FoveatedRenderingPreset configured, FoveatedVrsPassScope scope)
        {
            var value = FoveatedRenderingConfig.Resolve(configured, true);
            if (value == FoveatedRenderingPreset.Off || IntPtr.Size != 8 ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return null;
            try
            {
                if (!UgevrD3D12VrsAvailable()) return null;
                var effectiveScope = FoveatedRenderingConfig.ResolvePassScope(scope, value);
                return new UnityD3D12VrsCamera(value, effectiveScope, !ViewmodelPass.BuiltIn);
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static UnityD3D12VrsCamera TryCreateHook(D3D12FoveatedVrsRuntimeHost host,
            ref D3D12VrsUnityBinding binding)
        {
            if (host == null || !host.Active || IntPtr.Size != 8 ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return null;
            if (!host.TryEnableSceneHook(ref binding, out var callback)) return null;
            return new UnityD3D12VrsCamera((FoveatedRenderingPreset)host.ActivePolicyPreset,
                FoveatedVrsPassScope.OpaqueOnly, !ViewmodelPass.BuiltIn)
            {
                hook = host,
                hookedEvent = new UnityD3D12Scheduler.Request { Callback = callback, EventId = binding.EventId }
            };
        }

        internal void ConfigureEyeGaze(bool enabled, float threshold, Action<string> log)
        {
            eyeGazeEnabled = enabled;
            gazeUnavailable = false;
            reportedTracking = false;
            gazeThreshold = FoveatedRenderingConfig.Threshold(threshold);
            gazeLog = log;
            log?.Invoke("OPENXR_VRS route=d3d12 eyeTracked=" + enabled +
                " dirtyThreshold=" + gazeThreshold + " mode=FFR");
        }

        internal void SetEyeCenters(EyeGazeFoveation left, EyeGazeFoveation right, float threshold)
        {
            leftGaze = left;
            rightGaze = right;
            gazeThreshold = FoveatedRenderingConfig.Threshold(threshold);
            eyeGazeEnabled = true;
        }

#if UGEVR_MONO_D3D12
        void ID3D12VrsEyeBracket.PreparePair(OpenXRStereo pair) => PreparePair(pair);
#endif

        internal void PreparePair(OpenXRStereo pair)
        {
            if (disposed || !eyeGazeEnabled || gazeUnavailable) return;
            OpenXrGazeSample sample;
            try { UgevrReadOpenXrGaze(out sample); }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error))
            {
                gazeUnavailable = true;
                return;
            }
            var id = pair.Id;
            leftGaze.Update(true, sample, id.Generation, id.Number, id.DisplayTime,
                pair.Left.Frustum(1, 2), pair.Left.EyeToHead.Rotation);
            rightGaze.Update(true, sample, id.Generation, id.Number, id.DisplayTime,
                pair.Right.Frustum(1, 2), pair.Right.EyeToHead.Rotation);
            if (!reportedTracking && (leftGaze.Tracking || rightGaze.Tracking))
            {
                reportedTracking = true;
                gazeLog?.Invoke("OPENXR_VRS route=d3d12 mode=ETFR firstValidSample=true fallback=FFR");
            }
        }

        bool TryQueueEye(RenderTexture target, int index, Matrix4x4 projection, out UnityD3D12Scheduler.Request request)
        {
            request = default;
            if (!target || !target.IsCreated() || (hook != null && target.antiAliasing != 1) ||
                projection.m00 <= 0 || projection.m11 == 0)
                return false;
            // Some D3D12 cameras flip vertical bounds before Camera.Render.
            float a = Mathf.Atan((projection.m12 + 1) / projection.m11);
            float b = Mathf.Atan((projection.m12 - 1) / projection.m11);
            var eye = new D3D12VrsSceneEye
            {
                Index = (uint)index,
                Width = (uint)target.width,
                Height = (uint)target.height,
                Preset = preset,
                Left = Mathf.Atan((projection.m02 - 1) / projection.m00),
                Right = Mathf.Atan((projection.m02 + 1) / projection.m00),
                Up = Mathf.Max(a, b),
                Down = Mathf.Min(a, b)
            };
            try
            {
                if (hook == null)
                {
                    if (eyeGazeEnabled && !gazeUnavailable)
                    {
                        var gaze = index == 0 ? leftGaze : rightGaze;
                        try
                        {
                            request = UgevrD3D12VrsQueueGaze(ref eye, gaze.X, gaze.Y, gazeThreshold, gaze.Tracking);
                        }
                        catch (EntryPointNotFoundException)
                        {
                            request = UgevrD3D12VrsQueue(ref eye);
                        }
                    }
                    else
                    {
                        request = UgevrD3D12VrsQueue(ref eye);
                    }
                }
                else
                {
                    request = hookedEvent;
                    request.Token = hook.QueueSceneEye(ref eye);
                }
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { request = default; }
            return request.Callback != IntPtr.Zero && request.Token != IntPtr.Zero;
        }

        void PrepareTicketBuffers(int index, UnityD3D12Scheduler.Request request)
        {
            long token = request.Token.ToInt64();
            var finish = finishBuffers[index];
            finish.Clear();
            finish.IssuePluginEventAndData(request.Callback, request.EventId, new IntPtr(token + 2));
            finishArmed[index] = true;
            var restore = restoreBuffers[index];
            restore.Clear();
            restore.IssuePluginEventAndData(request.Callback, request.EventId, new IntPtr(token + 1));
            var begin = beginBuffers[index];
            begin.Clear();
            begin.IssuePluginEventAndData(request.Callback, request.EventId, request.Token);
        }

        void ExecuteArmedFinish(int index)
        {
            if (!finishArmed[index]) return;
            finishArmed[index] = false;
            Graphics.ExecuteCommandBuffer(finishBuffers[index]);
        }

        void AttachBuiltInBuffers(Camera camera, int index, bool deferred, FoveatedVrsPassScope scope)
        {
            var before = deferred ? CameraEvent.BeforeGBuffer : CameraEvent.BeforeForwardOpaque;
            var after = deferred ? CameraEvent.AfterGBuffer : CameraEvent.AfterForwardOpaque;
            var begin = beginBuffers[index];
            var restore = restoreBuffers[index];
            bool attachSafe = hook == null && scope >= FoveatedVrsPassScope.SafeExtended;
            bool attachFull = hook == null && scope >= FoveatedVrsPassScope.FullExtended;

            // Install every restoration point first so setup failure cannot leave an unmatched begin.
            camera.AddCommandBuffer(after, restore);
            if (deferred && attachSafe) camera.AddCommandBuffer(CameraEvent.AfterLighting, restore);
            if (attachSafe) camera.AddCommandBuffer(CameraEvent.AfterImageEffectsOpaque, restore);
            if (attachFull)
            {
                camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, restore);
                camera.AddCommandBuffer(CameraEvent.AfterImageEffects, restore);
            }
            camera.AddCommandBuffer(before, begin);
            if (deferred && attachSafe) camera.AddCommandBuffer(CameraEvent.BeforeLighting, begin);
            if (attachSafe) camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin);
            if (attachFull)
            {
                camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, begin);
                camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, begin);
            }
        }

        void DetachBuiltInBuffers(Camera camera, int index, bool deferred, FoveatedVrsPassScope scope)
        {
            if (!camera) return;
            var before = deferred ? CameraEvent.BeforeGBuffer : CameraEvent.BeforeForwardOpaque;
            var after = deferred ? CameraEvent.AfterGBuffer : CameraEvent.AfterForwardOpaque;
            var begin = beginBuffers[index];
            var restore = restoreBuffers[index];
            bool attachSafe = hook == null && scope >= FoveatedVrsPassScope.SafeExtended;
            bool attachFull = hook == null && scope >= FoveatedVrsPassScope.FullExtended;

            Exception firstError = null;
            try { camera.RemoveCommandBuffer(before, begin); } catch (Exception error) { firstError = error; }
            if (deferred && attachSafe) { try { camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, begin); } catch (Exception error) { if (firstError == null) firstError = error; } }
            if (attachSafe) { try { camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin); } catch (Exception error) { if (firstError == null) firstError = error; } }
            if (attachFull)
            {
                try { camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, begin); } catch (Exception error) { if (firstError == null) firstError = error; }
                try { camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, begin); } catch (Exception error) { if (firstError == null) firstError = error; }
            }
            try { camera.RemoveCommandBuffer(after, restore); } catch (Exception error) { if (firstError == null) firstError = error; }
            if (deferred && attachSafe) { try { camera.RemoveCommandBuffer(CameraEvent.AfterLighting, restore); } catch (Exception error) { if (firstError == null) firstError = error; } }
            if (attachSafe) { try { camera.RemoveCommandBuffer(CameraEvent.AfterImageEffectsOpaque, restore); } catch (Exception error) { if (firstError == null) firstError = error; } }
            if (attachFull)
            {
                try { camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, restore); } catch (Exception error) { if (firstError == null) firstError = error; }
                try { camera.RemoveCommandBuffer(CameraEvent.AfterImageEffects, restore); } catch (Exception error) { if (firstError == null) firstError = error; }
            }
            if (firstError != null) throw firstError;
        }

        public void BeginBuiltInEye(Camera camera, int index, Matrix4x4 projection)
        {
            if (disposed || rendering || !camera || (uint)index > 1 || draws != null || !ViewmodelPass.BuiltIn)
                return;
            var target = camera.targetTexture;
            if (camera.orthographic || !UnityValue.Same(camera.rect, new Rect(0, 0, 1, 1)))
                return;
            if (!TryQueueEye(target, index, projection, out var request))
                return;

            var effectiveScope = hook == null ? passScope : FoveatedVrsPassScope.OpaqueOnly;
            bool deferred = camera.actualRenderingPath == RenderingPath.DeferredShading;
            rendering = true;
            builtInCamera = camera;
            builtInEye = index;
            builtInDeferred = deferred;
            builtInAttachedScope = effectiveScope;
            try
            {
                PrepareTicketBuffers(index, request);
                AttachBuiltInBuffers(camera, index, deferred, effectiveScope);
            }
            catch
            {
                EndBuiltInEye();
                throw;
            }
        }

        public void EndBuiltInEye()
        {
            if (!rendering || builtInCamera == null) return;
            var camera = builtInCamera;
            int index = builtInEye;
            bool deferred = builtInDeferred;
            var scope = builtInAttachedScope;
            builtInCamera = null;
            builtInAttachedScope = FoveatedVrsPassScope.OpaqueOnly;
            try
            {
                DetachBuiltInBuffers(camera, index, deferred, scope);
            }
            finally
            {
                try { ExecuteArmedFinish(index); }
                finally { rendering = false; }
            }
        }

        public void BeginSrpEye(int index, RenderTexture target, Matrix4x4 projection)
        {
            if (disposed || rendering || draws == null || ViewmodelPass.BuiltIn ||
                (uint)index > 1 || !target || !target.IsCreated())
                return;
            rendering = true;
            srpArmedTargets[0] = target;
            srpArmedEyes[0] = index;
            srpArmedProjections[0] = projection;
            srpSlotUsed[0] = false;
            srpArmedTargets[1] = null;
            srpSlotUsed[1] = false;
            srpArmedCount = 1;
            activeSrpCamera = null;
        }

        public void EndSrpEye()
        {
            EndSrpScope();
        }

        public void BeginSrpPair(RenderTexture leftTarget, Matrix4x4 leftProjection,
            RenderTexture rightTarget, Matrix4x4 rightProjection)
        {
            if (disposed || rendering || draws == null || ViewmodelPass.BuiltIn ||
                !leftTarget || !leftTarget.IsCreated() || !rightTarget || !rightTarget.IsCreated() ||
                leftTarget == rightTarget)
                return;
            rendering = true;
            srpArmedTargets[0] = leftTarget;
            srpArmedEyes[0] = 0;
            srpArmedProjections[0] = leftProjection;
            srpSlotUsed[0] = false;
            srpArmedTargets[1] = rightTarget;
            srpArmedEyes[1] = 1;
            srpArmedProjections[1] = rightProjection;
            srpSlotUsed[1] = false;
            srpArmedCount = 2;
            activeSrpCamera = null;
        }

        public void EndSrpPair()
        {
            EndSrpScope();
        }

        void EndSrpScope()
        {
            if (!rendering || srpArmedCount == 0) return;
            srpArmedCount = 0;
            srpArmedTargets[0] = srpArmedTargets[1] = null;
            srpSlotUsed[0] = srpSlotUsed[1] = false;
            activeSrpCamera = null;
            try
            {
                if (draws != null) draws.End();
            }
            finally
            {
                try { ExecuteArmedFinish(0); }
                finally
                {
                    try { ExecuteArmedFinish(1); }
                    finally { rendering = false; }
                }
            }
        }

        void OnSrpCameraBegin(Camera camera)
        {
            if (disposed || srpArmedCount == 0 || activeSrpCamera != null || draws == null || !camera || camera.orthographic)
                return;
            var target = camera.targetTexture;
            if (!target || !UnityValue.Same(camera.rect, new Rect(0, 0, 1, 1))) return;
            for (int slot = 0; slot < srpArmedCount; ++slot)
            {
                if (srpSlotUsed[slot] || target != srpArmedTargets[slot]) continue;
                int eyeIndex = srpArmedEyes[slot];
                if (!TryQueueEye(target, eyeIndex, srpArmedProjections[slot], out var request))
                    return;
                srpSlotUsed[slot] = true;
                PrepareTicketBuffers(eyeIndex, request);
                activeSrpCamera = camera;
                draws.Begin(camera, target, beginBuffers[eyeIndex], restoreBuffers[eyeIndex],
                    request.Callback, request.EventId, data: request.Token);
                return;
            }
        }

        void OnSrpCameraEnd(Camera camera)
        {
            if (activeSrpCamera == null || !ReferenceEquals(camera, activeSrpCamera)) return;
            activeSrpCamera = null;
            if (draws != null) draws.End();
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
            if (!TryQueueEye(target, index, projection, out var request))
            {
                camera.Render();
                return;
            }

            var deferred = draws == null && camera.actualRenderingPath == RenderingPath.DeferredShading;
            var effectiveScope = hook == null ? passScope : FoveatedVrsPassScope.OpaqueOnly;
            try
            {
                PrepareTicketBuffers(index, request);
                if (draws != null)
                {
                    try
                    {
                        draws.Begin(camera, target, beginBuffers[index], restoreBuffers[index],
                            request.Callback, request.EventId, data: request.Token);
                        camera.Render();
                    }
                    finally { draws.End(); }
                    return;
                }
                try
                {
                    AttachBuiltInBuffers(camera, index, deferred, effectiveScope);
                    camera.Render();
                }
                finally
                {
                    DetachBuiltInBuffers(camera, index, deferred, effectiveScope);
                }
            }
            finally
            {
                ExecuteArmedFinish(index);
            }
        }

        void ReleaseCommandBuffers()
        {
            for (int i = 0; i < 2; ++i)
            {
                beginBuffers[i].Release();
                restoreBuffers[i].Release();
                finishBuffers[i].Release();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            if (rendering) throw new InvalidOperationException("Cannot dispose during an eye render.");
            disposed = true;
            try
            {
                srpBridge?.Dispose();
                srpBridge = null;
                draws = null;
                ReleaseCommandBuffers();
            }
            finally { hook?.TryShutdown("camera_disposed"); }
        }
    }
}
