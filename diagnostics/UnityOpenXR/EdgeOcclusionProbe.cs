using System;
using System.Text;
using UnityEngine;
using Sample = EdgeOcclusionOracle.Sample;

// The game's Update owns input and movement. The stereo observer only reads them.
internal sealed class EdgeOcclusionProbe : MonoBehaviour
{
    readonly RenderTexture[] targets = new RenderTexture[2];
    Transform foreground;
    Texture2D row;
    Sample tick, previousPair, entry;
    Camera rendering;
    RenderTexture renderingTarget;
    int polls, updates, callbacks, pairs;
    bool invalid;

    internal void Initialize(Shader shader)
    {
        if (QualitySettings.activeColorSpace != ColorSpace.Gamma || shader.name != "Unlit/Color")
            throw new InvalidOperationException("Edge occlusion requires the default Gamma probe");
        var edgeShader = Resources.Load<Shader>("EdgeOcclusion");
        if (!edgeShader || !edgeShader.isSupported)
            throw new InvalidOperationException("Missing raw-code edge occlusion shader");

        // Render the foreground first. With depth disabled the rear quad overwrites it.
        foreground = Quad(edgeShader, new Vector4(0, 12, 0, 255),
            new Vector3(.193f, 0, .2f), new Vector3(.016f, .05f, 1), 1999);
        Quad(edgeShader, new Vector4(12, 0, 0, 255),
            new Vector3(.384f, 0, .4f), new Vector3(.096f, .10f, 1), 2000);
        row = new Texture2D(EdgeOcclusionOracle.Size, EdgeOcclusionOracle.ReadHeight, TextureFormat.RGBA32, false, true);
        Camera.onPreRender += BeforeEye;
        Camera.onPostRender += AfterEye;
    }

    Transform Quad(Shader shader, Vector4 code, Vector3 position, Vector3 scale, int queue)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.transform.SetParent(transform, false);
        quad.transform.position = position;
        quad.transform.localScale = scale;
        var material = new Material(shader) { renderQueue = queue };
        material.SetVector("_Code", code);
        quad.GetComponent<Renderer>().sharedMaterial = material;
        return quad.transform;
    }

    int PollInput()
    {
        return polls++ % 4;
    }

    void Update()
    {
        if (updates != 0 && Time.frameCount != tick.Frame + 1) invalid = true;
        int input = PollInput();
        foreground.position = new Vector3(ForegroundX(input), 0, .2f);
        tick = new Sample(Time.frameCount, ++updates, polls, input);
    }

    static float ForegroundX(int input) { return .193f + .0025f * input; }

    static bool IsEye(Camera camera) { return camera.name == "UGEVR OpenXR eye"; }

    bool AtGameTick()
    {
        return tick.Valid && tick.Frame == Time.frameCount &&
            foreground.position == new Vector3(ForegroundX(tick.Input), 0, .2f);
    }

    void BeforeEye(Camera camera)
    {
        if (!IsEye(camera)) return;
        invalid |= rendering != null || camera.enabled || !camera.targetTexture ||
            callbacks >= 2 || !AtGameTick();
        if (callbacks == 0) entry = tick;
        invalid |= !EdgeOcclusionOracle.SameTick(entry, tick);
        rendering = camera;
        renderingTarget = camera.targetTexture;
    }

    void AfterEye(Camera camera)
    {
        if (!IsEye(camera)) return;
        invalid |= rendering != camera || renderingTarget != camera.targetTexture ||
            !AtGameTick() || !EdgeOcclusionOracle.SameTick(entry, tick);
        if (callbacks < 2) targets[callbacks] = camera.targetTexture;
        ++callbacks;
        rendering = null;
        renderingTarget = null;
    }

    internal void VerifyPair(ulong scheduled, ulong nativeFrame, ulong displayTime)
    {
        if (invalid || rendering != null || callbacks != 2 || scheduled != (ulong)pairs + 1 ||
            !targets[0] || !targets[1] || targets[0] == targets[1] ||
            (pairs != 0 && !EdgeOcclusionOracle.Advances(previousPair, entry)))
            throw new InvalidOperationException("Invalid eye callback or once-only gameplay evidence");

        var previous = RenderTexture.active;
        try
        {
            for (int eye = 0; eye < targets.Length; ++eye)
            {
                var target = targets[eye];
                if (target.width != EdgeOcclusionOracle.Size || target.height != EdgeOcclusionOracle.Size)
                    throw new InvalidOperationException("Unexpected occlusion target size");
                RenderTexture.active = target;
                row.ReadPixels(new Rect(0, EdgeOcclusionOracle.FirstRow, EdgeOcclusionOracle.Size,
                    EdgeOcclusionOracle.ReadHeight), 0, 0, false);
                var colors = row.GetPixels32();
                for (int y = 0; y < EdgeOcclusionOracle.ReadHeight; y += EdgeOcclusionOracle.RowStride)
                    CheckReadbackRow(eye, y, colors);
                targets[eye] = null;
            }
        }
        finally { RenderTexture.active = previous; }
        Debug.Log("OPENXR_EDGE_PAIR " + ++pairs + " " + nativeFrame + " " + displayTime + " " + entry.Frame +
            " " + entry.Updates + " " + entry.Polls + " " + entry.Input + " " + callbacks);
        previousPair = entry;
        callbacks = 0;
    }

    void CheckReadbackRow(int eye, int y, Color32[] colors)
    {
        var scan = new byte[EdgeOcclusionOracle.Size];
        int start = y * scan.Length;
        for (int x = 0; x < scan.Length; ++x)
        {
            var c = colors[start + x];
            scan[x] = EdgeOcclusionOracle.Classify(c.r, c.g, c.b);
        }
        try { EdgeOcclusionOracle.CheckRow(eye, entry.Input, scan); }
        catch (InvalidOperationException ex)
        {
            var runs = new StringBuilder();
            int count = 0;
            for (int x = 0; x < scan.Length; ++x)
            {
                var c = colors[start + x];
                if (x > 0 && c.Equals(colors[start + x - 1])) continue;
                if (++count > 24) { runs.Append(" ..."); break; }
                runs.AppendFormat(" {0}:{1}/{2}/{3}", x, c.r, c.g, c.b);
            }
            throw new InvalidOperationException(ex.Message + ", row " + (y + EdgeOcclusionOracle.FirstRow) +
                "; RGB run starts" + runs, ex);
        }
    }

    void OnDestroy()
    {
        Camera.onPreRender -= BeforeEye;
        Camera.onPostRender -= AfterEye;
        if (row) Destroy(row);
    }
}
