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

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11VrsEye
    {
        public uint Size, Version, Eye, Width, Height, Preset, GazeValid;
        public float Left, Right, Up, Down;
        public float X, Y, Z, W;
    }

    public interface ID3D11NvapiVrsTransport
    {
        uint GetAbiVersion();
        NvVrsStatus Initialize(IntPtr texture, out uint owner, out IntPtr callback);
        NvVrsStatus QueueEye(uint owner, ref D3D11VrsEye eye, out int ticket);
        void Shutdown(uint owner);
        bool IsCleanupPending();
    }

    public sealed class D3D11NvapiVrsBridge : IDisposable
    {
        public const string OptInEnvironmentKey = "UGEVR_D3D11_VRS";
        public const int CleanupEventId = 3;
        readonly ID3D11NvapiVrsTransport transport;
        uint owner;
        IntPtr callback;
        IntPtr lastCallback;
        public IntPtr Callback { get { return callback; } }
        public IntPtr LastCallback { get { return callback != IntPtr.Zero ? callback : lastCallback; } }
        public bool Initialized { get { return owner != 0; } }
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

        public NvVrsStatus Initialize(IntPtr texture)
        {
            if (Initialized) return NvVrsStatus.Busy;
            if (texture == IntPtr.Zero) return NvVrsStatus.InvalidInput;
            try
            {
                if (transport.GetAbiVersion() != 1) return NvVrsStatus.AbiMismatch;
                uint token;
                IntPtr render;
                var status = transport.Initialize(texture, out token, out render);
                if (render != IntPtr.Zero) lastCallback = render;
                if (status != NvVrsStatus.Ok) return status;
                owner = token;
                callback = render;
                if (token != 0 && render != IntPtr.Zero) return status;
                Dispose();
                return NvVrsStatus.Unavailable;
            }
            catch (Exception) { return NvVrsStatus.BridgeMissing; }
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
        }

        sealed class Native : ID3D11NvapiVrsTransport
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

            public uint GetAbiVersion() { return UgevrNv_GetAbiVersion(); }
            public NvVrsStatus Initialize(IntPtr texture, out uint owner, out IntPtr callback)
            { return UgevrNv_Initialize(texture, out owner, out callback); }
            public NvVrsStatus QueueEye(uint owner, ref D3D11VrsEye eye, out int ticket)
            { return UgevrNv_QueueEye(owner, ref eye, out ticket); }
            public void Shutdown(uint owner) { UgevrNv_Shutdown(owner); }
            public bool IsCleanupPending() { return UgevrNv_IsCleanupPending() != 0; }
        }
    }
}
