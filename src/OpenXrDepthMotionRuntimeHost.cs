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
        // returns non-null.
        public IDisposable D3D12SubmitQueueLease;
        public bool DepthExtensionEnabled;
        public bool SpaceWarpExtensionEnabled;
        public uint ExpectedWidth;
        public uint ExpectedHeight;
        public uint MinSceneDrawCalls;
    }

    // Opt-in, fail-closed managed runtime host for OpenXrDepthMotionBridge.
    // Disabled by default (UGEVR_OPENXR_DEPTH_SUBMIT=1): performs zero P/Invokes
    // and zero allocations when disabled, refuses startup with an explicit
    // diagnostic when native device or OpenXR depth extension prerequisites are
    // absent, polls diagnostics with 0 B steady-state allocations when active, and
    // preserves draining state across retryable TryShutdown() calls.
    public sealed class OpenXrDepthMotionRuntimeHost
    {
        private readonly OpenXrDepthMotionBridge bridge;
        private readonly OpenXrDepthBackendApi backendApi;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;
        private IntPtr retainedD3D12SubmitQueue;
        private IDisposable retainedD3D12SubmitQueueLease;
        private OpenXrDepthSubmitDiagnostics lastDiagnostics;
        private bool active;
        private bool draining;
        private bool stopped;
        private bool faultLogged;

        private OpenXrDepthMotionRuntimeHost(
            OpenXrDepthMotionBridge activeBridge,
            OpenXrDepthBackendApi api,
            IntPtr d3d12SubmitQueue,
            IDisposable d3d12SubmitQueueLease,
            Action<string> infoLogger,
            Action<string> warningLogger)
        {
            bridge = activeBridge;
            backendApi = api;
            retainedD3D12SubmitQueue = api == OpenXrDepthBackendApi.D3D12 ? d3d12SubmitQueue : IntPtr.Zero;
            retainedD3D12SubmitQueueLease = api == OpenXrDepthBackendApi.D3D12 ? d3d12SubmitQueueLease : null;
            logInfo = infoLogger;
            logWarning = warningLogger;
            active = true;
            draining = false;
            stopped = false;
            faultLogged = false;
        }

        public static OpenXrDepthMotionRuntimeHost TryStart(
            bool optInEnabled,
            OpenXrDepthMotionPrerequisites prerequisites,
            IOpenXrDepthMotionAbiTransport customTransport,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;

            if (!prerequisites.DepthExtensionEnabled)
            {
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DISABLED reason=missing_depth_extension backend=" +
                        prerequisites.BackendApi);
                }
                return null;
            }

            if (prerequisites.BackendApi != OpenXrDepthBackendApi.D3D11 &&
                prerequisites.BackendApi != OpenXrDepthBackendApi.D3D12)
            {
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DISABLED reason=unsupported_backend backend=" +
                        prerequisites.BackendApi);
                }
                return null;
            }

            if (prerequisites.NativeDevice == IntPtr.Zero)
            {
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DISABLED reason=missing_native_device backend=" +
                        prerequisites.BackendApi);
                }
                return null;
            }

            if (prerequisites.BackendApi == OpenXrDepthBackendApi.D3D12 &&
                prerequisites.D3D12SubmitQueue == IntPtr.Zero)
            {
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DISABLED reason=missing_d3d12_submit_queue backend=" +
                        prerequisites.BackendApi);
                }
                return null;
            }

            if (prerequisites.BackendApi == OpenXrDepthBackendApi.D3D12 &&
                prerequisites.D3D12SubmitQueueLease == null)
            {
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DISABLED reason=missing_d3d12_submit_queue_lease backend=" +
                        prerequisites.BackendApi);
                }
                return null;
            }

            var bridge = new OpenXrDepthMotionBridge(true, customTransport);
            var cfg = new OpenXrDepthSubmitConfig
            {
                Enabled = 1u,
                DepthExtensionEnabled = 1u,
                SpaceWarpExtensionEnabled = prerequisites.SpaceWarpExtensionEnabled ? 1u : 0u,
                ExpectedWidth = prerequisites.ExpectedWidth,
                ExpectedHeight = prerequisites.ExpectedHeight,
                MinSceneDrawCalls = prerequisites.MinSceneDrawCalls,
            };

            bool ok = prerequisites.BackendApi == OpenXrDepthBackendApi.D3D11
                ? bridge.InitializeD3D11(prerequisites.NativeDevice, ref cfg)
                : bridge.InitializeD3D12(prerequisites.NativeDevice, ref cfg);

            if (!ok)
            {
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DISABLED reason=" + MapFailureReason(bridge.LastStatus) +
                        " backend=" + prerequisites.BackendApi +
                        " status=" + bridge.LastStatus);
                }
                return null;
            }

            if (logInfo != null)
            {
                logInfo("OPENXR_DEPTH_SUBMIT_ENABLED backend=" + prerequisites.BackendApi +
                    " depth=1 spaceWarp=" + (prerequisites.SpaceWarpExtensionEnabled ? "1" : "0"));
            }

            return new OpenXrDepthMotionRuntimeHost(
                bridge,
                prerequisites.BackendApi,
                prerequisites.D3D12SubmitQueue,
                prerequisites.D3D12SubmitQueueLease,
                logInfo,
                logWarning);
        }

        public bool Active { get { return active; } }
        public bool Draining { get { return draining; } }
        public bool Stopped { get { return stopped; } }
        public int LastStatus { get { return bridge.LastStatus; } }
        public OpenXrDepthBackendApi BackendApi { get { return backendApi; } }
        public IntPtr RetainedD3D12SubmitQueue { get { return retainedD3D12SubmitQueue; } }
        public bool HasRetainedD3D12QueueLease { get { return retainedD3D12SubmitQueueLease != null; } }
        public OpenXrDepthSubmitDiagnostics LastDiagnostics { get { return lastDiagnostics; } }

        // Zero-allocation steady-state tick when active or inactive.
        public bool Tick()
        {
            if (!active || draining) return false;
            if (bridge.TryReadDiagnostics(out lastDiagnostics))
            {
                return true;
            }

            if (!bridge.Available)
            {
                active = false;
                if (!faultLogged)
                {
                    faultLogged = true;
                    if (logWarning != null)
                    {
                        logWarning("OPENXR_DEPTH_SUBMIT_FAULT reason=bridge_unavailable backend=" +
                            backendApi + " status=" + bridge.LastStatus);
                    }
                }
            }
            return false;
        }

        // Retryable shutdown using the retained D3D12 submit queue (or IntPtr.Zero for D3D11).
        public bool TryShutdown(uint timeoutMs, string reason)
        {
            return TryShutdown(retainedD3D12SubmitQueue, timeoutMs, reason);
        }

        // Retryable shutdown. Quiesces active polling immediately; for D3D12,
        // always resolves to the retained submit queue (never passing IntPtr.Zero)
        // and clears the retained queue only after proven drain completion.
        public bool TryShutdown(IntPtr d3d12SubmitQueue, uint timeoutMs, string reason)
        {
            if (stopped) return true;
            active = false;

            IntPtr effectiveQueue = IntPtr.Zero;
            if (backendApi == OpenXrDepthBackendApi.D3D12)
            {
                effectiveQueue = d3d12SubmitQueue != IntPtr.Zero ? d3d12SubmitQueue : retainedD3D12SubmitQueue;
                if (effectiveQueue == IntPtr.Zero)
                {
                    draining = true;
                    if (logWarning != null)
                    {
                        logWarning("OPENXR_DEPTH_SUBMIT_DRAIN_INCOMPLETE reason=" + (reason ?? "shutdown") +
                            " backend=" + backendApi +
                            " status=" + OpenXrDepthMotionBridge.StatusDrainIncomplete);
                    }
                    return false;
                }
            }

            if (bridge.TryShutdown(effectiveQueue, timeoutMs))
            {
                draining = false;
                stopped = true;
                ReleaseRetainedQueueLease();
                if (logInfo != null)
                {
                    logInfo("OPENXR_DEPTH_SUBMIT_STOPPED reason=" + (reason ?? "shutdown") +
                        " backend=" + backendApi +
                        " frames=" + lastDiagnostics.FramesPrepared +
                        " depth=" + lastDiagnostics.DepthSubmissions +
                        " spaceWarp=" + lastDiagnostics.SpaceWarpSubmissions);
                }
                return true;
            }

            // Preserve queue custody and retry state on ANY failed shutdown unless
            // native diagnostics explicitly confirm zero pending/quarantined work
            // and an inactive backend.
            OpenXrDepthSubmitDiagnostics confirmDiag;
            if (bridge.TryReadDiagnostics(out confirmDiag) &&
                confirmDiag.Active == 0u &&
                confirmDiag.HasUnprovenGpuWork == 0u &&
                confirmDiag.InFlightCopyResources == 0UL)
            {
                lastDiagnostics = confirmDiag;
                draining = false;
                stopped = true;
                ReleaseRetainedQueueLease();
                if (logInfo != null)
                {
                    logInfo("OPENXR_DEPTH_SUBMIT_STOPPED_CONFIRMED_IDLE reason=" + (reason ?? "shutdown") +
                        " backend=" + backendApi +
                        " status=" + bridge.LastStatus);
                }
                return true;
            }

            draining = true;
            if (logWarning != null)
            {
                logWarning("OPENXR_DEPTH_SUBMIT_DRAIN_INCOMPLETE reason=" + (reason ?? "shutdown") +
                    " backend=" + backendApi +
                    " status=" + bridge.LastStatus);
            }
            return false;
        }

        private void ReleaseRetainedQueueLease()
        {
            retainedD3D12SubmitQueue = IntPtr.Zero;
            IDisposable lease = retainedD3D12SubmitQueueLease;
            retainedD3D12SubmitQueueLease = null;
            if (lease != null)
            {
                lease.Dispose();
            }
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
