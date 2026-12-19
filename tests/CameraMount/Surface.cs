using UnityEngine.SceneManagement;

namespace UnityEngine.SceneManagement
{
    public readonly record struct Scene(string name, int Lifetime, bool isLoaded = true)
    {
        public bool IsValid() => Lifetime != 0;
    }
}

namespace UnityEngine
{
    public class MissingReferenceException : Exception { }
    public class Object
    {
        public bool Dead;
        public static bool operator ==(Object a, Object b) =>
            a is null ? b is null || b.Dead : b is null ? a.Dead : ReferenceEquals(a, b);
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object other) => ReferenceEquals(this, other);
        public override int GetHashCode() => base.GetHashCode();
    }

    public class Component : Object { public GameObject gameObject; }
    public sealed class Gameplay : Component
    {
        public int Calls;
        public string OwnerOnly => throw new InvalidOperationException("unexpected game getter");
        public override string ToString() => throw new InvalidOperationException("unexpected game method");
    }

    public sealed class Transform : Component
    {
        readonly Transform parent;
        public readonly List<Transform> Children = new();
        public System.Numerics.Vector3 LocalPosition;
        public System.Numerics.Quaternion LocalRotation = System.Numerics.Quaternion.Identity;
        public int PositionReads, RotationReads;
        public Transform(Transform parent) { this.parent = parent; }
        public int childCount => Children.Count;
        public Transform GetChild(int index) => Children[index];
        System.Numerics.Vector3 WorldPosition => parent == null ? LocalPosition :
            parent.WorldPosition + System.Numerics.Vector3.Transform(LocalPosition, parent.WorldRotation);
        System.Numerics.Quaternion WorldRotation => parent == null ? LocalRotation :
            parent.WorldRotation * LocalRotation;

        // No setters exist on this test boundary.
        public (float x, float y, float z) position
        {
            get
            {
                ++PositionReads;
                if (Dead) throw new MissingReferenceException();
                var p = WorldPosition;
                return (p.X, p.Y, p.Z);
            }
        }

        public (float x, float y, float z, float w) rotation
        {
            get
            {
                ++RotationReads;
                if (Dead) throw new MissingReferenceException();
                var q = WorldRotation;
                return (q.X, q.Y, q.Z, q.W);
            }
        }
    }

    public sealed class GameObject : Object
    {
        public Scene scene = new("MountRoom", 1);
        public string name;
        public readonly Transform transform;
        public readonly List<Component> Attached = new();
        public GameObject(string name, GameObject parent = null)
        {
            this.name = name;
            transform = new Transform(parent?.transform) { gameObject = this };
            parent?.transform.Children.Add(transform);
            if (parent != null) scene = parent.scene;
            Attached.Add(transform);
        }
        public T[] GetComponents<T>() => Attached.Cast<T>().ToArray();
    }
}
