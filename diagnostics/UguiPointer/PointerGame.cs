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
    public const string VisibleProduct = "UGEVR Visible uGUI Fixture";
    public const int VisibleWidth = 800, VisibleHeight = 600;
    GraphicRaycaster caster;
    EventSystem events;
    SentinelModule sentinel;
    SyntheticUguiPointer pointer;
    bool visible;

    // The fixture owns this input boundary. Only its unreserved peer action
    // may reach the independent gameplay observer.
    void RoutePeer(bool reserved, bool edge)
    {
        if (!reserved && edge) sentinel.ReceivePeerEdge();
    }

    static bool HasVisibleExtent()
    {
        return Screen.fullScreenMode == FullScreenMode.Windowed &&
            Screen.width == VisibleWidth && Screen.height == VisibleHeight;
    }

    void CaptureVisible(Camera camera, string directory)
    {
        if (!HasVisibleExtent()) throw new Exception("Visible pointer extent changed before capture.");
        if (camera.targetTexture || RenderTexture.active) throw new Exception("Unexpected capture target");
        Canvas.ForceUpdateCanvases();
        var pixels = new Texture2D(VisibleWidth, VisibleHeight, TextureFormat.RGB24, false);
        try
        {
            camera.Render();
            if (camera.targetTexture || RenderTexture.active) throw new Exception("Capture target changed");
            if (!HasVisibleExtent()) throw new Exception("Visible pointer extent changed while rendering.");
            pixels.ReadPixels(new Rect(0, 0, VisibleWidth, VisibleHeight), 0, 0, false);
            using (var stream = File.Open(Path.Combine(directory, "visible.rgb"), FileMode.CreateNew, FileAccess.Write))
            {
                var bytes = pixels.GetRawTextureData();
                stream.Write(bytes, 0, bytes.Length);
            }
        }
        finally { Destroy(pixels); }
    }

    void CheckText(Canvas canvas, Camera camera, string directory)
    {
        var field = new GameObject("Owned plain text", typeof(RectTransform)).AddComponent<InputField>();
        field.transform.SetParent(canvas.transform, false);
        var label = new GameObject("Text", typeof(RectTransform)).AddComponent<Text>();
        label.transform.SetParent(field.transform, false);
        label.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        label.raycastTarget = false;
        field.textComponent = label;
        field.text = "A";
        int notifications = 0;
        field.onValueChanged.AddListener(value => ++notifications);
        var owner = new object();
        events.SetSelectedGameObject(null);
        try
        {
            using (var text = new SyntheticUguiText(events, canvas, field))
            {
                text.Sample(field, owner, true, true, null, false);
                RoutePeer(true, true);
                text.Sample(field, owner, true, true, "\U0001F642", false);
                if (field.text != "A\U0001F642" || notifications != 1) throw new Exception("Text append");
                text.Sample(field, owner, true, false, null, true);
                text.Sample(field, owner, true, true, null, true);
                if (field.text != "A\U0001F642" || notifications != 1) throw new Exception("Text loss");
                text.Sample(field, owner, true, true, null, false);
                RoutePeer(true, true);
                text.Sample(field, owner, true, true, null, true);
                if (field.text != "A" || notifications != 2 || field.isFocused ||
                    events.currentSelectedGameObject || canvas.worldCamera != camera)
                    throw new Exception("Text restoration");
            }
            if (sentinel.PeerEdges != 0) throw new Exception("Reserved peer leak");
            RoutePeer(false, true);
            if (sentinel.PeerEdges != 1) throw new Exception("Missing peer positive control");
            using (var writer = new StreamWriter(File.Open(Path.Combine(directory, "visible-state.txt"),
                FileMode.CreateNew, FileAccess.Write)))
                writer.WriteLine("text append loss rearm delete 2 peer 0 1 selection-empty");
        }
        finally
        {
            events.SetSelectedGameObject(events.gameObject);
            Destroy(field.gameObject);
        }
    }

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
        visible = Array.IndexOf(Environment.GetCommandLineArgs(), "-ugevr-visible-pointer") >= 0;
        bool batch = Application.isBatchMode;
        string version = Application.unityVersion;
        if (visible)
            Debug.Log("Visible pointer startup: batch=" + batch + " Unity=" + version +
                " product=" + Application.productName + " graphics=" + SystemInfo.graphicsDeviceType +
                " mode=" + Screen.fullScreenMode + " screen=" + Screen.width + "x" + Screen.height);
        if (version != "2019.4.31f1" || batch == visible)
        {
            if (visible) Debug.LogError("Visible pointer refused: expected a non-batch Unity 2019.4.31f1 player.");
            Application.Quit(2);
            yield break;
        }
        if (visible)
        {
            if (Application.productName != VisibleProduct ||
                SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 ||
                Screen.fullScreenMode != FullScreenMode.Windowed)
            {
                Debug.LogError("Visible pointer refused: expected the private windowed D3D11 fixture.");
                Application.Quit(2);
                yield break;
            }
            if (!HasVisibleExtent())
            {
                // Unity applies a resolution request at the end of a frame.
                // Request a client size once, without changing the display mode.
                Screen.SetResolution(VisibleWidth, VisibleHeight, FullScreenMode.Windowed);
                for (int frame = 0; frame < 8 && !HasVisibleExtent(); frame++) yield return null;
            }
            Debug.Log("Visible pointer settled: mode=" + Screen.fullScreenMode +
                " screen=" + Screen.width + "x" + Screen.height);
            if (!HasVisibleExtent())
            {
                Debug.LogError("Visible pointer refused: expected an actual windowed 800x600 screen.");
                Application.Quit(2);
                yield break;
            }
        }
        var host = new GameObject("Game events");
        events = host.AddComponent<EventSystem>();
        sentinel = host.AddComponent<SentinelModule>();
        events.SetSelectedGameObject(host);
        var original = new GameObject("Original UI camera").AddComponent<Camera>();
        original.pixelRect = new Rect(80,60,640,480);
        original.orthographic = true;
        if (visible)
        {
            original.clearFlags = CameraClearFlags.SolidColor;
            original.backgroundColor = Color.black;
        }
        var canvas = new GameObject("Game UI", typeof(RectTransform)).AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        canvas.worldCamera = original;
        caster = canvas.gameObject.AddComponent<GraphicRaycaster>();
        var first = Cell("A",0,0);
        Cell("B",1,0);
        Cell("C",0,1);
        Cell("D",1,1);
        var replacement = Cell("R",0,0);
        if (visible)
        {
            first.GetComponent<Image>().color = Color.red;
            replacement.GetComponent<Image>().color = Color.clear;
            canvas.transform.Find("B").GetComponent<Image>().color = Color.green;
        }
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
                    if (visible) CaptureVisible(original, Path.GetDirectoryName(output));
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
                if (visible)
                {
                    if (!HasVisibleExtent()) throw new Exception("Visible pointer extent changed during dispatch.");
                    CheckText(canvas, original, Path.GetDirectoryName(output));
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
        if (visible) RoutePeer(true, pressed);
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
