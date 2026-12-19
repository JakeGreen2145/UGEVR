// Only the adapter's call surface. A test chooses the returned raycast leaf.
// No simulation of Unity hit testing or selection. Those require the player.
using System;
using System.Collections.Generic;
using UnityEngine.EventSystems;

namespace UnityEngine
{
    public class Object { public static implicit operator bool(Object o) => o != null; }
    public sealed class GameObject : Object
    {
        public Transform transform;
        public bool activeInHierarchy=true;
        public Canvas Owner;
        public T GetComponentInParent<T>() where T : class
        {
            for (var t=transform; t; t=t.parent)
                if (t.gameObject.Owner is T value) return value;
            return null;
        }
        public bool Handles, AcceptsDrop;
        public string Name;
        public GameObject(string name, GameObject parent = null)
        {
            Name = name; transform = new Transform { gameObject=this, parent=parent?.transform };
        }
    }
    public sealed class Transform : Object
    {
        public Transform parent;
        public GameObject gameObject;
        public bool IsChildOf(Transform other) => this == other || (parent && parent.IsChildOf(other));
    }
    public record struct Rect(float x,float y,float width,float height);
    public record struct Vector2(float x,float y)
    {
        public static Vector2 zero => default;
        public float sqrMagnitude => x*x+y*y;
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x-b.x,a.y-b.y);
    }
    public static class Time { public static float unscaledTime => 1; }
    public enum RenderMode { ScreenSpaceCamera }
    public sealed class Canvas : Object
    {
        public bool isRootCanvas=true, isActiveAndEnabled=true;
        public RenderMode renderMode=RenderMode.ScreenSpaceCamera;
        public Camera worldCamera=new();
        public Transform transform=new GameObject("root").transform;
        public Canvas() { transform.gameObject.Owner=this; }
    }
    public sealed class Camera : Object
    {
        public bool isActiveAndEnabled=true;
        public Rect pixelRect=new(80,60,640,480);
        public int targetDisplay=0;
        public Object targetTexture=null;
    }
}

namespace UnityEngine.UI
{
    public sealed class GraphicRaycaster : Object
    {
        public Canvas Root=new();
        public GameObject Leaf;
        public Camera eventCamera => Root.worldCamera;
        public bool isActiveAndEnabled=true;
        public T GetComponent<T>() where T : class => Root as T;
        public void Raycast(PointerEventData e, List<RaycastResult> results)
        {
            if (Leaf) results.Add(new RaycastResult { gameObject=Leaf,module=this });
        }
    }
    public struct Navigation
    {
        public enum Mode { None, Automatic, Explicit }
        public Mode mode;
        public Selectable selectOnLeft, selectOnRight, selectOnUp, selectOnDown;
    }
    public sealed class Selectable : Object
    {
        public Selectable(GameObject target) { gameObject=target; }
        public GameObject gameObject;
        public Navigation navigation;
        public bool isActiveAndEnabled=true, interactable=true;
        public bool IsInteractable() => interactable;
        public T GetComponentInParent<T>() where T : class => gameObject.GetComponentInParent<T>();
    }
    public sealed class InputField : Object
    {
        public enum ContentType { Standard, Password }
        public enum InputType { Standard, Password }
        public enum LineType { SingleLine, MultiLineNewline }
        public enum CharacterValidation { None, Integer }
        public readonly GameObject gameObject;
        public InputField(GameObject target) { gameObject=target; }
        public bool isActiveAndEnabled=true, interactable=true, isFocused, readOnly;
        public ContentType contentType;
        public InputType inputType;
        public LineType lineType;
        public CharacterValidation characterValidation;
        public Func<string,int,char,char> onValidateInput;
        public Action<string> changed;
        public int characterLimit;
        string value="";
        public string text
        {
            get => value;
            set
            {
                if (this.value==value) return;
                this.value=value;
                changed?.Invoke(value);
            }
        }
        public bool IsInteractable() => interactable;
        public T GetComponentInParent<T>() where T : class => gameObject.GetComponentInParent<T>();
    }
}

namespace UnityEngine.EventSystems
{
    public sealed class EventSystem : Object
    {
        public static EventSystem current;
        public bool isFocused=true, isActiveAndEnabled=true;
        public int pixelDragThreshold=5;
        public bool alreadySelecting;
        public GameObject currentSelectedGameObject;
        public void SetSelectedGameObject(GameObject next)
        {
            if (alreadySelecting || next==currentSelectedGameObject) return;
            alreadySelecting=true;
            try
            {
                var data=new BaseEventData(this);
                if (currentSelectedGameObject) ExecuteEvents.Execute(currentSelectedGameObject,data,"deselect");
                currentSelectedGameObject=next;
                if (next) ExecuteEvents.Execute(next,data,"select");
            }
            finally { alreadySelecting=false; }
        }
    }
    public enum MoveDirection { None, Left, Right, Up, Down }
    public sealed class BaseEventData { public BaseEventData(EventSystem system) {} }
    public struct RaycastResult { public GameObject gameObject; public UI.GraphicRaycaster module; }
    public sealed class PointerEventData
    {
        public enum InputButton { Left }
        public PointerEventData(EventSystem system) {}
        public int pointerId, clickCount;
        public float clickTime;
        public InputButton button;
        public bool eligibleForClick, dragging, useDragThreshold;
        public Vector2 position, delta, scrollDelta, pressPosition;
        public RaycastResult pointerCurrentRaycast, pointerPressRaycast;
        public GameObject pointerPress, pointerDrag, pointerEnter, rawPointerPress;
        public List<GameObject> hovered=new();
    }
    public interface IEventSystemHandler {}
    public interface IDragHandler : IEventSystemHandler {}
    public interface IScrollHandler : IEventSystemHandler {}
    public interface IPointerClickHandler : IEventSystemHandler {}
    public interface IPointerDownHandler : IEventSystemHandler {}
    public interface IDropHandler : IEventSystemHandler {}
    public static class ExecuteEvents
    {
        public const string pointerEnterHandler="enter", pointerExitHandler="exit", pointerDownHandler="down",
            initializePotentialDrag="init", beginDragHandler="begin", dragHandler="drag", pointerUpHandler="up",
            pointerClickHandler="click", endDragHandler="end", scrollHandler="scroll", dropHandler="drop",
            submitHandler="submit", cancelHandler="cancel";
        public static Action<GameObject,PointerEventData,string> Record;
        public static Action<GameObject,string> RecordNavigation;
        public static void Execute(GameObject o,BaseEventData data,string kind)
        {
            if (o.Handles) RecordNavigation(o,kind);
        }
        public static bool CanHandleEvent<T>(GameObject o) => typeof(T)==typeof(IDropHandler) ? o.AcceptsDrop : o.Handles;
        public static void Execute(GameObject o,PointerEventData data,string kind)
        {
            if (kind==dropHandler ? o.AcceptsDrop : o.Handles) Record(o,data,kind);
        }
    }
}
