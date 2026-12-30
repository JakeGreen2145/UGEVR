using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ugevr
{
    public sealed partial class AuthoringBrowser
    {
        internal static float[] Coordinates(Vector3 p) { return new[] { p.x, p.y, p.z }; }
        internal static float[] Coordinates(Quaternion q) { return new[] { q.x, q.y, q.z, q.w }; }

        internal static AgentJson AgentSelector(GameObject obj, AgentSceneQuery query = null)
        {
#if UGEVR_UNITY52
            // A level name cannot qualify a path across additive loads.
            return null;
#else
            if (obj == null) return null;
            var path = new List<string>();
            var siblings = new List<int>();
            for (Transform t = obj.transform; t != null; t = t.parent)
            {
                if (path.Count == MaxDepth || t.name.Length > MaxText) return null;
                path.Add(t.name);
                siblings.Add(t.GetSiblingIndex());
            }
            path.Reverse();
            siblings.Reverse();
            string scene = obj.scene.name;
            if (query != null && query.Inspect != null && !query.MatchesSelector(scene, path.ToArray(), siblings.ToArray()))
                return null;
            return new AgentJson { { "scene", scene }, { "path", path }, { "sibling_indices", siblings } };
#endif
        }

        internal static AgentJson AgentCamera(Camera camera)
        {
            if (camera == null) return null;
            var t = camera.transform;
            var selector = AgentSelector(camera.gameObject);
            return new AgentJson {
                { "name", camera.name }, { "path", selector == null ? camera.name :
                    String.Join("/", ((List<string>)selector["path"]).ToArray()) },
                { "position", Coordinates(t.position) }, { "rotation", Coordinates(t.rotation) },
                { "fov", camera.fieldOfView }, { "near_clip", camera.nearClipPlane },
                { "far_clip", camera.farClipPlane }, { "culling_mask", camera.cullingMask }, { "depth", camera.depth }
            };
        }

        static AgentJson ComponentMetadata(Component component, bool deep, List<string> materials)
        {
            var behaviour = component as Behaviour;
            var renderer = component as Renderer;
            var canvas = component as Canvas;
            var camera = component as Camera;
            var type = component.GetType();
            string summary = type.Name;
            var result = new AgentJson {
                { "type", type.FullName }, { "enabled", behaviour != null ? behaviour.enabled : renderer == null || renderer.enabled }
            };
            if (renderer != null)
            {
                var slots = renderer.sharedMaterials;
                var details = new List<AgentJson>();
                for (int i = 0; i < slots.Length && materials.Count < 64; ++i)
                {
                    var material = slots[i];
                    materials.Add(material == null ? null : material.name);
                    if (deep && material != null)
                        details.Add(new AgentJson { { "slot", i }, { "name", material.name },
                            { "shader", material.shader == null ? null : material.shader.name } });
                }
                summary += " (" + slots.Length + " material slots)";
                if (deep) result["renderer"] = new AgentJson {
                    { "materials", details }, { "receive_shadows", renderer.receiveShadows },
                    { "shadow_casting", renderer.shadowCastingMode.ToString() },
                    { "bounds_center", Coordinates(renderer.bounds.center) }, { "bounds_size", Coordinates(renderer.bounds.size) }
                };
            }
            if (canvas != null)
            {
                summary += " " + canvas.renderMode;
                if (deep) result["canvas"] = new AgentJson {
                    { "render_mode", canvas.renderMode.ToString() }, { "sorting_order", canvas.sortingOrder },
                    { "sorting_layer_id", canvas.sortingLayerID }, { "scale_factor", canvas.scaleFactor },
                    { "plane_distance", canvas.planeDistance }, { "target_display", canvas.targetDisplay },
                    { "world_camera", canvas.worldCamera == null ? null : canvas.worldCamera.name }
                };
            }
            if (camera != null && deep) result["camera"] = AgentCamera(camera);
            if (deep)
            {
                var fields = new List<AgentJson>();
                foreach (var field in DeclaredFields(component))
                {
                    if (fields.Count == MaxExportedComponentFields) break;
                    fields.Add(new AgentJson { { "name", field.Name }, { "type", field.FieldType.FullName } });
                }
                result["declared_fields"] = fields;
            }
            result["summary"] = summary;
            return result;
        }

        internal static AgentJson DescribeAgentObject(GameObject obj, GameObject mounted, string anchor,
            bool deep = false, AgentJson selector = null)
        {
            if (obj == null || (selector = selector ?? AgentSelector(obj)) == null) return null;
            var t = obj.transform;
            var renderer = obj.GetComponent<Renderer>();
            var components = new List<AgentJson>();
            var materials = new List<string>();
            foreach (var component in obj.GetComponents<Component>())
            {
                if (components.Count == 64) break;
                if (component == null) continue;
                try { components.Add(ComponentMetadata(component, deep, materials)); }
                catch (Exception) { components.Add(new AgentJson { { "type", component.GetType().FullName },
                    { "enabled", null }, { "summary", "Metadata unavailable" } }); }
            }
            return new AgentJson {
                { "selector", selector }, { "name", obj.name }, { "active", obj.activeInHierarchy },
                { "layer", obj.layer }, { "layer_name", LayerMask.LayerToName(obj.layer) }, { "tag", obj.tag },
                { "world_position", Coordinates(t.position) }, { "world_rotation", Coordinates(t.rotation) },
                { "local_position", Coordinates(t.localPosition) }, { "local_scale", Coordinates(t.localScale) },
                { "bounds_center", Coordinates(renderer == null ? t.position : renderer.bounds.center) },
                { "bounds_size", Coordinates(renderer == null ? Vector3.zero : renderer.bounds.size) },
                { "components", components }, { "materials", materials }, { "mounted_anchor", obj == mounted ? anchor : null }
            };
        }

        internal sealed class AgentScan
        {
            readonly AgentSceneQuery query;
            readonly GameObject mounted;
            readonly string anchor;
            readonly Vector3 center;
            readonly double units;
            readonly List<GameObject> nearest = new List<GameObject>();
            readonly List<double> distances = new List<double>();
            readonly List<AgentJson> results = new List<AgentJson>();
            readonly List<Component> components = new List<Component>();

            internal AgentScan(AgentSceneQuery filter, Vector3 position, double unitsPerMeter,
                GameObject target, string mountedAnchor)
            {
                query = filter;
                center = position;
                units = unitsPerMeter;
                mounted = target;
                anchor = mountedAnchor;
            }

            internal List<AgentJson> Run()
            {
                for (int i = 0; i < SceneManager.sceneCount; ++i)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.isLoaded) continue;
                    // Unity returns all roots at once. Refuse pathological arrays.
                    if (scene.rootCount > 65536) { query.Truncated = true; continue; }
                    bool more = true;
                    foreach (var root in scene.GetRootGameObjects())
                        if (root != null && !Visit(root.transform, 0)) { more = false; break; }
                    if (!more) break;
                }
                for (int i = 0; i < nearest.Count; ++i)
                {
                    var obj = nearest[i];
                    var selector = AgentSelector(obj);
                    if (selector == null) continue;
                    var types = new List<string>();
                    obj.GetComponents(components);
                    foreach (var component in components)
                    {
                        if (types.Count == 64) break;
                        if (component != null) types.Add(component.GetType().FullName);
                    }
                    results.Add(new AgentJson { { "selector", selector }, { "name", obj.name }, { "layer", obj.layer },
                        { "tag", obj.tag }, { "distance", distances[i] }, { "components", types } });
                }
                return results;
            }

            bool Visit(Transform t, int depth)
            {
                if (!query.Visit()) return false;
                try
                {
                    var obj = t.gameObject;
                    if ((obj.hideFlags & HideFlags.HideInHierarchy) != 0) return true;
                    var point = t.position;
                    double x = point.x - center.x, y = point.y - center.y, z = point.z - center.z;
                    double distance = Math.Sqrt(x*x + y*y + z*z) / units;
                    if (Nearby)
                    {
                        if (obj.activeInHierarchy && InSphere(point, center, (float)(12 * units)))
                        {
                            int at = distances.BinarySearch(distance);
                            if (at < 0) at = ~at;
                            if (at < AgentSceneQuery.MaxNearby)
                            {
                                nearest.Insert(at, obj);
                                distances.Insert(at, distance);
                                if (nearest.Count > AgentSceneQuery.MaxNearby)
                                {
                                    nearest.RemoveAt(AgentSceneQuery.MaxNearby);
                                    distances.RemoveAt(AgentSceneQuery.MaxNearby);
                                }
                            }
                        }
                    }
                    else if (query.Matches(obj.name, obj.activeInHierarchy, obj.layer, obj.tag, distance) &&
                        HasComponent(obj))
                    {
                        var selector = AgentSelector(obj, query);
                        if (selector != null)
                        {
                            if (results.Count == query.Limit) { query.Truncated = true; return false; }
                            results.Add(DescribeAgentObject(obj, mounted, anchor, query.Inspect != null, selector));
                        }
                    }
                    if (depth + 1 >= MaxDepth)
                    {
                        if (t.childCount != 0) query.Truncated = true;
                        return true;
                    }
                    for (int i = 0; i < t.childCount; ++i)
                        if (!Visit(t.GetChild(i), depth + 1)) return false;
                }
                catch (Exception) { query.Truncated = true; }
                return true;
            }

            internal bool Nearby { get; set; }
            bool HasComponent(GameObject obj)
            {
                if (query.Component.Length == 0) return true;
                obj.GetComponents(components);
                foreach (var component in components)
                    if (component != null && query.MatchesComponent(component.GetType().FullName)) return true;
                return false;
            }
        }
    }
}
