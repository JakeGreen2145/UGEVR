using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ugevr
{
    // One cooperatively reserved navigation channel. Directional edges are
    // authored by the canvas; no global Selectable search or input polling.
    public sealed class SyntheticUguiNavigation : IDisposable
    {
        readonly EventSystem system;
        readonly Canvas canvas;
        readonly Camera camera;
        readonly Selectable initial;
        Selectable owned;
        GameObject ownedSelection;
        readonly bool submitOnRelease, orderedInput;
        long lastSequence;
        bool armed, submitPending, dispatching, cancelled, disposed;

        public SyntheticUguiNavigation(EventSystem system, Canvas selected, Selectable initial) :
            this(system, selected, initial, false) {}

        public SyntheticUguiNavigation(EventSystem system, Canvas selected, Selectable initial, bool submitOnRelease) :
            this(system, selected, initial, submitOnRelease, false) {}

        public SyntheticUguiNavigation(EventSystem system, Canvas selected, Selectable initial,
                                       bool submitOnRelease, bool orderedInput)
        {
            if (!system || !selected || !initial) throw new ArgumentNullException();
            this.system = system;
            canvas = selected;
            camera = canvas.worldCamera;
            this.initial = initial;
            this.submitOnRelease = submitOnRelease;
            this.orderedInput = orderedInput;
            if (!SurfaceCurrent() || !Eligible(initial))
                throw new ArgumentException("Expected an active screen-camera canvas and an owned selectable.");
        }

        bool SurfaceCurrent()
        {
            return system && system.isActiveAndEnabled && EventSystem.current == system &&
                canvas && canvas.isActiveAndEnabled && canvas.isRootCanvas &&
                canvas.renderMode == RenderMode.ScreenSpaceCamera && camera && camera.isActiveAndEnabled &&
                canvas.worldCamera == camera && camera.targetTexture == null && camera.targetDisplay == 0;
        }

        bool Eligible(Selectable target)
        {
            return target && target.isActiveAndEnabled && target.IsInteractable() &&
                target.GetComponentInParent<Canvas>() == canvas;
        }

        bool CanDispatch()
        {
            return !cancelled && !disposed && SurfaceCurrent() && system.isFocused && !system.alreadySelecting;
        }

        bool OwnsSelection()
        {
            return Eligible(owned) && system.currentSelectedGameObject == ownedSelection;
        }

        static Selectable Neighbor(Selectable from, MoveDirection direction)
        {
            var links = from.navigation;
            if (links.mode != Navigation.Mode.Explicit) return null;
            switch (direction)
            {
                case MoveDirection.Left: return links.selectOnLeft;
                case MoveDirection.Right: return links.selectOnRight;
                case MoveDirection.Up: return links.selectOnUp;
                case MoveDirection.Down: return links.selectOnDown;
                default: return null;
            }
        }

        void ClearSelection()
        {
            // Keep the GameObject identity even if its Selectable was removed.
            bool clear = ownedSelection && system && system.currentSelectedGameObject == ownedSelection;
            if (clear && system.alreadySelecting) return;
            owned = null;
            ownedSelection = null;
            if (clear) system.SetSelectedGameObject(null);
        }

        void Select(Selectable target)
        {
            if (!CanDispatch() || system.currentSelectedGameObject || !Eligible(target)) return;
            owned = target;
            ownedSelection = target.gameObject;
            system.SetSelectedGameObject(ownedSelection);
        }

        // Values are absolute. A valid neutral sample arms one action, so
        // held, mixed, or interrupted input cannot act on reacquisition.
        public void Sample(Canvas selected, bool tracked, bool focused, MoveDirection direction, bool submit, bool cancel)
        {
            RequireSample();
            if (!orderedInput) Consume(selected, tracked, focused, direction, submit, cancel);
        }

        /// <summary>Accept positive, consecutive sequence numbers from the reserved feed.</summary>
        public void SampleOrdered(long sequence, Canvas selected, bool tracked, bool focused,
                                  MoveDirection direction, bool submit, bool cancel)
        {
            RequireSample();
            if (!orderedInput || sequence <= lastSequence) return;
            if (sequence - lastSequence > 1) Disarm();
            lastSequence = sequence;
            Consume(selected, tracked, focused, direction, submit, cancel);
        }

        void RequireSample()
        {
            if (disposed) throw new ObjectDisposedException("SyntheticUguiNavigation");
            if (dispatching) throw new InvalidOperationException("Recursive navigation sample.");
        }

        void Disarm()
        {
            armed = false;
            submitPending = false;
        }

        void Consume(Canvas selected, bool tracked, bool focused, MoveDirection direction, bool submit, bool cancel)
        {
            dispatching = true;
            cancelled = false;
            try
            {
                if (!tracked || !focused || selected != canvas || !CanDispatch() ||
                    (ReferenceEquals(owned, null) ? system.currentSelectedGameObject != null : !OwnsSelection()))
                { cancelled = true; return; }

                if (direction == MoveDirection.None && !submit && !cancel)
                {
                    if (submitPending)
                    {
                        submitPending = false;
                        DispatchSubmit();
                    }
                    if (!owned) Select(initial);
                    armed = CanDispatch() && OwnsSelection();
                    return;
                }
                if (submitPending)
                {
                    if (!submit || cancel || direction != MoveDirection.None) submitPending = false;
                    return;
                }
                if (!armed) return;
                armed = false;
                if ((submit && cancel) || ((submit || cancel) && direction != MoveDirection.None)) return;
                if (submit)
                {
                    if (submitOnRelease) submitPending = true;
                    else DispatchSubmit();
                    return;
                }
                if (cancel)
                {
                    ExecuteEvents.Execute(owned.gameObject, new BaseEventData(system), ExecuteEvents.cancelHandler);
                    cancelled = true;
                    return;
                }
                var from = owned;
                var next = Neighbor(from, direction);
                if (next == from || !Eligible(next)) return;
                ClearSelection();
                if (Eligible(from) && Neighbor(from, direction) == next) Select(next);
            }
            catch { cancelled = true; throw; }
            finally
            {
                try
                {
                    if (!CanDispatch() || !OwnsSelection())
                    {
                        Disarm();
                        ClearSelection();
                    }
                }
                finally { dispatching = false; }
            }
        }

        void DispatchSubmit()
        {
            ExecuteEvents.Execute(owned.gameObject, new BaseEventData(system), ExecuteEvents.submitHandler);
        }

        public void Cancel()
        {
            cancelled = true;
            Disarm();
            if (dispatching) return;
            dispatching = true;
            try { ClearSelection(); }
            finally { dispatching = false; }
        }

        public void Dispose() { disposed = true; Cancel(); }
    }
}
