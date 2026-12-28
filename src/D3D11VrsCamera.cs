using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    // Keep all signatures reachable from Built-in free of SRP-only Unity types.
    internal interface ID3D11VrsSrpDraws : IDisposable
    {
        void Begin(Camera scene, RenderTexture eye, CommandBuffer enable, CommandBuffer restore, IntPtr callback, int ticket,
            Camera ignoredSibling = null, bool alreadyBegun = false);
        void End();
    }

    // The camera lease only exists for the scene camera. Viewmodels, UI
    // cameras, desktop presentation and the eye submission run outside it.
    internal sealed class D3D11VrsCamera : IDisposable
    {
        static D3D11NvapiVrsRuntimeHost pendingCleanupHost;
        static IntPtr pendingCleanupCallback;

        internal readonly D3D11NvapiVrsRuntimeHost Host;
        readonly Action<string> warn;
        bool srp, suspended;
        readonly bool extendedRequested;
        bool extendedBuiltIn { get { return !srp && !suspended && extendedRequested; } }
        CommandBuffer begin, end;
        ID3D11VrsSrpDraws draws;
        Camera camera;
        CameraEvent before, after;
        bool attachedExtended;
        IntPtr callback;
        int ticket;
        bool disposed;

        internal bool ExtendedBuiltInPasses { get { return extendedBuiltIn; } }

        internal D3D11VrsCamera(D3D11NvapiVrsRuntimeHost host, bool useSrp, Action<string> warning,
            bool extendedBuiltInPasses = false)
        {
            Host = host;
            srp = useSrp;
            extendedRequested = extendedBuiltInPasses;
            warn = warning;
        }

        // Never tear down the native host just to change Unity draw callbacks.
        // Its queued render-thread cleanup can outlive this frame.
        internal void RebindPipeline(bool useSrp, bool supported)
        {
            if (ticket != 0) throw new InvalidOperationException("Cannot replace an active VRS eye.");
            suspended = !supported;
            srp = useSrp;
            var previous = draws;
            draws = null;
            if (previous != null) previous.Dispose();
        }

        internal readonly struct Lease : IDisposable
        {
            readonly D3D11VrsCamera owner;
            internal Lease(D3D11VrsCamera value) { owner = value; }
            public void Dispose() { if (owner != null) owner.Finish(); }
        }

        // Keep SRP type resolution off the Built-in path on older Unity versions.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ID3D11VrsSrpDraws CreateSrpDraws() => new D3D11VrsSrpDraws();

        internal Lease Begin(Camera scene, int index, Matrix4x4 projection, Camera ignoredSibling = null, bool alreadyBegun = false)
        {
            if (disposed || suspended || ticket != 0 || !Host.IsAvailable) return default(Lease);
            try
            {
                var target = scene.targetTexture;
                if (!target || !target.IsCreated() || projection.m00 <= 0 || projection.m11 <= 0)
                    return default(Lease);
                var eye = new D3D11VrsEye {
                    Eye = (uint)index, Width = (uint)target.width, Height = (uint)target.height,
                    Left = Mathf.Atan((projection.m02 - 1) / projection.m00),
                    Right = Mathf.Atan((projection.m02 + 1) / projection.m00),
                    Up = Mathf.Atan((projection.m12 + 1) / projection.m11),
                    Down = Mathf.Atan((projection.m12 - 1) / projection.m11)
                };
                int queued;
                if (!Host.QueueEye(Host.NeedsTexture ? target.GetNativeTexturePtr() : IntPtr.Zero, ref eye, out queued))
                {
                    ScheduleCleanupIfPending();
                    return default(Lease);
                }
                ticket = queued;
                callback = Host.Callback;
                if (begin == null) begin = new CommandBuffer { name = "UGEVR VRS opaque" };
                if (end == null) end = new CommandBuffer { name = "UGEVR VRS restore" };
                begin.Clear();
                end.Clear();
                begin.IssuePluginEvent(callback, ticket);
                end.IssuePluginEvent(callback, ticket + 1);
                if (srp)
                {
                    if (draws == null) draws = CreateSrpDraws();
                    draws.Begin(scene, target, begin, end, callback, ticket, ignoredSibling, alreadyBegun);
                }
                else
                {
                    bool deferred = scene.actualRenderingPath == RenderingPath.DeferredShading;
                    before = deferred ? CameraEvent.BeforeGBuffer : CameraEvent.BeforeForwardOpaque;
                    after = deferred ? CameraEvent.AfterGBuffer : CameraEvent.AfterForwardOpaque;
                    camera = scene;
                    attachedExtended = extendedBuiltIn;
                    // Install every restoration point first so setup failure cannot leave an unmatched begin.
                    camera.AddCommandBuffer(after, end);
                    if (deferred) camera.AddCommandBuffer(CameraEvent.AfterLighting, end);
                    if (attachedExtended)
                    {
                        camera.AddCommandBuffer(CameraEvent.AfterImageEffectsOpaque, end);
                        camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, end);
                        camera.AddCommandBuffer(CameraEvent.AfterImageEffects, end);
                    }
                    camera.AddCommandBuffer(before, begin);
                    if (deferred) camera.AddCommandBuffer(CameraEvent.BeforeLighting, begin);
                    if (attachedExtended)
                    {
                        camera.AddCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin);
                        camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, begin);
                        camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, begin);
                    }
                }
                return new Lease(this);
            }
            catch (Exception error)
            {
                Dispose();
                if (ticket != 0) Finish();
                warn("D3D11_VRS_UNAVAILABLE camera=" + error.Message);
                return default(Lease);
            }
        }

        void Finish()
        {
            try
            {
                if (draws != null) draws.End();
                if (camera)
                {
                    bool deferred = before == CameraEvent.BeforeGBuffer;
                    bool extended = attachedExtended;
                    Exception firstError = null;
                    try { camera.RemoveCommandBuffer(before, begin); } catch (Exception error) { firstError = error; }
                    if (deferred) { try { camera.RemoveCommandBuffer(CameraEvent.BeforeLighting, begin); } catch (Exception error) { if (firstError == null) firstError = error; } }
                    if (extended)
                    {
                        try { camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffectsOpaque, begin); } catch (Exception error) { if (firstError == null) firstError = error; }
                        try { camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, begin); } catch (Exception error) { if (firstError == null) firstError = error; }
                        try { camera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, begin); } catch (Exception error) { if (firstError == null) firstError = error; }
                    }
                    try { camera.RemoveCommandBuffer(after, end); } catch (Exception error) { if (firstError == null) firstError = error; }
                    if (deferred) { try { camera.RemoveCommandBuffer(CameraEvent.AfterLighting, end); } catch (Exception error) { if (firstError == null) firstError = error; } }
                    if (extended)
                    {
                        try { camera.RemoveCommandBuffer(CameraEvent.AfterImageEffectsOpaque, end); } catch (Exception error) { if (firstError == null) firstError = error; }
                        try { camera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, end); } catch (Exception error) { if (firstError == null) firstError = error; }
                        try { camera.RemoveCommandBuffer(CameraEvent.AfterImageEffects, end); } catch (Exception error) { if (firstError == null) firstError = error; }
                    }
                    if (firstError != null) throw firstError;
                }
            }
            finally
            {
                camera = null;
                attachedExtended = false;
                // Backup restore for skipped camera stages or a throwing render.
                GL.IssuePluginEvent(callback, ticket + 2);
                ticket = 0;
                if (disposed) Release();
            }
        }

        public void Dispose()
        {
            disposed = true;
            if (ticket == 0) Release();
        }

        void Release()
        {
            IntPtr cleanupCb = callback != IntPtr.Zero ? callback : Host.LastCallback;
            Host.Dispose();
            if (cleanupCb != IntPtr.Zero && Host.IsCleanupPending)
            {
                pendingCleanupHost = Host;
                pendingCleanupCallback = cleanupCb;
                GL.IssuePluginEvent(cleanupCb, D3D11NvapiVrsBridge.CleanupEventId);
            }
            if (draws != null) { draws.Dispose(); draws = null; }
            if (begin != null) { begin.Release(); begin = null; }
            if (end != null) { end.Release(); end = null; }
        }

        void ScheduleCleanupIfPending()
        {
            IntPtr cleanupCb = callback != IntPtr.Zero ? callback : Host.LastCallback;
            if (cleanupCb != IntPtr.Zero && Host.IsCleanupPending)
            {
                pendingCleanupHost = Host;
                pendingCleanupCallback = cleanupCb;
                GL.IssuePluginEvent(cleanupCb, D3D11NvapiVrsBridge.CleanupEventId);
            }
        }

        internal static void PumpPendingCleanup()
        {
            if (pendingCleanupCallback == IntPtr.Zero) return;
            if (pendingCleanupHost == null || !pendingCleanupHost.IsCleanupPending)
            {
                pendingCleanupHost = null;
                pendingCleanupCallback = IntPtr.Zero;
                return;
            }
            GL.IssuePluginEvent(pendingCleanupCallback, D3D11NvapiVrsBridge.CleanupEventId);
        }
    }
}
