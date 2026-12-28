using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr
{
    // Optional hook for the registered session client. Only a render-only drain
    // can advance an existing pose subscription without another approval.
    public interface IEyeResizeListener
    {
        void OnEyeResize(OpenVrPoseHost host, ulong previousGeneration, ulong nextGeneration);
    }

    // Owned by one injector. No discovery, file loading or second VR initialization.
    public sealed class OpenVrPoseHost
    {
        const int WrongThread = -5, Stopped = -7, Busy = -8, Exhausted = -10;
        readonly Thread owner = Thread.CurrentThread;
        readonly bool openXR;
        IntPtr publisher;
        ulong registration;
        bool closed, publishing;

        internal OpenVrPoseHost() { }
        internal OpenVrPoseHost(bool openXR) { this.openXR = openXR; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Client
        {
            public uint Size, Version;
            public ulong RequiredCapabilities;
            public uint Phase, Thread;
            public IntPtr OnPose, User;
        }

        [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)]
        static extern int CreatePosePublisher(ref Client client, out IntPtr handle);
        [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)]
        static extern int PublishTrackingHead(IntPtr handle, ulong generation, ulong frame,
            ref RigidPose head, out int code, out long elapsed);
        [DllImport("UnityVRRenderBridge", CallingConvention = CallingConvention.Cdecl)]
        static extern int DestroyPosePublisher(IntPtr handle);

        // Same publisher implementation and ABI in the packaged D3D11 host.
        // Never resolve UnityVRRenderBridge or its OpenVR import on this route.
        static class Xr
        {
            [DllImport("UGEVR.OpenXR.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int CreatePosePublisher(ref Client client, out IntPtr handle);
            [DllImport("UGEVR.OpenXR.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int PublishTrackingHead(IntPtr handle, ulong generation, ulong frame,
                ref RigidPose head, out int code, out long elapsed);
            [DllImport("UGEVR.OpenXR.dll", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int DestroyPosePublisher(IntPtr handle);
        }

        public int Start(Client client, out ulong ticket)
        {
            ticket = 0;
            if (Thread.CurrentThread != owner) return WrongThread;
            if (closed) return Stopped;
            if (publisher != IntPtr.Zero) return Busy;
            if (registration == ulong.MaxValue) return Exhausted;
            int status = openXR ? Xr.CreatePosePublisher(ref client, out publisher) :
                                  CreatePosePublisher(ref client, out publisher);
            if (status == 0) ticket = ++registration;
            return status;
        }

        public int Stop(ulong ticket)
        {
            if (Thread.CurrentThread != owner) return WrongThread;
            if (ticket == 0 || ticket > registration) return -1;
            if (ticket != registration || publisher == IntPtr.Zero) return 0;
            if (publishing) return Busy;
            int status = openXR ? Xr.DestroyPosePublisher(publisher) : DestroyPosePublisher(publisher);
            if (status == 0) publisher = IntPtr.Zero;
            return status;
        }

        public long LastCallbackNanoseconds { get; private set; }

        internal int Publish(ulong generation, ulong frame, RigidPose head, out int code)
        {
            code = 0;
            if (Thread.CurrentThread != owner) return WrongThread;
            if (publishing) return Busy;
            if (closed || publisher == IntPtr.Zero) return 0;
            publishing = true;
            int status;
            try
            {
                long elapsed;
                status = openXR ? Xr.PublishTrackingHead(publisher, generation, frame, ref head, out code, out elapsed) :
                                  PublishTrackingHead(publisher, generation, frame, ref head, out code, out elapsed);
                LastCallbackNanoseconds = elapsed;
            }
            finally
            {
                publishing = false;
                if (closed) Stop(registration);
            }
            if (status != 0) Stop(registration);
            return status;
        }

        internal void Close()
        {
            if (Thread.CurrentThread != owner) throw new InvalidOperationException("Pose host requires its frame owner.");
            closed = true;
            if (!publishing && publisher != IntPtr.Zero) Stop(registration);
        }
    }
}
