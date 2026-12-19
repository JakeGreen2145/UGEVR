using System;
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

        // Render the foreground first. With depth disabled the rear quad overwrites it.
        foreground = Quad(shader, new Color32(0, 12, 0, 255),
            new Vector3(.193f, .074f, .2f), new Vector3(.016f, .05f, 1), 1999);
        Quad(shader, new Color32(12, 0, 0, 255),
            new Vector3(.384f, .148f, .4f), new Vector3(.096f, .10f, 1), 2000);
        row = new Texture2D(EdgeOcclusionOracle.Size, 1, TextureFormat.RGB24, false);
        Camera.onPreRender += BeforeEye;
        Camera.onPostRender += AfterEye;
    }

    Transform Quad(Shader shader, Color color, Vector3 position, Vector3 scale, int queue)
    {
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.transform.SetParent(transform, false);
        quad.transform.position = position;
        quad.transform.localScale = scale;
        quad.GetComponent<Renderer>().material = new Material(shader) { color = color, renderQueue = queue };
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
        foreground.position = new Vector3(ForegroundX(input), .074f, .2f);
        tick = new Sample(Time.frameCount, ++updates, polls, input);
    }

    static float ForegroundX(int input) { return .193f + .0025f * input; }

    static bool IsEye(Camera camera) { return camera.name == "UGEVR OpenXR eye"; }

    bool AtGameTick()
    {
        return tick.Valid && tick.Frame == Time.frameCount &&
            foreground.position == new Vector3(ForegroundX(tick.Input), .074f, .2f);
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
                row.ReadPixels(new Rect(0, EdgeOcclusionOracle.Row, EdgeOcclusionOracle.Size, 1), 0, 0, false);
                var colors = row.GetPixels32();
                var scan = new byte[colors.Length];
                for (int x = 0; x < scan.Length; ++x)
                {
                    var c = colors[x];
                    scan[x] = c.b > 2 || c.r > 16 || c.g > 16 || (c.r > 2 && c.g > 2) ? (byte)3 :
                        c.r > 2 ? (byte)1 : c.g > 2 ? (byte)2 : (byte)0;
                }
                EdgeOcclusionOracle.CheckRow(eye, entry.Input, scan);
                targets[eye] = null;
            }
        }
        finally { RenderTexture.active = previous; }
        Debug.Log("OPENXR_EDGE_PAIR " + ++pairs + " " + nativeFrame + " " + displayTime + " " + entry.Frame +
            " " + entry.Updates + " " + entry.Polls + " " + entry.Input + " " + callbacks);
        previousPair = entry;
        callbacks = 0;
    }

    void OnDestroy()
    {
        Camera.onPreRender -= BeforeEye;
        Camera.onPostRender -= AfterEye;
        if (row) Destroy(row);
    }
}
