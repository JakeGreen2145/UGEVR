using System.Collections.Generic;

// Stand-ins only for engine lifecycle and logging. The scenario, recipient
// and Steam Input adapter used by the offline executable are the real sources.
namespace UnityEngine
{
    public class MonoBehaviour
    {
        public bool isActiveAndEnabled = true;
    }

    public static class Debug
    {
        public static readonly List<string> Lines = new List<string>();
        public static void Log(object value) { Lines.Add(value.ToString()); }
    }
}
