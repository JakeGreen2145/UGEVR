using System;
using System.Collections.Generic;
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

    public sealed class Transform : Component
    {
        public readonly List<GameObject> Children = new();
        public int childCount => Children.Count;
        public static int ChildReads;
        public Transform GetChild(int index)
        {
            ++ChildReads;
            return Children[index].transform;
        }
    }

    public sealed class MeshRenderer : Component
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
