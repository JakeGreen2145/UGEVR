// Fixture-only compilation contracts for the linked production backend.
// The game-specific factory is unavailable in this assembly.
namespace Ugevr
{
    public interface IOwnedGamepad {}
    public interface IOwnedDualGamepad : IOwnedGamepad {}
    public interface IOwnedDualCancelGamepad : IOwnedDualGamepad {}
    public enum OwnedGamepadButton { South, West }
    public struct OwnedPadState
    {
        public bool Added, Enabled, Current, ButtonDown;
        public double X, Y;
        public bool Neutral => !ButtonDown && System.Math.Abs(X)<.001 && System.Math.Abs(Y)<.001;
    }
    public struct OwnedDualPadState
    {
        public OwnedPadState Pad;
        public double LookX, LookY, RightTrigger;
        public bool EastDown, SouthDown, StartDown;
        public bool Neutral => !StartDown && RightTrigger==0 && !EastDown && !SouthDown && Pad.Neutral &&
            System.Math.Abs(LookX)<.001 && System.Math.Abs(LookY)<.001;
    }
    public struct OwnedDualCancelPadState
    {
        public OwnedDualPadState Dual;
        public bool EastDown;
    }
    // Authored software samples only. No native action transport is linked.
    internal struct ActionHand { internal uint Primary; internal float Trigger, Squeeze; }
    internal struct ActionPair
    {
        internal ulong Generation, Number;
        internal long DisplayTime;
        internal uint Profile;
        internal ActionHand Left, Right;
    }
    public interface IOpenXRLocalGamepad { bool TryGetLocalGamepad(out LocalGamepadSample sample); }
    public struct LocalGamepadSample
    {
        public int DeviceId, UnityFrame;
        public ulong Sequence;
        public OwnedDualPadState State;
    }

    static class PublicKeyboardEReader
    {
        public static bool MatchesIdentity(System.Reflection.AssemblyName name, System.Guid module)
        {
            return false;
        }
    }
}
