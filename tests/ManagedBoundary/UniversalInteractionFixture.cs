using System;
using System.Collections.Generic;

namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { Off, On, ShadowsOnly }
}

namespace UnityEngine
{
    public sealed class MeshRenderer : Renderer {}
    public sealed class MeshFilter : Component { public Mesh sharedMesh; }
    public sealed class SkinnedMeshRenderer : Renderer { public Mesh sharedMesh; }
    public enum AnimatorCullingMode { AlwaysAnimate, CullCompletely }
    public sealed class Animator : Component
    {
        public bool isHuman, applyRootMotion;
        public AnimatorCullingMode cullingMode;
    }

    public partial struct Quaternion
    {
        public static Quaternion Inverse(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);
        public static Vector3 operator *(Quaternion q, Vector3 v)
        {
            var point = new Ugevr.Orientation(q.x,q.y,q.z,q.w).Rotate(new Ugevr.Position(v.x,v.y,v.z));
            return new Vector3((float)point.X,(float)point.Y,(float)point.Z);
        }
        public static Quaternion Slerp(Quaternion a, Quaternion b, float weight)
        {
            var q = System.Numerics.Quaternion.Slerp(new(a.x,a.y,a.z,a.w), new(b.x,b.y,b.z,b.w), weight);
            return new Quaternion(q.X,q.Y,q.Z,q.W);
        }
    }

    public struct Ray
    {
        public Vector3 origin, direction;
        public Vector3 GetPoint(float t) => origin + direction * t;
    }

    public struct Bounds
    {
        public Vector3 center, size;
        public Vector3 ClosestPoint(Vector3 p)
        {
            var lo = center - size * .5f;
            var hi = center + size * .5f;
            return new Vector3(Math.Clamp(p.x,lo.x,hi.x),Math.Clamp(p.y,lo.y,hi.y),Math.Clamp(p.z,lo.z,hi.z));
        }
        public float SqrDistance(Vector3 p) => (p - ClosestPoint(p)).sqrMagnitude;
        // The fixture casts along +Z. Unity supplies the general intersection.
        public bool IntersectRay(Ray ray, out float distance)
        {
            if (ray.direction != new Vector3(0,0,1)) throw new NotSupportedException();
            distance = Math.Max(0, center.z - size.z * .5f - ray.origin.z);
            return SqrDistance(ray.GetPoint(distance)) < 1e-8f;
        }
    }

    public class Collider : Component
    {
        public bool enabled = true;
        public Bounds bounds;
    }
    public sealed class TerrainCollider : Collider {}
    public sealed class CharacterController : Collider {}
    public sealed class Rigidbody : Component {}
    public struct RaycastHit { public Collider collider; public float distance; }
    public enum QueryTriggerInteraction { Collide }
    public enum SendMessageOptions { DontRequireReceiver }
    public static class Physics { public const int DefaultRaycastLayers = ~4; }
    public struct PhysicsScene
    {
        public RaycastHit[] Rays;
        public Collider[] Contacts;
        public int Raycast(Vector3 origin, Vector3 direction, RaycastHit[] results, float maxDistance,
            int mask, QueryTriggerInteraction triggers)
        {
            Rays.CopyTo(results, 0);
            return Rays.Length;
        }
        public int OverlapSphere(Vector3 hand, float radius, Collider[] results, int mask, QueryTriggerInteraction triggers)
        {
            Contacts.CopyTo(results, 0);
            return Contacts.Length;
        }
    }

    internal static class InteractionScene
    {
        internal static Action<GameObject, string> Message;
        internal static void SendMessage(this GameObject obj, string method, SendMessageOptions options) => Message(obj, method);
        internal static bool IsChildOf(this Transform node, Transform parent)
        {
            for (; node; node = node.parent) if (node == parent) return true;
            return false;
        }
        internal static Transform GetChild(this Transform node, int index) => node.gameObject.HierarchyTransforms[index];
        internal static T GetComponent<T>(this Component obj) where T : Component
        {
            foreach (var c in obj.gameObject.AdditionalComponents) if (c is T match) return match;
            return null;
        }
        internal static T GetComponentInChildren<T>(this Component obj, bool inactive) where T : Component => obj.GetComponent<T>();
        internal static void GetComponentsInChildren<T>(this Component obj, bool inactive, List<T> results)
        {
            ++obj.ComponentInventoryQueries;
            results.Clear();
            foreach (var c in obj.gameObject.AdditionalComponents) if (c is T match) results.Add(match);
        }
        internal static Vector3 WorldToViewportPoint(this Camera camera, Vector3 p) => new Vector3(.5f+p.x,.5f+p.y,p.z);
    }
}
