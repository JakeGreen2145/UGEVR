using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Ugevr;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class PointerGame : MonoBehaviour
{
    GraphicRaycaster caster;
    EventSystem events;
    SentinelModule sentinel;
    SyntheticUguiPointer pointer;
    readonly Vector2 a = new Vector2(50, 90), b = new Vector2(550, 90);
    readonly PanelHitMap crop = Map(-200,-60,1000,600,600,420);

    // Fail closed if scene setup throws before the trace writer is opened.
    void Update()
    {
        if (Time.realtimeSinceStartup > 30) Application.Quit(4);
    }

    static PanelHitMap Map(int x, int y, int w, int h, int ew, int eh)
    {
        return new PanelHitMap(new[] { new Position(x,y,1), new Position(x,y+h,1),
            new Position(x+w,y+h,1), new Position(x+w,y,1) }, ew, eh);
    }

    CellTrace Cell(string label, int x, int y)
    {
        var obj = new GameObject(label, typeof(RectTransform));
        var rect = (RectTransform)obj.transform;
        rect.SetParent(caster.transform, false);
        rect.anchorMin = new Vector2(x*.5f,y*.5f);
        rect.anchorMax = rect.anchorMin + new Vector2(.5f,.5f);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        obj.AddComponent<Image>();
        return obj.AddComponent<CellTrace>();
    }

    IEnumerator Start()
    {
        if (!Application.isBatchMode || Application.unityVersion != "2019.4.31f1") { Application.Quit(2); yield break; }
        var host = new GameObject("Game events");
        events = host.AddComponent<EventSystem>();
        sentinel = host.AddComponent<SentinelModule>();
        events.SetSelectedGameObject(host);
        var original = new GameObject("Original UI camera").AddComponent<Camera>();
        original.pixelRect = new Rect(80,60,640,480);
        original.orthographic = true;
        var canvas = new GameObject("Game UI", typeof(RectTransform)).AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = original;
        caster = canvas.gameObject.AddComponent<GraphicRaycaster>();
        var first = Cell("A",0,0);
        Cell("B",1,0);
        Cell("C",0,1);
        Cell("D",1,1);
        var replacement = Cell("R",0,0);
        // Let both graphics acquire canvas depth before the first sample.
        // Swap hit eligibility during up without registering a new graphic.
        first.Replacement = replacement.GetComponent<Image>();
        first.Replacement.raycastTarget = false;
        yield return null;
        yield return null;
        Canvas.ForceUpdateCanvases();
        var output = Path.Combine(Application.dataPath, "../events.txt");
        using (var writer = new StreamWriter(File.Open(output, FileMode.CreateNew, FileAccess.Write)))
        {
            CellTrace.Output = writer;
            int before = sentinel.Frames;
            try
            {
                CheckOwner();
                using (pointer = new SyntheticUguiPointer(events, caster))
                {
                    Grid("crop", crop, new[] {50,550}, new[] {90,390});
                    Grid("full", Map(40,10,320,240,400,300), new[] {120,280}, new[] {70,190});
                    CellTrace.Scenario = "edges";
                    Send(Vector2.zero,false);
                    Send(new Vector2(599,419),false);
                    Send(new Vector2(600,419),true);
                    Send(new Vector2(599,420),false);

                    CellTrace.Scenario = "drag";
                    Send(a,false); Send(a,true); Send(b,true);
                    pointer.Sample(caster,crop,b,true,true,true,new Vector2(1,-2));
                    Send(b,false); pointer.Cancel();

                    var other = new GameObject("Other",typeof(RectTransform),typeof(Canvas),typeof(GraphicRaycaster));
                    other.SetActive(false);
                    foreach (bool dragging in new[] {false,true})
                    foreach (var loss in new[] {"tracking","focus","owner","capture"})
                    {
                        CellTrace.Scenario = loss + (dragging ? "-drag" : "-press");
                        Send(a,false); Send(a,true);
                        if (dragging) Send(b,true);
                        pointer.Sample(loss=="owner" ? other.GetComponent<GraphicRaycaster>() : caster,
                            loss=="capture" ? null : crop,dragging ? b : a,loss!="tracking",loss!="focus",false,Vector2.zero);
                        // A held sample after loss cannot synthesize another down.
                        Send(a,true); Send(a,false); pointer.Cancel();
                    }
                    CellTrace.Scenario = "replace";
                    first.ReplaceOnUp = true;
                    CheckCell(first);
                    Send(a,false); Send(a,true); Send(a,false);
                    CheckCell(replacement);
                    Send(a,false); pointer.Cancel();
                    CellTrace.Scenario = "dispose";
                    Send(b,false); Send(b,true);
                }
                CheckOwner();
            }
            catch (Exception ex) { Debug.LogException(ex); Application.Quit(3); yield break; }
            yield return null;
            CheckOwner();
            writer.WriteLine("preserved " + before + " " + sentinel.Frames);
        }
        Application.Quit(0);
    }

    // Use the original screen-space centre independently of PanelHitMap.
    void CheckCell(CellTrace expected)
    {
        var hits = new List<RaycastResult>();
        caster.Raycast(new PointerEventData(events) { position = new Vector2(240,180) }, hits);
        if (hits.Count != 1 || hits[0].gameObject != expected.gameObject)
        {
            var image = expected.GetComponent<Image>();
            throw new Exception("Expected sole hit " + expected.name + ", got " + hits.Count +
                ", depth=" + image.depth + ", culled=" + image.canvasRenderer.cull +
                ", raycastTarget=" + image.raycastTarget);
        }
    }

    void CheckOwner()
    {
        if (EventSystem.current != events || events.currentInputModule != sentinel ||
            !sentinel.isActiveAndEnabled || sentinel.Frames == 0 ||
            events.currentSelectedGameObject != events.gameObject ||
            events.GetComponents<BaseInputModule>().Length != 1) throw new Exception("Game input state changed");
    }

    void Send(Vector2 position, bool pressed)
    {
        pointer.Sample(caster,crop,position,true,true,pressed,Vector2.zero);
    }

    void Grid(string name, PanelHitMap map, int[] xs, int[] ys)
    {
        CellTrace.Scenario = name;
        foreach (int y in ys) foreach (int x in xs)
        {
            foreach (bool level in new[] {false,true,false})
                pointer.Sample(caster,map,new Vector2(x,y),true,true,level,Vector2.zero);
            pointer.Cancel();
        }
    }
}
