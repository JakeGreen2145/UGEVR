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

    public interface IOpenXrDepthMotionAbiTransport
    {
        int IsEnvEnabled();
        int InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config);
        int InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config);
        int ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics);
        int Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs);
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

        private static readonly uint ConfigSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthSubmitConfig));
        private static readonly uint DiagnosticsSize = (uint)Marshal.SizeOf(typeof(OpenXrDepthSubmitDiagnostics));

        private readonly IOpenXrDepthMotionAbiTransport transport;
        private readonly bool enabled;
        private bool unavailable;
        private bool draining;
        private int lastStatus;

        public OpenXrDepthMotionBridge()
            : this(IsEnvOptInEnabled(), PInvokeTransport.Instance)
        {
        }

        public OpenXrDepthMotionBridge(bool optInEnabled, IOpenXrDepthMotionAbiTransport customTransport)
        {
            enabled = optInEnabled;
            transport = customTransport ?? PInvokeTransport.Instance;
            unavailable = false;
            draining = false;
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
                lastStatus = transport.ReadDiagnostics(ref diagnostics);
                return lastStatus == StatusOk;
            }
            catch (DllNotFoundException) { MarkUnavailable(); return false; }
            catch (EntryPointNotFoundException) { MarkUnavailable(); return false; }
            catch (BadImageFormatException) { MarkUnavailable(); return false; }
        }

        // Retryable shutdown: always attempts the native Shutdown export when opted in
        // (even if ReadDiagnostics previously failed due to a missing export).
        // Returns false with Draining == true if native drain is incomplete so the
        // caller can retry with the submitting D3D12 command queue.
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
            private static extern int UgevrDepth_ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics);

            [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
            private static extern int UgevrDepth_Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs);

            public int IsEnvEnabled() { return UgevrDepth_IsEnvEnabled(); }
            public int InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config) { return UgevrDepth_InitializeD3D11(d3d11Device, ref config); }
            public int InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config) { return UgevrDepth_InitializeD3D12(d3d12Device, ref config); }
            public int ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics) { return UgevrDepth_ReadDiagnostics(ref diagnostics); }
            public int Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs) { return UgevrDepth_Shutdown(d3d12SubmitQueue, timeoutMs); }
        }
    }
}
