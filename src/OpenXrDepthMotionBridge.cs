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
        private readonly bool enabled;
        private bool unavailable;
        private bool draining;
        private bool sessionDraining;
        private IntPtr sessionD3D12SubmitQueue;
        private IDisposable sessionD3D12SubmitQueueLease;
        private int lastStatus;

        public OpenXrDepthMotionBridge()
            : this(IsEnvOptInEnabled(), PInvokeTransport.Instance)
        {
        }

        public OpenXrDepthMotionBridge(bool optInEnabled, IOpenXrDepthMotionAbiTransport customTransport)
        {
            enabled = optInEnabled;
            useDirectPInvoke = customTransport == null || ReferenceEquals(customTransport, PInvokeTransport.Instance);
            transport = customTransport ?? PInvokeTransport.Instance;
            unavailable = false;
            draining = false;
            sessionDraining = false;
            sessionD3D12SubmitQueue = IntPtr.Zero;
            sessionD3D12SubmitQueueLease = null;
            lastStatus = StatusOk;
        }

        public static bool IsEnvOptInEnabled()
        {
            string value = Environment.GetEnvironmentVariable(OptInEnvironmentKey);
            return string.Equals(value, "1", StringComparison.Ordinal);
        }

        public bool Enabled { get { return enabled; } }
        public bool Available { get { return enabled && !unavailable; } }
        public bool Draining { get { return draining; } }
        public bool SessionDraining { get { return sessionDraining; } }
        public IntPtr RetainedSessionD3D12Queue { get { return sessionD3D12SubmitQueue; } }
        public bool HasRetainedSessionD3D12QueueLease { get { return sessionD3D12SubmitQueueLease != null; } }
        public int LastStatus { get { return lastStatus; } }

        public bool InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config)
        {
            if (!Available || draining) return false;
            config.StructSize = ConfigSize;
            config.AbiVersion = AbiVersion;
            try
            {
                lastStatus = transport.InitializeD3D11(d3d11Device, ref config);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public bool InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config)
        {
            if (!Available || draining) return false;
            config.StructSize = ConfigSize;
            config.AbiVersion = AbiVersion;
            try
            {
                lastStatus = transport.InitializeD3D12(d3d12Device, ref config);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Zero-allocation steady-state diagnostics query.
        public bool TryReadDiagnostics(out OpenXrDepthSubmitDiagnostics diagnostics)
        {
            diagnostics = new OpenXrDepthSubmitDiagnostics
            {
                StructSize = DiagnosticsSize,
                AbiVersion = AbiVersion,
            };
            if (!Available) return false;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrDepth_ReadDiagnostics(ref diagnostics)
                    : transport.ReadDiagnostics(ref diagnostics);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Retryable shutdown: always attempts the native Shutdown export when opted in
        // (even if ReadDiagnostics previously failed due to a missing export).
        public bool TryShutdown(IntPtr d3d12SubmitQueue, uint timeoutMs)
        {
            if (!enabled) return true;
            try
            {
                int status = transport.Shutdown(d3d12SubmitQueue, timeoutMs);
                if (!unavailable || status != StatusOk) lastStatus = status;
                if (status == StatusOk)
                {
                    draining = false;
                    return true;
                }
                if (status == StatusDrainIncomplete)
                {
                    draining = true;
                }
                return false;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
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
            try
            {
                lastStatus = transport.DiscoverExtensions(xrExtensionProperties, propertyCount, ref support);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        public bool SessionBindD3D11(IntPtr d3d11Device, ref OpenXrDepthSessionBinding binding)
        {
            if (!Available || sessionDraining) return false;
            binding.StructSize = SessionBindingSize;
            binding.AbiVersion = AbiVersion;
            try
            {
                lastStatus = transport.SessionBindD3D11(d3d11Device, ref binding);
                if (lastStatus == StatusOk)
                {
                    ReleaseSessionQueueLease();
                    return true;
                }
                return false;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Binds a D3D12 session. When active (OptInEnabled != 0 && DepthExtensionEnabled != 0),
        // requires both a non-zero submit queue and an explicit IDisposable custody lease;
        // ownership of the lease transfers to the bridge ONLY when this method returns true.
        public bool SessionBindD3D12(
            IntPtr d3d12Device,
            IntPtr d3d12SubmitQueue,
            IDisposable d3d12SubmitQueueLease,
            ref OpenXrDepthSessionBinding binding)
        {
            if (!Available || sessionDraining) return false;
            bool requiresQueue = binding.OptInEnabled != 0u && binding.DepthExtensionEnabled != 0u;
            if (requiresQueue && (d3d12SubmitQueue == IntPtr.Zero || d3d12SubmitQueueLease == null))
            {
                lastStatus = StatusInvalidArgument;
                return false;
            }

            binding.StructSize = SessionBindingSize;
            binding.AbiVersion = AbiVersion;
            try
            {
                lastStatus = transport.SessionBindD3D12(d3d12Device, d3d12SubmitQueue, ref binding);
                if (lastStatus == StatusOk)
                {
                    if (requiresQueue)
                    {
                        if (!ReferenceEquals(sessionD3D12SubmitQueueLease, d3d12SubmitQueueLease))
                        {
                            ReleaseSessionQueueLease();
                        }
                        sessionD3D12SubmitQueue = d3d12SubmitQueue;
                        sessionD3D12SubmitQueueLease = d3d12SubmitQueueLease;
                    }
                    else
                    {
                        ReleaseSessionQueueLease();
                    }
                    return true;
                }
                return false;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Zero-allocation steady-state D3D11 layer assembly.
        public bool TrySessionAssembleD3D11Layers(
            ref OpenXrDepthD3D11AssembleInput input,
            IntPtr projectionViews2,
            out OpenXrDepthAttachResult result)
        {
            result = new OpenXrDepthAttachResult
            {
                StructSize = AttachResultSize,
                AbiVersion = AbiVersion,
            };
            if (!Available || sessionDraining) return false;
            input.StructSize = D3D11AssembleInputSize;
            input.AbiVersion = AbiVersion;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrDepth_SessionAssembleD3D11Layers(ref input, projectionViews2, ref result)
                    : transport.SessionAssembleD3D11Layers(ref input, projectionViews2, ref result);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Zero-allocation steady-state D3D12 layer assembly.
        public bool TrySessionAssembleD3D12Layers(
            ulong activeSession,
            ulong frameGeneration,
            ulong frameNumber,
            long displayTime,
            IntPtr projectionViews2,
            out OpenXrDepthAttachResult result)
        {
            result = new OpenXrDepthAttachResult
            {
                StructSize = AttachResultSize,
                AbiVersion = AbiVersion,
            };
            if (!Available || sessionDraining) return false;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrDepth_SessionAssembleD3D12Layers(
                        activeSession, frameGeneration, frameNumber, displayTime, projectionViews2, ref result)
                    : transport.SessionAssembleD3D12Layers(
                        activeSession, frameGeneration, frameNumber, displayTime, projectionViews2, ref result);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Zero-allocation detach-only cleanup for reused projection views while
        // inactive or draining: invokes native SessionAssembleD3D11Layers with an
        // invalid session so provider-owned nodes are unlinked without admitting work.
        public void TryDetachSessionD3D11Layers(IntPtr projectionViews2)
        {
            if (!Available || projectionViews2 == IntPtr.Zero) return;
            var detachInput = new OpenXrDepthD3D11AssembleInput
            {
                StructSize = D3D11AssembleInputSize,
                AbiVersion = AbiVersion,
                ActiveSession = 0UL,
                PredictedDisplayTime = 0L,
            };
            var ignored = new OpenXrDepthAttachResult
            {
                StructSize = AttachResultSize,
                AbiVersion = AbiVersion,
            };
            try
            {
                if (useDirectPInvoke)
                    PInvokeTransport.UgevrDepth_SessionAssembleD3D11Layers(ref detachInput, projectionViews2, ref ignored);
                else
                    transport.SessionAssembleD3D11Layers(ref detachInput, projectionViews2, ref ignored);
            }
            catch (DllNotFoundException) { MarkUnavailable(); }
            catch (EntryPointNotFoundException) { MarkUnavailable(); }
            catch (BadImageFormatException) { MarkUnavailable(); }
        }

        // Zero-allocation detach-only cleanup for reused projection views while
        // inactive or draining: invokes native SessionAssembleD3D12Layers with an
        // invalid session so provider-owned nodes are unlinked without admitting work.
        public void TryDetachSessionD3D12Layers(IntPtr projectionViews2)
        {
            if (!Available || projectionViews2 == IntPtr.Zero) return;
            var ignored = new OpenXrDepthAttachResult
            {
                StructSize = AttachResultSize,
                AbiVersion = AbiVersion,
            };
            try
            {
                if (useDirectPInvoke)
                    PInvokeTransport.UgevrDepth_SessionAssembleD3D12Layers(0UL, 0UL, 0UL, 0L, projectionViews2, ref ignored);
                else
                    transport.SessionAssembleD3D12Layers(0UL, 0UL, 0UL, 0L, projectionViews2, ref ignored);
            }
            catch (DllNotFoundException) { MarkUnavailable(); }
            catch (EntryPointNotFoundException) { MarkUnavailable(); }
            catch (BadImageFormatException) { MarkUnavailable(); }
        }

        // Zero-allocation steady-state session diagnostics query.
        public bool TrySessionReadDiagnostics(out OpenXrDepthSubmitDiagnostics diagnostics)
        {
            diagnostics = new OpenXrDepthSubmitDiagnostics
            {
                StructSize = DiagnosticsSize,
                AbiVersion = AbiVersion,
            };
            if (!Available) return false;
            try
            {
                lastStatus = useDirectPInvoke
                    ? PInvokeTransport.UgevrDepth_SessionReadDiagnostics(ref diagnostics)
                    : transport.SessionReadDiagnostics(ref diagnostics);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Retryable session shutdown using the retained D3D12 submit queue.
        public bool TrySessionShutdown(uint timeoutMs)
        {
            return TrySessionShutdown(sessionD3D12SubmitQueue, timeoutMs);
        }

        // Retryable session shutdown: preserves retained D3D12 queue & custody lease
        // across ANY failed shutdown until drain is proven or native diagnostics confirm idle.
        public bool TrySessionShutdown(IntPtr d3d12SubmitQueueOverride, uint timeoutMs)
        {
            if (!enabled) return true;
            IntPtr effectiveQueue = d3d12SubmitQueueOverride != IntPtr.Zero
                ? d3d12SubmitQueueOverride
                : sessionD3D12SubmitQueue;
            try
            {
                int status = transport.SessionShutdown(effectiveQueue, timeoutMs);
                if (!unavailable || status != StatusOk) lastStatus = status;
                if (status == StatusOk)
                {
                    sessionDraining = false;
                    ReleaseSessionQueueLease();
                    return true;
                }

                OpenXrDepthSubmitDiagnostics confirm;
                if (TrySessionReadDiagnostics(out confirm) &&
                    confirm.Active == 0u &&
                    confirm.HasUnprovenGpuWork == 0u &&
                    confirm.InFlightCopyResources == 0UL)
                {
                    sessionDraining = false;
                    ReleaseSessionQueueLease();
                    return true;
                }

                sessionDraining = true;
                return false;
            }
            catch (DllNotFoundException) { MarkUnavailable(); sessionDraining = sessionD3D12SubmitQueueLease != null; return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); sessionDraining = sessionD3D12SubmitQueueLease != null; return false; }
            catch (BadImageFormatException) { MarkUnavailable(); sessionDraining = sessionD3D12SubmitQueueLease != null; return false; }
        }

        private void ReleaseSessionQueueLease()
        {
            sessionD3D12SubmitQueue = IntPtr.Zero;
            IDisposable lease = sessionD3D12SubmitQueueLease;
            sessionD3D12SubmitQueueLease = null;
            if (lease != null)
            {
                lease.Dispose();
            }
        }

        private void MarkUnavailable()
        {
            unavailable = true;
            lastStatus = StatusBridgeUnavailable;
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
