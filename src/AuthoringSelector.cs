#nullable disable
using System;
using System.Collections.Generic;

namespace Ugevr
{
    // Only this structural value crosses a reload. Names are literal, including '/'.
    public sealed class AuthoringSelector
    {
        internal const int MaxDepth = 32, MaxText = 512;
        public readonly string SceneName;
        public readonly string ComponentType;
        readonly string[] path;
        public string[] Path { get { return (string[])path.Clone(); } }

        public AuthoringSelector(string sceneName, string[] path, string componentType = null)
        {
            if (string.IsNullOrEmpty(sceneName) || sceneName.Length > MaxText ||
                path == null || path.Length == 0 || path.Length > MaxDepth ||
                (componentType != null && (componentType.Length == 0 || componentType.Length > MaxText)))
                throw new ArgumentException("Invalid scene, path or component type.");
            this.path = (string[])path.Clone();
            foreach (string name in this.path)
                if (name == null || name.Length > MaxText)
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

        internal bool MatchesPath(string sceneName, List<string> segments)
        {
            if (SceneName != sceneName || path.Length != segments.Count) return false;
            for (int i = 0; i < path.Length; ++i)
                if (path[i] != segments[i]) return false;
            return true;
        }

        internal bool Matches(string sceneName, string componentType, int count)
        {
            return SceneName == sceneName && ComponentType == componentType && path.Length == count;
        }

        internal string Segment(int index) { return path[index]; }
        internal int PathLength { get { return path.Length; } }
    }
}
