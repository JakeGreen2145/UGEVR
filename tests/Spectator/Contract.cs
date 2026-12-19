using System;
using UnityEngine;
using Ugevr;

namespace UnityEngine
{
    public class Object
    {
        public bool destroyed;
        public static implicit operator bool(Object value) => value != null && !value.destroyed;
    }

    public class Camera : Object
    {
        public static Camera main = new Camera();
        public RenderTexture targetTexture;
    }

    public static class Screen
    {
        public static int width = 1600, height = 900;
    }

    public class Texture : Object { }

    public class RenderTexture : Texture
    {
        public int width = 800, height = 800;
        public bool created = true, sRGB = true;
        public bool IsCreated() => created;
        public static bool failRestore;
        static RenderTexture target;
        public static RenderTexture active
        {
            get => target;
            set
            {
                if (failRestore && value != null) throw new Exception("target");
                target = value;
            }
        }
    }

    public static class GL
    {
        public static bool failRestore;
        static bool write;
        public static bool sRGBWrite
        {
            get => write;
            set
            {
                if (failRestore && !value) throw new Exception("color");
                write = value;
            }
        }
    }

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }

    public static class Graphics
    {
        public static int calls;
        public static bool fail, write;
        public static Texture source;
        public static RenderTexture destination;
        public static Vector2 scale, offset;

        public static void Blit(Texture texture, RenderTexture target, Vector2 uvScale, Vector2 uvOffset)
        {
            ++calls;
            source = texture;
            destination = target;
            scale = uvScale;
            offset = uvOffset;
            write = GL.sRGBWrite;
            RenderTexture.active = target;
            if (fail) throw new Exception("blit");
        }
    }
}

static class Contract
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Main()
    {
        var output = new SpectatorOutput();
        var left = new RenderTexture();
        var right = new RenderTexture();
        var prior = RenderTexture.active = new RenderTexture();
        SpectatorResult Show(ulong frame, SpectatorEye eye = SpectatorEye.Left,
            SpectatorSource orientation = SpectatorSource.Upright, ulong active = 1, ulong pair = 1)
            => output.Present(active, pair, frame, left, right, eye, orientation);

        void Refuse(SpectatorResult result, SpectatorStatus expected)
        {
            Check(result.Status == expected && Graphics.calls == 0 &&
                RenderTexture.active == prior && !GL.sRGBWrite, expected.ToString());
        }

        void Draw(SpectatorResult result, Texture source, float u0, float v0, float u1, float v1)
        {
            Check(result.Status == SpectatorStatus.BlitIssued && Graphics.calls == 1 &&
                Graphics.source == source && Graphics.destination == null && Graphics.write, "desktop draw");
            var start = Graphics.offset;
            var delta = Graphics.scale;
            Check(Math.Abs(start.x - u0) < 1e-6 && Math.Abs(start.y - v0) < 1e-6 &&
                Math.Abs(start.x + delta.x - u1) < 1e-6 && Math.Abs(start.y + delta.y - v1) < 1e-6,
                "source coordinates at desktop bottom left and top right");
            Check(RenderTexture.active == prior && !GL.sRGBWrite, "state restored");
            Graphics.calls = 0;
        }

        Refuse(Show(1, default), SpectatorStatus.Disabled);
        Refuse(Show(1), SpectatorStatus.StalePair);
        Refuse(Show(1, (SpectatorEye)99), SpectatorStatus.InvalidSettings);
        Refuse(Show(1, orientation: default), SpectatorStatus.InvalidSettings);
        output = new SpectatorOutput();
        Refuse(Show(0), SpectatorStatus.StalePair);
        SpectatorSettings.Decode("left-upright", out var eye, out var orientation);
        Draw(Show(1, eye, orientation), left, 0, .21875f, 1, .78125f);
        Refuse(Show(1, SpectatorEye.Right), SpectatorStatus.StalePair);
        SpectatorSettings.Decode("right-flipped", out eye, out orientation);
        Draw(Show(2, eye, orientation), right, 0, .78125f, 1, .21875f);
        Screen.width = 450;
        Draw(Show(3, SpectatorEye.Right), right, .25f, 0, .75f, 1);
        Screen.width = 900;
        Draw(Show(4), left, 0, 0, 1, 1);
        Refuse(Show(3), SpectatorStatus.StalePair);
        Refuse(Show(5, active: 2), SpectatorStatus.StalePair);
        Refuse(Show(6), SpectatorStatus.StalePair);
        Refuse(Show(1, active: 2, pair: 3), SpectatorStatus.StalePair);
        Draw(Show(1, active: 2, pair: 2), left, 0, 0, 1, 1);

        output = new SpectatorOutput();
        right.created = false;
        Refuse(Show(1), SpectatorStatus.IncompletePair);
        right.created = true;
        left.destroyed = true;
        Refuse(Show(2), SpectatorStatus.IncompletePair);
        left.destroyed = false;
        right = null;
        Refuse(Show(3, SpectatorEye.Right), SpectatorStatus.IncompletePair);
        right = left;
        Refuse(Show(4), SpectatorStatus.IncompletePair);
        right = new RenderTexture { width = 1 };
        Refuse(Show(5), SpectatorStatus.IncompletePair);
        right.width = 800;
        Camera.main.targetTexture = prior;
        Refuse(Show(6), SpectatorStatus.DesktopUnavailable);
        Camera.main.targetTexture = null;
        Screen.width = 0;
        Refuse(Show(7), SpectatorStatus.DesktopUnavailable);
        Screen.width = 900;
        Draw(Show(8), left, 0, 0, 1, 1);
        Refuse(Show(9, SpectatorEye.Off), SpectatorStatus.Disabled);

        Graphics.fail = true;
        var failed = Show(10);
        Check(failed.Status == SpectatorStatus.Failed && failed.Failure.Message == "blit" &&
            RenderTexture.active == prior && !GL.sRGBWrite, "blit failure restored");
        RenderTexture.failRestore = GL.failRestore = true;
        failed = Show(11);
        Check(failed.Failure.Message == "blit" && failed.TargetRestoreFailure.Message == "target" &&
            failed.ColorRestoreFailure.Message == "color", "independent cleanup outcomes");
        Console.WriteLine("Spectator output contract passed");
    }
}
