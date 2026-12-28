using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    public struct D3D12FoveatedVrsPrerequisites
    {
        public IntPtr D3D12Device;
        // 1 = Conservative, 2 = Balanced, 3 = Performance (0 = Off).
        public uint Preset;
        public bool EyeGazeExtensionAdvertised;
        public bool EyeGazeSystemSupported;
        public bool EyeGazeActive;
        public bool UseCapabilitiesOverride;
        public bool OverrideTier2Supported;
        public bool OverrideAdditionalRatesSupported;
        public uint OverrideTileSize;
    }

    // Opt-in, fail-closed managed runtime host for D3D12FoveatedVrsBridge.
    // Disabled by default. Performs zero P/Invokes and 0 B
    // allocations when disabled, refuses startup with an explicit diagnostic when
    // D3D12 device or Tier-2 VRS prerequisites are absent, rejects D3D12's
    // UINT64_MAX device-removed fence sentinel, executes per-eye Prepare/Bind/Notify
    // with 0 B steady-state allocations, and preserves draining custody across
    // retryable TryShutdown() calls.
    public sealed class D3D12FoveatedVrsRuntimeHost
    {
        private readonly D3D12FoveatedVrsBridge bridge;
        private readonly IntPtr d3d12Device;
        private readonly Func<IntPtr, int> addRefDevice;
        private readonly Func<IntPtr, int> releaseDevice;
        private readonly Action<string> logInfo;
        private readonly Action<string> logWarning;
        private D3D12VrsInitConfig initConfig;
        private D3D12VrsDiagnostics lastDiagnostics;
        private ulong lastCompletedFence;
        private uint activePolicyPreset;
        private bool policySuspended;
        private bool active;
        private bool draining;
        private bool stopped;
        private bool faultLogged;

        private D3D12FoveatedVrsRuntimeHost(
            D3D12FoveatedVrsBridge activeBridge,
            IntPtr device,
            Func<IntPtr, int> deviceAddRef,
            Func<IntPtr, int> deviceRelease,
            D3D12VrsInitConfig activeInitConfig,
            D3D12VrsDiagnostics initialDiagnostics,
            bool startActive,
            Action<string> infoLogger,
            Action<string> warningLogger)
        {
            bridge = activeBridge;
            d3d12Device = device;
            addRefDevice = deviceAddRef;
            releaseDevice = deviceRelease;
            initConfig = activeInitConfig;
            lastDiagnostics = initialDiagnostics;
            lastCompletedFence = 0UL;
            activePolicyPreset = activeInitConfig.Preset;
            logInfo = infoLogger;
            logWarning = warningLogger;
            active = startActive;
            draining = !startActive;
            stopped = false;
            faultLogged = false;
        }

        // OpenVR route startup gate used by Injector.cs: strictly zero-cost when
        // disabled (0 B alloc, 0 P/Invokes), refuses non-D3D12 graphics APIs cleanly
        // with an explicit diagnostic before touching native code, and delegates to
        // TryStart() when running on D3D12.
        public static D3D12FoveatedVrsRuntimeHost TryStartForOpenVrRoute(
            bool optInEnabled,
            bool isDirect3D12,
            IntPtr d3d12Device,
            uint preset,
            ID3D12FoveatedVrsAbiTransport customTransport,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;

            if (!isDirect3D12)
            {
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DISABLED reason=non_d3d12_graphics_api route=openvr preset=" + preset);
                }
                return null;
            }

            var prerequisites = new D3D12FoveatedVrsPrerequisites
            {
                D3D12Device = d3d12Device,
                Preset = preset,
            };
            return TryStart(true, prerequisites, customTransport, logInfo, logWarning);
        }

        public static D3D12FoveatedVrsRuntimeHost TryStartConfigured(
            FoveatedRenderingPreset configured, D3D12FoveatedVrsPrerequisites prerequisites,
            ID3D12FoveatedVrsAbiTransport customTransport, Action<string> logInfo, Action<string> logWarning,
            Func<string, string> getEnv = null, bool openXrEyeTracked = false)
        {
            prerequisites.Preset = (uint)FoveatedRenderingConfig.Resolve(configured, true, getEnv);
            if (openXrEyeTracked && prerequisites.Preset != 0)
            {
                // Call after the OpenXR start event. A successfully created action
                // implies both the negotiated extension and system support.
                bool available = false;
                try { available = UgevrOpenXrGazeAvailable() != 0; }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
                prerequisites.EyeGazeActive = prerequisites.EyeGazeExtensionAdvertised =
                    prerequisites.EyeGazeSystemSupported = available;
            }
            return TryStart(prerequisites.Preset != 0, prerequisites, customTransport, logInfo, logWarning);
        }

        public static D3D12FoveatedVrsRuntimeHost TryStart(
            bool optInEnabled,
            D3D12FoveatedVrsPrerequisites prerequisites,
            ID3D12FoveatedVrsAbiTransport customTransport,
            Action<string> logInfo,
            Action<string> logWarning,
            Func<IntPtr, int> addRefDevice = null,
            Func<IntPtr, int> releaseDevice = null)
        {
            if (!optInEnabled) return null;

            if ((addRefDevice == null) != (releaseDevice == null))
            {
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DISABLED reason=unbalanced_device_ref_callbacks preset=" + prerequisites.Preset);
                }
                return null;
            }

            Func<IntPtr, int> resolvedAddRef = addRefDevice ?? (customTransport == null ? (Func<IntPtr, int>)System.Runtime.InteropServices.Marshal.AddRef : null);
            Func<IntPtr, int> resolvedRelease = releaseDevice ?? (customTransport == null ? (Func<IntPtr, int>)System.Runtime.InteropServices.Marshal.Release : null);

            if (prerequisites.Preset == 0u || prerequisites.Preset > 3u)
            {
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DISABLED reason=invalid_preset preset=" + prerequisites.Preset);
                }
                return null;
            }

            if (prerequisites.D3D12Device == IntPtr.Zero)
            {
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DISABLED reason=missing_d3d12_device preset=" + prerequisites.Preset);
                }
                return null;
            }

            var bridge = new D3D12FoveatedVrsBridge(true, customTransport);
            var cfg = new D3D12VrsInitConfig
            {
                Preset = prerequisites.Preset,
                EyeGazeExtensionAdvertised = prerequisites.EyeGazeExtensionAdvertised ? 1u : 0u,
                EyeGazeSystemSupported = prerequisites.EyeGazeSystemSupported ? 1u : 0u,
                EyeGazeActive = prerequisites.EyeGazeActive ? 1u : 0u,
                UseCapabilitiesOverride = prerequisites.UseCapabilitiesOverride ? 1u : 0u,
                OverrideTier2Supported = prerequisites.OverrideTier2Supported ? 1u : 0u,
                OverrideAdditionalRatesSupported = prerequisites.OverrideAdditionalRatesSupported ? 1u : 0u,
                OverrideTileSize = prerequisites.OverrideTileSize,
            };

            if (!bridge.Initialize(prerequisites.D3D12Device, ref cfg))
            {
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DISABLED reason=" + MapFailureReason(bridge.LastStatus) +
                        " status=" + bridge.LastStatus);
                }
                return null;
            }

            D3D12VrsDiagnostics initialDiag;
            if (!bridge.TryReadDiagnostics(out initialDiag) || initialDiag.Active == 0u)
            {
                bool cleaned = bridge.TryShutdown(0UL);
                if (cleaned || !bridge.OwnsNativeState)
                {
                    if (logWarning != null)
                    {
                        logWarning("D3D12_VRS_DISABLED reason=tier2_unsupported status=" + bridge.LastStatus);
                    }
                    return null;
                }

                // Post-init cleanup failed while the bridge still holds process-wide
                // native ownership: return a quiesced Draining host so the caller can
                // retry TryShutdown() and release ownership cleanly.
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DRAIN_INCOMPLETE reason=startup_cleanup_failed status=" + bridge.LastStatus);
                }
                return new D3D12FoveatedVrsRuntimeHost(bridge, prerequisites.D3D12Device, resolvedAddRef, resolvedRelease, cfg, initialDiag, false, logInfo, logWarning);
            }

            if (logInfo != null)
            {
                logInfo("D3D12_VRS_ENABLED preset=" + prerequisites.Preset +
                    " tileSize=" + initialDiag.TileSize +
                    " eyeGaze=" + (initialDiag.EyeGazeActive != 0u ? "1" : "0"));
            }

            return new D3D12FoveatedVrsRuntimeHost(bridge, prerequisites.D3D12Device, resolvedAddRef, resolvedRelease, cfg, initialDiag, true, logInfo, logWarning);
        }

        public bool Active { get { return active; } }
        public bool Draining { get { return draining; } }
        public bool Stopped { get { return stopped; } }
        public bool PolicySuspended { get { return policySuspended; } }
        public uint ActivePolicyPreset { get { return policySuspended ? 0u : activePolicyPreset; } }
        public int LastStatus { get { return bridge.LastStatus; } }
        public ulong LastCompletedFence { get { return lastCompletedFence; } }
        public D3D12VrsDiagnostics LastDiagnostics { get { return lastDiagnostics; } }

        // Applies a dynamic foveation policy preset (0 = Disabled/Suspended, 1 = Subtle/Conservative,
        // 2 = Balanced, 3 = Aggressive/Performance) to the active D3D12 VRS host.
        // Contract is preset-only (native UgevrD3D12FoveatedVrs ABI v1 selects shading-rate radii
        // internally from D3D12VrsInitConfig.Preset):
        // - Preset 0 suspends PrepareEye()/BindEye() and invalidates both eye SRIs.
        // - Switching between native presets 1..3 checks that zero GPU resources are in flight
        //   (returning false so the caller retries cleanly after fence retirement) and re-initializes
        //   the native VRS bridge at the new preset so the next PrepareEye() generates the new SRI.
        public bool TryApplyPolicyTier(uint targetPreset)
        {
            if (!active || draining || stopped || targetPreset > 3u)
                return false;

            if (targetPreset == 0u)
            {
                policySuspended = true;
                activePolicyPreset = 0u;
                bridge.InvalidateEye(0u);
                bridge.InvalidateEye(1u);
                return true;
            }

            if (targetPreset == initConfig.Preset)
            {
                if (!bridge.InvalidateEye(0u) || !bridge.InvalidateEye(1u))
                    return false;
                policySuspended = false;
                activePolicyPreset = targetPreset;
                return true;
            }

            D3D12VrsDiagnostics diag;
            if (!bridge.TryReadDiagnostics(out diag) || diag.InFlightResources != 0UL)
                return false;

            // Hold an explicit COM reference lease across TryShutdown() -> Initialize() so the
            // native uploader releasing its ComPtr<ID3D12Device> cannot drop the last reference
            // and leave d3d12Device dangling during re-initialization. Balanced on every exit path.
            bool deviceRefHeld = false;
            if (addRefDevice != null && releaseDevice != null)
            {
                addRefDevice(d3d12Device);
                deviceRefHeld = true;
            }

            try
            {
                if (!bridge.TryShutdown(lastCompletedFence))
                {
                    active = false;
                    draining = true;
                    return false;
                }

                D3D12VrsInitConfig nextCfg = initConfig;
                nextCfg.Preset = targetPreset;
                if (!bridge.Initialize(d3d12Device, ref nextCfg))
                {
                    active = false;
                    draining = bridge.OwnsNativeState;
                    stopped = !bridge.OwnsNativeState;
                    return false;
                }

                D3D12VrsDiagnostics nextDiag;
                if (!bridge.TryReadDiagnostics(out nextDiag) || nextDiag.Active == 0u)
                {
                    active = false;
                    draining = bridge.OwnsNativeState;
                    stopped = !bridge.OwnsNativeState;
                    return false;
                }

                initConfig = nextCfg;
                lastDiagnostics = nextDiag;
                policySuspended = false;
                activePolicyPreset = targetPreset;
                return true;
            }
            finally
            {
                if (deviceRefHeld)
                    releaseDevice(d3d12Device);
            }
        }

        [DllImport("UgevrUnityD3D12.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int UgevrOpenXrGazeAvailable();
        [DllImport("UgevrUnityD3D12.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int UgevrReadOpenXrGaze(out OpenXrGazeSample sample);

        private EyeGazeFoveation leftGaze, rightGaze;
        private bool gazeUnavailable, legacyPackets;
        public bool EyeTrackingActive => Active && !legacyPackets && !policySuspended && (leftGaze.Tracking || rightGaze.Tracking);

        // A scene-command-list owner supplies the identity of the prediction
        // being drawn. The V5 copy-only probe never calls this path.
        public bool PrepareOpenXrEye(IntPtr list, ref D3D12VrsPrepareEyeInput input,
            ulong generation, ulong number, long displayTime, bool eyeTracked = true,
            float dirtyThreshold = FoveatedRenderingConfig.DefaultDirtyThreshold, Orientation? eyeToHead = null)
        {
            if (!active || draining || policySuspended || input.EyeIndex > 1) return false;
            OpenXrGazeSample sample = default(OpenXrGazeSample);
            if (eyeTracked && !legacyPackets && !gazeUnavailable && initConfig.EyeGazeActive != 0 &&
                initConfig.EyeGazeSystemSupported != 0 && initConfig.EyeGazeExtensionAdvertised != 0)
            {
                try { UgevrReadOpenXrGaze(out sample); }
                catch (DllNotFoundException) { gazeUnavailable = true; }
                catch (EntryPointNotFoundException) { gazeUnavailable = true; }
                catch (BadImageFormatException) { gazeUnavailable = true; }
            }
            var eye = new EyeFrustum(Math.Tan(input.FovAngleLeft), Math.Tan(input.FovAngleRight),
                Math.Tan(input.FovAngleDown), Math.Tan(input.FovAngleUp), 1, 2);
            ref EyeGazeFoveation filter = ref (input.EyeIndex == 0 ? ref leftGaze : ref rightGaze);
            filter.Update(eyeTracked, sample, generation, number, displayTime, eye, eyeToHead ?? Orientation.Identity);
            if (!legacyPackets)
            {
                filter.Apply(ref input, FoveatedRenderingConfig.Threshold(dirtyThreshold));
                if (PrepareEye(list, ref input)) return true;
                if (bridge.LastStatus != D3D12FoveatedVrsBridge.StatusUnsupportedVersion) return false;
                legacyPackets = true;
            }
            input.AbiVersion = 1;
            input.GazeValid = 0;
            return PrepareEye(list, ref input);
        }

        // Zero-allocation steady-state per-eye SRI preparation.
        public bool PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
        {
            if (!active || draining || policySuspended) return false;
            return bridge.PrepareEye(d3d12CmdList, ref input);
        }

        // Zero-allocation steady-state per-eye pass binding.
        public bool BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
        {
            if (!active || draining || policySuspended) return false;
            return bridge.BindEye(d3d12CmdList5, eyeIndex, passKind, drawCompletionFenceValue);
        }

        // Zero-allocation steady-state fence retirement notification.
        // Explicitly rejects ulong.MaxValue (D3D12 device-removed fence sentinel).
        public bool TryNotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
        {
            remainingInFlight = 0UL;
            if (stopped) return false;
            if (!bridge.TryNotifyCompletedFence(completedFenceValue, out remainingInFlight))
            {
                return false;
            }
            if (completedFenceValue > lastCompletedFence)
            {
                lastCompletedFence = completedFenceValue;
            }
            return true;
        }

        public bool DiscardPendingEyeUpload(uint eyeIndex)
        {
            if (!active || draining) return false;
            return bridge.DiscardPendingEyeUpload(eyeIndex);
        }

        public bool InvalidateEye(uint eyeIndex)
        {
            if (!active || draining) return false;
            return bridge.InvalidateEye(eyeIndex);
        }

        // Zero-allocation steady-state diagnostics tick.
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
                        logWarning("D3D12_VRS_FAULT reason=bridge_unavailable status=" + bridge.LastStatus);
                    }
                }
            }
            return false;
        }

        // Retryable shutdown using the latest proven completed fence value.
        public bool TryShutdown(string reason)
        {
            return TryShutdown(lastCompletedFence, reason);
        }

        // Retryable shutdown: explicitly refuses ulong.MaxValue (device-removed sentinel),
        // quiesces active work immediately, and preserves Draining custody until the
        // native bridge confirms zero in-flight SRI resources.
        public bool TryShutdown(ulong completedFenceValue, string reason)
        {
            if (stopped) return true;
            active = false;

            if (completedFenceValue == D3D12FoveatedVrsBridge.DeviceRemovedFenceValue)
            {
                draining = true;
                if (logWarning != null)
                {
                    logWarning("D3D12_VRS_DRAIN_INCOMPLETE reason=" + (reason ?? "shutdown") +
                        " status=" + D3D12FoveatedVrsBridge.StatusInvalidArgument);
                }
                return false;
            }

            if (completedFenceValue > lastCompletedFence)
            {
                lastCompletedFence = completedFenceValue;
            }

            if (bridge.TryShutdown(lastCompletedFence))
            {
                draining = false;
                stopped = true;
                if (logInfo != null)
                {
                    logInfo("D3D12_VRS_STOPPED reason=" + (reason ?? "shutdown") +
                        " fence=" + lastCompletedFence);
                }
                return true;
            }

            draining = true;
            if (logWarning != null)
            {
                logWarning("D3D12_VRS_DRAIN_INCOMPLETE reason=" + (reason ?? "shutdown") +
                    " status=" + bridge.LastStatus);
            }
            return false;
        }

        private static string MapFailureReason(int status)
        {
            switch (status)
            {
                case D3D12FoveatedVrsBridge.StatusBridgeUnavailable: return "bridge_unavailable";
                case D3D12FoveatedVrsBridge.StatusUnsupportedVersion: return "abi_version_mismatch";
                case D3D12FoveatedVrsBridge.StatusStructSizeMismatch: return "struct_size_mismatch";
                case D3D12FoveatedVrsBridge.StatusInFlightWork: return "in_flight_work";
                default: return "init_failed";
            }
        }
    }
}
