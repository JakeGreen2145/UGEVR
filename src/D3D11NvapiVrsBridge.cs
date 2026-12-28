using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    public enum NvVrsStatus
    {
        Ok, Unavailable, NonNvidia, MissingDll, MissingFunction, InitializationFailed,
        Unsupported, InvalidInput, TextureFailed, ViewFailed, BindFailed, RestoreFailed,
        DeviceLost, Busy, AbiMismatch, BridgeMissing
    }

    public enum D3D11VrsBackend : uint
    {
        None = 0,
        NvapiD3D11 = 1,
        DxvkVulkanFsr = 2
    }

    public enum D3D11VrsStatusReason : uint
    {
        None = 0,
        NvapiActive = 1,
        DxvkFsrActive = 2,
        DxvkFsrCapableNoCmdBufHook = 3,
        DxvkFsrUnsupported = 4,
        DxvkVulkanUnavailable = 5,
        D3D11VendorNoVrsApi = 6,
        NvapiUnavailable = 7,
        NvapiGpuNoVrsSupport = 8,
        WarpAdapter = 9,
        DeviceLost = 10,
        InvalidInput = 11,
        Busy = 12,
        RuntimeFault = 13
    }

    [Flags]
    public enum D3D11VrsBackendFlags : uint
    {
        None = 0,
        DxvkInteropDetected = 1u << 0,
        VkFsrPipelineSupported = 1u << 1,
        VkFsrAttachmentSupported = 1u << 2,
        VkCmdSetFsrResolved = 1u << 3,
        RecommendsD3D12VrsOrCas = 1u << 4,
        DxvkCmdBufHookAttached = 1u << 5
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11VrsEye
    {
        public uint Size, Version, Eye, Width, Height, Preset, GazeValid;
        public float Left, Right, Up, Down;
        public float X, Y, Z, W;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11VrsBackendStatus
    {
        public const uint StructSize = 64;
        public const uint StructVersion = 1;

        public uint Size, Version;
        public D3D11VrsBackend Backend, ProbedBackend;
        public D3D11VrsStatusReason Reason;
        public NvVrsStatus Status;
        public uint VendorId, DeviceId;
        public uint TileWidth, TileHeight;
        public uint MinTileWidth, MinTileHeight;
        public uint MaxTileWidth, MaxTileHeight;
        public D3D11VrsBackendFlags Flags;
        public uint Reserved;

        public bool RecommendsD3D12VrsOrCas
        {
            get { return (Flags & D3D11VrsBackendFlags.RecommendsD3D12VrsOrCas) != 0; }
        }
    }

    public interface ID3D11NvapiVrsTransport
    {
        uint GetAbiVersion();
        NvVrsStatus Initialize(IntPtr texture, out uint owner, out IntPtr callback);
        NvVrsStatus QueueEye(uint owner, ref D3D11VrsEye eye, out int ticket);
        void Shutdown(uint owner);
        bool IsCleanupPending();
    }

    public interface ID3D11NvapiVrsDiagnosticsTransport : ID3D11NvapiVrsTransport
    {
        bool TryGetBackendStatus(out D3D11VrsBackendStatus status);
    }

    public sealed class D3D11NvapiVrsBridge : IDisposable
    {
        public const string OptInEnvironmentKey = "UGEVR_D3D11_VRS";
        public const int CleanupEventId = 3;
        readonly ID3D11NvapiVrsTransport transport;
        uint owner;
        IntPtr callback;
        IntPtr lastCallback;
        D3D11VrsBackendStatus backendStatus;

        public IntPtr Callback { get { return callback; } }
        public IntPtr LastCallback { get { return callback != IntPtr.Zero ? callback : lastCallback; } }
        public bool Initialized { get { return owner != 0; } }
        public D3D11VrsBackend Backend { get { return Initialized ? backendStatus.Backend : D3D11VrsBackend.None; } }
        public D3D11VrsBackend ProbedBackend { get { return backendStatus.ProbedBackend; } }
        public D3D11VrsStatusReason StatusReason { get { return backendStatus.Reason; } }
        public D3D11VrsBackendStatus BackendStatus { get { return backendStatus; } }
        public bool RecommendsD3D12VrsOrCas { get { return backendStatus.RecommendsD3D12VrsOrCas; } }
        public bool IsCleanupPending
        {
            get
            {
                try { return transport.IsCleanupPending(); }
                catch (Exception) { return false; }
            }
        }

        public D3D11NvapiVrsBridge(ID3D11NvapiVrsTransport custom = null)
        {
            transport = custom ?? new Native();
        }

        public static string FormatBackend(D3D11VrsBackend backend)
        {
            switch (backend)
            {
                case D3D11VrsBackend.NvapiD3D11: return "nvapi";
                case D3D11VrsBackend.DxvkVulkanFsr: return "dxvk_vk_fsr";
                default: return "none";
            }
        }

        public static string FormatReason(D3D11VrsStatusReason reason)
        {
            switch (reason)
            {
                case D3D11VrsStatusReason.NvapiActive: return "nvapi_active";
                case D3D11VrsStatusReason.DxvkFsrActive: return "dxvk_fsr_active";
                case D3D11VrsStatusReason.DxvkFsrCapableNoCmdBufHook: return "dxvk_fsr_capable_no_cmdbuf_hook";
                case D3D11VrsStatusReason.DxvkFsrUnsupported: return "dxvk_fsr_unsupported";
                case D3D11VrsStatusReason.DxvkVulkanUnavailable: return "dxvk_vulkan_unavailable";
                case D3D11VrsStatusReason.D3D11VendorNoVrsApi: return "d3d11_vendor_no_vrs_api";
                case D3D11VrsStatusReason.NvapiUnavailable: return "nvapi_unavailable";
                case D3D11VrsStatusReason.NvapiGpuNoVrsSupport: return "nvapi_gpu_no_vrs_support";
                case D3D11VrsStatusReason.WarpAdapter: return "warp_adapter";
                case D3D11VrsStatusReason.DeviceLost: return "device_lost";
                case D3D11VrsStatusReason.InvalidInput: return "invalid_input";
                case D3D11VrsStatusReason.Busy: return "busy";
                case D3D11VrsStatusReason.RuntimeFault: return "runtime_fault";
                default: return "none";
            }
        }

        public NvVrsStatus Initialize(IntPtr texture)
        {
            if (Initialized) return NvVrsStatus.Busy;
            if (texture == IntPtr.Zero)
            {
                backendStatus = SynthesizeStatus(NvVrsStatus.InvalidInput);
                return NvVrsStatus.InvalidInput;
            }
            try
            {
                if (transport.GetAbiVersion() != 1)
                {
                    backendStatus = SynthesizeStatus(NvVrsStatus.AbiMismatch);
                    return NvVrsStatus.AbiMismatch;
                }
                uint token;
                IntPtr render;
                var status = transport.Initialize(texture, out token, out render);
                if (render != IntPtr.Zero) lastCallback = render;
                RefreshBackendStatus(status);
                if (status != NvVrsStatus.Ok) return status;
                owner = token;
                callback = render;
                if (token != 0 && render != IntPtr.Zero) return status;
                Dispose();
                backendStatus = SynthesizeStatus(NvVrsStatus.Unavailable);
                return NvVrsStatus.Unavailable;
            }
            catch (Exception)
            {
                backendStatus = SynthesizeStatus(NvVrsStatus.BridgeMissing);
                return NvVrsStatus.BridgeMissing;
            }
        }

        public NvVrsStatus QueueEye(ref D3D11VrsEye eye, out int ticket)
        {
            ticket = 0;
            if (!Initialized) return NvVrsStatus.Unavailable;
            if (eye.Eye > 1 || eye.Width == 0 || eye.Height == 0 || eye.Preset == 0 || eye.Preset > 3)
                return NvVrsStatus.InvalidInput;
            eye.Size = 60;
            if (eye.Version != 2) eye.Version = 1;
            try { return transport.QueueEye(owner, ref eye, out ticket); }
            catch (Exception) { return NvVrsStatus.BridgeMissing; }
        }

        public void Dispose()
        {
            if (owner == 0) return;
            try { transport.Shutdown(owner); }
            catch (Exception) { }
            owner = 0;
            callback = IntPtr.Zero;
            backendStatus.Backend = D3D11VrsBackend.None;
        }

        void RefreshBackendStatus(NvVrsStatus status)
        {
            var diagTransport = transport as ID3D11NvapiVrsDiagnosticsTransport;
            D3D11VrsBackendStatus queried;
            if (diagTransport != null)
            {
                try
                {
                    if (diagTransport.TryGetBackendStatus(out queried))
                    {
                        backendStatus = queried;
                        return;
                    }
                }
                catch (Exception) { }
            }
            backendStatus = SynthesizeStatus(status);
        }

        static D3D11VrsBackendStatus SynthesizeStatus(NvVrsStatus status)
        {
            var result = new D3D11VrsBackendStatus
            {
                Size = D3D11VrsBackendStatus.StructSize,
                Version = D3D11VrsBackendStatus.StructVersion,
                Status = status
            };
            switch (status)
            {
                case NvVrsStatus.Ok:
                    result.Backend = D3D11VrsBackend.NvapiD3D11;
                    result.ProbedBackend = D3D11VrsBackend.NvapiD3D11;
                    result.Reason = D3D11VrsStatusReason.NvapiActive;
                    result.TileWidth = 16;
                    result.TileHeight = 16;
                    result.MinTileWidth = 16;
                    result.MinTileHeight = 16;
                    result.MaxTileWidth = 16;
                    result.MaxTileHeight = 16;
                    break;
                case NvVrsStatus.NonNvidia:
                    result.Reason = D3D11VrsStatusReason.D3D11VendorNoVrsApi;
                    result.Flags = D3D11VrsBackendFlags.RecommendsD3D12VrsOrCas;
                    break;
                case NvVrsStatus.MissingDll:
                case NvVrsStatus.MissingFunction:
                case NvVrsStatus.InitializationFailed:
                    result.ProbedBackend = D3D11VrsBackend.NvapiD3D11;
                    result.Reason = D3D11VrsStatusReason.NvapiUnavailable;
                    result.Flags = D3D11VrsBackendFlags.RecommendsD3D12VrsOrCas;
                    break;
                case NvVrsStatus.Unsupported:
                    result.ProbedBackend = D3D11VrsBackend.NvapiD3D11;
                    result.Reason = D3D11VrsStatusReason.NvapiGpuNoVrsSupport;
                    result.Flags = D3D11VrsBackendFlags.RecommendsD3D12VrsOrCas;
                    break;
                case NvVrsStatus.DeviceLost:
                    result.Reason = D3D11VrsStatusReason.DeviceLost;
                    break;
                case NvVrsStatus.InvalidInput:
                    result.Reason = D3D11VrsStatusReason.InvalidInput;
                    break;
                case NvVrsStatus.Busy:
                    result.Reason = D3D11VrsStatusReason.Busy;
                    break;
                default:
                    result.Reason = D3D11VrsStatusReason.RuntimeFault;
                    break;
            }
            return result;
        }

        sealed class Native : ID3D11NvapiVrsDiagnosticsTransport
        {
            const string Library = "UgevrD3D11NvapiVrs";
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern uint UgevrNv_GetAbiVersion();
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern NvVrsStatus UgevrNv_Initialize(IntPtr texture, out uint owner, out IntPtr callback);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern NvVrsStatus UgevrNv_QueueEye(uint owner, ref D3D11VrsEye eye, out int ticket);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern void UgevrNv_Shutdown(uint owner);
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern int UgevrNv_IsCleanupPending();
            [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
            static extern NvVrsStatus UgevrNv_GetBackendStatus(ref D3D11VrsBackendStatus status);

            public uint GetAbiVersion() { return UgevrNv_GetAbiVersion(); }
            public NvVrsStatus Initialize(IntPtr texture, out uint owner, out IntPtr callback)
            { return UgevrNv_Initialize(texture, out owner, out callback); }
            public NvVrsStatus QueueEye(uint owner, ref D3D11VrsEye eye, out int ticket)
            { return UgevrNv_QueueEye(owner, ref eye, out ticket); }
            public void Shutdown(uint owner) { UgevrNv_Shutdown(owner); }
            public bool IsCleanupPending() { return UgevrNv_IsCleanupPending() != 0; }
            public bool TryGetBackendStatus(out D3D11VrsBackendStatus status)
            {
                status = new D3D11VrsBackendStatus
                {
                    Size = D3D11VrsBackendStatus.StructSize,
                    Version = D3D11VrsBackendStatus.StructVersion
                };
                try { return UgevrNv_GetBackendStatus(ref status) == NvVrsStatus.Ok; }
                catch (Exception) { status = default(D3D11VrsBackendStatus); return false; }
            }
        }
    }
}
