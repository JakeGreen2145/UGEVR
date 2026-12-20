using System;
using System.IO;
using Ugevr;
using UnityEngine;

internal static class CooperativeImguiScenario
{
    const int Width = 64, Height = 48;

    sealed class DrawFault : Exception {}

    public static Action Run(Shader shader, string output, Func<int> repaintCount)
    {
        if (!shader || !shader.isSupported || repaintCount() <= 0)
            throw new InvalidOperationException("Expected supported coverage shader and desktop OnGUI repaint.");
        var ordinary = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var isolated = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var pixels = new Texture2D(Width, Height, TextureFormat.RGBA32, false, true);
        var material = new Material(shader);
        material.SetTexture("_MainTex", Texture2D.whiteTexture);
        var previous = RenderTexture.active;
        bool srgb = GL.sRGBWrite, invert = GL.invertCulling;
        int repaints = repaintCount(), draws = 0;
        bool injectFault = false;
        try
        {
            if (!ordinary.Create() || !isolated.Create())
                throw new InvalidOperationException("Could not allocate fixture targets.");
            RenderTexture.active = ordinary;
            GL.sRGBWrite = false;
            GL.invertCulling = true;
            GL.PushMatrix();
            try
            {
                GL.LoadPixelMatrix(0, Width, 0, Height);
                OrdinaryMarker(material);
                Save(output, "ordinary-before", pixels);

                var capture = new CooperativeImguiCapture(isolated, target =>
                {
                    if (RenderTexture.active != target || GL.sRGBWrite || GL.invertCulling)
                        throw new InvalidOperationException("Unexpected private render state.");
                    draws++;
                    // Deliberately diverge from the caller's projection.
                    GL.LoadPixelMatrix(0, Width * 2, 0, Height * 2);
                    if (injectFault)
                    {
                        Quad(material, Color.red, 0, 0, 16, 16);
                        throw new DrawFault();
                    }
                    Quad(material, Color.green, 32, 24, 96, 72);
                });

                if (capture.Render(false, ordinary) || draws != 0)
                    throw new InvalidOperationException("Ordinary pass invoked the owned draw.");
                CheckRestored(ordinary);
                Save(output, "ordinary-refused", pixels);
                if (!capture.Render(true, ordinary) || draws != 1)
                    throw new InvalidOperationException("Private draw did not complete.");
                CheckRestored(ordinary);
                SavePrivate(output, "private", pixels, ordinary, isolated);

                injectFault = true;
                try
                {
                    capture.Render(true, ordinary);
                    throw new InvalidOperationException("A faulty private draw was accepted.");
                }
                catch (DrawFault) { }
                CheckRestored(ordinary);
                if (draws != 2) throw new InvalidOperationException("Fault control did not draw exactly once.");
                // Never publish or read the partial private result.
                Save(output, "ordinary-after-fault", pixels);
                OrdinaryMarker(material);
                Save(output, "ordinary-matrix-canary", pixels);

                injectFault = false;
                if (!capture.Render(true, ordinary) || draws != 3 || repaintCount() != repaints)
                    throw new InvalidOperationException("Recovery or repaint exclusion failed.");
                CheckRestored(ordinary);
                SavePrivate(output, "private-recovered", pixels, ordinary, isolated);
                File.WriteAllText(Path.Combine(output, "imgui-trace.txt"),
                    "desktop-repaint-positive\nordinary-skipped 0\nprivate 1\nfault-discarded 2\nrecovered 3\n" +
                    "repaint-count-unchanged\nactive-target-srgb-culling-restored\n");
            }
            finally { GL.PopMatrix(); }
        }
        finally
        {
            RenderTexture.active = previous;
            GL.sRGBWrite = srgb;
            GL.invertCulling = invert;
            ordinary.Release();
            isolated.Release();
            UnityEngine.Object.Destroy(ordinary);
            UnityEngine.Object.Destroy(isolated);
            UnityEngine.Object.Destroy(pixels);
            UnityEngine.Object.Destroy(material);
        }
        return () =>
        {
            if (ordinary || isolated || pixels || material)
                throw new InvalidOperationException("Cooperative IMGUI resources survived teardown.");
        };
    }

    static void CheckRestored(RenderTexture ordinary)
    {
        if (RenderTexture.active != ordinary || GL.sRGBWrite || !GL.invertCulling)
            throw new InvalidOperationException("The owned draw did not restore caller graphics state.");
    }

    static void OrdinaryMarker(Material material)
    {
        GL.Clear(false, true, Color.clear);
        Quad(material, Color.blue, 4, 4, 12, 12);
    }

    static void Quad(Material material, Color color, int x0, int y0, int x1, int y1)
    {
        if (!material.SetPass(0)) throw new InvalidOperationException("Coverage pass unavailable.");
        GL.Begin(GL.QUADS);
        try
        {
            GL.Color(color);
            GL.TexCoord2(0, 0);
            GL.Vertex3(x0, y0, 0);
            GL.Vertex3(x1, y0, 0);
            GL.Vertex3(x1, y1, 0);
            GL.Vertex3(x0, y1, 0);
        }
        finally { GL.End(); }
    }

    static void SavePrivate(string output, string name, Texture2D pixels, RenderTexture ordinary, RenderTexture isolated)
    {
        RenderTexture.active = isolated;
        try { Save(output, name, pixels); }
        finally { RenderTexture.active = ordinary; }
        CheckRestored(ordinary);
    }

    static void Save(string output, string name, Texture2D pixels)
    {
        pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
        File.WriteAllBytes(Path.Combine(output, name + ".rgba"), pixels.GetRawTextureData());
    }
}
