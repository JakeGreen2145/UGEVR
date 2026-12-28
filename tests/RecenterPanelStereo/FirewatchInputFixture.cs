namespace Ugevr
{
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
    public enum EVRButtonId { k_EButton_Axis0 = 32 }
}
