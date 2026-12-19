using System;
using System.Collections;
using System.IO;
using Ugevr;
using UnityEngine;

public sealed class SpectatorProbe : MonoBehaviour
{
    readonly SpectatorOutput presenter = new SpectatorOutput();
    readonly RenderTexture[] eyes = new RenderTexture[4];
    Texture2D capture;
    Camera desktop;
    string directory;

    static RenderTexture Marker(int width, bool right)
    {
        var tex = new Texture2D(width, 12, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Point;
        for (int y = 0; y < 12; ++y)
            for (int x = 0; x < width; ++x)
                tex.SetPixel(x, y, new Color32((byte)(right ? 220 : 40), (byte)(9*x+12), (byte)(18*y+16), 255));
        tex.Apply();
        var target = new RenderTexture(width, 12, 0, RenderTextureFormat.ARGB32);
        target.filterMode = FilterMode.Point;
        var prior = RenderTexture.active;
        try { Graphics.Blit(tex, target); }
        finally { RenderTexture.active = prior; Destroy(tex); }
        return target;
    }

    void Capture(int step, string phase)
    {
        RenderTexture.active = null;
        capture.ReadPixels(new Rect(0, 0, 640, 480), 0, 0, false);
        File.WriteAllBytes(Path.Combine(directory, step + "-" + phase + ".rgb"), capture.GetRawTextureData());
    }

    void Present(int step, SpectatorEye eye, SpectatorSource source, int pair)
    {
        if (Screen.width != 640 || Screen.height != 480 || QualitySettings.activeColorSpace != ColorSpace.Gamma)
            throw new Exception("Unexpected screen or color space");
        Capture(step, "before");
        // An unrelated target makes accidental redirection or lost restoration observable.
        var sentinel = eyes[2-pair];
        RenderTexture.active = sentinel;
        bool write = GL.sRGBWrite;
        var result = presenter.Present(1, 1, (ulong)step, eyes[pair], eyes[pair+1], eye, source);
        bool restored = RenderTexture.active == sentinel && write == GL.sRGBWrite;
        Capture(step, "after");
        Debug.Log("SPECTATOR " + step + " " + Time.frameCount + " " + eye + " " + source + " " +
            eyes[pair].width + " " + result.Status + " " + restored);
        if (!restored || result.Failure != null || result.TargetRestoreFailure != null ||
            result.ColorRestoreFailure != null ||
            result.Status != (eye == SpectatorEye.Off ? SpectatorStatus.Disabled : SpectatorStatus.BlitIssued))
            throw new Exception("Presentation or restoration failed",
                result.Failure ?? result.TargetRestoreFailure ?? result.ColorRestoreFailure);
    }

    IEnumerator Start()
    {
        Application.runInBackground = true;
        directory = Path.GetDirectoryName(Application.consoleLogPath);
        desktop = gameObject.AddComponent<Camera>();
        gameObject.tag = "MainCamera";
        desktop.clearFlags = CameraClearFlags.SolidColor;
        desktop.cullingMask = 0;
        desktop.allowHDR = false;
        desktop.allowMSAA = false;
        capture = new Texture2D(640, 480, TextureFormat.RGB24, false);
        for (int i = 0; i < 4; i++) eyes[i] = Marker(i < 2 ? 12 : 24, i % 2 == 1);
        Debug.Log("SPECTATOR_BEGIN " + Application.unityVersion + " " + SystemInfo.graphicsDeviceType);
        yield return null;
        var order = new[] { SpectatorEye.Off, SpectatorEye.Left, SpectatorEye.Right,
            SpectatorEye.Left, SpectatorEye.Right, SpectatorEye.Off };
        int exit = 0;
        for (int i = 0; i < order.Length; i++)
        {
            desktop.backgroundColor = new Color32(6, (byte)(31+i*20), 244, 255);
            yield return new WaitForEndOfFrame();
            try { Present(i+1, order[i], i == 2 || i == 3 ? SpectatorSource.UpsideDown :
                          SpectatorSource.Upright, i >= 3 ? 2 : 0); }
            catch (Exception e) { Debug.LogException(e); exit = 1; break; }
            yield return null;
        }
        RenderTexture.active = null;
        foreach (var eye in eyes) { eye.Release(); Destroy(eye); }
        Destroy(capture);
        Debug.Log("SPECTATOR_END " + exit);
        Application.Quit(exit);
    }
}
