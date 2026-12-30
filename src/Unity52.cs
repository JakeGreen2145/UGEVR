#if UGEVR_UNITY52
global using Scene = UnityEngine.SceneManagement.LegacyLevel;
global using SceneManager = UnityEngine.SceneManagement.LegacyLevels;
using System;

namespace UnityEngine.SceneManagement
{
    // Pre-SceneManager players expose a level index and name. Reloads can
    // reuse both, so each load notification also retires the previous epoch.
    internal readonly struct LegacyLevel : IEquatable<LegacyLevel>
    {
        readonly int index;
        readonly long epoch;
        internal readonly string name;
        internal LegacyLevel(int index, string name, long epoch)
        {
            this.index = index;
            this.name = name;
            this.epoch = epoch;
        }

        public bool IsValid() => epoch != 0;
        public bool isLoaded => IsValid() && this == LegacyLevels.GetActiveScene();
        public bool Equals(LegacyLevel other) => index == other.index && epoch == other.epoch && name == other.name;
        public override bool Equals(object value) => value is LegacyLevel other && Equals(other);
        public override int GetHashCode() => epoch.GetHashCode() ^ index;
        public static bool operator ==(LegacyLevel left, LegacyLevel right) => left.Equals(right);
        public static bool operator !=(LegacyLevel left, LegacyLevel right) => !left.Equals(right);

        public int rootCount => throw LegacyLevels.NoInventory();
        public GameObject[] GetRootGameObjects() => throw LegacyLevels.NoInventory();
    }

    internal static class LegacyLevels
    {
        static long epoch = 1;

        internal static void LevelLoaded() => ++epoch;
        internal static LegacyLevel GetActiveScene() => new LegacyLevel(Application.loadedLevel, Application.loadedLevelName, epoch);

        internal static NotSupportedException NoInventory() =>
            new NotSupportedException("Loaded scene inventory requires Unity 5.3.");
        internal static int sceneCount => throw NoInventory();
        internal static LegacyLevel GetSceneAt(int index) => throw NoInventory();
    }
}

namespace UnityEngine
{
    internal static class Unity52
    {
        // A resource or prefab cannot be attributed to the active level.
        // Never admit scene-scoped edits on the strength of a level number.
        extension(GameObject owner)
        {
            public SceneManagement.LegacyLevel scene => throw SceneManagement.LegacyLevels.NoInventory();
        }

        extension(Canvas canvas)
        {
            public int targetDisplay
            {
                get => throw SceneManagement.LegacyLevels.NoInventory();
                set => throw SceneManagement.LegacyLevels.NoInventory();
            }
        }

        public static T GetComponentInChildren<T>(this Transform owner, bool includeInactive) where T : Component
        {
            var children = owner.GetComponentsInChildren<T>(includeInactive);
            return children.Length == 0 ? null : children[0];
        }
    }
}
#endif
