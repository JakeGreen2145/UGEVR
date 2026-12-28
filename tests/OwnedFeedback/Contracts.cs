// Compile only the adapter under test. No runtime, game or controller dependencies.
namespace Ugevr
{
    static class PublicKeyboardEReader
    {
        public static bool MatchesIdentity(System.Reflection.AssemblyName name,System.Guid module) {return false;}
    }
}
namespace UnityEngine { public struct Vector2 { public float x,y; } }
