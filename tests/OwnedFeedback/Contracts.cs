// Compile only the adapter under test. No runtime, game or controller dependencies.
namespace Ugevr
{
    public interface IOwnedGamepad {}
    public interface IOwnedDualGamepad : IOwnedGamepad {}
    public interface IOwnedDualCancelGamepad : IOwnedDualGamepad {}
    public enum OwnedGamepadButton { South,West }
    public struct OwnedPadState { public bool Added,Enabled,Current,ButtonDown; public double X,Y; }
    public struct OwnedDualPadState { public OwnedPadState Pad; public double LookX,LookY,RightTrigger; public bool EastDown,SouthDown,StartDown; }
    public struct OwnedDualCancelPadState { public OwnedDualPadState Dual; public bool EastDown; }
    static class PublicKeyboardEReader
    {
        public static bool MatchesIdentity(System.Reflection.AssemblyName name,System.Guid module) {return false;}
    }
}
namespace UnityEngine { public struct Vector2 { public float x,y; } }
