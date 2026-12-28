namespace Ugevr
{
    public struct LegacyHandSample
    {
        public uint Index;
        public ulong Pressed;
        public double X, Y, Trigger;
    }

    public struct LegacyPairSample
    {
        public bool Available;
        public LegacyHandSample Left, Right;
    }

    public struct RewiredPanelTestHand
    {
        public uint Index;
        public ulong Pressed;
        public double Trigger;
        public RigidPose Aim;
    }

    public struct RewiredPairSample
    {
        public RewiredPanelTestHand Left, Right;
        public double CompletedAt;
    }
}

namespace Valve.VR
{
    public enum EVRButtonId { k_EButton_ApplicationMenu = 1, k_EButton_Axis0 = 32, k_EButton_Axis1 = 33 }
}
