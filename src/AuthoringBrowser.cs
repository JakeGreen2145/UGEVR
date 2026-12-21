using System;
using System.Collections.Generic;
using System.Threading;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Ugevr
{
    public enum AuthoringStatus
    {
        Complete, Unique, Missing, Ambiguous, Destroyed, Stale,
        Disabled, WrongThread, InvalidScope, LimitExceeded, Unavailable, UnsupportedComponent
    }

    public sealed class AuthoringHandle
    {
        public readonly AuthoringSelector Selector;
        internal readonly object InspectionIdentity = new object();
        internal readonly AuthoringBrowser Owner;
        internal readonly GameObject Root;
        internal readonly Object Target;
        internal readonly Scene Scene;

        internal AuthoringHandle(AuthoringBrowser owner, GameObject root, Scene scene,
                                 Object target, AuthoringSelector selector)
        {
            Owner = owner;
            Root = root;
            Scene = scene;
            Target = target;
            Selector = selector;
        }
    }

    public sealed partial class AuthoringBrowser
    {
        public const int MaxRoots = 32, MaxObjects = 512, MaxDepth = AuthoringSelector.MaxDepth,
                         MaxComponents = 2048, MaxText = AuthoringSelector.MaxText;
        readonly Thread mainThread;
        readonly bool enabled;

        public AuthoringBrowser(Thread unityMainThread, bool explicitlyEnabled = false)
        {
            if (unityMainThread == null) throw new ArgumentNullException("unityMainThread");
            mainThread = unityMainThread;
            enabled = explicitlyEnabled;
        }

        // Flow-style YAML using only JSON arrays and strings. Caller owns local publication.
        public AuthoringStatus Snapshot(GameObject[] approvedRoots, string gameId, string buildSha256,
            out string yaml)
        {
            yaml = null;
            if (string.IsNullOrEmpty(gameId) || gameId.Length > 64 ||
                string.IsNullOrEmpty(buildSha256) || buildSha256.Length != 64)
                return AuthoringStatus.InvalidScope;
            AuthoringSelector[] rows;
            var status = Browse(approvedRoots, out rows);
            if (status != AuthoringStatus.Complete) return status;
            var result = new StringBuilder("[[\"ugevr-objects-v1\",");
            Quote(result, gameId);
            result.Append(',');
            Quote(result, buildSha256);
            result.Append(']');
            foreach (var row in rows)
            {
                result.Append(",\n[");
                Quote(result, row.SceneName);
                result.Append(',');
                Quote(result, row.ComponentType ?? "");
                foreach (var segment in row.Path)
                {
                    result.Append(',');
                    Quote(result, segment);
                }
                result.Append(']');
                if (result.Length >= 2097152) return AuthoringStatus.LimitExceeded;
            }
            yaml = result.Append(']').ToString();
            return AuthoringStatus.Complete;
        }

        static void Quote(StringBuilder builder, string value)
        {
            builder.Append('"');
            foreach (char c in value)
            {
                if (c < 32 || c > 126 || c == '"' || c == '\\')
                    builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else builder.Append(c);
            }
            builder.Append('"');
        }

        public AuthoringStatus Browse(GameObject[] approvedRoots, out AuthoringSelector[] entries)
        {
            entries = new AuthoringSelector[0];
            var scan = new Scan(this, null);
            var status = scan.Run(approvedRoots);
            if (status == AuthoringStatus.Complete) entries = scan.Entries.ToArray();
            return status;
        }

        public AuthoringStatus Resolve(GameObject[] approvedRoots, AuthoringSelector selector,
                                       out AuthoringHandle handle)
        {
            handle = null;
            if (selector == null) throw new ArgumentNullException("selector");
            var scan = new Scan(this, selector);
            var status = scan.Run(approvedRoots);
            if (status != AuthoringStatus.Complete) return status;
            if (scan.Count == 0) return AuthoringStatus.Missing;
            if (scan.Count > 1) return AuthoringStatus.Ambiguous;
            handle = scan.Match;
            return AuthoringStatus.Unique;
        }

        public AuthoringStatus Validate(GameObject[] approvedRoots, AuthoringHandle handle)
        {
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            if (handle == null || handle.Owner != this) return AuthoringStatus.Stale;
            try
            {
                if (handle.Target == null || handle.Root == null) return AuthoringStatus.Destroyed;
                AuthoringHandle current;
                var status = Resolve(approvedRoots, handle.Selector, out current);
                if (status == AuthoringStatus.Missing) return AuthoringStatus.Stale;
                if (status != AuthoringStatus.Unique) return status;
                return ReferenceEquals(handle.Target, current.Target) &&
                       ReferenceEquals(handle.Root, current.Root) && handle.Scene == current.Scene
                    ? AuthoringStatus.Unique : AuthoringStatus.Stale;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }

        // Call after validating the typed handle. A unique component type cannot disambiguate its owner.
        internal AuthoringStatus ValidateComponentOwner(GameObject[] roots, AuthoringHandle selected, Component component,
                                                        out GameObject owner)
        {
            owner = null;
            var selector = selected.Selector;
            AuthoringHandle current;
            var status = Resolve(roots, new AuthoringSelector(selector.SceneName, selector.Path), out current);
            if (status != AuthoringStatus.Unique) return status;
            try
            {
                if (component == null) return AuthoringStatus.Destroyed;
                var candidate = (GameObject)current.Target;
                if (!ReferenceEquals(component.gameObject, candidate)) return AuthoringStatus.Stale;
                owner = candidate;
                return AuthoringStatus.Unique;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }

        sealed class Scan
        {
            readonly AuthoringBrowser owner;
            readonly AuthoringSelector wanted;
            readonly List<AuthoringHandle> objectsFound;
            readonly List<string> path = new List<string>();
            int objects, components;
            internal readonly List<AuthoringSelector> Entries;
            internal int Count;
            internal AuthoringHandle Match;

            internal Scan(AuthoringBrowser owner, AuthoringSelector wanted, List<AuthoringHandle> objectsFound = null)
            {
                this.owner = owner;
                this.wanted = wanted;
                this.objectsFound = objectsFound;
                if (wanted == null && objectsFound == null) Entries = new List<AuthoringSelector>();
            }

            internal AuthoringStatus Run(GameObject[] roots)
            {
                if (!owner.enabled) return AuthoringStatus.Disabled;
                if (Thread.CurrentThread != owner.mainThread) return AuthoringStatus.WrongThread;
                if (roots == null || roots.Length == 0) return AuthoringStatus.InvalidScope;
                if (roots.Length > MaxRoots) return AuthoringStatus.LimitExceeded;
                try
                {
                    foreach (var root in roots)
                    {
                        if (root == null) return AuthoringStatus.Destroyed;
                        var scene = root.scene;
                        if (!scene.IsValid() || !scene.isLoaded) return AuthoringStatus.Unavailable;
                        string name = scene.name;
                        if (string.IsNullOrEmpty(name)) return AuthoringStatus.Unavailable;
                        if (name.Length > MaxText) return AuthoringStatus.LimitExceeded;
                        var status = Visit(root, scene, name, root);
                        if (status != AuthoringStatus.Complete) return status;
                    }
                    return AuthoringStatus.Complete;
                }
                catch (Exception) { return AuthoringStatus.Unavailable; }
            }

            AuthoringStatus Visit(GameObject root, Scene scene, string sceneName, GameObject node)
            {
                if (++objects > MaxObjects || path.Count >= MaxDepth) return AuthoringStatus.LimitExceeded;
                if (node == null) return AuthoringStatus.Destroyed;
                string name = node.name;
                if (name == null) return AuthoringStatus.Unavailable;
                if (name.Length > MaxText) return AuthoringStatus.LimitExceeded;
                path.Add(name);
                bool resolveOnly = wanted != null && objectsFound == null;
                bool pathMatches = false;
                string[] segments = null;
                if (resolveOnly)
                {
                    pathMatches = wanted.MatchesPath(sceneName, path);
                    if (pathMatches && wanted.ComponentType == null && ++Count == 1)
                        Match = new AuthoringHandle(owner, root, scene, node, wanted);
                }
                else
                {
                    segments = path.ToArray();
                    Record(root, scene, node, new AuthoringSelector(sceneName, segments));
                }

                // These Mono versions expose component enumeration as one bulk read per object.
                var attached = node.GetComponents<Component>();
                if (attached.Length > MaxComponents - components) return AuthoringStatus.LimitExceeded;
                components += attached.Length;
                for (int c = 0; c < attached.Length; ++c)
                {
                    var component = attached[c];
                    if (ReferenceEquals(component, null)) return AuthoringStatus.Unavailable;
                    if (component == null) return AuthoringStatus.Destroyed;
                    string type = component.GetType().AssemblyQualifiedName;
                    if (string.IsNullOrEmpty(type)) return AuthoringStatus.Unavailable;
                    if (type.Length > MaxText) return AuthoringStatus.LimitExceeded;
                    if (resolveOnly)
                    {
                        if (pathMatches && wanted.ComponentType == type && ++Count == 1)
                            Match = new AuthoringHandle(owner, root, scene, component, wanted);
                    }
                    else if (objectsFound == null)
                        Record(root, scene, component, new AuthoringSelector(sceneName, segments, type));
                }

                var transform = node.transform;
                int children = transform.childCount;
                if (children > MaxObjects - objects || (children > 0 && path.Count >= MaxDepth))
                    return AuthoringStatus.LimitExceeded;
                for (int i = 0; i < children; ++i)
                {
                    if (objects >= MaxObjects) return AuthoringStatus.LimitExceeded;
                    var child = transform.GetChild(i);
                    if (child == null) return AuthoringStatus.Destroyed;
                    var status = Visit(root, scene, sceneName, child.gameObject);
                    if (status != AuthoringStatus.Complete) return status;
                }
                path.RemoveAt(path.Count - 1);
                return AuthoringStatus.Complete;
            }

            void Record(GameObject root, Scene scene, Object target, AuthoringSelector selector)
            {
                if (objectsFound != null)
                {
                    if (target is GameObject) objectsFound.Add(new AuthoringHandle(owner, root, scene, target, selector));
                }
                else if (wanted == null) Entries.Add(selector);
                else if (wanted.Matches(selector) && ++Count == 1)
                    Match = new AuthoringHandle(owner, root, scene, target, selector);
            }
        }
    }
}
