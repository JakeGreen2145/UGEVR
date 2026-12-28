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
        public int rootCount => GetRootGameObjects().Length;
        public GameObject[] GetRootGameObjects() => SceneManager.Roots[Lifetime];
    }
    public static class SceneManager
    {
        public static readonly Dictionary<int, GameObject[]> Roots = new();
        public static Scene[] Scenes = Array.Empty<Scene>();
        public static int sceneCount => Scenes.Length;
        public static Scene GetSceneAt(int index) => Scenes[index];
    }
}

namespace UnityEngine
{
    public class MissingReferenceException : Exception { }
    public class Object
    {
        public static int Reads;
        static int nextId = 1000;
        public bool Dead;
        public int Id = ++nextId;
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
        public int GetInstanceID() => Id;
    }

    public class Component : Object
    {
        public GameObject gameObject;
    }

    public class Behaviour : Component { public bool enabled = true; }
    public static class LayerMask { public static string LayerToName(int layer) => "Layer " + layer; }
    public readonly record struct Vector2(float x, float y);
    public readonly record struct Vector3(float x, float y, float z)
    {
        public static Vector3 zero => default;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator *(Vector3 a, float b) => new(a.x * b, a.y * b, a.z * b);
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
    }
    public readonly record struct Ray(Vector3 origin, Vector3 direction)
    {
        public Vector3 GetPoint(float distance) => origin + direction * distance;
    }
    public readonly record struct Bounds(Vector3 min, Vector3 max)
    {
        public Vector3 center => (min + max) * .5f;
        public Vector3 size => max - min;
    }
    public readonly record struct Rect(float x, float y, float width, float height)
    {
        public Vector2 size => new(width, height);
        public bool Contains(Vector2 point) => point.x >= x && point.x < x + width && point.y >= y && point.y < y + height;
    }
    [Flags]
    public enum HideFlags { None = 0, HideInHierarchy = 1 }
    public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }
    public sealed class Camera : Behaviour
    {
        public string name => gameObject.name;
        public float nearClipPlane = .1f, fieldOfView = 60, depth;
        public Transform transform => gameObject.transform;
        public int targetDisplay, cullingMask = -1;
        public float farClipPlane = 100;
        public Rect pixelRect = new(0, 0, 100, 100);
        public Vector3 WorldToScreenPoint(Vector3 world) => new(world.x + 50, world.y + 50, world.z);
        public Ray ScreenPointToRay(Vector3 pixel) => new(new Vector3(pixel.x - 50, pixel.y - 50, 0), new Vector3(0, 0, 1));
    }
    public sealed class Canvas : Behaviour
    {
        public int sortingOrder, sortingLayerID;
        public Canvas rootCanvas => this;
        public bool isActiveAndEnabled = true, isRootCanvas = true;
        public RenderMode renderMode;
        public Camera worldCamera;
        public int targetDisplay;
        public float planeDistance, scaleFactor, referencePixelsPerUnit;
    }
    public sealed class CanvasRenderer : Component { }
    public sealed class CanvasGroup : Component { }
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

    public class Transform : Component
    {
        public string name => gameObject.name;
        public Vector3 localPosition;
        public Vector3 localScale;
        public Vector3 position { get => localPosition; set => localPosition = value; }
        public Quaternion rotation { get => localRotation; set => localRotation = value; }
        public Quaternion localRotation;
        public Vector3 lossyScale => localScale;
        public Vector3 forward => new(0, 0, 1);
        public Vector3 right => new(1, 0, 0);
        public Vector3 up => new(0, 1, 0);
        public Transform parent;
        public bool hasChanged;
        public readonly List<GameObject> Children = new();
        public int childCount => Children.Count;
        public int GetSiblingIndex() => parent == null
            ? Array.IndexOf(gameObject.scene.GetRootGameObjects(), gameObject) : parent.Children.IndexOf(gameObject);
        public bool IsChildOf(Transform other)
        {
            for (var node = parent; node is not null; node = node.parent)
                if (ReferenceEquals(node, other)) return true;
            return false;
        }
        public static int ChildReads;
        public Transform GetChild(int index)
        {
            ++ChildReads;
            return Children[index].transform;
        }
    }

    public sealed class RectTransform : Transform
    {
        public enum Axis { Horizontal, Vertical }
        public Rect rect;
        public Vector2 sizeDelta;
        public Vector2 anchorMin, anchorMax, pivot;
        public Vector3 InverseTransformPoint(Vector3 point) => point - position;
        public void SetSizeWithCurrentAnchors(Axis axis, float size) =>
            sizeDelta = axis == Axis.Horizontal ? sizeDelta with { x = size } : sizeDelta with { y = size };
    }

    public sealed class Shader : Object { public string name; }
    public sealed class Material : Object
    {
        public string name;
        public Shader shader;
        public int Marker;
    }

    public class Renderer : Component
    {
        public bool enabled = true;
        public bool receiveShadows;
        public Bounds bounds;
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
        public string tag = "Untagged";
        public Scene scene = new("Map", 1);
        public string name;
        public HideFlags hideFlags;
        public int layer;
        public readonly Transform transform;
        public readonly List<Component> Attached = new();
        public bool Fail;
        public GameObject(string label, Transform supplied = null)
        {
            name = label;
            transform = supplied ?? new Transform();
            transform.gameObject = this;
            Attached.Add(transform);
        }
        public T GetComponent<T>() where T : Component
        {
            foreach (var component in Attached)
                if (component is T typed) return typed;
            return null;
        }
        public void GetComponents(List<Component> results)
        {
            results.Clear();
            results.AddRange(Attached);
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
