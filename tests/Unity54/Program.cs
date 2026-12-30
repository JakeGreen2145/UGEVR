using System;
using UnityEngine;
using Ugevr;

static class Program
{
    static void Require(bool condition, string failure)
    {
        if (!condition) throw new Exception(failure);
    }

    static void Unsupported(Action operation)
    {
        try { operation(); }
        catch (NotSupportedException) { return; }
        throw new Exception("An unavailable temporal API must reject the pass.");
    }

    static void Main()
    {
        Unsupported(() => Unity55.RequireTemporalProjection(typeof(Camera), false));
        Unsupported(() => Unity55.RequireTemporalProjection(typeof(ReadOnlyCamera), false));
        Unity55.RequireTemporalProjection(typeof(PatchedCamera), false);
        Unsupported(() => Unity55.RequireTemporalProjection(typeof(PatchedCamera), true));
        var camera = new Camera();
        Unsupported(() => _ = camera.nonJitteredProjectionMatrix);
        Unsupported(() => camera.nonJitteredProjectionMatrix = default);
        Unsupported(() => _ = camera.useJitteredProjectionMatrixForTransparentRendering);
        Unsupported(() => camera.useJitteredProjectionMatrixForTransparentRendering = true);
        var patched = new PatchedCamera();
        patched.nonJitteredProjectionMatrix = new Matrix4x4(4);
        Require(patched.nonJitteredProjectionMatrix.Value == 4, "A real camera baseline takes precedence");

        var canvas = new Canvas { isRootCanvas = true };
        Require(ReferenceEquals(canvas.rootCanvas, canvas), "The fallback returns a verified root canvas");
        Require(new Canvas().rootCanvas == null, "The fallback declines an unverified root canvas");
        var nested = new PatchedCanvas { rootCanvas = canvas };
        Require(!nested.isRootCanvas && ReferenceEquals(nested.rootCanvas, canvas),
            "A native rootCanvas property takes precedence for a nested canvas");

        var line = new LineRenderer();
        line.positionCount = 2;
        LineStyle.Width(line, .25f);
        LineStyle.Color(line, new Color(7));
        Require(line.count == 2 && line.width == (.25f, .25f) && line.color == (new Color(7), new Color(7)),
            "Both ends of a pointer must have the configured width and color");

        var preset = new BuiltInQualityPresetAdapter();
        preset.Apply(VrQualityPreset.Performance);
        Require(preset.Dirty && QualitySettings.antiAliasing == 0 && QualitySettings.shadowCascades == 2 &&
            !QualitySettings.realtimeReflectionProbes, "Performance caps on the available settings");
        QualitySettings.antiAliasing = 2;
        preset.Observe();
        QualitySettings.antiAliasing = 0;
        preset.Dispose();
        Require(!preset.Dirty && QualitySettings.antiAliasing == 0 && QualitySettings.shadowCascades == 4 &&
            QualitySettings.realtimeReflectionProbes, "Restore only settings still owned by VR");

        QualitySettings.antiAliasing = 8;
        QualitySettings.refuseProbes = true;
        preset = new BuiltInQualityPresetAdapter();
        try { preset.Apply(VrQualityPreset.Performance); throw new Exception("Expected a refused setting"); }
        catch (InvalidOperationException) { }
        Require(!preset.Dirty && QualitySettings.antiAliasing == 8 && QualitySettings.shadowCascades == 4 &&
            QualitySettings.realtimeReflectionProbes, "A partially applied preset must roll back");
        Console.WriteLine("Unity 5.4 temporal API, pointer and quality restoration checks passed.");
    }
}

namespace Ugevr
{
    enum VrQualityPreset { Quality, Balanced, Performance }
}

namespace UnityEngine
{
    class Application { }
    class Camera { public bool hdr; public RenderTexture targetTexture { get; set; } }
    class ReadOnlyCamera : Camera { public Matrix4x4 nonJitteredProjectionMatrix { get; private set; } }
    class PatchedCamera : Camera { public Matrix4x4 nonJitteredProjectionMatrix { get; set; } }
    class Canvas { public bool isRootCanvas { get; set; } }
    class PatchedCanvas : Canvas { public Canvas rootCanvas { get; set; } }
    record struct Matrix4x4(int Value);
    record struct Vector3(float X);
    record struct Quaternion(float W);
    record struct Color(int Value);
    class Transform { public Vector3 position; public Quaternion rotation; }
    class RenderTexture
    {
        public int antiAliasing { get; set; }
        public static implicit operator bool(RenderTexture value) => value != null;
    }
    class LineRenderer
    {
        public int count;
        public (float, float) width;
        public (Color, Color) color;
        public void SetVertexCount(int value) => count = value;
        public void SetWidth(float start, float end) => width = (start, end);
        public void SetColors(Color start, Color end) => color = (start, end);
    }
    static class QualitySettings
    {
        public static int antiAliasing = 8, shadowCascades = 4;
        public static bool refuseProbes;
        static bool probes = true;
        public static bool realtimeReflectionProbes
        {
            get => probes;
            set { if (!refuseProbes) probes = value; }
        }
    }
}
