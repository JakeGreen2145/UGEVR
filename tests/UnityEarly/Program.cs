using System;
using Ugevr;
using UnityEngine;

static class Program
{
    const string D3D11 = "Direct3D 11.0 [level 11.0]";

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static void Refused(string version, string driver)
    {
        try { EarlyCameraPolicy.RequirePlayer(version, driver); }
        catch (NotSupportedException) { return; }
        throw new Exception("Unsupported player or driver admitted");
    }

    struct EyeDraw : IStereoPair<EarlyCameraPolicy>
    {
        internal int Epoch, Eyes;
        internal Action<int> AfterEye;
        public bool Ready(ref EarlyCameraPolicy snapshot) => snapshot.Current(Epoch);
        public bool Draw(ref EarlyCameraPolicy snapshot, int index)
        {
            ++Eyes;
            AfterEye?.Invoke(index);
            return true;
        }
    }

    static void Main()
    {
        foreach (string version in new[] { "4.2.1f4", "4.6.9p2", "4.7.2", "5.0.0f4" })
            EarlyCameraPolicy.RequirePlayer(version, D3D11);
        foreach (string version in new[] { null, "", "4.1.0", "4.6.bad", "4.8.0", "5.0.01", "5.0.2", "5.1.3", "2022.3.0" })
            Refused(version, D3D11);
        foreach (string driver in new[] { null, "Direct3D 9.0", "Direct3D 11.", "Direct3D 12.0", "OpenGL" })
            Refused("4.7.0f1", driver);

        var world = new Camera();
        var second = new Camera();
        Camera.allCameras = new[] { world, second };
        Check(!new EarlyCameraPolicy(1).Source, "Ambiguous untagged cameras");
        Camera.main = world;
        var selected = new EarlyCameraPolicy(1);
        Check(selected.Current(1) && !selected.Current(2), "Same-level reload invalidates the old pose");
        Application.loadedLevel++;
        Check(!selected.Current(1), "Level index changed before notification");
        selected = new EarlyCameraPolicy(1);
        Application.loadedLevelName = "Next";
        Check(!selected.Current(1), "Level name changed before notification");
        Camera.main = null;
        second.orthographic = true;
        selected = new EarlyCameraPolicy(1);
        Check(selected.Source == world, "Unique perspective fallback");
        world.targetTexture = new RenderTexture();
        Check(!selected.Current(1), "Reject offscreen targets");
        world.targetTexture = null;
        world.clearFlags = CameraClearFlags.Depth;
        Check(!new EarlyCameraPolicy(1).Source, "Do not submit uncleared colors");
        world.clearFlags = CameraClearFlags.Skybox;
        selected = new EarlyCameraPolicy(1);

        var draw = new EyeDraw { Epoch = 1 };
        Check(StereoPair.Execute(ref draw, ref selected) && draw.Eyes == 2, "Two eyes on a stable source");
        draw = new EyeDraw { Epoch = 1, AfterEye = _ => world.enabled = false };
        Check(!StereoPair.Execute(ref draw, ref selected) && draw.Eyes == 1, "Lost source suppresses second eye");
        world.enabled = true;
        draw = new EyeDraw { Epoch = 1, AfterEye = i => { if (i == 1) world.gameObject.activeInHierarchy = false; } };
        Check(!StereoPair.Execute(ref draw, ref selected) && draw.Eyes == 2, "Last callback invalidated submission");

        var callbacks = new EngineCallbacks();
        int retired = 0;
        Check(callbacks.BeginSession(final => { if (final) ++retired; }, null), "First owner");
        callbacks.LeaveWork();
        Check(callbacks.EnterWork() && callbacks.Stop() && !callbacks.Running && retired == 0,
            "Stop inside an eye callback closes admission before releasing targets");
        callbacks.LeaveWork();
        Check(retired == 1 && !callbacks.Stop() && !callbacks.EnterWork(), "Terminal drain runs once");
        Console.WriteLine("Early Mono player, camera, stereo and lifetime checks passed.");
    }
}

namespace UnityEngine
{
    static class Application { public static int loadedLevel; public static string loadedLevelName = "Start"; }
    class SystemInfo { public static string graphicsDeviceVersion => ""; }
    record struct Color32(byte r, byte g, byte b);
    class Texture2D { public int width => 0; public int height => 0; public Color32[] GetPixels32() => null; }
    class Object { public static implicit operator bool(Object value) => value != null; }
    class GameObject { public bool activeInHierarchy = true; }
    class RenderTexture : Object
    {
        public IntPtr GetNativeTexturePtr() => IntPtr.Zero;
        public bool IsCreated() => false;
    }
    enum CameraClearFlags { Skybox, SolidColor, Depth }
    class Camera : Object
    {
        public static Camera main;
        public static Camera[] allCameras;
        public bool enabled = true, orthographic;
        public GameObject gameObject = new();
        public int cullingMask = -1;
        public CameraClearFlags clearFlags = CameraClearFlags.SolidColor;
        public RenderTexture targetTexture;
    }
}
