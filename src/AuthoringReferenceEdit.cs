using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    public enum AuthoringReferenceStatus
    {
        Disabled, WrongThread, Busy, WrongType, Missing, Ambiguous, Destroyed, InvalidScope,
        StaleIdentity, Unavailable, Previewed, Applied, Unchanged, Restored, ExternalChange, EffectUnknown
    }

    public sealed class AuthoringReferencePreview
    {
        public readonly AuthoringReferenceRecord Record;
        public readonly AuthoringHandle Renderer, Anchor;
        public const string Member = "UnityEngine.Renderer.probeAnchor = UnityEngine.Transform";

        internal AuthoringReferencePreview(AuthoringReferenceRecord record, AuthoringHandle renderer,
            AuthoringHandle anchor)
        {
            Record = record;
            Renderer = renderer;
            Anchor = anchor;
        }
    }

    // Fixed typed operation. The host supplies approved roots at a synchronized Unity phase.
    public sealed class AuthoringReferenceEdit
    {
        readonly AuthoringBrowser browser;
        readonly Thread thread;
        readonly string game, build;
        readonly Func<AuthoringReferenceRecord> loadCurrent;
        readonly bool enabled;
        AuthoringReferencePreview pending, applied;
        Transform original;
        bool busy;

        public AuthoringReferenceEdit(AuthoringBrowser browser, Thread unityThread,
            string gameId, string buildSha256, Func<AuthoringReferenceRecord> loadCurrent,
            bool explicitlyEnabled = false)
        {
            if (browser == null || unityThread == null || unityThread != Thread.CurrentThread ||
                string.IsNullOrEmpty(gameId) || !AuthoringReferenceRecord.IsBuildHash(buildSha256) ||
                loadCurrent == null) throw new ArgumentException("Incomplete authoring reference host.");
            this.browser = browser;
            thread = unityThread;
            game = gameId;
            build = buildSha256;
            this.loadCurrent = loadCurrent;
            enabled = explicitlyEnabled;
        }

        public AuthoringReferenceStatus Preview(GameObject[] roots, AuthoringReferenceRecord record,
            out AuthoringReferencePreview preview)
        {
            preview = null;
            if (Thread.CurrentThread != thread) return AuthoringReferenceStatus.WrongThread;
            if (!enabled) return AuthoringReferenceStatus.Disabled;
            if (busy || applied != null) return AuthoringReferenceStatus.Busy;
            pending = null;
            if (record == null || record.Removed || record.Revision <= 0 ||
                record.Game != game || record.Build != build) return AuthoringReferenceStatus.StaleIdentity;

            AuthoringHandle renderer, anchor;
            var status = Resolve(roots, record.Renderer, typeof(MeshRenderer), out renderer);
            if (status != AuthoringReferenceStatus.Previewed) return status;
            status = Resolve(roots, record.Anchor, typeof(Transform), out anchor);
            if (status != AuthoringReferenceStatus.Previewed) return status;
            if (renderer.Scene != anchor.Scene) return AuthoringReferenceStatus.StaleIdentity;
            preview = pending = new AuthoringReferencePreview(record, renderer, anchor);
            return AuthoringReferenceStatus.Previewed;
        }

        // Passing the exact preview is the host's explicit approval. It is consumed once.
        public AuthoringReferenceStatus Apply(GameObject[] roots, AuthoringReferencePreview approved)
        {
            if (Thread.CurrentThread != thread) return AuthoringReferenceStatus.WrongThread;
            if (!enabled) return AuthoringReferenceStatus.Disabled;
            if (busy) return AuthoringReferenceStatus.Busy;
            if (approved == null || !ReferenceEquals(approved, pending))
                return AuthoringReferenceStatus.StaleIdentity;
            pending = null;
            busy = true;
            try
            {
                var status = Validate(roots, approved);
                if (status != AuthoringReferenceStatus.Previewed) return status;
                AuthoringReferenceRecord current;
                try { current = loadCurrent(); }
                catch (Exception) { return AuthoringReferenceStatus.Unavailable; }
                if (!approved.Record.Matches(current)) return AuthoringReferenceStatus.StaleIdentity;
                status = Validate(roots, approved);
                if (status != AuthoringReferenceStatus.Previewed) return status;
                var renderer = (MeshRenderer)approved.Renderer.Target;
                var anchor = (Transform)approved.Anchor.Target;
                original = renderer.probeAnchor;
                if (ReferenceEquals(original, anchor)) return AuthoringReferenceStatus.Unchanged;
                if (original == null && !ReferenceEquals(original, null)) return AuthoringReferenceStatus.Destroyed;
                renderer.probeAnchor = anchor;
                applied = approved;
                return AuthoringReferenceStatus.Applied;
            }
            catch (Exception) { return AuthoringReferenceStatus.EffectUnknown; }
            finally
            {
                if (applied == null) original = null;
                busy = false;
            }
        }

        // Unsave changes the file only. Restore is a separate explicit live operation.
        public AuthoringReferenceStatus Restore(GameObject[] roots, AuthoringReferencePreview approved)
        {
            if (Thread.CurrentThread != thread) return AuthoringReferenceStatus.WrongThread;
            if (!enabled) return AuthoringReferenceStatus.Disabled;
            if (busy) return AuthoringReferenceStatus.Busy;
            if (approved == null || !ReferenceEquals(approved, applied))
                return AuthoringReferenceStatus.StaleIdentity;
            applied = null;
            var previous = original;
            original = null;
            busy = true;
            try
            {
                var status = ValidateEndpoint(roots, approved.Record.Renderer, approved.Renderer);
                if (status != AuthoringStatus.Unique) return Classify(status);
                var renderer = (MeshRenderer)approved.Renderer.Target;
                if (!ReferenceEquals(renderer.probeAnchor, approved.Anchor.Target))
                    return AuthoringReferenceStatus.ExternalChange;
                if (previous == null && !ReferenceEquals(previous, null)) return AuthoringReferenceStatus.Destroyed;
                renderer.probeAnchor = previous;
                return AuthoringReferenceStatus.Restored;
            }
            catch (Exception) { return AuthoringReferenceStatus.EffectUnknown; }
            finally { busy = false; }
        }

        AuthoringReferenceStatus Resolve(GameObject[] roots, AuthoringSelector selector,
            Type component, out AuthoringHandle target)
        {
            target = null;
            AuthoringHandle obj;
            var status = browser.Resolve(roots, selector, out obj);
            if (status != AuthoringStatus.Unique) return Classify(status);
            var typed = new AuthoringSelector(selector.SceneName, selector.Path, component.AssemblyQualifiedName);
            status = browser.Resolve(roots, typed, out target);
            return status == AuthoringStatus.Missing ? AuthoringReferenceStatus.WrongType : Classify(status);
        }

        AuthoringReferenceStatus Validate(GameObject[] roots, AuthoringReferencePreview preview)
        {
            var status = ValidateEndpoint(roots, preview.Record.Renderer, preview.Renderer);
            if (status != AuthoringStatus.Unique) return Classify(status);
            return Classify(ValidateEndpoint(roots, preview.Record.Anchor, preview.Anchor));
        }

        AuthoringStatus ValidateEndpoint(GameObject[] roots, AuthoringSelector selector, AuthoringHandle endpoint)
        {
            var status = browser.Validate(roots, endpoint);
            if (status != AuthoringStatus.Unique) return status;
            AuthoringHandle obj;
            // A duplicate object may lack the selected component. The structural
            // path still has to identify one object to apply a persisted reference.
            return browser.Resolve(roots, selector, out obj);
        }

        static AuthoringReferenceStatus Classify(AuthoringStatus status)
        {
            switch (status)
            {
                case AuthoringStatus.Unique: return AuthoringReferenceStatus.Previewed;
                case AuthoringStatus.Disabled: return AuthoringReferenceStatus.Disabled;
                case AuthoringStatus.WrongThread: return AuthoringReferenceStatus.WrongThread;
                case AuthoringStatus.Missing: return AuthoringReferenceStatus.Missing;
                case AuthoringStatus.Ambiguous: return AuthoringReferenceStatus.Ambiguous;
                case AuthoringStatus.Destroyed: return AuthoringReferenceStatus.Destroyed;
                case AuthoringStatus.Stale: return AuthoringReferenceStatus.StaleIdentity;
                case AuthoringStatus.InvalidScope: return AuthoringReferenceStatus.InvalidScope;
                default: return AuthoringReferenceStatus.Unavailable;
            }
        }
    }
}
