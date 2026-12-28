// SPDX-License-Identifier: MIT
// Compile-time Unity API declarations used by UnityVRInjector.
using System.Collections.Generic;
using UnityEngine;

namespace UnityEngine.EventSystems
{
    public interface IEventSystemHandler { }

    public interface IPointerClickHandler : IEventSystemHandler
    {
        void OnPointerClick(PointerEventData eventData);
    }

    public abstract class UIBehaviour : MonoBehaviour { }

    public abstract class AbstractEventData
    {
        public virtual void Reset() => throw null;
    }

    public class BaseEventData : AbstractEventData
    {
        public BaseEventData(EventSystem eventSystem) => throw null;
    }

    public struct RaycastResult
    {
        public GameObject gameObject { get => throw null; set => throw null; }
        public BaseRaycaster module;
        public float distance;
    }

    public class PointerEventData : BaseEventData
    {
        public enum InputButton
        {
            Left = 0,
            Right = 1,
            Middle = 2,
        }

        public PointerEventData(EventSystem eventSystem) : base(eventSystem) => throw null;

        public InputButton button { get => throw null; set => throw null; }
        public int clickCount { get => throw null; set => throw null; }
        public RaycastResult pointerCurrentRaycast { get => throw null; set => throw null; }
        public int pointerId { get => throw null; set => throw null; }
        public RaycastResult pointerPressRaycast { get => throw null; set => throw null; }
        public Vector2 position { get => throw null; set => throw null; }
        public Vector2 pressPosition { get => throw null; set => throw null; }
    }

    public abstract class BaseRaycaster : UIBehaviour
    {
        public abstract Camera eventCamera { get; }
        public abstract void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList);
    }

    public class EventSystem : UIBehaviour
    {
        public static EventSystem current { get => throw null; set => throw null; }
        public bool isFocused { get => throw null; }
    }

    public static class ExecuteEvents
    {
        public delegate void EventFunction<T1>(T1 handler, BaseEventData eventData);

        public static EventFunction<IPointerClickHandler> pointerClickHandler { get => throw null; }

        public static GameObject ExecuteHierarchy<T>(GameObject root, BaseEventData eventData, EventFunction<T> callbackFunction)
            where T : IEventSystemHandler => throw null;
    }
}

namespace UnityEngine.UI
{
    public class GraphicRaycaster : UnityEngine.EventSystems.BaseRaycaster
    {
        public override Camera eventCamera { get => throw null; }
        public override void Raycast(UnityEngine.EventSystems.PointerEventData eventData, List<UnityEngine.EventSystems.RaycastResult> resultAppendList) => throw null;
    }
}
