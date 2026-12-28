#if UGEVR_WORLD_UGUI && !UGEVR_NO_PHYSICS
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ugevr
{
    // World canvases often have no physics collider. Limit GraphicRaycaster
    // work to a fingertip near the canvas plane and inside its rectangle.
    internal sealed class WorldCanvasContact
    {
        readonly List<GraphicRaycaster> casters = new List<GraphicRaycaster>();
        readonly List<RaycastResult> hits = new List<RaycastResult>();
        EventSystem system;
        PointerEventData pointer;
        double refresh;

        internal void Clear()
        {
            casters.Clear();
            hits.Clear();
            system = null;
            pointer = null;
            refresh = 0;
        }

        internal void Probe(Camera camera, Vector3 hand, float radius, double now,
            ref UniversalWorldInteraction.Hit best)
        {
            if (!EventSystem.current || !EventSystem.current.isActiveAndEnabled || !EventSystem.current.isFocused) return;
            if (system != EventSystem.current || now >= refresh)
            {
                Clear();
                system = EventSystem.current;
                pointer = new PointerEventData(system);
                refresh = now + 2;
                foreach (var caster in UnityEngine.Object.FindObjectsOfType<GraphicRaycaster>())
                {
                    var canvas = caster.GetComponent<Canvas>();
                    if (canvas && canvas.renderMode == RenderMode.WorldSpace) casters.Add(caster);
                    if (casters.Count == 64) break;
                }
            }
            float nearest = best.Target ? (best.Point - hand).sqrMagnitude : radius * radius;
            foreach (var caster in casters)
            {
                if (!caster || !caster.isActiveAndEnabled || caster.eventCamera != camera) continue;
                var canvas = caster.GetComponent<Canvas>();
                if (!canvas || !canvas.isActiveAndEnabled || canvas.renderMode != RenderMode.WorldSpace ||
                    (camera.cullingMask & (1 << canvas.gameObject.layer)) == 0) continue;
                var rect = canvas.transform as RectTransform;
                if (!rect || !rect.rect.Contains(rect.InverseTransformPoint(hand))) continue;
                var screen = camera.WorldToScreenPoint(hand);
                if (screen.z <= 0 || Math.Abs(Vector3.Dot(hand - rect.position, rect.forward)) > radius) continue;
                pointer.Reset();
                pointer.pointerId = -49002;
                pointer.position = screen;
                pointer.button = PointerEventData.InputButton.Left;
                hits.Clear();
                caster.Raycast(pointer, hits);
                if (hits.Count == 0) continue;
                var hit = hits[0];
                if (!hit.gameObject || hit.module != caster || !hit.gameObject.transform.IsChildOf(rect)) continue;
                var draw = hit.gameObject.GetComponent<CanvasRenderer>();
                if (!draw || draw.cull || draw.GetAlpha() <= .02f) continue;
                var point = camera.ScreenPointToRay(screen).GetPoint(hit.distance);
                float distance = (point - hand).sqrMagnitude;
                if (distance > nearest) continue;
                nearest = distance;
                pointer.pointerCurrentRaycast = hit;
                best.Target = hit.gameObject;
                best.Point = point;
                best.Pointer = pointer;
            }
        }

        internal static void Click(UniversalWorldInteraction.Hit hit)
        {
            var pointer = hit.Pointer;
            pointer.clickCount = 1;
            pointer.pressPosition = pointer.position;
            pointer.pointerPressRaycast = pointer.pointerCurrentRaycast;
            ExecuteEvents.ExecuteHierarchy(hit.Target, pointer, ExecuteEvents.pointerClickHandler);
        }
    }
}
#endif
