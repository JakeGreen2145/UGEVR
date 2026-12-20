using System;
using System.Collections.Generic;
using UnityEngine.Rendering;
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
    public sealed class Material : Object { public Color color; }
    public record struct Color(float r, float g, float b, float a);
    public class Renderer : Component
    {
        public Transform transform => gameObject.transform;
        public bool forceRenderingOff;
        public ShadowCastingMode shadowCastingMode;
        Material[] slots = new Material[0];
        public Material[] sharedMaterials
        {
            get => (Material[])slots.Clone();
            set => slots = (Material[])value.Clone();
        }
    }
    public sealed class MeshRenderer : Renderer { }
    public sealed class SkinnedMeshRenderer : Renderer { }
    public sealed class MeshFilter : Component { }
    public class Collider : Component
    {
        public bool enabled = true, isTrigger;
        public Vector3 SurfacePoint;
        public int SurfaceReads;
        public Vector3 ClosestPoint(Vector3 point) { ++SurfaceReads; return SurfacePoint; }
    }
    public sealed class BoxCollider : Collider { }
    public sealed class SphereCollider : Collider { }
    public sealed class CapsuleCollider : Collider { }
    public sealed class Rigidbody : Component { }
    public sealed class Gameplay : Component { }
    public record struct Vector3(float x, float y, float z);
    public record struct Quaternion(float x, float y, float z, float w);

    public sealed class Transform : Component
    {
        public readonly List<Transform> Children = new();
        public Transform parent;
        public int childCount => Children.Count;
        public Transform GetChild(int i) => Children[i];
        bool changed;
        public bool FailRotation, RejectPosition, RejectRotation, RejectFlag;
        public bool hasChanged
        {
            get => changed;
            set { if (RejectFlag) throw new Exception("flag"); changed = value; }
        }
        public int Writes;
        Vector3 p = new(4, 5, 6);
        Quaternion q = new(1, 0, 0, 0);
        public Vector3 localPosition
        {
            get => p;
            set { if (RejectPosition) throw new Exception("position"); ++Writes; changed = true; p = value; }
        }
        public Quaternion localRotation
        {
            get => q;
            set { if (RejectRotation) throw new Exception("rotation"); ++Writes; changed = true; q = value; }
        }
        // Model a translated parent with identity rotation.
        public Vector3 position
        {
            get => p with { x = p.x + 10 };
            set => localPosition = value with { x = value.x - 10 };
        }
        public Quaternion rotation
        {
            get => q;
            set { if (FailRotation) throw new InvalidOperationException("apply"); localRotation = value; }
        }
    }

    public sealed class GameObject : Object
    {
        public bool activeInHierarchy = true;
        public Scene scene = new("Map", 1);
        public string name;
        public readonly Transform transform;
        public readonly List<Component> Attached = new();
        public GameObject(string label, GameObject parent = null)
        {
            name = label;
            transform = new Transform { gameObject = this, parent = parent?.transform };
            parent?.transform.Children.Add(transform);
            Attached.Add(transform);
        }
        public T[] GetComponents<T>() => (T[])(object)Attached.ToArray();
    }
}

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off, On, TwoSided, ShadowsOnly }
}
