using System;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;

// The game side has no reference to the adapter or its projection.
public sealed class CellTrace : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
    IPointerDownHandler, IPointerUpHandler, IPointerClickHandler, IInitializePotentialDragHandler,
    IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
{
    public static TextWriter Output;
    public static string Scenario;
    public bool ReplaceOnUp;
    public GameObject Replacement;

    void Record(string kind, PointerEventData e)
    {
        var root = GetComponentInParent<Canvas>();
        var camera = root.worldCamera;
        Vector2 local;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)root.transform,
            e.position, camera, out local)) throw new Exception("No event plane");
        Output.WriteLine(String.Format(CultureInfo.InvariantCulture,
            "{0} {1} {2} {3} {4:R} {5:R} {6:R} {7:R} {8} {9} {10:R} {11:R} {12:R} {13:R} {14:R} {15:R}",
            Scenario, name, kind, e.pointerId, e.position.x, e.position.y, local.x, local.y,
            e.enterEventCamera == camera ? 1 : 0, e.pressEventCamera == camera ? 1 : 0,
            e.pressPosition.x, e.pressPosition.y, e.delta.x, e.delta.y, e.scrollDelta.x, e.scrollDelta.y));
    }

    public void OnPointerEnter(PointerEventData e) { Record("enter", e); }
    public void OnPointerExit(PointerEventData e) { Record("exit", e); }
    public void OnPointerDown(PointerEventData e) { Record("down", e); }
    public void OnPointerUp(PointerEventData e)
    {
        Record("up", e);
        if (ReplaceOnUp)
        {
            GetComponent<UnityEngine.UI.Image>().raycastTarget = false;
            Replacement.SetActive(true);
            Canvas.ForceUpdateCanvases();
        }
    }
    public void OnPointerClick(PointerEventData e) { Record("click", e); }
    public void OnInitializePotentialDrag(PointerEventData e) { Record("init", e); }
    public void OnBeginDrag(PointerEventData e) { Record("begin", e); }
    public void OnDrag(PointerEventData e) { Record("drag", e); }
    public void OnEndDrag(PointerEventData e) { Record("end", e); }
    public void OnScroll(PointerEventData e) { Record("scroll", e); }
}
