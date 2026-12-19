using System;
using System.Threading;
using Ugevr;

namespace UGEVR.Examples
{
    // Same extension and assertions for the cooperative player and CLR model.
    internal static class DialScenario
    {
        internal static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        internal static AuthoringHandle Extension(DialLookup scope)
        {
            AuthoringHandle handle;
            int value;
            Require(scope.Lookup(out handle) == AuthoringStatus.Unique &&
                    handle.Selector.ComponentType == typeof(ProbeDial).AssemblyQualifiedName, "typed lookup");
            Require(scope.Read(handle, out value) == AuthoringStatus.Complete && value == 0, "initial level");
            Require(scope.ApplyOnce(handle) == AuthoringStatus.Complete, "approved operation");
            Require(scope.Read(handle, out value) == AuthoringStatus.Complete && value == 37, "readback");
            Require(scope.ApplyOnce(handle) == AuthoringStatus.Stale, "replay");
            return handle;
        }

        internal static DialLookup Start(ProbeDial supplied, out AuthoringHandle retained)
        {
            DialLookup scope;
            var thread = Thread.CurrentThread;
            Require(DialLookup.Open(thread, supplied, out scope) == AuthoringStatus.Disabled && scope == null,
                    "default inactive");
            Require(DialLookup.Open(thread, supplied, out scope, true) == AuthoringStatus.Unique, "read-only open");
            AuthoringHandle readOnly;
            Require(scope.Lookup(out readOnly) == AuthoringStatus.Unique &&
                    scope.ApplyOnce(readOnly) == AuthoringStatus.Disabled && supplied.Calls == 0 &&
                    supplied.Level == 0, "lookup grants no write");
            Require(scope.Revoke() == AuthoringStatus.Complete, "retire read-only scope");
            Require(DialLookup.Open(thread, supplied, out scope, true, 37) == AuthoringStatus.Unique, "explicit grant");
            Require(scope.ApplyOnce(readOnly) == AuthoringStatus.Stale, "foreign handle");
            retained = Extension(scope);
            Require(supplied.Level == 37 && supplied.Captured == 37 && supplied.Calls == 1, "exact effect");
            return scope;
        }

        internal static void Replaced(DialLookup prior, AuthoringHandle retained, ProbeDial replacement)
        {
            int value;
            Require(prior.Read(retained, out value) == AuthoringStatus.Destroyed && value == 0,
                    "destroyed handle");
            Require(prior.ApplyOnce(retained) == AuthoringStatus.Stale, "retired operation");
            DialLookup next;
            Require(DialLookup.Open(Thread.CurrentThread, replacement, out next, true, 37)
                    == AuthoringStatus.Unique, "fresh grant");
            Require(next.ApplyOnce(retained) == AuthoringStatus.Stale &&
                    replacement.Level == 0 && replacement.Calls == 0, "replacement untouched");
            var current = Extension(next);
            Require(replacement.Level == 37 && replacement.Captured == 37 && replacement.Calls == 1,
                    "replacement effect");
            Require(next.Revoke() == AuthoringStatus.Complete &&
                    next.Read(current, out value) == AuthoringStatus.Stale, "opt-out");
        }
    }
}
