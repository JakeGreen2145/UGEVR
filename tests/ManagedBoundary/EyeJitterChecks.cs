using System;
using Ugevr;
using UnityEngine;

internal static class EyeJitterChecks
{
    static Matrix4x4 Perspective(float x, float y)
    {
        var m = new Matrix4x4();
        m[0,0] = 1.5f;
        m[1,1] = 2;
        m[0,2] = x;
        m[1,2] = y;
        m[2,2] = -1.25f;
        m[2,3] = -2.25f;
        m[3,2] = -1;
        return m;
    }

    static Camera Desktop(float dx = 2f/2048, float dy = -1f/1024) => new Camera
    {
        pixelWidth = 2048, pixelHeight = 1024,
        nonJitteredProjectionMatrix = Perspective(.125f, -.0625f),
        projectionMatrix = Perspective(.125f + dx, -.0625f + dy)
    };

    static bool Same(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 16; ++i) if (a[i] != b[i]) return false;
        return true;
    }

    static double Pixel(Matrix4x4 projection, int row, int extent, double x, double y, double z)
    {
        double Clip(int r) => projection[r,0]*x + projection[r,1]*y + projection[r,2]*z + projection[r,3];
        return (1 + Clip(row)/Clip(3))*extent*.5;
    }

    public static void Run(Action<bool,string> assert)
    {
        var prior = Camera.onPreRender;
        void Reject(Action operation, string name)
        {
            bool refused = false;
            try { operation(); }
            catch (InvalidOperationException) { refused = true; }
            assert(refused && Camera.onPreRender == prior, "Reject jitter and release listener: " + name);
        }
        void RejectDesktop(Camera camera, string name, int width = 1024, int height = 2048)
        {
            Reject(() => { using (new EyeJitterScope(camera, width, height)) {} }, name);
        }

        // Powers of two give exact pixel boundaries. Swap aspect ratios to
        // distinguish the horizontal and vertical conversion factors.
        foreach (var (dx,dy) in new[] { (2f/2048, -1f/1024), (-1f/2048, 2f/1024), (0f, 0f) })
        {
            var camera = Desktop(dx, dy);
            var desktop = camera.projectionMatrix;
            var stableDesktop = camera.nonJitteredProjectionMatrix;
            using (var jitter = new EyeJitterScope(camera, 1024, 2048))
            using (new CameraState(camera))
            {
                foreach (int side in new[] { -1, 1 })
                {
                    var stable = Perspective(side*.25f, .03125f);
                    stable[0,0] = .875f;
                    stable[1,1] = 1.125f;
                    var expected = stable;
                    expected[0,2] += dx*2;
                    expected[1,2] += dy*.5f;
                    jitter.Apply(stable);
                    assert(Same(camera.projectionMatrix, expected) && Same(camera.nonJitteredProjectionMatrix, stable),
                           "Eye projection preserves independent desktop pixel offsets and asymmetric eye geometry");
                    Camera.onPreRender?.Invoke(Desktop());
                    Camera.onPreRender?.Invoke(camera);
                    jitter.Verify();
                }
            }
            assert(Camera.onPreRender == prior && Same(camera.projectionMatrix, desktop) &&
                   Same(camera.nonJitteredProjectionMatrix, stableDesktop),
                   "Both desktop projections and prior listeners survive sequential eye rendering");
        }

        // Project a moving point at different depths through both frustums.
        // Measure the shift in output pixels independently of matrix deltas.
        var scene = Desktop();
        var ui = Desktop();
        using (var jitter = new EyeJitterScope(scene, 1024, 2048))
        using (var state = new CameraState(scene, null, CameraTransformRestoration.World, null, true))
        {
            foreach (int side in new[] { -1, 1 })
            {
                var eye = Perspective(.125f * side, -.0625f);
                scene.targetTexture = new RenderTexture();
                scene.projectionMatrix = eye;
                OverlayCameraPass.Prepare(scene, ui, 8);
                var slice = eye;
                slice[2,0] = .25f;
                ui.projectionMatrix = slice;
                jitter.Apply(eye, ui);
                state.PrepareEyeCulling();
                Camera.onPreRender(scene);
                jitter.Verify();
                state.VerifyEyeCulling();
                foreach (double z in new[] { -1.5, -3, -6 })
                {
                    double Shift(int row, int extent) =>
                        Pixel(scene.projectionMatrix,row,extent,z*.1+.03*side,.25,z) -
                        Pixel(eye,row,extent,z*.1+.03*side,.25,z);
                    assert(Math.Abs(Shift(0,1024)+1)<1e-6 && Math.Abs(Shift(1,2048)-.5)<1e-6,
                           "Both eyes retain the desktop pixel displacement at varying depths");
                }
                assert(Same(ui.projectionMatrix,slice) && Same(ui.nonJitteredProjectionMatrix,slice),
                       "The private UI pass keeps its own stable oblique projection");
            }
        }
        assert(Camera.onPreRender == prior, "Combined culling and jitter leave no observer behind");
        RejectDesktop(Desktop(2.5f/2048, 0), "horizontal jitter beyond one pixel");
        RejectDesktop(Desktop(0, -2.5f/1024), "vertical jitter beyond one pixel");
        RejectDesktop(Desktop(), "zero eye width", 0, 2048);
        RejectDesktop(Desktop(), "negative eye height", 1024, -1);
        var badSize = Desktop();
        badSize.pixelWidth = -1;
        RejectDesktop(badSize, "negative desktop width");
        badSize.pixelWidth = 2048;
        badSize.pixelHeight = 0;
        RejectDesktop(badSize, "zero desktop height");

        foreach (var (row,col,value) in new[] { (3,2,0f), (3,3,1f), (0,0,0f), (1,1,-1f),
                                                (0,2,float.NaN), (1,2,float.PositiveInfinity), (2,3,float.NegativeInfinity) })
        {
            var camera = Desktop(0, 0);
            var invalid = camera.projectionMatrix;
            invalid[row,col] = value;
            camera.projectionMatrix = camera.nonJitteredProjectionMatrix = invalid;
            RejectDesktop(camera, "invalid perspective at " + row + "," + col);
        }
        foreach (bool stable in new[] { false, true })
        {
            var camera = Desktop();
            var matrix = stable ? camera.nonJitteredProjectionMatrix : camera.projectionMatrix;
            matrix[2,3] += .125f;
            if (stable) camera.nonJitteredProjectionMatrix = matrix;
            else camera.projectionMatrix = matrix;
            RejectDesktop(camera, "depth terms differ between desktop projections");
        }

        var idle = new EyeJitterScope(Desktop(), 1024, 2048);
        Reject(idle.Verify, "verification before Apply");
        Reject(() => idle.Apply(new Matrix4x4()), "invalid stable eye projection");
        idle.Dispose();
        Reject(() => idle.Apply(Perspective(0,0)), "reuse after disposal");

        foreach (string fault in new[] { "absent", "duplicate", "projection", "stable", "late projection", "late stable" })
        {
            var camera = Desktop();
            var desktop = camera.projectionMatrix;
            var stableDesktop = camera.nonJitteredProjectionMatrix;
            Reject(() =>
            {
                using (var jitter = new EyeJitterScope(camera, 1024, 2048))
                using (new CameraState(camera))
                {
                    jitter.Apply(Perspective(-.25f, .125f));
                    var projected = camera.projectionMatrix;
                    var stable = camera.nonJitteredProjectionMatrix;
                    if (fault == "projection") camera.projectionMatrix = stable;
                    if (fault == "stable") camera.nonJitteredProjectionMatrix = projected;
                    Camera.onPreRender?.Invoke(Desktop());
                    if (fault != "absent") Camera.onPreRender?.Invoke(camera);
                    if (fault == "duplicate") Camera.onPreRender?.Invoke(camera);
                    // Transient overrides disappear before verification. Late
                    // overrides begin only after the callback has returned.
                    camera.projectionMatrix = fault == "late projection" ? stable : projected;
                    camera.nonJitteredProjectionMatrix = fault == "late stable" ? projected : stable;
                    jitter.Verify();
                }
            }, fault);
            assert(Same(camera.projectionMatrix, desktop) && Same(camera.nonJitteredProjectionMatrix, stableDesktop),
                   "Jitter refusal restores both projections: " + fault);
        }

        var interrupted = Desktop();
        var before = interrupted.projectionMatrix;
        var stableBefore = interrupted.nonJitteredProjectionMatrix;
        var failure = new Exception("Synthetic interrupted render");
        try
        {
            using (var jitter = new EyeJitterScope(interrupted, 1024, 2048))
            using (new CameraState(interrupted))
            {
                jitter.Apply(Perspective(.25f, 0));
                throw failure;
            }
        }
        catch (Exception error) when (error == failure) {}
        assert(Camera.onPreRender == prior && Same(interrupted.projectionMatrix, before) &&
               Same(interrupted.nonJitteredProjectionMatrix, stableBefore),
               "Interrupted render before Verify restores projections and releases the listener");
    }
}
