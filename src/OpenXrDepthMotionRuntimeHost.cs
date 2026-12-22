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
        private OpenXrDepthSubmitDiagnostics lastDiagnostics;
        private bool active;
        private bool draining;
        private bool stopped;
        private bool faultLogged;

        private OpenXrDepthMotionRuntimeHost(
            OpenXrDepthMotionBridge activeBridge,
            OpenXrDepthBackendApi api,
            Action<string> infoLogger,
            Action<string> warningLogger)
        {
            bridge = activeBridge;
            backendApi = api;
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

            return new OpenXrDepthMotionRuntimeHost(bridge, prerequisites.BackendApi, logInfo, logWarning);
        }

        public bool Active { get { return active; } }
        public bool Draining { get { return draining; } }
        public bool Stopped { get { return stopped; } }
        public int LastStatus { get { return bridge.LastStatus; } }
        public OpenXrDepthBackendApi BackendApi { get { return backendApi; } }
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

        // Retryable shutdown. Quiesces active polling immediately; if the native
        // bridge reports StatusDrainIncomplete (-5), Draining remains true and
        // Stopped remains false so the caller can retry on subsequent teardown hooks.
        public bool TryShutdown(IntPtr d3d12SubmitQueue, uint timeoutMs, string reason)
        {
            if (stopped) return true;
            active = false;

            if (bridge.TryShutdown(d3d12SubmitQueue, timeoutMs))
            {
                draining = false;
                stopped = true;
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

            if (bridge.Draining)
            {
                draining = true;
                if (logWarning != null)
                {
                    logWarning("OPENXR_DEPTH_SUBMIT_DRAIN_INCOMPLETE reason=" + (reason ?? "shutdown") +
                        " backend=" + backendApi +
                        " status=" + bridge.LastStatus);
                }
                return false;
            }

            draining = false;
            stopped = true;
            if (logWarning != null)
            {
                logWarning("OPENXR_DEPTH_SUBMIT_STOP_FAILED reason=" + (reason ?? "shutdown") +
                    " backend=" + backendApi +
                    " status=" + bridge.LastStatus);
            }
            return false;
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
