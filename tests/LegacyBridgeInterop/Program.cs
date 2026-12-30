using System;
using System.Runtime.InteropServices;
using Ugevr;

namespace UnityEngine
{
    // This is the only simulated managed Unity API. Delaying delivery lets us
    // check both sides of the real P/Invoke boundary before and after a drain.
    internal static class GL
    {
        internal static int Pending;
        public static void IssuePluginEvent(int ticket) => Pending = ticket;
    }
}

internal static class Program
{
    const string Bridge = "UnityVRRenderBridge";
    [DllImport("d3d11", ExactSpelling = true)]
    static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags,
        IntPtr levels, uint count, uint sdk, out IntPtr device, IntPtr level, IntPtr context);
    [DllImport(Bridge, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern void UnitySetGraphicsDevice(IntPtr device, int renderer, int change);
    [DllImport(Bridge, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern void UnityRenderEvent(int ticket);
    [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)]
    static extern void SetFrameState(ulong generation, ulong frame);
    [DllImport(Bridge, CallingConvention = CallingConvention.Cdecl)]
    static extern ulong GetCompletedDrainGeneration();

    static void Main()
    {
        const int warp = 5, d3d11 = 2;
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, warp, IntPtr.Zero, 0,
            IntPtr.Zero, 0, 7, out var device, IntPtr.Zero, IntPtr.Zero));
        try
        {
            UnitySetGraphicsDevice(device, d3d11, 0);
            using (var owner = new LegacyOpenVrEvents())
            {
                SetFrameState(1, 1);
                owner.Issue(3);
                int ticket = UnityEngine.GL.Pending;
                UnityRenderEvent(3);
                if (ticket <= 0 || GetCompletedDrainGeneration() != 0)
                    throw new Exception("Raw event unexpectedly completed a drain.");
                UnityRenderEvent(ticket);
                if (GetCompletedDrainGeneration() != 1) throw new Exception("Drain not acknowledged.");
                owner.DrainAcknowledged();
                SetFrameState(2, 1);
                owner.Issue(3);
                if (ticket == UnityEngine.GL.Pending) throw new Exception("Reused ticket.");
            }
            UnityRenderEvent(UnityEngine.GL.Pending);
            if (GetCompletedDrainGeneration() != 2) throw new Exception("Lost terminal drain.");
            using (new LegacyOpenVrEvents()) { }
            Console.WriteLine($"Managed/native legacy callback checks passed ({IntPtr.Size * 8}-bit).");
        }
        finally
        {
            UnitySetGraphicsDevice(IntPtr.Zero, d3d11, 1);
            Marshal.Release(device);
        }
    }
}
