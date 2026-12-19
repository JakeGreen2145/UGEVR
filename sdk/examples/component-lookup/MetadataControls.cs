#if DIAL_CONTROL
using System;
using System.Threading;
using Ugevr;
using UnityEngine;

namespace UGEVR.Examples
{
    // Only the offline project substitutes this type. All direct calls still
    // compile so a missing admission check would expose an editable target.
    public sealed class ProbeDial : MonoBehaviour
    {
#if NO_PROPERTY
        public int Level;
#elif NO_GETTER
        public int Level { internal get; set; }
#elif NO_SETTER
        public int Level { get; internal set; }
#else
        public int Level { get; set; }
#endif
        public int Captured { get; private set; }
        public int Calls { get; private set; }

#if NO_CAPTURE
        internal void Capture()
#elif WRONG_SIGNATURE
        public void Capture(int ignored = 0)
#else
        public void Capture()
#endif
        {
            Captured = Level;
            ++Calls;
        }
    }

    static class MetadataControls
    {
        static void Main()
        {
            var root = new GameObject("Private dial");
            var dial = new ProbeDial { Id = 42, gameObject = root, Level = 11 };
            root.Attached.Add(dial);
            var owner = Thread.CurrentThread;
            DialLookup scope;
            DialScenario.Require(DialLookup.Open(owner, dial, out scope, true, 37) == AuthoringStatus.Unavailable &&
                                 scope == null, "missing metadata granted an edit");
            var read = DialLookup.Open(owner, dial, out scope, true);
#if NO_PROPERTY || NO_GETTER
            DialScenario.Require(read == AuthoringStatus.Unavailable && scope == null, "missing public getter");
#else
            AuthoringHandle handle;
            int level;
            DialScenario.Require(read == AuthoringStatus.Unique && scope.Lookup(out handle) == AuthoringStatus.Unique &&
                                 scope.Read(handle, out level) == AuthoringStatus.Complete && level == 11 &&
                                 scope.ApplyOnce(handle) == AuthoringStatus.Disabled, "read-only scope");
#endif
            DialScenario.Require(dial.Level == 11 && dial.Calls == 0 && dial.Captured == 0, "partial effect");
            Console.WriteLine("SIMULATED " + typeof(ProbeDial).Assembly.GetName().Name + " refused before edit");
        }
    }
}
#endif
