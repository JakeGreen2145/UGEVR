using System.Runtime.InteropServices;

namespace Ugevr
{
    // Value copies only. The callback's native pointer never escapes its call.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActionPose
    {
        internal float Qx, Qy, Qz, Qw, X, Y, Z;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActionHand
    {
        internal float X, Y, Trigger, Squeeze;
        internal uint Primary;
        internal ActionPose Aim, Grip;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ActionPair
    {
        internal ulong Generation, Number;
        internal long DisplayTime;
        internal uint Profile;
        internal ActionHand Left, Right;
    }
}
