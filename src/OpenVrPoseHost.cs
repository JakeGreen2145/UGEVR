using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ugevr
{
    // Owned by one injector. No discovery, file loading or second VR initialization.
    public sealed class OpenVrPoseHost
    {
        const int WrongThread = -5, Stopped = -7, Busy = -8, Exhausted = -10;
        readonly Thread owner = Thread.CurrentThread;
        IntPtr publisher;
        ulong registration;
        bool closed, publishing;

        internal OpenVrPoseHost() { }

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

        public int Start(Client client, out ulong ticket)
        {
            ticket = 0;
            if (Thread.CurrentThread != owner) return WrongThread;
            if (closed) return Stopped;
            if (publisher != IntPtr.Zero) return Busy;
            if (registration == ulong.MaxValue) return Exhausted;
            int status = CreatePosePublisher(ref client, out publisher);
            if (status == 0) ticket = ++registration;
            return status;
        }

        public int Stop(ulong ticket)
        {
            if (Thread.CurrentThread != owner) return WrongThread;
            if (ticket == 0 || ticket > registration) return -1;
            if (ticket != registration || publisher == IntPtr.Zero) return 0;
            if (publishing) return Busy;
            int status = DestroyPosePublisher(publisher);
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
                status = PublishTrackingHead(publisher, generation, frame, ref head, out code, out elapsed);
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
