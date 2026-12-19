using System;
using System.IO;
using System.Threading;
using UnityEngine;
using Ugevr;

public sealed partial class AttachmentProbe : MonoBehaviour
{
    public Shader shader;
    Camera view;
    RenderTexture image;
    Texture2D pixels;
    Material material;
    Mesh mesh;
    string directory;

    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    GameObject Leaf(GameObject parent)
    {
        var obj = new GameObject("Marker");
        obj.transform.SetParent(parent.transform, false);
        obj.transform.localPosition = new Vector3(-.5f, 0, 0);
        obj.transform.localRotation = Quaternion.Euler(0, 0, 180);
        obj.AddComponent<MeshFilter>().sharedMesh = mesh;
        obj.AddComponent<MeshRenderer>().sharedMaterial = material;
        return obj;
    }

    void Capture(string name)
    {
        view.Render();
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = image;
            pixels.ReadPixels(new Rect(0, 0, 320, 240), 0, 0, false);
            File.WriteAllBytes(Path.Combine(directory, name + ".rgb"), pixels.GetRawTextureData());
        }
        finally { RenderTexture.active = previous; }
    }

    static void Restored(Transform t, Vector3 saved, Quaternion rotation, bool changed)
    {
        Require(t.localPosition == saved && t.localRotation == rotation && t.hasChanged == changed, "local restore");
    }

    void PrepareCamera()
    {
        view = gameObject.AddComponent<Camera>();
        view.enabled = false;
        view.orthographic = true;
        view.orthographicSize = 3;
        view.aspect = 4f/3;
        view.transform.position = new Vector3(0, 0, -10);
        view.clearFlags = CameraClearFlags.SolidColor;
        view.backgroundColor = Color.black;
        view.allowHDR = view.allowMSAA = false;
        image = new RenderTexture(320, 240, 24, RenderTextureFormat.ARGB32);
        view.targetTexture = image;
        pixels = new Texture2D(320, 240, TextureFormat.RGB24, false);
        material = new Material(shader);
        material.color = Color.green;
        mesh = new Mesh();
        mesh.vertices = new[] { new Vector3(-.5f,-.25f,0), new Vector3(-.5f,.25f,0),
                                new Vector3(.5f,.25f,0), new Vector3(.5f,-.25f,0) };
        mesh.triangles = new[] { 0,1,2,0,2,3 };
        mesh.RecalculateBounds();
    }

    partial void RunStored(ref bool handled);

    void Run()
    {
        directory = Path.GetDirectoryName(Application.consoleLogPath);
        var fields = File.ReadAllLines(Path.Combine(directory, "loaded.txt"));
        Require(fields.Length == 4 && fields[3] == "1", "selector revision");
        var selector = new AuthoringSelector(fields[0], new[] { fields[1], fields[2] });
        Debug.Log("ATTACH " + Application.unityVersion + " " + SystemInfo.graphicsDeviceType + " " + string.Join(" ", fields));
        PrepareCamera();
        var root = new GameObject("Approved");
        root.transform.position = new Vector3(.5f, 0, 0);
        var roots = new[] { root };
        var obj = Leaf(root);
        var t = obj.transform;
        var saved = t.localPosition;
        var rotation = t.localRotation;
        var browser = new AuthoringBrowser(Thread.CurrentThread, true);
        AuthoringHandle handle;
        Require(browser.Resolve(roots, selector, out handle) == AuthoringStatus.Unique, "resolve");
        var offset = new RigidPose(new Position(.5,0,0), new Orientation(0,0,0,1));
        var attachment = new VisualAttachment(handle, VisualSource.RightGrip, offset);
        int draws = 0;
        Capture("before");
        for (int i = 0; i < 2; i++)
        {
            bool turn = i == 1;
            var pose = new RigidPose(turn ? new Position(1.5,1,0) : new Position(-2,-1,0),
                turn ? new Orientation(0,0,1,1) : new Orientation(0,0,0,1));
            var sample = new VisualAttachmentSample(VisualSource.RightGrip, i+1, pose, true);
            t.hasChanged = turn;
            Require(attachment.TryRender(browser, roots, handle, i+1, sample, delegate {
                ++draws;
                Require(t.position == (turn ? new Vector3(1.5f,1.5f,0) : new Vector3(-1.5f,-1,0)), "world pose");
                Capture("during" + i);
            }), "draw refused");
            Restored(t, saved, rotation, turn);
            Capture("after" + i);
            Debug.Log("ATTACH restored " + i + " " + turn);
        }

        var next = new VisualAttachmentSample(VisualSource.RightGrip, 3, offset, true);
        var fault = new ApplicationException("draw fault");
        t.hasChanged = false;
        try
        {
            attachment.TryRender(browser, roots, handle, 3, next, delegate { throw fault; });
            throw new Exception("fault lost");
        }
        catch (ApplicationException e) { Require(ReferenceEquals(e, fault), "different fault"); }
        Restored(t, saved, rotation, false);
        Debug.Log("ATTACH draw fault restored");
        var other = Leaf(root);
        AuthoringHandle candidate;
        Require(browser.Resolve(roots, selector, out candidate) == AuthoringStatus.Ambiguous && candidate == null &&
                browser.Validate(roots, handle) == AuthoringStatus.Ambiguous, "duplicate");
        Action forbidden = delegate { ++draws; throw new Exception("unauthorized draw"); };
        Require(!attachment.TryRender(browser, roots, handle, 3, next, forbidden), "duplicate accepted");
        Debug.Log("ATTACH duplicate Ambiguous");
        obj.name = "Retired";
        obj.SetActive(false);
        other.transform.hasChanged = false;
        Require(browser.Resolve(roots, selector, out candidate) == AuthoringStatus.Unique &&
                browser.Validate(roots, handle) == AuthoringStatus.Stale, "replacement");
        Require(!attachment.TryRender(browser, roots, handle, 3, next, forbidden) &&
                !attachment.TryRender(browser, roots, candidate, 3, next, forbidden), "replacement accepted");
        Restored(other.transform, saved, rotation, false);
        Require(draws == 2, "draw count");
        Capture("replacement");
        Debug.Log("ATTACH replacement Stale draws=2");
    }

    void Start()
    {
        int code = 0;
        try
        {
            bool handled = false;
            RunStored(ref handled);
            if (!handled) Run();
        }
        catch (Exception e) { Debug.LogException(e); code = 1; }
        finally
        {
            if (view) view.targetTexture = null;
            if (image) { image.Release(); Destroy(image); }
            if (pixels) Destroy(pixels);
            if (material) Destroy(material);
            if (mesh) Destroy(mesh);
        }
        Debug.Log("ATTACH end " + code);
        Application.Quit(code);
    }
}
