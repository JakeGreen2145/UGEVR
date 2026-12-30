using System;
using Ugevr;
using UnityEngine;

static class Program
{
    struct Windows : PlayerWindowFocus.IWindows
    {
        internal IntPtr window;
        internal uint owner;
        internal bool dialog, switched, missing, lost;
        int reads;
        public uint ProcessId => 17;
        public IntPtr Foreground()
        {
            if (missing) throw new EntryPointNotFoundException();
            return switched && ++reads > 1 ? new IntPtr(42) : window;
        }
        public uint Owner(IntPtr id) => owner;
        public bool IsPlayer(IntPtr id)
        {
            if (lost) PlayerWindowFocus.Report(false);
            return !dialog;
        }
    }

    static void Require(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    static void Main()
    {
        var player = new Windows { window = new IntPtr(1), owner = 17 };
        Require(!PlayerWindowFocus.Read(player) && !Application.isFocused, "No implicit focus at startup");
        PlayerWindowFocus.Report(true);
        Require(PlayerWindowFocus.Read(player), "Confirmed foreground player");
        Require(!PlayerWindowFocus.Read(player with { window = IntPtr.Zero }), "No active window");
        Require(!PlayerWindowFocus.Read(player with { owner = 0 }), "Unknown owner");
        Require(!PlayerWindowFocus.Read(player with { owner = 24 }), "Foreign owner");
        Require(!PlayerWindowFocus.Read(player with { dialog = true }), "Same-process dialog");
        Require(!PlayerWindowFocus.Read(player with { switched = true }), "Focus changed during query");
        Require(!PlayerWindowFocus.Read(player with { missing = true }), "Missing window API");
        Require(!PlayerWindowFocus.Read(player with { lost = true }), "Unity withdrew focus");
        Require(!PlayerWindowFocus.Read(player), "No automatic reacquisition");
        var camera = new Camera();
        camera.allowHDR = true;
        Require(camera.hdr && camera.allowHDR, "Legacy HDR enabled");
        camera.allowHDR = false;
        Require(!camera.hdr, "Legacy HDR disabled");
        QualitySettings.antiAliasing = 4;
        Require(camera.allowMSAA, "Window sample setting");
        camera.targetTexture = new RenderTexture { antiAliasing = 1 };
        Require(!camera.allowMSAA, "Single-sample eye");
        Unity55.RequireSingleSample(camera.targetTexture);
        camera.targetTexture.antiAliasing = 2;
        Require(camera.allowMSAA && QualitySettings.antiAliasing == 4, "Target-specific MSAA");
        foreach (var invalid in new RenderTexture[] { null, camera.targetTexture })
        {
            try { Unity55.RequireSingleSample(invalid); throw new Exception("Expected UI target refusal"); }
            catch (InvalidOperationException) { }
        }
        var line = new LineRenderer();
        line.positionCount = 2;
        Require(line.numPositions == 2, "Line vertex count");
        var mount = new Transform();
        mount.SetPositionAndRotation(new Vector3(5), new Quaternion(3));
        Require(mount.position.X == 5 && mount.rotation.W == 3, "Mounted eye pose");
        Console.WriteLine("Unity 5.5 focus, camera, target and transform checks passed.");
    }
}

namespace UnityEngine
{
    class Application { }
    class Camera { public bool hdr; public RenderTexture targetTexture; }
    class RenderTexture
    {
        public int antiAliasing;
        public static implicit operator bool(RenderTexture value) => value != null;
    }
    static class QualitySettings { public static int antiAliasing; }
    class LineRenderer { public int numPositions; }
    record struct Vector3(float X);
    record struct Quaternion(float W);
    class Transform { public Vector3 position; public Quaternion rotation; }
}
