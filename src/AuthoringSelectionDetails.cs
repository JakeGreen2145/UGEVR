using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // Immutable historical observation. This describes a structural binding,
    // never grants permission to act on it, and carries no Unity object references.
    public sealed class AuthoringSelectionDetails
    {
        public readonly AuthoringSelector Selector;
        public readonly long SnapshotRevision;
        readonly string[] components;

        internal AuthoringSelectionDetails(AuthoringSelector selector, long revision, string[] components)
        {
            Selector = selector;
            SnapshotRevision = revision;
            this.components = components;
        }

        public string[] ComponentTypes { get { return (string[])components.Clone(); } }
    }

    public sealed partial class AuthoringBrowser
    {
        long selectionSnapshotRevision;

        // Pointed is the exact hit supplied by the cooperative input owner. Do
        // not search the rest of the scene or substitute an ancestor or name match.
        public AuthoringStatus SnapshotPointedObject(GameObject[] approvedRoots, GameObject pointed,
            out AuthoringSelectionDetails details)
        {
            details = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            if (pointed == null) return AuthoringStatus.Destroyed;
            var objects = new List<AuthoringHandle>();
            var status = new Scan(this, null, objects).Run(approvedRoots);
            if (status != AuthoringStatus.Complete) return status;
            AuthoringHandle match = null;
            foreach (var candidate in objects)
            {
                if (!ReferenceEquals(candidate.Target, pointed)) continue;
                if (match != null) return AuthoringStatus.Ambiguous;
                match = candidate;
            }
            if (match == null) return AuthoringStatus.Missing;
            foreach (var candidate in objects)
            {
                if (!ReferenceEquals(candidate, match) && match.Selector.Matches(candidate.Selector))
                    return AuthoringStatus.Ambiguous;
            }
            try
            {
                var attached = pointed.GetComponents<Component>();
                if (attached.Length > MaxComponents || selectionSnapshotRevision == long.MaxValue)
                    return AuthoringStatus.LimitExceeded;
                var types = new string[attached.Length];
                for (int i = 0; i < attached.Length; i++)
                {
                    var component = attached[i];
                    if (component == null || !ReferenceEquals(component.gameObject, pointed))
                        return AuthoringStatus.Unavailable;
                    string name = component.GetType().AssemblyQualifiedName;
                    if (string.IsNullOrEmpty(name) || name.Length > MaxText) return AuthoringStatus.Unavailable;
                    types[i] = name;
                }
                details = new AuthoringSelectionDetails(match.Selector, ++selectionSnapshotRevision, types);
                return AuthoringStatus.Unique;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }
    }
}
