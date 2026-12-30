using System;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    // Run on Unity's thread. The hover query borrows the caller's roots and
    // returns a value; path resolution runs only when the user selects a hit.
    internal sealed class InWorldPicker
    {
        internal const int MaxRoots = 256, MaxObjects = 4096;
        readonly GameObject[] protection;
        int visited, bestId;
        GameObject best;
        float distance;

        internal InWorldPicker(GameObject[] protection) { this.protection = protection; }

        internal AuthoringStatus Pick(GameObject[] roots, RigidPose pointer, Camera camera,
            RigidPose viewer, float screenDistance, float limit, out GameObject hit, out float hitDistance,
            float screenWidth = 0)
        {
            hit = null;
            hitDistance = limit;
            if (roots == null || roots.Length == 0 || !(limit > 0) || float.IsInfinity(limit))
                return AuthoringStatus.InvalidScope;
            if (roots.Length > MaxRoots) return AuthoringStatus.LimitExceeded;
            visited = 0;
            best = null;
            bestId = int.MaxValue;
            distance = limit;
            var forward = pointer.Rotation.Rotate(new Position(0, 0, 1));
            var ray = new Ray(Vector(pointer.Position), Vector(forward));
            for (int i = 0; i < roots.Length; ++i)
            {
                var root = roots[i];
                if (root == null) continue;
                if (!Visit(root.transform, ray, camera, viewer, screenDistance, screenWidth, 0))
                {
                    best = null;
                    return AuthoringStatus.LimitExceeded;
                }
            }
            hit = best;
            best = null;
            hitDistance = distance;
            return hit == null ? AuthoringStatus.Missing : AuthoringStatus.Unique;
        }

        internal AuthoringStatus Select(AuthoringBrowser browser, GameObject[] roots, GameObject hit,
            out AuthoringHandle selected)
        {
            selected = null;
            if (hit == null || Protected(hit.transform, true)) return AuthoringStatus.InvalidScope;
            return browser.ResolveEditorHit(roots, hit, out selected);
        }

        internal bool Protected(Transform node, bool includeAncestors)
        {
            for (int i = 0; i < protection.Length; ++i)
            {
                var root = protection[i];
                if (root == null) continue;
                var other = root.transform;
                if (node == other || node.IsChildOf(other) || (includeAncestors && other.IsChildOf(node)))
                    return true;
            }
            return false;
        }

        bool Visit(Transform node, Ray ray, Camera camera, RigidPose viewer, float screenDistance, float screenWidth, int depth)
        {
            if (++visited > MaxObjects || depth >= AuthoringBrowser.MaxDepth) return false;
            if (Protected(node, false)) return true;
            var obj = node.gameObject;
            if (!obj.activeInHierarchy || (obj.hideFlags & HideFlags.HideInHierarchy) != 0) return true;

            if (!Protected(node, true))
            {
                var renderer = obj.GetComponent<Renderer>();
                float t;
                if (renderer != null && renderer.enabled && (camera == null || (camera.cullingMask & (1 << obj.layer)) != 0) &&
                    BoundsHit(renderer.bounds, ray, distance, out t))
                    Consider(obj, t);
                var canvas = obj.GetComponent<Canvas>();
                var rect = node as RectTransform;
                if (canvas != null && canvas.isActiveAndEnabled && rect != null &&
                    CanvasHit(canvas, rect, camera, viewer, screenDistance, screenWidth, ray, distance, out t))
                    Consider(obj, t);
            }
            for (int i = 0; i < node.childCount; ++i)
                if (!Visit(node.GetChild(i), ray, camera, viewer, screenDistance, screenWidth, depth + 1)) return false;
            return true;
        }

        void Consider(GameObject obj, float t)
        {
            int id = obj.GetInstanceID();
            if (best != null && t == distance && id >= bestId) return;
            best = obj;
            distance = t;
            bestId = id;
        }

        internal static bool BoundsHit(Bounds bounds, Ray ray, float limit, out float distance)
        {
            distance = 0;
            var min = bounds.min;
            var max = bounds.max;
            return Slab(ray.origin.x, ray.direction.x, min.x, max.x, ref distance, ref limit) &&
                   Slab(ray.origin.y, ray.direction.y, min.y, max.y, ref distance, ref limit) &&
                   Slab(ray.origin.z, ray.direction.z, min.z, max.z, ref distance, ref limit);
        }

        static bool Slab(float origin, float direction, float min, float max, ref float entry, ref float exit)
        {
            if (direction == 0) return origin >= min && origin <= max;
            float a = (min - origin) / direction, b = (max - origin) / direction;
            entry = Math.Max(entry, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            return entry <= exit;
        }

        static bool CanvasHit(Canvas canvas, RectTransform rect, Camera camera, RigidPose viewer,
            float screenDistance, float screenWidth, Ray ray, float limit, out float t)
        {
#if UGEVR_UNITY53
            if (!canvas.isRootCanvas) { t = 0; return false; }
            var root = canvas;
#else
            var root = canvas.rootCanvas;
            if (root == null) { t = 0; return false; }
#endif
            if (root.renderMode != RenderMode.WorldSpace)
            {
                t = 0;
                if (camera == null || camera.targetDisplay != root.targetDisplay) return false;
                if (screenWidth > 0 && canvas.isRootCanvas)
                {
                    var size = rect.rect;
                    if (!(size.width > 0) || !(size.height > 0)) return false;
                    // Captured HUD panels use their logical aspect and physical
                    // width independently of the game camera's projection.
                    var center = Vector(viewer.Position + viewer.Rotation.Rotate(new Position(0, 0, screenDistance)));
                    var normal = Vector(viewer.Rotation.Rotate(new Position(0, 0, 1)));
                    if (!PlaneHit(center, normal, ray, limit, out t)) return false;
                    var displacement = ray.GetPoint(t) - center;
                    var panel = viewer.Rotation.Inverse().Rotate(new Position(displacement.x, displacement.y, displacement.z));
                    return Math.Abs(panel.X) <= screenWidth * .5 &&
                        Math.Abs(panel.Y) <= screenWidth * size.height / size.width * .5;
                }
                if (screenWidth > 0) return false;
                var forward = Vector(viewer.Rotation.Rotate(new Position(0, 0, 1)));
                var eye = Vector(viewer.Position);
                if (!PlaneHit(eye + forward * screenDistance, forward, ray, limit, out t)) return false;
                var delta = ray.GetPoint(t) - eye;
                var local = viewer.Rotation.Inverse().Rotate(new Position(delta.x, delta.y, delta.z));
                var view = camera.transform;
                var pixel = camera.WorldToScreenPoint(view.position + view.right * (float)local.X +
                    view.up * (float)local.Y + view.forward * (float)local.Z);
                if (!camera.pixelRect.Contains(new Vector2(pixel.x, pixel.y))) return false;
                var screenCamera = root.renderMode == RenderMode.ScreenSpaceCamera ? root.worldCamera : null;
                if (screenCamera == null) return Contains(rect, new Vector3(pixel.x, pixel.y, rect.position.z));
                var screenRay = screenCamera.ScreenPointToRay(pixel);
                float depth;
                return PlaneHit(rect.position, rect.forward, screenRay, screenCamera.farClipPlane, out depth) &&
                    Contains(rect, screenRay.GetPoint(depth));
            }
            return PlaneHit(rect.position, rect.forward, ray, limit, out t) && Contains(rect, ray.GetPoint(t));
        }

        internal static bool PlaneHit(Vector3 point, Vector3 normal, Ray ray, float limit, out float t)
        {
            t = 0;
            float facing = Vector3.Dot(ray.direction, normal);
            if (Math.Abs(facing) < 1e-6f) return false;
            t = Vector3.Dot(point - ray.origin, normal) / facing;
            return t >= 0 && t <= limit;
        }

        static bool Contains(RectTransform rect, Vector3 point)
        {
            var local = rect.InverseTransformPoint(point);
            return rect.rect.Contains(new Vector2(local.x, local.y));
        }

        internal static Vector3 Vector(Position value)
        {
            return new Vector3((float)value.X, (float)value.Y, (float)value.Z);
        }
    }

    public sealed partial class AuthoringBrowser
    {
        internal AuthoringStatus ResolveEditorHit(GameObject[] roots, GameObject hit, out AuthoringHandle selected)
        {
            selected = null;
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            if (roots == null || roots.Length == 0) return AuthoringStatus.InvalidScope;
            if (roots.Length > InWorldPicker.MaxRoots) return AuthoringStatus.LimitExceeded;
            var path = new string[MaxDepth];
            int length = 0;
            GameObject root = null;
            for (var node = hit.transform; node != null; node = node.parent)
            {
                var obj = node.gameObject;
                string name = node.name;
                if (length == path.Length || name.Length > MaxText) return AuthoringStatus.LimitExceeded;
                path[length++] = name;
                for (int i = 0; i < roots.Length; ++i)
                {
                    if (!ReferenceEquals(obj, roots[i])) continue;
                    if (root != null) return AuthoringStatus.Ambiguous;
                    root = roots[i];
                }
                if (root != null) break;
            }
            if (root == null) return AuthoringStatus.Missing;
            var scene = root.scene;
            if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(scene.name)) return AuthoringStatus.Unavailable;
            if (scene.name.Length > MaxText) return AuthoringStatus.LimitExceeded;
            Array.Reverse(path, 0, length);
            Array.Resize(ref path, length);
            var handle = new AuthoringHandle(this, root, scene, hit, new AuthoringSelector(scene.name, path));
            var status = ValidateEditorHit(roots, handle);
            if (status == AuthoringStatus.Unique) selected = handle;
            return status;
        }

        // Check the pinned path and its siblings, without scanning the unrelated
        // component trees in a level whenever an editor preview is drawn.
        internal AuthoringStatus ValidateEditorHit(GameObject[] roots, AuthoringHandle handle)
        {
            if (!enabled) return AuthoringStatus.Disabled;
            if (Thread.CurrentThread != mainThread) return AuthoringStatus.WrongThread;
            if (handle == null || handle.Owner != this || roots == null) return AuthoringStatus.Stale;
            if (roots.Length > InWorldPicker.MaxRoots) return AuthoringStatus.LimitExceeded;
            var hit = handle.Target as GameObject;
            if (hit == null || handle.Root == null) return AuthoringStatus.Destroyed;
            var selector = handle.Selector;
            if (handle.Scene != hit.scene || !hit.scene.isLoaded || handle.Scene.name != selector.SceneName)
                return AuthoringStatus.Stale;

            int matchingRoots = 0;
            for (int i = 0; i < roots.Length; ++i)
            {
                var root = roots[i];
                if (root == null) continue;
                if (ReferenceEquals(root, handle.Root)) ++matchingRoots;
                else if ((root.name == selector.Segment(0) && root.scene.name == selector.SceneName) ||
                    hit.transform.IsChildOf(root.transform)) return AuthoringStatus.Ambiguous;
            }
            if (matchingRoots == 0) return AuthoringStatus.Stale;
            if (matchingRoots > 1) return AuthoringStatus.Ambiguous;

            int remaining = InWorldPicker.MaxObjects;
            var node = hit.transform;
            for (int depth = selector.PathLength - 1; depth > 0; --depth)
            {
                if (node == null || node.parent == null || node.name != selector.Segment(depth))
                    return AuthoringStatus.Stale;
                var parent = node.parent;
                int count = parent.childCount;
                if ((remaining -= count) < 0) return AuthoringStatus.LimitExceeded;
                for (int i = 0; i < count; ++i)
                {
                    var sibling = parent.GetChild(i);
                    if (sibling != node && sibling.name == selector.Segment(depth))
                        return AuthoringStatus.Ambiguous;
                }
                node = parent;
            }
            return node != null && ReferenceEquals(node.gameObject, handle.Root) &&
                node.name == selector.Segment(0) ? AuthoringStatus.Unique : AuthoringStatus.Stale;
        }
    }
}
