using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    internal static class OpenXRD3D11Handoff
    {
        const string Library = "UGEVR.OpenXR.dll";

        [StructLayout(LayoutKind.Sequential)]
        internal struct Frame : IEquatable<Frame>
        {
            internal ulong Generation, Number;
            internal long DisplayTime;

            public bool Equals(Frame other)
            {
                return Generation == other.Generation && Number == other.Number && DisplayTime == other.DisplayTime;
            }

            public override bool Equals(object obj)
            {
                return obj is Frame && Equals((Frame)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Generation.GetHashCode();
                    hash = (hash * 397) ^ Number.GetHashCode();
                    hash = (hash * 397) ^ DisplayTime.GetHashCode();
                    return hash;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Eye
        {
            internal float Qx, Qy, Qz, Qw;
            internal float X, Y, Z;
            internal float AngleLeft, AngleRight, AngleUp, AngleDown;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Prediction
        {
            internal Frame Id;
            internal uint Width, Height;
            internal Eye Left, Right;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "UgevrXrTake")]
        internal static extern int Take(IntPtr host, out Prediction prediction);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "UgevrXrRenderEvent")]
        internal static extern IntPtr RenderEvent();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "UgevrXrQueue")]
        static extern int Queue(IntPtr host, ref Frame id, IntPtr left, IntPtr right);

        // A positive ticket must be issued with RenderEvent() and host after both eye writes.
        internal static int Submit(IntPtr host, Frame id, IntPtr left, IntPtr right)
        {
            if (left == IntPtr.Zero || right == IntPtr.Zero) return 0;
            return Queue(host, ref id, left, right);
        }

        internal static int Skip(IntPtr host, Frame id)
        {
            return Queue(host, ref id, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
