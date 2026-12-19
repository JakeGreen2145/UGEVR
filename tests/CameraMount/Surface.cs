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
        static int nextId;
        readonly int id = Interlocked.Increment(ref nextId);
        public bool Dead;
        public int GetInstanceID() => id;
        public static bool operator ==(Object a, Object b) =>
            a is null ? b is null || b.Dead : b is null ? a.Dead : ReferenceEquals(a, b);
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object other) => ReferenceEquals(this, other);
        public override int GetHashCode() => base.GetHashCode();
    }

    public class Component : Object { public GameObject gameObject; }
    public sealed class MeshRenderer : Component { }
    public sealed class MeshFilter : Component { }
    public sealed class Camera : Component
    {
        public bool enabled;
        public Transform transform => gameObject.transform;
    }
    public readonly record struct Vector3(float x, float y, float z)
    {
        public float sqrMagnitude => x * x + y * y + z * z;
    }
    public readonly record struct Quaternion(float x, float y, float z, float w)
    {
        public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    }
    public readonly struct Matrix4x4
    {
        readonly float[] values;
        public Matrix4x4(System.Numerics.Matrix4x4 matrix)
        {
            values = new[] { matrix.M11, matrix.M12, matrix.M13, matrix.M14,
                matrix.M21, matrix.M22, matrix.M23, matrix.M24, matrix.M31, matrix.M32,
                matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44 };
        }
        public float this[int index] => values[index];
    }
    public sealed class Gameplay : Component
    {
        public int Calls;
        public string OwnerOnly => throw new InvalidOperationException("unexpected game getter");
        public override string ToString() => throw new InvalidOperationException("unexpected game method");
    }

    public sealed class Transform : Component
    {
        public Transform parent { get; private set; }
        public readonly List<Transform> Children = new();
        public System.Numerics.Vector3 LocalPosition;
        public System.Numerics.Quaternion LocalRotation = System.Numerics.Quaternion.Identity;
        public int PositionReads, RotationReads;
        public int PoseWrites;
        public bool hasChanged;
        public Action AfterWorldWrite;
        public Transform(Transform parent) { this.parent = parent; }
        public int childCount => Children.Count;
        public Transform GetChild(int index) => Children[index];
        System.Numerics.Vector3 WorldPosition => parent == null ? LocalPosition :
            parent.WorldPosition + System.Numerics.Vector3.Transform(LocalPosition, parent.WorldRotation);
        System.Numerics.Quaternion WorldRotation => parent == null ? LocalRotation :
            parent.WorldRotation * LocalRotation;

        public Vector3 position
        {
            get
            {
                ++PositionReads;
                if (Dead) throw new MissingReferenceException();
                var p = WorldPosition;
                return new(p.X, p.Y, p.Z);
            }
            set => SetPositionAndRotation(value, rotation);
        }

        public Quaternion rotation
        {
            get
            {
                ++RotationReads;
                if (Dead) throw new MissingReferenceException();
                var q = WorldRotation;
                return new(q.X, q.Y, q.Z, q.W);
            }
            set => SetPositionAndRotation(position, value);
        }

        public Vector3 localPosition
        {
            get => new(LocalPosition.X, LocalPosition.Y, LocalPosition.Z);
            set { LocalPosition = new(value.x, value.y, value.z); PoseWrites++; hasChanged = true; }
        }
        public Quaternion localRotation
        {
            get => new(LocalRotation.X, LocalRotation.Y, LocalRotation.Z, LocalRotation.W);
            set { LocalRotation = new(value.x, value.y, value.z, value.w); PoseWrites++; hasChanged = true; }
        }
        Vector3 scale = new(1, 1, 1);
        public Vector3 localScale
        {
            get => scale;
            set { scale = value; hasChanged = true; }
        }
        public Vector3 lossyScale => localScale;
        public void Reparent(Transform value)
        {
            parent?.Children.Remove(this);
            parent = value;
            parent?.Children.Add(this);
            hasChanged = true;
        }
        System.Numerics.Matrix4x4 WorldMatrix => System.Numerics.Matrix4x4.CreateFromQuaternion(WorldRotation) *
            System.Numerics.Matrix4x4.CreateTranslation(WorldPosition);
        public Matrix4x4 localToWorldMatrix => new(WorldMatrix);
        public Matrix4x4 worldToLocalMatrix
        {
            get { System.Numerics.Matrix4x4.Invert(WorldMatrix, out var inverse); return new(inverse); }
        }

        public void SetPositionAndRotation(Vector3 p, Quaternion q)
        {
            var world = new System.Numerics.Vector3(p.x, p.y, p.z);
            var rotation = new System.Numerics.Quaternion(q.x, q.y, q.z, q.w);
            if (parent != null)
            {
                var inverse = System.Numerics.Quaternion.Inverse(parent.WorldRotation);
                world = System.Numerics.Vector3.Transform(world - parent.WorldPosition, inverse);
                rotation = inverse * rotation;
            }
            LocalPosition = world;
            LocalRotation = rotation;
            PoseWrites++;
            hasChanged = true;
            AfterWorldWrite?.Invoke();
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
