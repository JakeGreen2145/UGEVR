using System.Collections.Generic;

namespace Ugevr
{
    // Unity 2017 exposes only Equals(object) on these structs. Resolve equality
    // on the running Mono version so a newer reference assembly cannot bake in
    // a missing typed overload. Unity's approximate == would weaken ownership checks.
    internal static class UnityValue
    {
        internal static bool Same<T>(T left, T right) where T : struct
        {
            return EqualityComparer<T>.Default.Equals(left, right);
        }
    }
}
