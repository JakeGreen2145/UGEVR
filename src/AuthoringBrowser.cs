using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Ugevr
{
    public enum AuthoringStatus
    {
        Complete, Unique, Missing, Ambiguous, Destroyed, Stale,
        Disabled, WrongThread, InvalidScope, LimitExceeded, Unavailable
    }

    // Only this structural value crosses a reload. Names are literal, including '/'.
    public sealed class AuthoringSelector
    {
        public readonly string SceneName;
        public readonly string ComponentType;
        readonly string[] path;
        public string[] Path { get { return (string[])path.Clone(); } }

        public AuthoringSelector(string sceneName, string[] path, string componentType = null)
        {
            if (string.IsNullOrEmpty(sceneName) || sceneName.Length > AuthoringBrowser.MaxText ||
                path == null || path.Length == 0 || path.Length > AuthoringBrowser.MaxDepth ||
                (componentType != null && (componentType.Length == 0 || componentType.Length > AuthoringBrowser.MaxText)))
                throw new ArgumentException("Invalid scene, path or component type.");
            this.path = (string[])path.Clone();
            foreach (string name in this.path)
                if (name == null || name.Length > AuthoringBrowser.MaxText)
                    throw new ArgumentException("Invalid path segment.");
            SceneName = sceneName;
            ComponentType = componentType;
        }

        internal bool Matches(AuthoringSelector other)
        {
            if (SceneName != other.SceneName || ComponentType != other.ComponentType ||
                path.Length != other.path.Length) return false;
            for (int i = 0; i < path.Length; ++i)
                if (path[i] != other.path[i]) return false;
            return true;
        }
    }

    public sealed class AuthoringHandle
    {
        public readonly AuthoringSelector Selector;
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

    public sealed class AuthoringBrowser
    {
        public const int MaxRoots = 32, MaxObjects = 512, MaxDepth = 32,
                         MaxComponents = 2048, MaxText = 512;
        readonly Thread mainThread;
        readonly bool enabled;

        public AuthoringBrowser(Thread unityMainThread, bool explicitlyEnabled = false)
        {
            if (unityMainThread == null) throw new ArgumentNullException("unityMainThread");
            mainThread = unityMainThread;
            enabled = explicitlyEnabled;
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

        sealed class Scan
        {
            readonly AuthoringBrowser owner;
            readonly AuthoringSelector wanted;
            readonly List<string> path = new List<string>();
            int objects, components;
            internal readonly List<AuthoringSelector> Entries = new List<AuthoringSelector>();
            internal int Count;
            internal AuthoringHandle Match;

            internal Scan(AuthoringBrowser owner, AuthoringSelector wanted)
            {
                this.owner = owner;
                this.wanted = wanted;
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
                var segments = path.ToArray();
                Record(root, scene, node, new AuthoringSelector(sceneName, segments));

                // These Mono versions expose component enumeration as one bulk read per object.
                var attached = node.GetComponents<Component>();
                if (attached.Length > MaxComponents - components) return AuthoringStatus.LimitExceeded;
                components += attached.Length;
                foreach (var component in attached)
                {
                    if (ReferenceEquals(component, null)) return AuthoringStatus.Unavailable;
                    if (component == null) return AuthoringStatus.Destroyed;
                    string type = component.GetType().AssemblyQualifiedName;
                    if (string.IsNullOrEmpty(type)) return AuthoringStatus.Unavailable;
                    if (type.Length > MaxText) return AuthoringStatus.LimitExceeded;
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
                if (wanted == null) Entries.Add(selector);
                else if (wanted.Matches(selector) && ++Count == 1)
                    Match = new AuthoringHandle(owner, root, scene, target, selector);
            }
        }
    }
}
