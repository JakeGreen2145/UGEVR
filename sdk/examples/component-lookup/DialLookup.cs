using System;
using System.Reflection;
using System.Threading;
using Ugevr;
using UnityEngine;

namespace UGEVR.Examples
{
    // Source-linked with AuthoringBrowser in the cooperating player. No
    // object search outside the one supplied leaf or runtime member dispatch.
    public sealed class DialLookup
    {
        readonly Thread owner;
        readonly AuthoringBrowser browser;
        readonly GameObject[] roots;
        readonly ProbeDial dial;
        readonly AuthoringHandle selected;
        readonly int? approvedLevel;
        readonly int original;
        bool consumed, closed;

        DialLookup(Thread owner, AuthoringBrowser browser, GameObject[] roots, ProbeDial dial,
                   AuthoringHandle selected, int? approvedLevel)
        {
            this.owner = owner;
            this.browser = browser;
            this.roots = roots;
            this.dial = dial;
            this.selected = selected;
            this.approvedLevel = approvedLevel;
            original = dial.Level;
        }

        // Direct C# calls can still resolve when a public metadata row is absent.
        // Require the entire approved operation before exposing a writable scope.
        static bool HasSurface(bool edit)
        {
            const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance;
            var type = typeof(ProbeDial);
            var level = type.GetProperty("Level", flags);
            if (level == null || level.PropertyType != typeof(int) || level.GetIndexParameters().Length != 0 ||
                level.GetGetMethod() == null) return false;
            if (!edit) return true;
            var capture = type.GetMethod("Capture", flags, null, Type.EmptyTypes, null);
            return level.GetSetMethod() != null && capture != null && !capture.IsGenericMethod &&
                   capture.ReturnType == typeof(void);
        }

        public static AuthoringStatus Open(Thread unityThread, ProbeDial supplied, out DialLookup lookup,
                                           bool enabled = false, int? approvedLevel = null)
        {
            lookup = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (unityThread != Thread.CurrentThread) return AuthoringStatus.WrongThread;
            if (approvedLevel < 0 || approvedLevel > 100) return AuthoringStatus.InvalidScope;
            try {
                if (supplied == null) return AuthoringStatus.Destroyed;
                var root = supplied.gameObject;
                if (root == null) return AuthoringStatus.Destroyed;
                if (root.transform.childCount != 0) return AuthoringStatus.InvalidScope;
                var type = typeof(ProbeDial).AssemblyQualifiedName;
                if (String.IsNullOrEmpty(type)) return AuthoringStatus.Unavailable;
                var selector = new AuthoringSelector(root.scene.name, new[] { root.name }, type);
                var roots = new[] { root };
                var browser = new AuthoringBrowser(unityThread, true);
                AuthoringHandle selected;
                var status = browser.Resolve(roots, selector, out selected);
                if (status != AuthoringStatus.Unique) return status;
                if (!ReferenceEquals(selected.Target, supplied)) return AuthoringStatus.Stale;
                if (!HasSurface(approvedLevel.HasValue)) return AuthoringStatus.Unavailable;
                lookup = new DialLookup(unityThread, browser, roots, supplied, selected, approvedLevel);
                return AuthoringStatus.Unique;
            } catch (Exception) { return AuthoringStatus.Unavailable; }
        }

        public AuthoringStatus Lookup(out AuthoringHandle handle)
        {
            handle = null;
            var status = Validate(selected);
            if (status == AuthoringStatus.Unique) handle = selected;
            return status;
        }

        AuthoringStatus Validate(AuthoringHandle handle)
        {
            if (owner != Thread.CurrentThread) return AuthoringStatus.WrongThread;
            if (closed || !ReferenceEquals(handle, selected)) return AuthoringStatus.Stale;
            AuthoringStatus status;
            try {
                if (dial == null || roots[0] == null) status = AuthoringStatus.Destroyed;
                else if (!ReferenceEquals(dial.gameObject, roots[0])) status = AuthoringStatus.Stale;
                else if (roots[0].transform.childCount != 0) status = AuthoringStatus.InvalidScope;
                else status = browser.Validate(roots, handle);
            } catch (Exception) { status = AuthoringStatus.Unavailable; }
            if (status != AuthoringStatus.Unique) closed = true;
            return status;
        }

        public AuthoringStatus Read(AuthoringHandle handle, out int level)
        {
            level = 0;
            var status = Validate(handle);
            if (status != AuthoringStatus.Unique) return status;
            try { level = dial.Level; }
            catch (Exception) { closed = true; return AuthoringStatus.Unavailable; }
            return AuthoringStatus.Complete;
        }

        // Only the fixture's preapproved value and method. Never retry a
        // partially applied operation or overwrite a changed baseline.
        public AuthoringStatus ApplyOnce(AuthoringHandle handle)
        {
            var status = Validate(handle);
            if (status != AuthoringStatus.Unique) return status;
            if (!approvedLevel.HasValue) return AuthoringStatus.Disabled;
            if (consumed) return AuthoringStatus.Stale;
            consumed = true;
            try {
                if (dial.Level != original) return AuthoringStatus.Stale;
                dial.Level = approvedLevel.Value;
                status = Validate(handle);
                if (status != AuthoringStatus.Unique) return status;
                if (dial.Level != approvedLevel.Value) return AuthoringStatus.Stale;
                dial.Capture();
                return AuthoringStatus.Complete;
            } catch (Exception) { closed = true; return AuthoringStatus.Unavailable; }
        }

        public AuthoringStatus Revoke()
        {
            if (owner != Thread.CurrentThread) return AuthoringStatus.WrongThread;
            closed = true;
            return AuthoringStatus.Complete;
        }
    }
}
