using System;

namespace Ugevr
{
    public enum OpenXrDepthBackendApi : uint
    {
        Unknown = 0u,
        D3D11 = 1u,
        D3D12 = 2u,
    }

    public struct OpenXrDepthMotionPrerequisites
    {
        public OpenXrDepthBackendApi BackendApi;
        public IntPtr NativeDevice;
        public IntPtr D3D12SubmitQueue;
        // Required for D3D12: explicit COM refcount / owner custody lease keeping
        // D3D12SubmitQueue alive until OpenXrDepthMotionRuntimeHost proves drain
        // completion. Ownership transfers to the returned host ONLY when TryStart
        // or TryStartSession returns non-null.
        public IDisposable D3D12SubmitQueueLease;
        public bool DepthExtensionEnabled;
        public bool SpaceWarpExtensionEnabled;
        public uint ExpectedWidth;
        public uint ExpectedHeight;
        public uint MinSceneDrawCalls;
        // Session-provider binding handles (required by TryStartSession).
        public ulong XrSession;
        public ulong DepthSwapchain;
        public ulong MotionSwapchain;
    }

    // Opt-in, fail-closed managed runtime host for OpenXrDepthMotionBridge.
    // Disabled by default (UGEVR_OPENXR_DEPTH_SUBMIT=1): performs zero P/Invokes
    // and zero allocations when disabled, refuses startup with an explicit
    // diagnostic when native device, session, swapchain, or OpenXR depth extension
    // prerequisites are absent, polls diagnostics & assembles projection layers
    // with 0 B steady-state allocations when active, and preserves D3D12 queue
    // custody + draining state across retryable TryShutdown() calls.
    public sealed class OpenXrDepthMotionRuntimeHost
    {
        private readonly OpenXrDepthMotionBridge bridge;
        private readonly OpenXrDepthBackendApi backendApi;
        private readonly bool sessionMode;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;
        DepthSubmitQueue coordinatorQueue;
        OpenXrDepthSubmitDiagnostics lastDiagnostics;
        GpuFeatureLifetime lifetime;

        OpenXrDepthMotionRuntimeHost(OpenXrDepthMotionBridge bridge, in OpenXrDepthMotionPrerequisites options,
            bool session, Action<string> info, Action<string> warn)
        {
            this.bridge = bridge;
            backendApi = options.BackendApi;
            sessionMode = session;
            // Session binds transfer custody to the bridge instead.
            if (!session && backendApi == OpenXrDepthBackendApi.D3D12)
                coordinatorQueue.Replace(options.D3D12SubmitQueue, options.D3D12SubmitQueueLease);
            logInfo = info;
            logWarning = warn;
        }

        // Zero-cost when disabled (0 B alloc, 0 P/Invokes).
        public static bool TryDiscoverExtensions(
            bool optInEnabled,
            IntPtr xrExtensionProperties,
            uint propertyCount,
            IOpenXrDepthMotionAbiTransport customTransport,
            out OpenXrDepthExtensionSupport support)
        {
            support = default(OpenXrDepthExtensionSupport);
            if (!optInEnabled) return false;
            var probe = new OpenXrDepthMotionBridge(true, customTransport);
            return probe.TryDiscoverExtensions(xrExtensionProperties, propertyCount, out support);
        }

        public static OpenXrDepthMotionRuntimeHost TryStart(bool optInEnabled,
            OpenXrDepthMotionPrerequisites prerequisites, IOpenXrDepthMotionAbiTransport customTransport,
            Action<string> logInfo, Action<string> logWarning) =>
            optInEnabled ? Start(prerequisites, false, customTransport, logInfo, logWarning) : null;

        public static OpenXrDepthMotionRuntimeHost TryStartSession(bool optInEnabled,
            OpenXrDepthMotionPrerequisites prerequisites, IOpenXrDepthMotionAbiTransport customTransport,
            Action<string> logInfo, Action<string> logWarning) =>
            optInEnabled ? Start(prerequisites, true, customTransport, logInfo, logWarning) : null;

        static string MissingRequirement(in OpenXrDepthMotionPrerequisites options, bool session)
        {
            if (!options.DepthExtensionEnabled) return "missing_depth_extension";
            bool d3d12 = options.BackendApi == OpenXrDepthBackendApi.D3D12;
            if (!d3d12 && options.BackendApi != OpenXrDepthBackendApi.D3D11) return "unsupported_backend";
            if (options.NativeDevice == IntPtr.Zero) return "missing_native_device";
            if (d3d12 && options.D3D12SubmitQueue == IntPtr.Zero) return "missing_d3d12_submit_queue";
            if (d3d12 && options.D3D12SubmitQueueLease == null) return "missing_d3d12_submit_queue_lease";
            if (session && options.XrSession == 0) return "missing_xr_session";
            if (session && options.DepthSwapchain == 0) return "missing_depth_swapchain";
            return null;
        }

        static OpenXrDepthMotionRuntimeHost Start(in OpenXrDepthMotionPrerequisites options, bool session,
            IOpenXrDepthMotionAbiTransport transport, Action<string> info, Action<string> warn)
        {
            var missing = MissingRequirement(options, session);
            if (missing != null)
            {
                GpuFeatureLifetime.SafeLog(warn, "OPENXR_DEPTH_SUBMIT_DISABLED reason=" + missing + " backend=" + options.BackendApi);
                return null;
            }

            bool spaceWarp = options.SpaceWarpExtensionEnabled && (!session || options.MotionSwapchain != 0);
            var bridge = new OpenXrDepthMotionBridge(true, transport);
            bool d3d11 = options.BackendApi == OpenXrDepthBackendApi.D3D11;
            bool ok;
            if (session)
            {
                var binding = new OpenXrDepthSessionBinding
                {
                    OptInEnabled = 1, DepthExtensionEnabled = 1, SpaceWarpExtensionEnabled = spaceWarp ? 1u : 0u,
                    ExpectedWidth = options.ExpectedWidth, ExpectedHeight = options.ExpectedHeight,
                    MinSceneDrawCalls = options.MinSceneDrawCalls, XrSession = options.XrSession,
                    DepthSwapchain = options.DepthSwapchain, MotionSwapchain = spaceWarp ? options.MotionSwapchain : 0
                };
                ok = d3d11 ? bridge.SessionBindD3D11(options.NativeDevice, ref binding)
                    : bridge.SessionBindD3D12(options.NativeDevice, options.D3D12SubmitQueue, options.D3D12SubmitQueueLease, ref binding);
            }
            else
            {
                var config = new OpenXrDepthSubmitConfig
                {
                    Enabled = 1, DepthExtensionEnabled = 1, SpaceWarpExtensionEnabled = spaceWarp ? 1u : 0u,
                    ExpectedWidth = options.ExpectedWidth, ExpectedHeight = options.ExpectedHeight,
                    MinSceneDrawCalls = options.MinSceneDrawCalls
                };
                ok = d3d11 ? bridge.InitializeD3D11(options.NativeDevice, ref config)
                    : bridge.InitializeD3D12(options.NativeDevice, ref config);
            }
            if (!ok)
            {
                GpuFeatureLifetime.SafeLog(warn, "OPENXR_DEPTH_SUBMIT_DISABLED reason=" + MapFailureReason(bridge.LastStatus) +
                    " backend=" + options.BackendApi + " status=" + bridge.LastStatus);
                return null;
            }

            var host = new OpenXrDepthMotionRuntimeHost(bridge, options, session, info, warn);
            GpuFeatureLifetime.SafeLog(info, (session ? "OPENXR_DEPTH_SUBMIT_SESSION_ENABLED" : "OPENXR_DEPTH_SUBMIT_ENABLED") +
                " backend=" + options.BackendApi + " depth=1 spaceWarp=" + (spaceWarp ? "1" : "0"));
            return host;
        }

        public bool Active => lifetime.Active;
        public bool Draining => lifetime.Draining;
        public bool Stopped => lifetime.Stopped;
        public bool SessionMode => sessionMode;
        public int LastStatus => bridge.LastStatus;
        public OpenXrDepthBackendApi BackendApi => backendApi;
        public IntPtr RetainedD3D12SubmitQueue => sessionMode ? bridge.RetainedSessionD3D12Queue : coordinatorQueue.Pointer;
        public bool HasRetainedD3D12QueueLease => sessionMode ? bridge.HasRetainedSessionD3D12QueueLease : coordinatorQueue.Retained;
        public OpenXrDepthSubmitDiagnostics LastDiagnostics => lastDiagnostics;

        // Reused projection views need stale provider-owned nodes detached
        // even after the host stops accepting frame work.
        bool CanAssemble(OpenXrDepthBackendApi api, IntPtr views)
        {
            if (!sessionMode || backendApi != api) return false;
            if (Active) return true;
            if (api == OpenXrDepthBackendApi.D3D11) bridge.TryDetachSessionD3D11Layers(views);
            else bridge.TryDetachSessionD3D12Layers(views);
            return false;
        }

        public bool TryAssembleD3D11Layers(ref OpenXrDepthD3D11AssembleInput input, IntPtr projectionViews2,
            out OpenXrDepthAttachResult result)
        {
            result = default;
            return CanAssemble(OpenXrDepthBackendApi.D3D11, projectionViews2) &&
                bridge.TrySessionAssembleD3D11Layers(ref input, projectionViews2, out result);
        }

        public bool TryAssembleD3D12Layers(ulong activeSession, ulong frameGeneration, ulong frameNumber,
            long displayTime, IntPtr projectionViews2, out OpenXrDepthAttachResult result)
        {
            result = default;
            return CanAssemble(OpenXrDepthBackendApi.D3D12, projectionViews2) &&
                bridge.TrySessionAssembleD3D12Layers(activeSession, frameGeneration, frameNumber, displayTime, projectionViews2, out result);
        }

        public bool Tick()
        {
            if (!Active) return false;
            if (bridge.ReadDiagnostics(sessionMode, out lastDiagnostics)) return true;
            if (!bridge.Available && lifetime.Fault() && logWarning != null)
                GpuFeatureLifetime.SafeLog(logWarning, "OPENXR_DEPTH_SUBMIT_FAULT reason=bridge_unavailable backend=" +
                    backendApi + " status=" + LastStatus);
            return false;
        }

        public bool TryShutdown(uint timeoutMs, string reason) => TryShutdown(IntPtr.Zero, timeoutMs, reason);

        public bool TryShutdown(IntPtr d3d12SubmitQueue, uint timeoutMs, string reason)
        {
            if (!lifetime.BeginShutdown()) return Stopped;
            bool released = false;
            try
            {
                IntPtr queue = IntPtr.Zero;
                if (backendApi == OpenXrDepthBackendApi.D3D12)
                    queue = d3d12SubmitQueue != IntPtr.Zero ? d3d12SubmitQueue : RetainedD3D12SubmitQueue;

                reason = reason ?? "shutdown";
                bool missing = backendApi == OpenXrDepthBackendApi.D3D12 && queue == IntPtr.Zero;
                if (missing || !bridge.Shutdown(sessionMode, queue, timeoutMs, true, out var idle))
                {
                    GpuFeatureLifetime.SafeLog(logWarning, "OPENXR_DEPTH_SUBMIT_DRAIN_INCOMPLETE reason=" + reason +
                        " backend=" + backendApi + " status=" + (missing ? OpenXrDepthMotionBridge.StatusDrainIncomplete : LastStatus));
                    return false;
                }

                released = true;
                if (sessionMode) bridge.ReleaseSessionQueue();
                else coordinatorQueue.Replace();
                if (idle.HasValue && !sessionMode)
                {
                    lastDiagnostics = idle.Value;
                    GpuFeatureLifetime.SafeLog(logInfo, "OPENXR_DEPTH_SUBMIT_STOPPED_CONFIRMED_IDLE reason=" + reason +
                        " backend=" + backendApi + " status=" + LastStatus);
                }
                else
                    GpuFeatureLifetime.SafeLog(logInfo, "OPENXR_DEPTH_SUBMIT_STOPPED reason=" + reason +
                        " backend=" + backendApi + " frames=" + lastDiagnostics.FramesPrepared +
                        " depth=" + lastDiagnostics.DepthSubmissions + " spaceWarp=" + lastDiagnostics.SpaceWarpSubmissions);
                return true;
            }
            finally { lifetime.FinishShutdown(released); }
        }

        private static string MapFailureReason(int status)
        {
            switch (status)
            {
                case OpenXrDepthMotionBridge.StatusBridgeUnavailable: return "bridge_unavailable";
                case OpenXrDepthMotionBridge.StatusUnsupportedVersion: return "abi_version_mismatch";
                case OpenXrDepthMotionBridge.StatusStructSizeMismatch: return "struct_size_mismatch";
                case OpenXrDepthMotionBridge.StatusDrainIncomplete: return "drain_incomplete";
                default: return "init_failed";
            }
        }
    }
}
