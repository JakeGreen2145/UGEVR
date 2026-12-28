using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OpenXrDepthSubmitConfig
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint Enabled;
        public uint DepthExtensionEnabled;
        public uint SpaceWarpExtensionEnabled;
        public uint ExpectedWidth;
        public uint ExpectedHeight;
        public uint MinSceneDrawCalls;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OpenXrDepthSubmitDiagnostics
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint BackendApi;
        public uint Active;
        public uint DepthActive;
        public uint SpaceWarpActive;
        public uint HasUnprovenGpuWork;
        public uint Reserved;
        public ulong FramesPrepared;
        public ulong DepthSubmissions;
        public ulong SpaceWarpSubmissions;
        public ulong FailClosedCount;
        public ulong InFlightCopyResources;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OpenXrDepthExtensionSupport
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint DepthSupported;
        public uint SpaceWarpSupported;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OpenXrDepthSessionBinding
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint OptInEnabled;
        public uint DepthExtensionEnabled;
        public uint SpaceWarpExtensionEnabled;
        public uint ExpectedWidth;
        public uint ExpectedHeight;
        public uint MinSceneDrawCalls;
        public ulong XrSession;
        public ulong DepthSwapchain;
        public ulong MotionSwapchain;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OpenXrDepthAttachResult
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint DepthAttached;
        public uint SpaceWarpAttached;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OpenXrDepthD3D11AssembleInput
    {
        public uint StructSize;
        public uint AbiVersion;
        public uint DepthImageReleasedForFrame;
        public uint MotionImageReleasedForFrame;
        public ulong ActiveSession;
        public long PredictedDisplayTime;
        public int DepthRectX;
        public int DepthRectY;
        public int DepthRectW;
        public int DepthRectH;
        public int MotionRectX;
        public int MotionRectY;
        public int MotionRectW;
        public int MotionRectH;
        public uint DepthWidthLeft;
        public uint DepthWidthRight;
        public uint DepthHeightLeft;
        public uint DepthHeightRight;
        public float NearMetersLeft;
        public float NearMetersRight;
        public float FarMetersLeft;
        public float FarMetersRight;
        public uint ReversedZLeft;
        public uint ReversedZRight;
        public uint DepthValidLeft;
        public uint DepthValidRight;
        public uint MotionWidthLeft;
        public uint MotionWidthRight;
        public uint MotionHeightLeft;
        public uint MotionHeightRight;
        public uint MotionDxgiFormatLeft;
        public uint MotionDxgiFormatRight;
        public uint MotionEncodingLeft;
        public uint MotionEncodingRight;
        public uint MotionValidLeft;
        public uint MotionValidRight;
        public float DeltaQx;
        public float DeltaQy;
        public float DeltaQz;
        public float DeltaQw;
        public float DeltaPx;
        public float DeltaPy;
        public float DeltaPz;
        public uint FrameSkip;
    }

    public interface IOpenXrDepthMotionAbiTransport
    {
        int IsEnvEnabled();
        int InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config);
        int InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config);
        int ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics);
        int Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs);

        int DiscoverExtensions(IntPtr xrExtensionProperties, uint propertyCount, ref OpenXrDepthExtensionSupport outSupport);
        int SessionBindD3D11(IntPtr d3d11Device, ref OpenXrDepthSessionBinding binding);
        int SessionBindD3D12(IntPtr d3d12Device, IntPtr d3d12SubmitQueue, ref OpenXrDepthSessionBinding binding);
        int SessionAssembleD3D11Layers(ref OpenXrDepthD3D11AssembleInput input, IntPtr projectionViews2, ref OpenXrDepthAttachResult outResult);
        int SessionAssembleD3D12Layers(ulong activeSession, ulong frameGeneration, ulong frameNumber, long displayTime, IntPtr projectionViews2, ref OpenXrDepthAttachResult outResult);
        int SessionReadDiagnostics(ref OpenXrDepthSubmitDiagnostics outDiagnostics);
        int SessionShutdown(IntPtr d3d12SubmitQueueOverride, uint timeoutMs);
    }

    // Each coordinator/session has its own queue. Publish the new custody
    // before calling the previous lease's potentially reentrant Dispose.
    internal struct DepthSubmitQueue
    {
        IDisposable lease;
        internal IntPtr Pointer { get; private set; }
        internal bool Retained => lease != null;

        internal void Replace(IntPtr pointer = default, IDisposable next = null)
        {
            var previous = lease;
            Pointer = pointer;
            lease = next;
            if (!ReferenceEquals(previous, next)) previous?.Dispose();
        }
    }

    // Opt-in, fail-closed, net35-compatible managed P/Invoke wrapper for
    // OpenXrDepthMotionAbi (UGEVR_OPENXR_DEPTH_SUBMIT=1, default OFF).
    // Performs zero P/Invokes and zero allocations when disabled.
    public sealed class OpenXrDepthMotionBridge
    {
        public const string OptInEnvironmentKey = "UGEVR_OPENXR_DEPTH_SUBMIT";
        public const string NativeLibraryName = "UgevrOpenXrDepthMotion";
        public const uint AbiVersion = 1u;

        public const int StatusOk = 0;
        public const int StatusInvalidArgument = -1;
        public const int StatusUnsupportedVersion = -2;
        public const int StatusStructSizeMismatch = -3;
        public const int StatusInitFailed = -4;
        public const int StatusDrainIncomplete = -5;
        public const int StatusInternalError = -6;
        public const int StatusBridgeUnavailable = -7;
        public const int StatusNotReady = -8;

        private static readonly uint ConfigSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthSubmitConfig));
        private static readonly uint DiagnosticsSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthSubmitDiagnostics));
        private static readonly uint ExtensionSupportSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthExtensionSupport));
        private static readonly uint SessionBindingSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthSessionBinding));
        private static readonly uint AttachResultSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthAttachResult));
        private static readonly uint D3D11AssembleInputSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthD3D11AssembleInput));

        private readonly IOpenXrDepthMotionAbiTransport transport;
        private readonly bool useDirectPInvoke;
        NativeBridgeState state;
        private bool draining;
        private bool sessionDraining;
        DepthSubmitQueue sessionQueue;

        public OpenXrDepthMotionBridge()
            : this(IsEnvOptInEnabled(), PInvokeTransport.Instance)
        {
        }

        public OpenXrDepthMotionBridge(bool optInEnabled, IOpenXrDepthMotionAbiTransport customTransport)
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
        public bool SessionDraining { get { return sessionDraining; } }
        public IntPtr RetainedSessionD3D12Queue { get { return sessionQueue.Pointer; } }
        public bool HasRetainedSessionD3D12QueueLease { get { return sessionQueue.Retained; } }
        public int LastStatus => state.LastStatus;

        public bool InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config) =>
            Initialize(d3d11Device, false, ref config);

        public bool InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config) =>
            Initialize(d3d12Device, true, ref config);

        bool Initialize(IntPtr device, bool d3d12, ref OpenXrDepthSubmitConfig config)
        {
            if (!Available || draining) return false;
            config.StructSize = ConfigSize;
            config.AbiVersion = AbiVersion;
            try
            {
                return state.Record(d3d12 ? transport.InitializeD3D12(device, ref config)
                    : transport.InitializeD3D11(device, ref config));
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        public bool TryReadDiagnostics(out OpenXrDepthSubmitDiagnostics diagnostics) =>
            ReadDiagnostics(false, out diagnostics);

        public bool TrySessionReadDiagnostics(out OpenXrDepthSubmitDiagnostics diagnostics) =>
            ReadDiagnostics(true, out diagnostics);

        internal bool ReadDiagnostics(bool session, out OpenXrDepthSubmitDiagnostics diagnostics)
        {
            diagnostics = new OpenXrDepthSubmitDiagnostics { StructSize = DiagnosticsSize, AbiVersion = AbiVersion };
            if (!Available) return false;
            try
            {
                if (session)
                    return state.Record(useDirectPInvoke ? PInvokeTransport.UgevrDepth_SessionReadDiagnostics(ref diagnostics)
                        : transport.SessionReadDiagnostics(ref diagnostics));
                return state.Record(useDirectPInvoke ? PInvokeTransport.UgevrDepth_ReadDiagnostics(ref diagnostics)
                    : transport.ReadDiagnostics(ref diagnostics));
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        public bool TryDiscoverExtensions(
            IntPtr xrExtensionProperties,
            uint propertyCount,
            out OpenXrDepthExtensionSupport support)
        {
            support = new OpenXrDepthExtensionSupport
            {
                StructSize = ExtensionSupportSize,
                AbiVersion = AbiVersion,
            };
            if (!Available) return false;
            try { return state.Record(transport.DiscoverExtensions(xrExtensionProperties, propertyCount, ref support)); }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        public bool SessionBindD3D11(IntPtr d3d11Device, ref OpenXrDepthSessionBinding binding) =>
            Bind(d3d11Device, false, IntPtr.Zero, null, ref binding);

        // A successful, active D3D12 bind transfers the queue lease to the bridge.
        public bool SessionBindD3D12(IntPtr d3d12Device, IntPtr d3d12SubmitQueue,
            IDisposable d3d12SubmitQueueLease, ref OpenXrDepthSessionBinding binding) =>
            Bind(d3d12Device, true, d3d12SubmitQueue, d3d12SubmitQueueLease, ref binding);

        bool Bind(IntPtr device, bool d3d12, IntPtr queue, IDisposable lease, ref OpenXrDepthSessionBinding binding)
        {
            if (!Available || sessionDraining) return false;
            bool retain = d3d12 && binding.OptInEnabled != 0 && binding.DepthExtensionEnabled != 0;
            if (retain && (queue == IntPtr.Zero || lease == null)) return state.Record(StatusInvalidArgument);

            binding.StructSize = SessionBindingSize;
            binding.AbiVersion = AbiVersion;
            try
            {
                if (!state.Record(d3d12 ? transport.SessionBindD3D12(device, queue, ref binding)
                    : transport.SessionBindD3D11(device, ref binding))) return false;
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            sessionQueue.Replace(retain ? queue : IntPtr.Zero, retain ? lease : null);
            return true;
        }

        public bool TrySessionAssembleD3D11Layers(ref OpenXrDepthD3D11AssembleInput input,
            IntPtr projectionViews2, out OpenXrDepthAttachResult result) =>
            Assemble11(ref input, projectionViews2, false, out result);

        public bool TrySessionAssembleD3D12Layers(ulong activeSession, ulong frameGeneration, ulong frameNumber,
            long displayTime, IntPtr projectionViews2, out OpenXrDepthAttachResult result) =>
            Assemble12(activeSession, frameGeneration, frameNumber, displayTime, projectionViews2, false, out result);

        // A zero session unlinks provider-owned nodes on reused views. This is
        // allowed during drain and must not overwrite the pending shutdown status.
        public void TryDetachSessionD3D11Layers(IntPtr projectionViews2)
        {
            var input = default(OpenXrDepthD3D11AssembleInput);
            if (projectionViews2 != IntPtr.Zero) Assemble11(ref input, projectionViews2, true, out _);
        }

        public void TryDetachSessionD3D12Layers(IntPtr projectionViews2)
        {
            if (projectionViews2 != IntPtr.Zero) Assemble12(0, 0, 0, 0, projectionViews2, true, out _);
        }

        bool BeginAssembly(bool detach, out OpenXrDepthAttachResult result)
        {
            result = new OpenXrDepthAttachResult { StructSize = AttachResultSize, AbiVersion = AbiVersion };
            return Available && (detach || !sessionDraining);
        }

        bool Assemble11(ref OpenXrDepthD3D11AssembleInput input, IntPtr views, bool detach,
            out OpenXrDepthAttachResult result)
        {
            if (!BeginAssembly(detach, out result)) return false;
            input.StructSize = D3D11AssembleInputSize;
            input.AbiVersion = AbiVersion;
            try
            {
                int status = useDirectPInvoke
                    ? PInvokeTransport.UgevrDepth_SessionAssembleD3D11Layers(ref input, views, ref result)
                    : transport.SessionAssembleD3D11Layers(ref input, views, ref result);
                return !detach && state.Record(status);
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        bool Assemble12(ulong session, ulong generation, ulong number, long time, IntPtr views, bool detach,
            out OpenXrDepthAttachResult result)
        {
            if (!BeginAssembly(detach, out result)) return false;
            try
            {
                int status = useDirectPInvoke
                    ? PInvokeTransport.UgevrDepth_SessionAssembleD3D12Layers(session, generation, number, time, views, ref result)
                    : transport.SessionAssembleD3D12Layers(session, generation, number, time, views, ref result);
                return !detach && state.Record(status);
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
        }

        public bool TryShutdown(IntPtr d3d12SubmitQueue, uint timeoutMs) =>
            Shutdown(false, d3d12SubmitQueue, timeoutMs, false, out _);

        public bool TrySessionShutdown(uint timeoutMs) => TrySessionShutdown(IntPtr.Zero, timeoutMs);

        public bool TrySessionShutdown(IntPtr d3d12SubmitQueueOverride, uint timeoutMs)
        {
            if (!Shutdown(true, d3d12SubmitQueueOverride, timeoutMs, true, out _)) return false;
            ReleaseSessionQueue();
            return true;
        }

        internal void ReleaseSessionQueue() => sessionQueue.Replace();

        // Direct coordinator callers consume the raw shutdown result. Hosts and
        // session owners can also prove idle from the corresponding diagnostics.
        internal bool Shutdown(bool session, IntPtr queue, uint timeoutMs, bool verifyIdle,
            out OpenXrDepthSubmitDiagnostics? idle)
        {
            idle = null;
            if (!Enabled) return true;
            if (session && queue == IntPtr.Zero) queue = sessionQueue.Pointer;
            ref bool pending = ref (session ? ref sessionDraining : ref draining);
            pending = true;
            try
            {
                int status = session ? transport.SessionShutdown(queue, timeoutMs) : transport.Shutdown(queue, timeoutMs);
                if (!state.Record(status))
                {
                    if (!verifyIdle || !ReadDiagnostics(session, out var diag)) return false;
                    if (diag.Active != 0 || diag.HasUnprovenGpuWork != 0 || diag.InFlightCopyResources != 0)
                        return state.Record(status);
                    idle = diag;
                }
            }
            catch (Exception error) when (NativeBridgeFailure.Unavailable(error)) { return state.MarkUnavailable(); }
            pending = false;
            return true;
        }

        private sealed class PInvokeTransport : IOpenXrDepthMotionAbiTransport
        {
            public static readonly PInvokeTransport Instance = new PInvokeTransport();
            private const string DllName = NativeLibraryName;

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_IsEnvEnabled();

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrDepth_ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_DiscoverExtensions(
                IntPtr xrExtensionProperties,
                uint propertyCount,
                ref OpenXrDepthExtensionSupport outSupport);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_SessionBindD3D11(
                IntPtr d3d11Device,
                ref OpenXrDepthSessionBinding binding);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_SessionBindD3D12(
                IntPtr d3d12Device,
                IntPtr d3d12SubmitQueue,
                ref OpenXrDepthSessionBinding binding);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrDepth_SessionAssembleD3D11Layers(
                ref OpenXrDepthD3D11AssembleInput input,
                IntPtr projectionViews2,
                ref OpenXrDepthAttachResult outResult);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrDepth_SessionAssembleD3D12Layers(
                ulong activeSession,
                ulong frameGeneration,
                ulong frameNumber,
                long displayTime,
                IntPtr projectionViews2,
                ref OpenXrDepthAttachResult outResult);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            internal static extern int UgevrDepth_SessionReadDiagnostics(
                ref OpenXrDepthSubmitDiagnostics outDiagnostics);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_SessionShutdown(
                IntPtr d3d12SubmitQueueOverride,
                uint timeoutMs);

            public int IsEnvEnabled() { return UgevrDepth_IsEnvEnabled(); }
            public int InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config) { return UgevrDepth_InitializeD3D11(d3d11Device, ref config); }
            public int InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config) { return UgevrDepth_InitializeD3D12(d3d12Device, ref config); }
            public int ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics) { return UgevrDepth_ReadDiagnostics(ref diagnostics); }
            public int Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs) { return UgevrDepth_Shutdown(d3d12SubmitQueue, timeoutMs); }

            public int DiscoverExtensions(IntPtr xrExtensionProperties, uint propertyCount, ref OpenXrDepthExtensionSupport outSupport)
            {
                return UgevrDepth_DiscoverExtensions(xrExtensionProperties, propertyCount, ref outSupport);
            }
            public int SessionBindD3D11(IntPtr d3d11Device, ref OpenXrDepthSessionBinding binding)
            {
                return UgevrDepth_SessionBindD3D11(d3d11Device, ref binding);
            }
            public int SessionBindD3D12(IntPtr d3d12Device, IntPtr d3d12SubmitQueue, ref OpenXrDepthSessionBinding binding)
            {
                return UgevrDepth_SessionBindD3D12(d3d12Device, d3d12SubmitQueue, ref binding);
            }
            public int SessionAssembleD3D11Layers(ref OpenXrDepthD3D11AssembleInput input, IntPtr projectionViews2, ref OpenXrDepthAttachResult outResult)
            {
                return UgevrDepth_SessionAssembleD3D11Layers(ref input, projectionViews2, ref outResult);
            }
            public int SessionAssembleD3D12Layers(ulong activeSession, ulong frameGeneration, ulong frameNumber, long displayTime, IntPtr projectionViews2, ref OpenXrDepthAttachResult outResult)
            {
                return UgevrDepth_SessionAssembleD3D12Layers(activeSession, frameGeneration, frameNumber, displayTime, projectionViews2, ref outResult);
            }
            public int SessionReadDiagnostics(ref OpenXrDepthSubmitDiagnostics outDiagnostics)
            {
                return UgevrDepth_SessionReadDiagnostics(ref outDiagnostics);
            }
            public int SessionShutdown(IntPtr d3d12SubmitQueueOverride, uint timeoutMs)
            {
                return UgevrDepth_SessionShutdown(d3d12SubmitQueueOverride, timeoutMs);
            }
        }
    }
}
