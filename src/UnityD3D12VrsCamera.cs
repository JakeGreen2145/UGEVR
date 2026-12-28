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
    {
        const string Library = "UgevrUnityD3D12.dll";
        [DllImport(Library, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool UgevrD3D12VrsAvailable();
        [DllImport(Library, ExactSpelling = true)]
        static extern UnityD3D12Scheduler.Request UgevrD3D12VrsQueue(ref D3D12VrsSceneEye eye);

        readonly uint preset;
        readonly ID3D11VrsSrpDraws draws;
        D3D12FoveatedVrsRuntimeHost hook;
        UnityD3D12Scheduler.Request hookedEvent;
        bool rendering, disposed;
        readonly CommandBuffer begin = new CommandBuffer { name = "UGEVR D3D12 VRS opaque" };
        readonly CommandBuffer restore = new CommandBuffer { name = "UGEVR D3D12 VRS restore" };
        readonly CommandBuffer finish = new CommandBuffer { name = "UGEVR D3D12 VRS eye end" };

        UnityD3D12VrsCamera(FoveatedRenderingPreset value, ID3D11VrsSrpDraws srp)
        {
            preset = (uint)value;
            draws = srp;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static ID3D11VrsSrpDraws CreateSrpDraws() => new D3D11VrsSrpDraws(false);

        public static UnityD3D12VrsCamera TryCreate(FoveatedRenderingPreset configured)
        {
            var value = FoveatedRenderingConfig.Resolve(configured, true);
            if (value == FoveatedRenderingPreset.Off || IntPtr.Size != 8 ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return null;
            ID3D11VrsSrpDraws srp = null;
            try
            {
                if (!UgevrD3D12VrsAvailable()) return null;
                if (!ViewmodelPass.BuiltIn) srp = CreateSrpDraws();
                return new UnityD3D12VrsCamera(value, srp);
            }
            catch (Exception)
            {
                if (srp != null) srp.Dispose();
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
            // Some D3D12 cameras flip vertical bounds before Camera.Render.
            float a = Mathf.Atan((projection.m12 + 1) / projection.m11);
            float b = Mathf.Atan((projection.m12 - 1) / projection.m11);
            var eye = new D3D12VrsSceneEye {
                Index = (uint)index, Width = (uint)target.width, Height = (uint)target.height, Preset = preset,
                Left = Mathf.Atan((projection.m02 - 1) / projection.m00),
                Right = Mathf.Atan((projection.m02 + 1) / projection.m00),
                Up = Mathf.Max(a, b), Down = Mathf.Min(a, b)
            };
            var deferred = draws == null && camera.actualRenderingPath == RenderingPath.DeferredShading;
            UnityD3D12Scheduler.Request request;
            try
            {
                if (hook == null) request = UgevrD3D12VrsQueue(ref eye);
                else
                {
                    request = hookedEvent;
                    request.Token = hook.QueueSceneEye(ref eye);
                }
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { request = default; }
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
                    camera.AddCommandBuffer(before, begin);
                    camera.Render();
                }
                finally
                {
                    try { camera.RemoveCommandBuffer(before, begin); }
                    finally { camera.RemoveCommandBuffer(after, restore); }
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
