// Offline stand-ins for Unity object lifetime and observable world writes.
using System;

namespace UnityEngine
{
    public class DisallowMultipleComponent : Attribute {}
    public class MonoBehaviour
    {
        public GameObject gameObject;
        public Transform transform { get { return gameObject.transform; } }
        public bool isActiveAndEnabled = true;
    }
    public class Scene
    {
        public int handle;
        public bool isLoaded = true;
    }
    public class GameObject
    {
        public Scene scene;
        public Transform transform;
        public bool activeInHierarchy = true;

        public GameObject(Scene scene, Transform parent = null)
        {
            this.scene = scene;
            transform = new Transform { gameObject = this, parent = parent };
            if (parent != null) parent.childCount++;
        }
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }
    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w)
        { this.x = x; this.y = y; this.z = z; this.w = w; }
    }
    public class Transform
    {
        public GameObject gameObject;
        public Transform parent;
        public int childCount, writes;
        public Vector3 position;
        public Quaternion rotation = new Quaternion(0, 0, 0, 1);
        public bool hasChanged, destroyed, fail;
        public void SetPositionAndRotation(Vector3 p, Quaternion q)
        {
            if (destroyed) throw new InvalidOperationException("Destroyed transform");
            writes++;
            position = p;
            rotation = q;
            hasChanged = true;
            if (fail) { fail = false; throw new InvalidOperationException("Controlled setter failure"); }
        }
        static bool Missing(Transform t) { return ReferenceEquals(t, null) || t.destroyed; }
        public static bool operator ==(Transform a, Transform b)
        { return ReferenceEquals(a, b) || (Missing(a) && Missing(b)); }
        public static bool operator !=(Transform a, Transform b) { return !(a == b); }
        public override bool Equals(object obj) { return ReferenceEquals(this, obj); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }
}
