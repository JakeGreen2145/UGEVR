using System;
using System.Collections.Generic;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off, On, TwoSided, ShadowsOnly }
}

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
        public static int Reads;
        public bool Dead;
        public int Id;
        public static bool operator ==(Object a, Object b)
        {
            ++Reads;
            if (a is null) return b is null || b.Dead;
            if (b is null) return a.Dead;
            return a.Id == b.Id;
        }
        public static bool operator !=(Object a, Object b) => !(a == b);
        public override bool Equals(object other) => other is Object value && this == value;
        public override int GetHashCode() => Id;
    }

    public class Component : Object
    {
        public GameObject gameObject;
    }

    public readonly record struct Vector3(float x, float y, float z);
    public readonly record struct Quaternion(float x, float y, float z, float w)
    {
        public static float Dot(Quaternion a, Quaternion b) => a.x*b.x + a.y*b.y + a.z*b.z + a.w*b.w;
    }

    public class Collider : Component
    {
        public bool enabled, isTrigger;
        public Vector3 ClosestPoint(Vector3 point) => point;
    }
    public sealed class BoxCollider : Collider { }
    public sealed class SphereCollider : Collider { }
    public sealed class CapsuleCollider : Collider { }

    public sealed class Transform : Component
    {
        public Vector3 position;
        public Vector3 localPosition;
        public Vector3 localScale;
        public Quaternion rotation, localRotation;
        public Transform parent;
        public bool hasChanged;
        public readonly List<GameObject> Children = new();
        public int childCount => Children.Count;
        public static int ChildReads;
        public Transform GetChild(int index)
        {
            ++ChildReads;
            return Children[index].transform;
        }
    }

    public sealed class Material : Object
    {
        public int Marker;
    }

    public class Renderer : Component
    {
        public bool enabled = true;
        public bool Hidden;
        public ShadowCastingMode Shadow = ShadowCastingMode.On;
        public int VisibilityWrites, ShadowWrites;
        public Action<bool> VisibilitySetter;
        public Action<ShadowCastingMode> ShadowSetter;
        public Material[] Shared = new Material[0];
        public int MaterialReads, MaterialWrites;
        public Action<Material[]> MaterialSetter;
        public Material[] sharedMaterials
        {
            get { ++MaterialReads; return (Material[])Shared.Clone(); }
            set { ++MaterialWrites; Shared = (Material[])value.Clone(); MaterialSetter?.Invoke(value); }
        }
        public bool forceRenderingOff
        {
            get { return Hidden; }
            set { ++VisibilityWrites; Hidden = value; VisibilitySetter?.Invoke(value); }
        }
        public ShadowCastingMode shadowCastingMode
        {
            get { return Shadow; }
            set { ++ShadowWrites; Shadow = value; ShadowSetter?.Invoke(value); }
        }
    }

    public sealed class SkinnedMeshRenderer : Renderer { }

    public sealed class MeshFilter : Component { }

    public sealed class MeshRenderer : Renderer
    {
        public Transform Anchor;
        public int AnchorReads, Writes;
        public Transform probeAnchor
        {
            get { ++AnchorReads; return Anchor; }
            set { ++Writes; Anchor = value; }
        }
    }

    public sealed class GameObject : Object
    {
        public bool activeInHierarchy = true;
        public Scene scene = new("Map", 1);
        public string name;
        public readonly Transform transform;
        public readonly List<Component> Attached = new();
        public bool Fail;
        public GameObject(string label)
        {
            name = label;
            transform = new Transform { gameObject = this };
            Attached.Add(transform);
        }
        public T[] GetComponents<T>()
        {
            if (Fail) throw new InvalidOperationException();
            return (T[])(object)Attached.ToArray();
        }
    }

    public sealed class Player : Component
    {
        public static int SideEffects;
        public int Danger { get { return ++SideEffects; } }
        public override string ToString() { ++SideEffects; return "player"; }
        public void Fire() { ++SideEffects; }
    }
}
