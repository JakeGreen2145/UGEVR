using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12VrsUnityBinding
    {
        internal IntPtr Fence, Frame;
        internal int EventId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D12VrsSceneEye
    {
        internal uint Index, Width, Height, Preset;
        internal float Left, Right, Up, Down;
    }

    internal interface ID3D12VrsSceneTransport
    {
        int EnableSceneHook(ref D3D12VrsUnityBinding binding, out IntPtr callback);
        IntPtr QueueSceneEye(ref D3D12VrsSceneEye eye);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D12VrsInitConfig
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint Preset;
        public uint EyeGazeExtensionAdvertised;
        public uint EyeGazeSystemSupported;
        public uint EyeGazeActive;
        public uint UseCapabilitiesOverride;
        public uint OverrideTier2Supported;
        public uint OverrideAdditionalRatesSupported;
        public uint OverrideTileSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D12VrsPrepareEyeInput
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint EyeIndex;
        public uint RenderWidth;
        public uint RenderHeight;
        public uint GazeValid;
        public float FovAngleLeft;
        public float FovAngleRight;
        public float FovAngleUp;
        public float FovAngleDown;
        public float GazeOriX;
        public float GazeOriY;
        public float GazeOriZ;
        public float GazeOriW;
        public ulong UploadCompletionFenceValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D12VrsDiagnostics
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint Preset;
        public uint Active;
        public uint Tier2Supported;
        public uint AdditionalShadingRatesSupported;
        public uint TileSize;
        public uint EyeGazeActive;
        public uint EyePreparedLeft;
        public uint EyePreparedRight;
        public uint EyeUsedEtfrLeft;
        public uint EyeUsedEtfrRight;
        public float EstimatedShadingCostRatioLeft;
        public float EstimatedShadingCostRatioRight;
        public ulong InFlightResources;
    }

    public interface ID3D12FoveatedVrsAbiTransport
    {
        uint GetAbiVersion();
        int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config);
        int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input);
        int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue);
        int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight);
        int DiscardPendingEyeUpload(uint eyeIndex);
        int InvalidateEye(uint eyeIndex);
        int Shutdown(ulong completedFenceValue);
        int ReadDiagnostics(ref D3D12VrsDiagnostics outDiagnostics);
    }

    // Opt-in, fail-closed, net35-compatible managed P/Invoke wrapper for
    // UgevrD3D12FoveatedVrs.dll (FoveatedRendering.Mode or UGEVR_D3D12_VRS=1).
    // Performs zero P/Invokes and zero allocations when disabled, refuses
    // D3D12 device-removed fence sentinel (ulong.MaxValue), and preserves
    // draining retry state across incomplete or failed shutdowns.
    public sealed class D3D12FoveatedVrsBridge
    {
        public const string OptInEnvironmentKey = "UGEVR_D3D12_VRS";
        public const string NativeLibraryName = "UgevrD3D12FoveatedVrs";
        public const uint AbiVersion = 1u;
        public const ulong DeviceRemovedFenceValue = ulong.MaxValue;

        public const int StatusOk = 0;
        public const int StatusInvalidArgument = -1;
        public const int StatusUnsupportedVersion = -2;
        public const int StatusStructSizeMismatch = -3;
        public const int StatusNotActive = -4;
        public const int StatusInFlightWork = -5;
        public const int StatusInternalError = -6;
        public const int StatusFailed = -7;
        public const int StatusBridgeUnavailable = -8;
        internal const int StatusCommandList5Unsupported = -9;
        internal const int StatusHookFailed = -10;

        private static readonly uint InitConfigSize = (uint)Marshal.SizeOf(typeof(D3D12VrsInitConfig));
        private static readonly uint PrepareEyeSize = (uint)Marshal.SizeOf(typeof(D3D12VrsPrepareEyeInput));
        private static readonly uint DiagnosticsSize = (uint)Marshal.SizeOf(typeof(D3D12VrsDiagnostics));

        // Kept in a nested static class so the disabled path never triggers
        // lock-object allocation (0 B when UGEVR_D3D12_VRS is off).
        private static class NativeStateGate
        {
            public static readonly object SyncRoot = new object();
            public static D3D12FoveatedVrsBridge ActiveOwner;
        }

        private readonly ID3D12FoveatedVrsAbiTransport transport;
        private readonly bool useDirectPInvoke;
        NativeBridgeState state;
        private bool draining;
        private bool ownsNativeState;

        public D3D12FoveatedVrsBridge(FoveatedRenderingPreset configured)
            : this(FoveatedRenderingConfig.Resolve(configured, true) != FoveatedRenderingPreset.Off, null)
        {
        }

        public D3D12FoveatedVrsBridge()
            : this(IsEnvOptInEnabled(), PInvokeTransport.Instance)
        {
        }

        public D3D12FoveatedVrsBridge(bool optInEnabled, ID3D12FoveatedVrsAbiTransport customTransport)
        {
            state = new NativeBridgeState(optInEnabled, StatusBridgeUnavailable);
            useDirectPInvoke = customTransport == null || ReferenceEquals(customTransport, PInvokeTransport.Instance);
            transport = customTransport ?? PInvokeTransport.Instance;
        }

        public static bool IsEnvOptInEnabled()
        {
            return RuntimeSettings.OptIn(OptInEnvironmentKey);
        }

        public bool Enabled => state.Enabled;
        public bool Available => state.Available;
        public bool Draining { get { return draining; } }
        public bool OwnsNativeState { get { return ownsNativeState; } }
        public int LastStatus => state.LastStatus;

        public bool TryGetAbiVersion(out uint version)
        {
            version = 0u;
            if (!Available) return false;
            try
            {
                version = transport.GetAbiVersion();
                return state.Record(version == AbiVersion ? StatusOk : StatusUnsupportedVersion);
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        public bool Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config)
        {
            if (!Available || draining) return false;

            lock (NativeStateGate.SyncRoot)
            {
                if (!Available || draining) return false;
                if (NativeStateGate.ActiveOwner != null && !ReferenceEquals(NativeStateGate.ActiveOwner, this))
                {
                    return state.Record(StatusInFlightWork);
                }

                bool previouslyOwned = ReferenceEquals(NativeStateGate.ActiveOwner, this);
                NativeStateGate.ActiveOwner = this;
                ownsNativeState = true;

                uint nativeVersion;
                if (!TryGetAbiVersion(out nativeVersion))
                {
                    if (!previouslyOwned) ReleaseOwnershipLocked();
                    return false;
                }

                config.StructSize = InitConfigSize;
                config.AbiVersion = AbiVersion;
                try
                {
                    if (state.Record(transport.Initialize(d3d12Device, ref config)))
                    {
                        if (config.Preset == 0u) ReleaseOwnershipLocked();
                        return true;
                    }
                    if (LastStatus == StatusInFlightWork)
                    {
                        draining = true;
                        return false;
                    }
                    if (!previouslyOwned) ReleaseOwnershipLocked();
                    return false;
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { state.MarkUnavailable(); if (!previouslyOwned) ReleaseOwnershipLocked(); return false; }
            }
        }

        // Keep the gate locked through the native call. Cleanup may retire
        // pending work during drain, but only the current owner can submit it.
        bool CanCallLocked(bool cleanup = false)
        {
            if (!Available || (!cleanup && draining)) return false;
            return ReferenceEquals(NativeStateGate.ActiveOwner, this) || state.Record(StatusNotActive);
        }

        internal bool EnableSceneHook(ref D3D12VrsUnityBinding binding, out IntPtr callback)
        {
            callback = IntPtr.Zero;
            if (!Available || binding.Fence == IntPtr.Zero || binding.Frame == IntPtr.Zero || binding.EventId < 0)
                return false;
            lock (NativeStateGate.SyncRoot)
            {
                if (!CanCallLocked() || !(transport is ID3D12VrsSceneTransport scene)) return false;
                try
                {
                    int result = scene.EnableSceneHook(ref binding, out callback);
                    return state.Record(result == StatusOk && callback == IntPtr.Zero ? StatusHookFailed : result);
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            }
        }

        internal IntPtr QueueSceneEye(ref D3D12VrsSceneEye eye)
        {
            if (!Available || eye.Index > 1 || eye.Width == 0 || eye.Height == 0) return IntPtr.Zero;
            lock (NativeStateGate.SyncRoot)
            {
                if (!CanCallLocked() || !(transport is ID3D12VrsSceneTransport scene)) return IntPtr.Zero;
                try { return scene.QueueSceneEye(ref eye); }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error))
                {
                    state.MarkUnavailable();
                    return IntPtr.Zero;
                }
            }
        }

        // Zero-allocation steady-state eye SRI preparation.
        public bool PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
        {
            if (!Available || draining) return false;
            if (d3d12CmdList == IntPtr.Zero ||
                input.EyeIndex >= 2u ||
                input.UploadCompletionFenceValue == 0UL ||
                input.UploadCompletionFenceValue == DeviceRemovedFenceValue)
            {
                return state.Record(StatusInvalidArgument);
            }

            lock (NativeStateGate.SyncRoot)
            {
                if (!CanCallLocked()) return false;

                input.StructSize = PrepareEyeSize;
                if (input.AbiVersion != 2) input.AbiVersion = AbiVersion;
                try
                {
                    return state.Record(useDirectPInvoke
                        ? PInvokeTransport.UgevrVrs_PrepareEye(d3d12CmdList, ref input)
                        : transport.PrepareEye(d3d12CmdList, ref input));
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            }
        }

        // Zero-allocation steady-state pass binding.
        public bool BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
        {
            if (!Available || draining) return false;
            if (d3d12CmdList5 == IntPtr.Zero ||
                eyeIndex >= 2u ||
                drawCompletionFenceValue == DeviceRemovedFenceValue)
            {
                return state.Record(StatusInvalidArgument);
            }

            lock (NativeStateGate.SyncRoot)
            {
                if (!CanCallLocked()) return false;

                try
                {
                    return state.Record(useDirectPInvoke
                        ? PInvokeTransport.UgevrVrs_BindEye(d3d12CmdList5, eyeIndex, passKind, drawCompletionFenceValue)
                        : transport.BindEye(d3d12CmdList5, eyeIndex, passKind, drawCompletionFenceValue));
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            }
        }

        // Zero-allocation steady-state fence retirement notification.
        // Serializes ownership verification through the native call so a stale notification
        // can never resume across shutdown/reinitialization and retire a new owner's work.
        public bool TryNotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
        {
            remainingInFlight = 0UL;
            if (!Available) return false;
            if (completedFenceValue == DeviceRemovedFenceValue)
            {
                return state.Record(StatusInvalidArgument);
            }

            lock (NativeStateGate.SyncRoot)
            {
                if (!CanCallLocked(cleanup: true)) return false;

                try
                {
                    return state.Record(useDirectPInvoke
                        ? PInvokeTransport.UgevrVrs_NotifyCompletedFence(completedFenceValue, out remainingInFlight)
                        : transport.NotifyCompletedFence(completedFenceValue, out remainingInFlight));
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            }
        }

        public bool DiscardPendingEyeUpload(uint eyeIndex) => ClearEye(eyeIndex, true);
        public bool InvalidateEye(uint eyeIndex) => ClearEye(eyeIndex, false);

        bool ClearEye(uint eyeIndex, bool discard)
        {
            if (!Available) return false;
            if (eyeIndex >= 2u) return state.Record(StatusInvalidArgument);
            lock (NativeStateGate.SyncRoot)
            {
                if (!CanCallLocked(cleanup: true)) return false;
                try { return state.Record(discard ? transport.DiscardPendingEyeUpload(eyeIndex) : transport.InvalidateEye(eyeIndex)); }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            }
        }

        // Zero-allocation steady-state diagnostics query.
        public bool TryReadDiagnostics(out D3D12VrsDiagnostics diagnostics)
        {
            diagnostics = new D3D12VrsDiagnostics
            {
                StructSize = DiagnosticsSize,
                AbiVersion = AbiVersion,
            };
            if (!Available) return false;
            try
            {
                return state.Record(useDirectPInvoke
                    ? PInvokeTransport.UgevrVrs_ReadDiagnostics(ref diagnostics)
                    : transport.ReadDiagnostics(ref diagnostics));
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        // Retryable shutdown: serializes ownership verification through the native call so
        // an uninitialized or former owner can never retire another owner's GPU work.
        // Explicitly rejects DeviceRemovedFenceValue (ulong.MaxValue), always attempts native
        // Shutdown for the active owner (even if ReadDiagnostics failed), and preserves
        // ownership + Draining == true on InFlightWork or any unproven failure.
        public bool TryShutdown(ulong completedFenceValue)
        {
            if (!Enabled) return true;

            lock (NativeStateGate.SyncRoot)
            {
                if (!ReferenceEquals(NativeStateGate.ActiveOwner, this))
                {
                    return state.Record(StatusNotActive);
                }
                draining = true;
                if (completedFenceValue == DeviceRemovedFenceValue) return state.Record(StatusInvalidArgument);
                try
                {
                    int status = transport.Shutdown(completedFenceValue);
                    if (!state.Record(status))
                    {
                        if (!TryReadDiagnostics(out var confirm)) return false;
                        if (confirm.Active != 0 || confirm.InFlightResources != 0) return state.Record(status);
                    }
                    draining = false;
                    ReleaseOwnershipLocked();
                    return true;
                }
                catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            }
        }

        private void ReleaseOwnershipLocked()
        {
            ownsNativeState = false;
            if (ReferenceEquals(NativeStateGate.ActiveOwner, this))
            {
                NativeStateGate.ActiveOwner = null;
            }
        }

        private sealed class PInvokeTransport : ID3D12FoveatedVrsAbiTransport, ID3D12VrsSceneTransport
        {
            public static readonly PInvokeTransport Instance = new PInvokeTransport();
            private const string DllName = NativeLibraryName;

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            static extern int UgevrVrs_EnableSceneHook(ref D3D12VrsUnityBinding binding, out IntPtr callback);
            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            static extern IntPtr UgevrVrs_QueueSceneEye(ref D3D12VrsSceneEye eye);
            public int EnableSceneHook(ref D3D12VrsUnityBinding binding, out IntPtr callback)
                => UgevrVrs_EnableSceneHook(ref binding, out callback);
            public IntPtr QueueSceneEye(ref D3D12VrsSceneEye eye) => UgevrVrs_QueueSceneEye(ref eye);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern uint UgevrVrs_GetAbiVersion();

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrVrs_Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrVrs_PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrVrs_BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrVrs_NotifyCompletedFence(ulong completedFenceValue, out ulong outRemainingInFlight);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrVrs_DiscardPendingEyeUpload(uint eyeIndex);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrVrs_InvalidateEye(uint eyeIndex);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrVrs_Shutdown(ulong completedFenceValue);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrVrs_ReadDiagnostics(ref D3D12VrsDiagnostics outDiagnostics);

            public uint GetAbiVersion() { return UgevrVrs_GetAbiVersion(); }
            public int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config) { return UgevrVrs_Initialize(d3d12Device, ref config); }
            public int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input) { return UgevrVrs_PrepareEye(d3d12CmdList, ref input); }
            public int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue) { return UgevrVrs_BindEye(d3d12CmdList5, eyeIndex, passKind, drawCompletionFenceValue); }
            public int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight) { return UgevrVrs_NotifyCompletedFence(completedFenceValue, out remainingInFlight); }
            public int DiscardPendingEyeUpload(uint eyeIndex) { return UgevrVrs_DiscardPendingEyeUpload(eyeIndex); }
            public int InvalidateEye(uint eyeIndex) { return UgevrVrs_InvalidateEye(eyeIndex); }
            public int Shutdown(ulong completedFenceValue) { return UgevrVrs_Shutdown(completedFenceValue); }
            public int ReadDiagnostics(ref D3D12VrsDiagnostics outDiagnostics) { return UgevrVrs_ReadDiagnostics(ref outDiagnostics); }
        }
    }
}
