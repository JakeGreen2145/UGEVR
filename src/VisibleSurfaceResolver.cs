using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    internal sealed class VisibleSurfaceResolver
    {
        static readonly int color = Shader.PropertyToID("_Color");
        static readonly int baseColor = Shader.PropertyToID("_BaseColor");

        // isVisible includes other cameras and lags a frame. Check the actual
        // camera mask and live draw state instead, without instancing materials.
        internal static bool Visible(Renderer renderer, int mask)
        {
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (mask & (1 << renderer.gameObject.layer)) == 0 ||
                renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly) return false;
            if (renderer is MeshRenderer)
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (!filter || !filter.sharedMesh) return false;
            }
            var skin = renderer as SkinnedMeshRenderer;
            if (skin && !skin.sharedMesh) return false;
            var material = renderer.sharedMaterial;
            if (!material || !material.shader || !material.shader.isSupported) return false;
            if (material.HasProperty(baseColor)) return material.GetColor(baseColor).a > .02f;
            return !material.HasProperty(color) || material.GetColor(color).a > .02f;
        }

#if !UGEVR_NO_PHYSICS
        internal const int Capacity = 128;
        const int MaxRenderers = 32;
        sealed class Entry
        {
            internal Collider Owner;
            internal double Expires;
            internal bool Terrain;
            internal readonly List<Renderer> Draws = new List<Renderer>(4);
        }

        readonly Dictionary<int, Entry> cache = new Dictionary<int, Entry>(Capacity);
        readonly int[] keys = new int[Capacity];
        int next;

        internal void Clear()
        {
            cache.Clear();
            next = 0;
        }

        Entry Lookup(Collider owner, double now)
        {
            int key = owner.GetInstanceID();
            Entry entry;
            if (!cache.TryGetValue(key, out entry))
            {
                if (cache.Count == Capacity)
                {
                    entry = cache[keys[next]];
                    cache.Remove(keys[next]);
                }
                else entry = new Entry();
                keys[next] = key;
                next = (next + 1) % Capacity;
                cache.Add(key, entry);
            }
            else if (ReferenceEquals(entry.Owner, owner) && now < entry.Expires) return entry;

            entry.Owner = owner;
            entry.Expires = now + 2;
            // TerrainPhysicsModule is optional. The physics hit is authoritative.
            entry.Terrain = owner.GetType().Name == "TerrainCollider";
            entry.Draws.Clear();
            if (!entry.Terrain)
            {
                owner.GetComponentsInChildren(false, entry.Draws);
                // Large grouping volumes aren't a single contact surface.
                if (entry.Draws.Count > MaxRenderers)
                {
                    entry.Draws.Clear();
                    entry.Draws.Capacity = 4;
                }
            }
            return entry;
        }

        internal float RayDistance(Collider owner, Ray ray, float hit, int mask, double now)
        {
            var entry = Lookup(owner, now);
            if (entry.Terrain) return hit;
            float nearest = float.PositiveInfinity;
            foreach (var renderer in entry.Draws)
            {
                if (!Visible(renderer, mask) || !renderer.gameObject.transform.IsChildOf(owner.gameObject.transform)) continue;
                var bounds = renderer.bounds;
                float distance;
                if (!bounds.IntersectRay(ray, out distance)) continue;
                distance = Math.Max(hit, distance);
                // Reject a renderer wholly in front of the hit, or behind the
                // collider. Keep a real mesh hit when already inside its AABB.
                var point = ray.GetPoint(distance);
                if (bounds.SqrDistance(point) <= 1e-8f && owner.bounds.SqrDistance(point) <= 1e-8f)
                    nearest = Math.Min(nearest, distance);
            }
            return nearest;
        }

        // The physics overlap already validates the collider shape. Validate
        // the *same* sphere against its visible geometry, including triggers.
        internal bool Contact(Collider owner, Vector3 hand, float radius, int mask, double now, out Vector3 point)
        {
            var entry = Lookup(owner, now);
            point = hand;
            if (entry.Terrain) return true;
            float best = radius * radius;
            bool found = false;
            foreach (var renderer in entry.Draws)
            {
                if (!Visible(renderer, mask) || !renderer.gameObject.transform.IsChildOf(owner.gameObject.transform)) continue;
                var closest = renderer.bounds.ClosestPoint(hand);
                float distance = (closest - hand).sqrMagnitude;
                if (distance <= best && owner.bounds.SqrDistance(closest) <= best)
                {
                    found = true;
                    best = distance;
                    point = closest;
                }
            }
            return found;
        }
#endif
    }
}
