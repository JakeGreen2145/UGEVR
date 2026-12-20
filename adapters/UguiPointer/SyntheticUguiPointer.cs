using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ugevr
{
    // One explicitly selected, restored screen-space camera canvas. No module,
    // player-loop hook, input polling, cursor write or global raycast.
    public sealed class SyntheticUguiPointer : IDisposable
    {
        readonly EventSystem system;
        readonly GraphicRaycaster caster;
        readonly Canvas canvas;
        readonly Camera camera;
        readonly Rect viewport;
        readonly PointerEventData data;
        readonly bool allowDrop, orderedInput;
        long lastSequence;
        readonly List<RaycastResult> hits = new List<RaycastResult>();
        readonly List<GameObject> path = new List<GameObject>();
        readonly List<GameObject> ownedHover = new List<GameObject>();
        readonly List<GameObject> eventHover = new List<GameObject>();
        GameObject hoverLeaf;
        GameObject capturedLeaf, capturedPress, capturedDrag;
        object captureOwner;
        bool armed, held, positioned, disposed, dispatching, cancelled, curvedCapture;
        const int PointerId = -49001;

        public SyntheticUguiPointer(EventSystem events, GraphicRaycaster selected)
            : this(events, selected, false) { }

        public SyntheticUguiPointer(EventSystem events, GraphicRaycaster selected, bool allowDrop)
            : this(events, selected, allowDrop, false) { }

        public SyntheticUguiPointer(EventSystem events, GraphicRaycaster selected, bool allowDrop, bool orderedInput)
        {
            if (!events || !selected) throw new ArgumentNullException();
            system = events;
            caster = selected;
            this.allowDrop = allowDrop;
            this.orderedInput = orderedInput;
            canvas = selected.GetComponent<Canvas>();
            camera = selected.eventCamera;
            if (!camera || !Supported()) throw new ArgumentException("Expected the original active screen camera and root canvas.");
            viewport = camera.pixelRect;
            data = new PointerEventData(system) { pointerId = PointerId, button = PointerEventData.InputButton.Left };
        }

        bool Supported()
        {
            return system && system.isActiveAndEnabled && EventSystem.current == system &&
                caster && caster.isActiveAndEnabled && canvas && canvas.isActiveAndEnabled && canvas.isRootCanvas &&
                canvas.renderMode == RenderMode.ScreenSpaceCamera && camera && camera.isActiveAndEnabled &&
                camera.targetTexture == null && camera.targetDisplay == 0 &&
                canvas.worldCamera == camera && caster.eventCamera == camera;
        }

        bool Current()
        {
            return !disposed && !cancelled && Supported() && system.isFocused && camera.pixelRect.Equals(viewport) &&
                Owned(capturedLeaf) && Owned(capturedPress) && Owned(capturedDrag) &&
                data.rawPointerPress == capturedLeaf && data.pointerPress == capturedPress && data.pointerDrag == capturedDrag;
        }

        bool Owned(GameObject target)
        {
            // A missing optional handler is fine. A destroyed Unity object is not.
            return ReferenceEquals(target, null) ||
                (target && target.activeInHierarchy && target.GetComponentInParent<Canvas>() == canvas);
        }

        GameObject Handler<T>(GameObject leaf) where T : IEventSystemHandler
        {
            if (!leaf || !Owned(leaf)) return null;
            for (Transform t = leaf ? leaf.transform : null; t; t = t.parent)
            {
                if (ExecuteEvents.CanHandleEvent<T>(t.gameObject)) return t.gameObject;
                if (t == canvas.transform) break;
            }
            return null;
        }

        RaycastResult Pick()
        {
            hits.Clear();
            caster.Raycast(data, hits);
            if (hits.Count == 0) return new RaycastResult();
            var first = hits[0];
            if (first.module != caster || !first.gameObject || !Owned(first.gameObject))
                throw new InvalidOperationException("Unexpected raycast owner.");
            return first;
        }

        void Hover(GameObject leaf)
        {
            path.Clear();
            for (Transform t = leaf ? leaf.transform : null; t; t = t.parent)
            {
                path.Add(t.gameObject);
                if (t == canvas.transform) break;
            }
            int remove = ownedHover.Count, add = path.Count;
            while (remove > 0 && add > 0 && ownedHover[remove-1] == path[add-1]) { --remove; --add; }
            try
            {
                while (remove-- > 0)
                {
                    var target = ownedHover[0];
                    ownedHover.RemoveAt(0);
                    if (!target) continue;
                    PublishHover();
                    ExecuteEvents.Execute(target, data, ExecuteEvents.pointerExitHandler);
                }
                hoverLeaf = leaf;
                for (int i = 0; i < add && Current(); i++)
                {
                    if (!Owned(path[i])) { cancelled = true; return; }
                    ownedHover.Insert(i, path[i]);
                    PublishHover();
                    ExecuteEvents.Execute(path[i], data, ExecuteEvents.pointerEnterHandler);
                }
            }
            finally { PublishHover(); }
        }

        void PublishHover()
        {
            // Event handlers may change the public event data. Keep dispatch ownership private.
            eventHover.Clear();
            eventHover.AddRange(ownedHover);
            data.hovered = eventHover;
            data.pointerEnter = hoverLeaf;
        }

        struct PressHandlers
        {
            internal GameObject Down, Recipient, Drag;

            internal bool SameAs(PressHandlers other) =>
                ReferenceEquals(Down, other.Down) &&
                ReferenceEquals(Recipient, other.Recipient) &&
                ReferenceEquals(Drag, other.Drag);
        }

        PressHandlers ResolvePress(GameObject leaf)
        {
            var down = Handler<IPointerDownHandler>(leaf);
            return new PressHandlers {
                Down = down, Recipient = down ? down : Handler<IPointerClickHandler>(leaf),
                Drag = Handler<IDragHandler>(leaf)
            };
        }

        void Press(GameObject leaf, Vector2 point, PressHandlers handlers)
        {
            data.pressPosition = point;
            data.pointerPressRaycast = data.pointerCurrentRaycast;
            data.eligibleForClick = true;
            data.useDragThreshold = true;
            data.clickCount = 1;
            data.clickTime = Time.unscaledTime;
            data.rawPointerPress = capturedLeaf = leaf;
            data.pointerPress = capturedPress = handlers.Recipient;
            data.pointerDrag = capturedDrag = handlers.Drag;
            if (handlers.Down) ExecuteEvents.Execute(handlers.Down, data, ExecuteEvents.pointerDownHandler);
            if (!Current() || !data.position.Equals(point))
            {
                cancelled = true;
                return;
            }
            var refreshed = capturedDrag ? Pick() : data.pointerCurrentRaycast;
            if (refreshed.gameObject != leaf || !Current() || !data.position.Equals(point) ||
                !handlers.SameAs(ResolvePress(leaf)))
            {
                cancelled = true;
                return;
            }
            data.pointerCurrentRaycast = refreshed;
            if (capturedDrag) ExecuteEvents.Execute(capturedDrag, data, ExecuteEvents.initializePotentialDrag);
        }

        void Move()
        {
            var drag = capturedDrag;
            if (!Current() || !drag || data.delta.sqrMagnitude == 0) return;
            float threshold = system.pixelDragThreshold;
            if (!data.dragging && (!data.useDragThreshold ||
                (data.position - data.pressPosition).sqrMagnitude >= threshold * threshold))
            {
                data.eligibleForClick = false;
                data.dragging = true;
                ExecuteEvents.Execute(drag, data, ExecuteEvents.beginDragHandler);
            }
            if (Current() && data.dragging && drag) ExecuteEvents.Execute(drag, data, ExecuteEvents.dragHandler);
        }

        void Release(bool completed)
        {
            var press = capturedPress;
            var drag = capturedDrag;
            var wasDragging = data.dragging;
            var leaf = data.pointerCurrentRaycast.gameObject;
            var point = data.position;
            var drop = completed && wasDragging && allowDrop ? Handler<IDropHandler>(leaf) : null;
            if (!completed) data.eligibleForClick = false;
            try
            {
                if (press) ExecuteEvents.Execute(press, data, ExecuteEvents.pointerUpHandler);
                if (!completed || !Current()) return;
                if (drop && data.dragging && data.position.Equals(point) && data.pointerCurrentRaycast.gameObject == leaf &&
                    Owned(drop) && Owned(leaf) && Pick().gameObject == leaf && Current() && Handler<IDropHandler>(leaf) == drop)
                    ExecuteEvents.Execute(drop, data, ExecuteEvents.dropHandler);
                if (press && !wasDragging && !data.dragging && data.eligibleForClick &&
                    data.rawPointerPress && data.rawPointerPress == data.pointerCurrentRaycast.gameObject &&
                    Pick().gameObject == data.rawPointerPress && Current() && Handler<IPointerClickHandler>(data.rawPointerPress) == press)
                    ExecuteEvents.Execute(press, data, ExecuteEvents.pointerClickHandler);
            }
            finally
            {
                try { if (wasDragging && drag) ExecuteEvents.Execute(drag, data, ExecuteEvents.endDragHandler); }
                finally
                {
                    if (!Current()) cancelled = true;
                    capturedLeaf = capturedPress = capturedDrag = null;
                    data.dragging = data.eligibleForClick = false;
                    data.pointerPress = data.rawPointerPress = data.pointerDrag = null;
                    data.pointerPressRaycast = new RaycastResult();
                }
            }
        }

        void Scroll(GameObject leaf, GameObject target, Vector2 point, Vector2 delta)
        {
            if (!target || !data.position.Equals(point) || data.pointerCurrentRaycast.gameObject != leaf ||
                data.pointerCurrentRaycast.module != caster || Handler<IScrollHandler>(leaf) != target) return;

            // Hover, press and release handlers can change the UI before scroll.
            var refreshed = Pick();
            if (refreshed.gameObject != leaf || !Current() || !data.position.Equals(point) ||
                Handler<IScrollHandler>(leaf) != target) return;
            data.pointerCurrentRaycast = refreshed;
            data.scrollDelta = delta;
            ExecuteEvents.Execute(target, data, ExecuteEvents.scrollHandler);
        }

        void Reset()
        {
            armed = held = positioned = false;
            captureOwner = null;
            data.delta = data.scrollDelta = Vector2.zero;
            Release(false);
            Hover(null);
            data.pointerCurrentRaycast = new RaycastResult();
        }

        // Supply one absolute button level per sample. After interruption the
        // host must supply a neutral sample before another press can start.
        public void Sample(GraphicRaycaster selected, PanelHitMap map, Vector2 eyePixel,
            bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            Sample(selected, caster, map, eyePixel, tracked, focused, pressed, scroll);
        }

        // Reuse the same token for successive maps of one owned capture.
        // Replace it when the source or capture session changes.
        public void Sample(GraphicRaycaster selected, object owner, PanelHitMap map, Vector2 eyePixel,
            bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            if (AcceptSample(null)) MapFlat(selected, owner, map, eyePixel, tracked, focused, pressed, scroll);
        }

        public void SampleOrdered(long sequence, GraphicRaycaster selected, object owner, PanelHitMap map,
            Vector2 eyePixel, bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            if (AcceptSample(sequence)) MapFlat(selected, owner, map, eyePixel, tracked, focused, pressed, scroll);
        }

        void MapFlat(GraphicRaycaster selected, object owner, PanelHitMap map, Vector2 eyePixel,
            bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            float x = 0, y = 0;
            bool hit = map != null && map.TryMap(eyePixel.x, eyePixel.y, viewport.x, viewport.y,
                viewport.width, viewport.height, out x, out y);
            SampleMapped(selected, owner, false, hit, new Vector2(x, y), tracked, focused, pressed, scroll);
        }

        public void SampleCurved(GraphicRaycaster selected, object owner, CylindricalPanelHitMap map, RigidPose ray,
            bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            if (AcceptSample(null)) MapCurved(selected, owner, map, ray, tracked, focused, pressed, scroll);
        }

        public void SampleCurvedOrdered(long sequence, GraphicRaycaster selected, object owner,
            CylindricalPanelHitMap map, RigidPose ray, bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            if (AcceptSample(sequence)) MapCurved(selected, owner, map, ray, tracked, focused, pressed, scroll);
        }

        void MapCurved(GraphicRaycaster selected, object owner, CylindricalPanelHitMap map, RigidPose ray,
            bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            float x = 0, y = 0;
            bool hit = map != null && map.TryMap(ray, viewport.x, viewport.y, viewport.width, viewport.height, out x, out y);
            SampleMapped(selected, owner, true, hit, new Vector2(x, y), tracked, focused, pressed, scroll);
        }

        bool AcceptSample(long? sequence)
        {
            if (disposed) throw new ObjectDisposedException("SyntheticUguiPointer");
            if (dispatching) throw new InvalidOperationException("Recursive pointer sample.");
            if (!orderedInput) return !sequence.HasValue;
            if (!sequence.HasValue || sequence.Value <= lastSequence) return false;
            bool gap = sequence.Value - lastSequence > 1;
            lastSequence = sequence.Value;
            if (gap) Cancel();
            return !gap;
        }

        void SampleMapped(GraphicRaycaster selected, object owner, bool curved, bool hit, Vector2 point,
            bool tracked, bool focused, bool pressed, Vector2 scroll)
        {
            dispatching = true;
            cancelled = false;
            try
            {
                if (!tracked || !focused || selected != caster || !Current() || !hit || owner == null ||
                    (captureOwner != null && (!ReferenceEquals(captureOwner, owner) || curvedCapture != curved)) ||
                    !(Math.Abs(scroll.x) <= float.MaxValue && Math.Abs(scroll.y) <= float.MaxValue))
                { cancelled = true; return; }
                captureOwner = owner;
                curvedCapture = curved;
                data.delta = positioned ? point - data.position : Vector2.zero;
                positioned = true;
                data.position = point;
                data.scrollDelta = scroll;
                data.pointerCurrentRaycast = Pick();
                var leaf = data.pointerCurrentRaycast.gameObject;
                var scrollTarget = scroll.sqrMagnitude > 0 ? Handler<IScrollHandler>(leaf) : null;
                bool startingPress = pressed && !held && armed;
                var pressHandlers = startingPress ? ResolvePress(leaf) : default(PressHandlers);
                Hover(leaf);
                if (!Current()) return;
                if (startingPress)
                {
                    var refreshed = Pick();
                    if (refreshed.gameObject != leaf || !Current() || !data.position.Equals(point) ||
                        !pressHandlers.SameAs(ResolvePress(leaf)))
                    { cancelled = true; return; }
                    data.pointerCurrentRaycast = refreshed;
                    Press(leaf, point, pressHandlers);
                }
                else if (held && armed && pressed) Move();
                else if (!pressed && held && armed) Release(true);
                held = pressed;
                if (!pressed) armed = true;
                if (armed && Current() && scrollTarget) Scroll(leaf, scrollTarget, point, scroll);
            }
            catch { cancelled = true; throw; }
            finally
            {
                try { if (!Current()) Reset(); }
                finally { dispatching = false; }
            }
        }

        public void Cancel()
        {
            cancelled = true;
            if (dispatching) return;
            dispatching = true;
            try { Reset(); }
            finally { dispatching = false; }
        }

        public void Dispose() { disposed = true; Cancel(); }
    }
}
