using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;
using Valve.VR;

static class EyeFarClipChecks
{
    const string Flag = "-ugevrEyeFarClipMeters=";
    static EyeFarClipLimit Request() => EyeFarClipLimit.Parse(new[] {"player", Flag + "20"});
    static Camera Scene() => new Camera {nearClipPlane=.5f, farClipPlane=80};
    static StereoOptics.Eye Optics(int side) => new StereoOptics.Eye(
        side < 0 ? -2 : -1, side < 0 ? 1 : 2, -.75f, 1.25f,
        new HmdMatrix34_t {m0=1,m5=1,m10=1,m3=side*.032f});

    static float Depth(Matrix4x4 m, float distance) =>
        (m[2,3] - distance*m[2,2]) / (m[3,3] - distance*m[3,2]);

    public static void Run(Action<bool,string> check)
    {
        void Reject<T>(Action run, string label) where T : Exception
        {
            try { run(); }
            catch (T) { check(true, label); return; }
            throw new Exception("Expected rejection: " + label);
        }
        check(EyeFarClipLimit.Parse(new[]{"player","-ugevrDisableEyeHDR"}) == null, "Far limit absent by default");
        foreach (var value in new[]{"1","20.125","10000"})
            check(EyeFarClipLimit.Parse(new[]{"p",Flag+value}).Meters ==
                float.Parse(value,System.Globalization.CultureInfo.InvariantCulture), "Accepted far clip " + value);
        foreach (string value in new[]{"", "0", ".99", "10000.01", "1e2", "NaN", "1,5", " 20"})
            Reject<ArgumentException>(() => EyeFarClipLimit.Parse(new[]{"player",Flag+value}), "Invalid far limit " + value);
        Reject<ArgumentException>(() => EyeFarClipLimit.Parse(new[]{"p",Flag+"1",Flag+"2"}), "Duplicate cap");
        check(EyeFarClipLimit.Parse(new[]{"p","-ugevrOpenXR","loader",Flag+"25"}).Meters == 25, "OpenXR D3D11 private eye cap");
        Reject<NotSupportedException>(() => EyeFarClipLimit.Parse(new[]{"p","-ugevrOpenXRV5",Flag+"25"}), "V5 refused");
        var request = Request();
        for (int i=0;i<5;++i)
            Reject<NotSupportedException>(() => request.RequireRoute(i==0,i==1,i==2,i==3,i==4), "Incompatible adapter " + i);
        request.RequireRoute(false,false,false,false,false);
        var camera = Scene();
        var previous = GraphicsSettings.currentRenderPipeline;
        try
        {
            GraphicsSettings.currentRenderPipeline = new object();
            Reject<NotSupportedException>(() => request.RequireRoute(false,false,false,false,false), "SRP startup");
            Reject<InvalidOperationException>(() => request.Begin(camera,1), "SRP transition");
        }
        finally { GraphicsSettings.currentRenderPipeline = previous; }
        foreach (var scale in new[]{0, -1, double.NaN, double.PositiveInfinity, double.MaxValue})
            Reject<InvalidOperationException>(() => request.Begin(camera,scale), "Invalid scale");
        Reject<InvalidOperationException>(() => {
            using var pair = request.Begin(camera,.025);
            pair.Project(Optics(-1));
        }, "Collapsed clip range");
        check(camera.FarWrites==1, "Refusals precede far plane write");
        var tiny = Scene();
        tiny.nearClipPlane=1e-12f;
        Reject<InvalidOperationException>(() => {
            using var pair = request.Begin(tiny,1);
            pair.Project(Optics(-1));
        }, "Finite far plane lost at float precision");

        var listener = Camera.onPreRender;
        {
            var staleScene = Scene();
            EyeFarClipLimit.Pair stalePair = default;
            using (var pair = request.Begin(staleScene, 1)) { stalePair = pair; }
            using (var pair = request.Begin(staleScene, 1))
            {
                stalePair.Dispose();
                pair.Project(Optics(-1));
                Camera.onPreRender(staleScene);
                pair.Verify();
            }
            check(staleScene.farClipPlane==80 && Camera.onPreRender==listener, "Stale Pair handle disposal never disturbs the next active borrow");
        }
        foreach (var scale in new[]{.875, 1.25, 5})
        {
            var expected = scale==.875 ? 17.5f : scale==1.25 ? 25 : 80;
            int writes = camera.FarWrites;
            using (new CameraState(camera))
            using (var near = new EyeNearClipScope(camera,.1,scale))
            using (var pair = request.Begin(camera,scale))
            {
                Reject<InvalidOperationException>(() => request.Begin(camera,1), "No nested pair");
                foreach (int side in new[]{-1,1})
                {
                    near.Apply();
                    pair.Project(Optics(side));
                    camera.RenderAction = () => {
                        var m = camera.projectionMatrix;
                        check(camera.farClipPlane==expected && Math.Abs(m[0,2]-side/3f)<1e-5,
                            "Camera and asymmetric frustum agree");
                        check(Math.Abs(Depth(m,(float)(.1*scale))+1)<1e-5 && Math.Abs(Depth(m,expected)-1)<1e-5 &&
                              Depth(m,expected*2)>1, "Near and far map to clip edges and distant point is excluded");
                        Camera.onPreRender(new Camera());
                        Camera.onPreRender(camera);
                    };
                    camera.Render();
                    pair.Verify();
                }
            }
            check(camera.farClipPlane==80 && camera.nearClipPlane==.5f && camera.AutomaticProjection &&
                  camera.FarWrites-writes==(expected<80 ? 2 : 0) && Camera.onPreRender==listener,
                  "Restore after pair, never extend shorter camera range");
        }

        foreach (var fault in new[]{"missing","duplicate","temporary","late","draw","near"})
        {
            var scene = Scene();
            Reject<InvalidOperationException>(() => {
                using var state = new CameraState(scene);
                using var pair = request.Begin(scene,1);
                pair.Project(Optics(1));
                var expected = scene.projectionMatrix;
                if (fault=="draw") throw new InvalidOperationException("draw failed");
                if (fault=="temporary") scene.ResetProjectionMatrix();
                if (fault!="missing") Camera.onPreRender(scene);
                if (fault=="duplicate") Camera.onPreRender(scene);
                if (fault=="temporary") scene.projectionMatrix=expected;
                if (fault=="late") scene.ResetProjectionMatrix();
                if (fault=="near") scene.nearClipPlane=.25f;
                pair.Verify();
            }, "Reject " + fault);
            check(scene.farClipPlane==80 && Camera.onPreRender==listener, "Cleanup after " + fault);
        }
        var game = Scene();
        Reject<InvalidOperationException>(() => {
            using var pair = request.Begin(game,1);
            pair.Project(Optics(-1));
            game.farClipPlane=55;
            Camera.onPreRender(game);
            pair.Verify();
        }, "Game reclaimed far clip");
        check(game.farClipPlane==55 && game.FarWrites==3 && Camera.onPreRender==listener, "Preserve game edit");
        Reject<InvalidOperationException>(() => request.Begin(game,1), "Do not reassert after ownership loss");
        var throwing = Scene();
        throwing.AfterFarWrite = value => { if (value==20) throw new ApplicationException(); };
        Reject<ApplicationException>(() => {
            using var pair = Request().Begin(throwing,1);
            pair.Project(Optics(1));
        }, "Far setter threw after mutation");
        check(throwing.farClipPlane==80, "Rollback partial setter failure");
        var lost = Scene();
        Reject<InvalidOperationException>(() => {
            using var pair = Request().Begin(lost,1);
            pair.Project(Optics(-1));
            UnityEngine.Object.Destroy(lost);
        }, "Camera destroyed while drawing");
        check(lost.FarWrites==2 && Camera.onPreRender==listener, "No writes after destruction");
        var contested = Scene();
        contested.AfterFarWrite = value => { if (value==80) contested.farClipPlane=45; };
        Reject<InvalidOperationException>(() => {
            using var pair = Request().Begin(contested,1);
            pair.Project(Optics(1));
            Camera.onPreRender(contested);
            pair.Verify();
        }, "Contested far restore");
        check(contested.farClipPlane==45, "Do not retry rejected restoration");
    }
}
