using System;
using Ugevr;
using UnityEngine;

internal static class EyeCullingChecks
{
    static Matrix4x4 View(float offset)
    {
        var m = new Matrix4x4();
        m[0,0] = m[1,1] = m[2,2] = m[3,3] = 1;
        m[0,3] = offset;
        return m;
    }

    static Matrix4x4 Projection(float scale, float shift = 0)
    {
        // Perspective near 1, far 9. The synthetic edge points sit at z = -2.
        var m = new Matrix4x4();
        m[0,0] = scale;
        m[0,2] = shift;
        m[1,1] = 1;
        m[2,2] = -1.25f;
        m[2,3] = -2.25f;
        m[3,2] = -1;
        return m;
    }

    static bool Visible(Matrix4x4 m, float x)
    {
        float Clip(int row) => m[row,0]*x - 2*m[row,2] + m[row,3];
        float w = Clip(3);
        return w > 0 && Math.Abs(Clip(0)) <= w && Math.Abs(Clip(1)) <= w && Math.Abs(Clip(2)) <= w;
    }

    static bool Same(Matrix4x4 a, Matrix4x4 b)
    {
        for (int i = 0; i < 16; ++i) if (a[i] != b[i]) return false;
        return true;
    }

    static CameraState Borrow(Camera camera) =>
        new CameraState(camera, null, CameraTransformRestoration.World, null, inspectCulling: true);

    static Camera Desktop() => new Camera { projectionMatrix = Projection(1), worldToCameraMatrix = View(0) };

    static void Eye(Camera camera, int side)
    {
        camera.projectionMatrix = Projection(.8f, side*.1f);
        camera.worldToCameraMatrix = View(-side*.2f);
    }

    public static void Run(Action<bool,string> assert)
    {
        var untouched = Desktop();
        untouched.cullingMatrix = Projection(2);
        using (new CameraState(untouched)) Eye(untouched, -1);
        assert(untouched.CullingReads == 0 && untouched.CullingResets == 0 && untouched.CullingWrites == 1,
               "Ordinary camera borrowing never inspects or resets custom culling without opt-in");

        foreach (bool matrix in new[] { false, true })
        foreach (bool disable in new[] { false, true })
        {
            var borrowedCamera = Desktop();
            borrowedCamera.useOcclusionCulling = true;
            borrowedCamera.cullingMask = 37;
            borrowedCamera.cullingMatrix = Projection(2);
            using (var state = matrix ? Borrow(borrowedCamera) : new CameraState(borrowedCamera))
            {
                foreach (int side in new[] { -1, 1 })
                {
                    Eye(borrowedCamera, side);
                    if (disable) borrowedCamera.useOcclusionCulling = false;
                    if (matrix) state.PrepareEyeCulling();
                    Camera.onPreRender?.Invoke(borrowedCamera);
                    assert(borrowedCamera.useOcclusionCulling == !disable && borrowedCamera.AutomaticCulling == matrix &&
                           borrowedCamera.cullingMask == 37, "Independent scene visibility controls on each eye");
                    if (matrix) state.VerifyEyeCulling();
                }
            }
            assert(borrowedCamera.useOcclusionCulling && borrowedCamera.cullingMask == 37 &&
                   !borrowedCamera.AutomaticCulling && Same(borrowedCamera.cullingMatrix, Projection(2)),
                   "Restore both camera settings after the pair");
        }

        foreach (bool matchesDesktop in new[] { false, true })
        {
            var camera = Desktop();
            var listener = Camera.onPreRender;
            var saved = matchesDesktop ? camera.cullingMatrix : Projection(2);
            camera.cullingMatrix = saved;
            assert(!Visible(saved, -2.85f) && !Visible(saved, 2.85f), "Desktop frustum excludes both edge points");
            using (var state = Borrow(camera))
            {
                foreach (int side in new[] { -1, 1 })
                {
                    Eye(camera, side);
                    state.PrepareEyeCulling();
                    var eye = camera.cullingMatrix;
                    assert(camera.AutomaticCulling && Visible(eye, side*2.85f) && !Visible(eye, -side*2.85f),
                           "Each asymmetric eye sees only its own edge point, side " + side);
                    Camera.onPreRender?.Invoke(Desktop()); // Unrelated cameras do not count.
                    Camera.onPreRender?.Invoke(camera);
                    state.VerifyEyeCulling();
                    assert(Camera.onPreRender == listener, "Verify releases the per-eye listener");
                    if (side < 0) camera.cullingMatrix = saved; // A game callback overrides the first eye.
                }
            }
            Eye(camera, 1);
            assert(!camera.AutomaticCulling && Same(camera.cullingMatrix, saved),
                   "Custom culling stays fixed after disposal, including explicit desktop-default values");
        }

        var coincident = Desktop();
        var fixedEye = Projection(.8f, -.1f) * View(.2f);
        coincident.cullingMatrix = fixedEye;
        using (var state = Borrow(coincident))
        {
            Eye(coincident, -1);
            state.PrepareEyeCulling();
            Camera.onPreRender(coincident);
            state.VerifyEyeCulling();
        }
        assert(!coincident.AutomaticCulling && Same(coincident.cullingMatrix, fixedEye),
               "A fixed matrix equal to the first eye still overrides desktop culling");

        var automatic = Desktop();
        using (var state = Borrow(automatic))
        {
            Eye(automatic, -1);
            state.PrepareEyeCulling();
            automatic.cullingMatrix = Projection(2);
        }
        assert(automatic.AutomaticCulling && !Visible(automatic.cullingMatrix, 2.85f),
               "Automatic culling returns to the restored desktop view");
        Eye(automatic, 1);
        assert(Visible(automatic.cullingMatrix, 2.85f), "Restored automatic culling follows later camera changes");

        foreach (string fault in new[] { "missing", "duplicate", "temporary", "late" })
        {
            var camera = Desktop();
            var listener = Camera.onPreRender;
            using (var state = Borrow(camera))
            {
                Eye(camera, 1);
                state.PrepareEyeCulling();
                if (fault == "temporary") camera.cullingMatrix = Projection(2);
                if (fault != "missing") Camera.onPreRender?.Invoke(camera);
                if (fault == "duplicate") Camera.onPreRender?.Invoke(camera);
                if (fault == "temporary") camera.ResetCullingMatrix();
                if (fault == "late") camera.cullingMatrix = Projection(2);
                bool rejected = false;
                try { state.VerifyEyeCulling(); }
                catch (InvalidOperationException) { rejected = true; }
                assert(rejected && Camera.onPreRender == listener, "Reject and unsubscribe on culling fault: " + fault);
            }
            assert(camera.AutomaticCulling, "Failed verification restores automatic culling: " + fault);
        }

        var interrupted = Desktop();
        var priorListener = Camera.onPreRender;
        interrupted.cullingMatrix = Projection(2);
        var renderFailure = new Exception("Interrupted eye render");
        interrupted.RenderAction = () => throw renderFailure;
        bool failed = false;
        try
        {
            using (var state = Borrow(interrupted))
            {
                Eye(interrupted, -1);
                state.PrepareEyeCulling();
                interrupted.Render();
            }
        }
        catch (Exception error) when (error == renderFailure) { failed = true; }
        assert(failed && Camera.onPreRender == priorListener && !interrupted.AutomaticCulling && Same(interrupted.cullingMatrix, Projection(2)),
               "Failed first-eye render propagates and restores custom culling");

        foreach (bool failCulling in new[] { false, true })
        {
            var camera = Desktop();
            camera.cullingMatrix = Projection(2);
            var state = Borrow(camera);
            Eye(camera, 1);
            camera.targetTexture = new RenderTexture();
            state.PrepareEyeCulling();
            if (failCulling) camera.CullingSetter = _ => throw new InvalidOperationException("Culling setter");
            else camera.TargetSetter = _ => throw new InvalidOperationException("Target setter");
            failed = false;
            try { state.Dispose(); }
            catch (InvalidOperationException) { failed = true; }
            assert(failed, "Restoration failure prevents a successful pair");
            assert(failCulling
                   ? camera.targetTexture == null && Same(camera.projectionMatrix, Projection(1)) && Same(camera.worldToCameraMatrix, View(0))
                   : !camera.AutomaticCulling && Same(camera.cullingMatrix, Projection(2)),
                   "Culling restoration is independent of the other borrowed camera fields");
        }

        var scene = Desktop();
        scene.targetTexture = new RenderTexture();
        scene.cullingMatrix = Projection(2);
        var ui = Desktop();
        foreach (int side in new[] { -1, 1 })
        {
            Eye(scene, side);
            OverlayCameraPass.Prepare(scene, ui, 8, side > 0);
            assert(ui.AutomaticCulling && Visible(ui.cullingMatrix, side*2.85f) &&
                   !Visible(ui.cullingMatrix, -side*2.85f) && !scene.AutomaticCulling,
                   "UI pass clears copied custom culling without mutating the source camera");
        }
    }
}
