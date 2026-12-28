#if !UGEVR_NO_PHYSICS
using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class UniversalWorldInteraction
    {
        internal struct Hit
        {
            internal GameObject Target;
            internal Vector3 Point;
#if UGEVR_WORLD_UGUI
            internal UnityEngine.EventSystems.PointerEventData Pointer;
#endif
        }

        // Keep input edges even while not touching anything. Sliding a held
        // trigger onto a new switch must never press it.
        internal sealed class Hand
        {
            internal GameObject Hover { get; private set; }
            bool held;
            double nextBump, nextClick;

            internal void Reset()
            {
                Hover = null;
                // Reacquired hands must release a carried press before clicking.
                held = true;
            }

            internal void Process(Hit hit, NativeInputRuntimeHost host, bool left, double now)
            {
                var input = host.Motion;
                var state = left ? input.Hands.Left : input.Hands.Right;
                if (!input.Admitted || state.Connected == 0) { Reset(); return; }
                bool pulse;
                bool click = Step(hit, state, input.Settings.HandBumpAction, now, out pulse);
                if (pulse && input.Settings.Haptics && input.Settings.HandBumpHaptics)
                    host.Pulse(!left, .22f, .025f, 110);
                if (click) Dispatch(hit);
            }

            internal bool Step(Hit hit, NativeInputHandState input, string action, double now, out bool pulse)
            {
                float pressure = action == "grip" ? input.Grip : input.Trigger;
                bool down = pressure >= (held ? .35f : .7f);
                bool edge = down && !held;
                held = down;
                var target = hit.Target;
                if (!target || !target.activeInHierarchy) target = null;
                pulse = target && target != Hover && now >= nextBump;
                Hover = target;
                if (pulse) nextBump = now + .18;
                if (!target || now < nextClick || !(action == "bump" ? pulse :
                    (action == "trigger" || action == "grip") && edge)) return false;
                nextClick = now + .25;
                return true;
            }
        }

        readonly VisibleSurfaceResolver surfaces = new VisibleSurfaceResolver();
        readonly RaycastHit[] rays = new RaycastHit[48];
        readonly Collider[] overlaps = new Collider[32];
        internal readonly Hand Left = new Hand(), Right = new Hand();
#if UGEVR_WORLD_UGUI
        readonly WorldCanvasContact ui = new WorldCanvasContact();
#endif

        internal void Clear()
        {
            Left.Reset();
            Right.Reset();
            surfaces.Clear();
            Array.Clear(overlaps, 0, overlaps.Length);
#if UGEVR_WORLD_UGUI
            ui.Clear();
#endif
        }

        static bool World(Collider collider, Transform eye, Transform body)
        {
            if (!collider || !collider.enabled || !collider.gameObject.activeInHierarchy) return false;
            var node = collider.gameObject.transform;
            return !node.IsChildOf(eye) && !eye.IsChildOf(node) && (!body || !node.IsChildOf(body));
        }

        internal Hit Aim(PhysicsScene scene, Camera camera, Transform body, Ray ray, float limit, double now)
        {
            int mask = camera.cullingMask & Physics.DefaultRaycastLayers;
            int count = scene.Raycast(ray.origin, ray.direction, rays, limit, mask, QueryTriggerInteraction.Collide);
            Hit best = default(Hit);
            // Unity doesn't guarantee a nearest subset when the buffer fills.
            if (count == rays.Length) return best;
            for (int i = 0; i < count; ++i)
            {
                var hit = rays[i];
                var collider = hit.collider;
                if (hit.distance > limit || !World(collider, camera.transform, body)) continue;
                float distance = surfaces.RayDistance(collider, ray, hit.distance, mask, now);
                if (distance > limit) continue;
                limit = distance;
                best.Target = collider.gameObject;
                best.Point = ray.GetPoint(distance);
            }
            return best;
        }

        internal Hit Touch(PhysicsScene scene, Camera camera, Transform body, Vector3 hand,
            float radius, double now, GameObject previous)
        {
            int mask = camera.cullingMask & Physics.DefaultRaycastLayers;
            int count = scene.OverlapSphere(hand, radius, overlaps, mask, QueryTriggerInteraction.Collide);
            Hit best = default(Hit);
            if (count == overlaps.Length) return best;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; ++i)
            {
                var collider = overlaps[i];
                Vector3 point;
                if (!World(collider, camera.transform, body) ||
                    !surfaces.Contact(collider, hand, radius, mask, now, out point)) continue;
                float distance = (point - hand).sqrMagnitude;
                if (collider.gameObject == previous) distance -= .04f * radius * radius;
                if (distance >= nearest) continue;
                nearest = distance;
                best.Target = collider.gameObject;
                best.Point = point;
            }
#if UGEVR_WORLD_UGUI
            ui.Probe(camera, hand, radius, now, ref best);
#endif
            return best;
        }

        internal static void Dispatch(Hit hit)
        {
            if (!hit.Target || !hit.Target.activeInHierarchy) return;
#if UGEVR_WORLD_UGUI
            if (hit.Pointer != null)
            {
                WorldCanvasContact.Click(hit);
                return;
            }
#endif
            // Only the touched object receives a local click. No OS input,
            // global use key, arbitrary method lookup, or broadcast to parents.
            hit.Target.SendMessage("OnMouseDown", SendMessageOptions.DontRequireReceiver);
            if (hit.Target && hit.Target.activeInHierarchy)
                hit.Target.SendMessage("OnMouseUp", SendMessageOptions.DontRequireReceiver);
        }
    }
}
#endif
