using System;
using System.Reflection;
using System.Threading;
using Ugevr;
using UnityEngine.SceneManagement;

namespace UGEVR.Examples
{
    // The driver outlives the two additive scenes. Neither a saved numeric ID
    // nor the structural selector can authorize a new instance.
    internal sealed class DialRetention
    {
        readonly ProbeDial original;
        readonly DialLookup lookup;
        readonly AuthoringHandle handle;
        readonly Scene scene;
        int unloads;
        bool wrongScene, retired;

        internal static void CheckMetadata(Type type)
        {
            const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance;
            var level = type.GetProperty("Level", flags);
            var capture = type.GetMethod("Capture", flags, null, Type.EmptyTypes, null);
            DialScenario.Require(level != null && level.PropertyType == typeof(int) &&
                level.GetIndexParameters().Length == 0 && level.GetGetMethod() != null &&
                level.GetSetMethod() != null && capture != null && !capture.IsGenericMethod &&
                capture.ReturnType == typeof(void), "missing retained Level or Capture");
        }

        internal DialRetention(ProbeDial supplied)
        {
            original = supplied;
            scene = supplied.gameObject.scene;
            DialScenario.Require(DialLookup.Open(Thread.CurrentThread, supplied, out lookup, true, 37)
                == AuthoringStatus.Unique, "initial approval");
            DialScenario.Require(lookup.Lookup(out handle) == AuthoringStatus.Unique &&
                supplied.Level == 0 && supplied.Calls == 0, "unspent handle");
        }

        internal void Unloaded(Scene value)
        {
            ++unloads;
            if (value != scene) wrongScene = true;
        }

        internal void Retire()
        {
            DialScenario.Require(!retired && unloads == 1 && !wrongScene && original == null,
                                 "expected one exact scene unload and destroyed component");
            DialScenario.Require(lookup.ApplyOnce(handle) == AuthoringStatus.Destroyed,
                                 "unused operation survived unload");
            retired = true;
        }

        internal void Replace(ProbeDial replacement)
        {
            DialScenario.Require(retired && replacement != null && original == null, "replacement order");
            DialLookup fresh;
            DialScenario.Require(DialLookup.Open(Thread.CurrentThread, replacement, out fresh, true, 37)
                == AuthoringStatus.Unique, "fresh approval");
            AuthoringHandle next;
            DialScenario.Require(fresh.Lookup(out next) == AuthoringStatus.Unique &&
                handle.Selector.Matches(next.Selector), "expected identical structural selector");
            DialScenario.Require(lookup.ApplyOnce(handle) == AuthoringStatus.Stale &&
                fresh.ApplyOnce(handle) == AuthoringStatus.Stale && replacement.Level == 0 &&
                replacement.Calls == 0, "late handle reached replacement");
            DialScenario.Extension(fresh);
            DialScenario.Require(replacement.Level == 37 && replacement.Captured == 37 &&
                replacement.Calls == 1 && fresh.Revoke() == AuthoringStatus.Complete, "fresh effect");
        }
    }
}
