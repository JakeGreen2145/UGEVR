using System;
using Ugevr;
using UnityEngine;
using Valve.VR;

internal static class PortalModeChecks
{
    static void LaunchSettings(Action<bool, string> check)
    {
        // The loader argument parser requires Windows filesystem semantics.
        // On Linux isolate the post-selection settings from loader discovery.
        var route = OperatingSystem.IsWindows()
            ? new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" })
            : new SessionRoute(new[] { "game" });
        if (!OperatingSystem.IsWindows())
            typeof(SessionRoute).GetField(nameof(SessionRoute.Name),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .SetValue(route, SessionRoute.OpenXr);
        var settings = new System.Collections.Generic.Dictionary<string, string> {
            ["UGEVR_PORTAL_MODE"] = "1", ["UGEVR_PORTAL_WIDTH_METERS"] = "3.25",
            ["UGEVR_PORTAL_HEIGHT_METERS"] = "1.5", ["UGEVR_PORTAL_DISTANCE_METERS"] = "2.5",
            ["UGEVR_PORTAL_LOCK_MODE"] = "recenter-on-command"
        };
        ResolvedSession Resolve() => new ResolvedSession(route,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Custom, kind),
            false, 0, key => settings.TryGetValue(key, out var value) ? value : null);
        var enabled = Resolve();
        settings["UGEVR_PORTAL_MODE"] = "0";
        var disabled = Resolve();
        settings.Clear();
        check(enabled.PortalRequested(false) && !disabled.PortalRequested(true),
            "OpenXR snapshots both portal mode overrides before reading plugin defaults");
        var portal = enabled.Portal((_, fallback) => fallback, PortalModeSettings.WorldLocked);
        check(portal.Width == 3.25 && portal.Height == 1.5 && portal.Distance == 2.5,
            "OpenXR portal uses launch geometry");
        portal.Track(new RigidPose(new Position(), Orientation.Identity), 0);
        portal.Track(new RigidPose(new Position(1, 0, 0), Orientation.Identity), 1);
        check(portal.Window.Position.X == 1, "OpenXR portal uses the launch lock mode");
    }

    internal static void Run(Action<bool, string> check)
    {
        LaunchSettings(check);
        var orientation = Orientation.Yaw(.6) * new Orientation(Math.Sin(.2), 0, 0, Math.Cos(.2));
        var window = new RigidPose(new Position(4, 2, 3), orientation);
        Position Point(double x, double y, double z) => window.Position + orientation.Rotate(new Position(x, y, z));
        PortalModeProjection.Eye Eye(double x, double y, double z)
        {
            check(PortalModeProjection.TryCreate(window, 2, 1, Point(x, y, z), .1, 100, out var result),
                "oriented portal admits a front-side eye");
            return result;
        }

        var center = Eye(0, 0, -2);
        var leaned = Eye(.3, .2, -1.5);
        check(Near(center.Projection[0, 2], 0) && Near(center.Projection[1, 2], 0), "centered frustum is symmetric");
        check(Near(leaned.Projection[0, 2], -.3) && Near(leaned.Projection[1, 2], -.4),
            "lateral and vertical head motion shift the frustum");
        check(Near(center.Projection[0, 0], 2) && Near(leaned.Projection[0, 0], 1.5) &&
            Near(leaned.Projection[1, 1], 3), "approaching the portal expands its angular extent");
        var left = Eye(-.032, .1, -2);
        var right = Eye(.032, .1, -2);
        foreach (var eye in new[] { left, right, leaned })
        {
            var lower = Project(eye, Point(-1, -.5, 0));
            var upper = Project(eye, Point(1, .5, 0));
            var plane = Project(eye, Point(.4, .25, 0));
            check(Near(lower.X, -1) && Near(lower.Y, -1) && Near(upper.X, 1) && Near(upper.Y, 1) &&
                Near(plane.X, .4) && Near(plane.Y, .5), "window corners and all plane points converge for both eyes");
        }
        check(Project(left, Point(0, 0, 1)).X < Project(right, Point(0, 0, 1)).X &&
              Project(left, Point(0, 0, -1)).X > Project(right, Point(0, 0, -1)).X,
              "disparity changes sign across the window plane");
        check(!PortalModeProjection.TryCreate(window, 2, 1, Point(0, 0, .1), .1, 100, out _) &&
              !PortalModeProjection.TryCreate(window, 2, 1, Point(0, 0, -.0001), .1, 100, out _) &&
              !PortalModeProjection.TryCreate(window, 0, 1, Point(0, 0, -2), .1, 100, out _) &&
              !PortalModeProjection.TryCreate(window, 2, 1, Point(0, 0, -2), double.NaN, 100, out _),
              "crossed, near-plane, degenerate, and nonfinite inputs fail closed");
        var sample = Point(.2, .1, -2);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        bool valid = true;
        for (int i = 0; i < 1000; ++i)
            valid &= PortalModeProjection.TryCreate(window, 2, 1, sample, .1, 100, out _);
        check(valid && GC.GetAllocatedBytesForCurrentThread() == allocated, "steady portal projection allocates no managed memory");

        var start = new RigidPose(new Position(0, 1.6, 0), Orientation.Identity);
        var moved = new RigidPose(new Position(.3, 1.8, .5), Orientation.Yaw(.4));
        var locked = new PortalModeHost(2, 1, 2, false);
        var recentered = new PortalModeHost(2, 1, 2, true);
        locked.Track(start, 0);
        recentered.Track(start, 0);
        recentered.Track(moved, 0);
        check(Near(recentered.Window.Position.X, 0), "head movement alone does not move the window");
        locked.Track(moved, 1);
        recentered.Track(moved, 1);
        check(Near(locked.Window.Position.X, 0) &&
            Near(recentered.Window.Position.X, .3 + 2 * Math.Sin(.4)), "only recenter-on-command reanchors");
        locked.Recenter();
        recentered.Recenter();
        locked.Track(moved, 1);
        recentered.Track(start, 1);
        check(Near(locked.Window.Position.X, 0) && Near(recentered.Window.Position.X, 0),
            "Explicit XR recenter respects the selected window lock policy");
        recentered.Track(moved, 2);
        locked.Reset();
        locked.Track(moved, 1);
        check(Near(locked.Window.Position.X, recentered.Window.Position.X), "a new activation anchors at its first head pose");
        RestoreCamera(check, recentered, moved);
        ResumeOpenVr(check);
        WorldUi(check);
        check(SessionRoute.CameraPassRefusal(SessionRoute.OpenXr, true, false, true, true, false, portal: true) == "" &&
            SessionRoute.CameraPassRefusal(SessionRoute.OpenXr, true, false, true, true, false) != "",
            "The borrowed URP stack is available on OpenXR only in portal mode");
        DesktopRenderSuppressionChecks.PortalStack(check);
        var ortho = new Camera { enabled = true, orthographic = true, clearFlags = CameraClearFlags.SolidColor };
        ortho.gameObject.scene = new UnityEngine.SceneManagement.Scene { handle = 19, Valid = true, isLoaded = true };
        var cameras = new[] { ortho };
        check(CameraLifetime.Fallback(cameras, 1) == null && CameraLifetime.Fallback(cameras, 1, true) == ortho,
            "Only portal selection admits a 2D desktop scene");
        ortho.targetTexture = new RenderTexture();
        check(CameraLifetime.Fallback(cameras, 1, true) == null, "Portal excludes offscreen minimaps");
    }

    static void WorldUi(Action<bool,string> check)
    {
        var portal = new PortalModeHost(2, 1, 2, false);
        var start = new RigidPose(new Position(0, 0, 0), Orientation.Identity);
        portal.Track(start, 0);
        var authored = Matrix4x4.Frustum(-.08f, .08f, -.05f, .05f, .1f, 100);
        Camera Desktop(int mask, float depth)
        {
            var camera = new Camera { enabled = true, cullingMask = mask, depth = depth, rect = new Rect(0,0,1,1),
                nearClipPlane = .1f, farClipPlane = 100, clearFlags = CameraClearFlags.Depth, projectionMatrix = authored };
            camera.gameObject.scene = new UnityEngine.SceneManagement.Scene { handle = 14, Valid = true, isLoaded = true };
            return camera;
        }
        var scene = Desktop(~32, -1);
        var ui = Desktop(32, 3);
        var world = new Canvas { renderMode = RenderMode.WorldSpace };
        world.gameObject.layer = 5;
        var cameras = Camera.DesktopCameras;
        var active = RenderTexture.active;
        Canvas.Instances.Add(world);
        try
        {
            using (var scope = new OverlayCanvasScope(scene, 1, 2, false, 2, false, null, false,
                0, UiPanelClipping.None, null, screenCameraCanvases: true, portalHeightMeters: 1))
                check(scope.PortalWorldUi && !scope.HasUi, "Portal detects world UI without borrowing any canvas");
            Camera.DesktopCameras = new[] { scene, ui, Desktop(32, 4) };
            check(portal.Ui.Find(scene) == null, "Multiple UI cameras are ambiguous");
            Camera.DesktopCameras = new[] { scene, ui };
            scene.cullingMask = -1;
            check(portal.Ui.Find(scene) == null, "Never render the same UI layer twice");
            scene.cullingMask = ~32;
            ui.targetTexture = new RenderTexture();
            check(portal.Ui.Find(scene) == null, "Exclude offscreen UI");
            ui.targetTexture = null;
            ui.clearFlags = CameraClearFlags.SolidColor;
            check(portal.Ui.Find(scene) == null, "UI may not erase scene color");
            ui.clearFlags = CameraClearFlags.Depth;
            check(portal.Ui.Find(scene) == ui, "Select only a later depth-only UI camera");
            double distance = PortalUiCamera.Distance(authored, 2, 1);
            check(Near(distance, 1), "Desktop height limits the virtual camera distance on wider portals");
            var projection = authored;
            projection[0,0] = (float)distance;
            var target = new RenderTexture();
            int draws = 0;
            foreach (var offset in new[]{ -.032, .032 })
            {
                var head = new RigidPose(new Position(.1, .2, .4), Orientation.Identity);
                portal.TryEye(head, new RigidPose(new Position(offset, 0, 0), Orientation.Identity), .1, 100, out var original);
                check(portal.FitEye(original, distance, scene, out var fitted) && Near(fitted.Pose.Position.Z, .2) &&
                    Near(fitted.Pose.Position.X, .1 + offset) && Near(fitted.Projection[0,0], .8) &&
                    Near(Project(fitted, new Position(.25, 0, distance)).X, .25) && Near(portal.Window.Position.Z, 2),
                    "FOV fit keeps virtual convergence, stereo baseline and physical portal placement");
                ui.RenderAction = () => {
                    Camera.onPreRender?.Invoke(ui);
                    ++draws;
                    check(ui.targetTexture == target && ui.projectionMatrix[0,0] == 1 && ui.projectionMatrix[0,2] == 0,
                        "Each eye receives the same uncropped desktop UI projection");
                };
                portal.Ui.Render(scene, ui, projection, target, CameraCurrentScope.Disabled);
            }
            ui.RenderAction = () => { RenderTexture.active = target; throw new Exception("UI render fault"); };
            bool failed = false;
            try { portal.Ui.Render(scene, ui, projection, target, CameraCurrentScope.Disabled); }
            catch (Exception error) when (error.Message == "UI render fault") { failed = true; }
            check(failed && draws == 2 && ui.targetTexture == null && RenderTexture.active == active &&
                UnityValue.ExactFiniteMatrixEqual(authored, ui.projectionMatrix) && ui.AutomaticCulling,
                "World UI camera and render state restore after both eyes and callback faults");
        }
        finally
        {
            Camera.DesktopCameras = cameras;
            Canvas.Instances.Remove(world);
            RenderTexture.active = active;
        }
    }

    static void ResumeOpenVr(Action<bool, string> check)
    {
        const int focus = (int)EVRCompositorError.DoNotHaveFocus;
        check(PortalOpenVrTracking.FocusLost(focus, focus, 0) && PortalOpenVrTracking.FocusLost(focus, 0, focus) &&
            PortalOpenVrTracking.FocusLost(focus, focus, focus) &&
            !PortalOpenVrTracking.FocusLost(focus, focus, (int)EVRCompositorError.InvalidTexture) &&
            !PortalOpenVrTracking.FocusLost(-1, focus, focus), "Only uncomplicated compositor focus loss is retryable");
        var basis = new HmdMatrix34_t { m0 = 1, m5 = 1, m10 = 1 };
        var damaged = basis;
        damaged.m11 = float.NaN;
        check(PortalOpenVrTracking.Valid(basis) && !PortalOpenVrTracking.Valid(default) &&
            !PortalOpenVrTracking.Valid(damaged), "Portal rejects zero-filled and nonfinite tracking transforms");
        var portal = new PortalModeHost(2, 1, 2, false);
        var gate = portal.Tracking;
        var initial = new RigidPose(new Position(0, 1.6, 0), Orientation.Identity);
        var jump = new RigidPose(new Position(0, 1.6, 1.95), Orientation.Identity);
        var leaned = new RigidPose(new Position(.15, 1.6, .1), Orientation.Yaw(.15));
        check(gate.Accept(portal, initial, basis), "First clean portal pose needs no dashboard delay");
        portal.Track(initial, 0);
        gate.Pause();
        check(!gate.Accept(portal, jump, basis) && !gate.Accept(portal, leaned, basis) &&
            !gate.Accept(portal, leaned, basis) && gate.Accept(portal, leaned, basis),
            "Dashboard dismissal discards a near-plane outlier and requires three coherent poses");
        portal.Track(leaned, 0);
        check(Near(portal.Window.Position.X, 0) && Near(portal.Window.Position.Z, 2),
            "Closing the dashboard while leaning does not drag the portal");
        // Check the first accepted pair, before a later frame can hide bad stereo.
        var menuPoint = new Position(-.4, 1.75, 2);
        for (int cycle = 0; cycle < 3; cycle++)
        {
            if (cycle > 0)
            {
                gate.Pause();
                check(!gate.Accept(portal, jump, basis) && !gate.Accept(portal, leaned, basis) &&
                    !gate.Accept(portal, leaned, basis) && gate.Accept(portal, leaned, basis),
                    "Repeated dashboard interruptions discard transient tracking poses");
                portal.Track(leaned, 0);
            }
            foreach (double offset in new[] { -.033, .033 })
            {
                check(portal.TryEye(leaned, new RigidPose(new Position(offset, 0, 0), Orientation.Identity),
                    .1, 100, out var resumed), "First resumed eye has a valid frustum");
                var uv = Project(resumed, menuPoint);
                check(Near(uv.X, -.4) && Near(uv.Y, .3) &&
                    Near(resumed.Projection[0, 0], 1.9 + Math.Sin(.15) * offset),
                    "First resumed menu converges at its original depth for each eye");
            }
        }
        check(!gate.Accept(portal, jump, basis) && !gate.Accept(portal, initial, basis) &&
            !gate.Accept(portal, initial, basis) && gate.Accept(portal, initial, basis),
            "Unannounced headset-local discontinuity is also rejected");
        var changed = new HmdMatrix34_t { m2 = -1, m3 = 3, m5 = 1, m8 = 1 };
        var rotated = new RigidPose(new Position(3, 1.6, 0), Orientation.Yaw(Math.PI / 2));
        check(!gate.Accept(portal, rotated, changed) && !gate.Accept(portal, rotated, changed) &&
            gate.Accept(portal, rotated, changed) && Near(portal.Window.Position.X, 5) && Near(portal.Window.Position.Z, 0),
            "A confirmed standing-space change preserves the portal in physical coordinates");
        check(portal.TryEye(rotated, new RigidPose(new Position(.032, 0, 0), Orientation.Identity), .1, 100, out var eye) &&
            Near(eye.Projection[0, 2], -.032) && Near(portal.GameEye(initial, eye, 1).Position.X, .032),
            "Window and virtual viewer share the corrected origin, preserving binocular disparity");
        gate.Pause();
        portal.Reset();
        check(gate.Accept(portal, initial, basis), "A new activation does not inherit stale tracking state");
    }

    static void RestoreCamera(Action<bool, string> check, PortalModeHost portal, RigidPose head)
    {
        var desktop = new RenderTexture();
        var source = new RenderTexture();
        var camera = new Camera {
            targetTexture = desktop, rect = new Rect(.1f, .2f, .8f, .7f), useOcclusionCulling = true,
            projectionMatrix = new Matrix4x4 { Marker = 19 }, worldToCameraMatrix = new Matrix4x4 { Marker = 23 },
            cullingMatrix = new Matrix4x4 { Marker = 29 }
        };
        var originalPosition = new Vector3(3, 4, 5);
        var originalRotation = new Quaternion(0, 0, 0, 1);
        camera.transform.position = originalPosition;
        camera.transform.rotation = originalRotation;
        var previous = RenderTexture.active;
        RenderTexture.active = desktop;
        try
        {
            var eyeToHead = new RigidPose(new Position(.032, 0, 0), Orientation.Identity);
            check(portal.TryEye(head, eyeToHead, .1, 100, out var eye), "portal host computes the tracked right eye");
            foreach (bool fail in new[] { false, true })
            {
                camera.RenderAction = () =>
                {
                    check(camera.targetTexture == source && camera.rect.Equals(new Rect(0, 0, 1, 1)) &&
                        camera.AutomaticCulling && camera.AutomaticView && !camera.useOcclusionCulling &&
                        Near(camera.transform.position.x, 3.064) && Near(camera.transform.position.z, 5) &&
                        Near(camera.projectionMatrix[0, 2], -.032), "borrowed camera renders the scaled off-axis eye");
                    RenderTexture.active = source;
                    if (fail) throw new InvalidOperationException("portal render fault");
                };
                bool caught = false;
                try { portal.RenderEye(camera, source, eye, 2, CameraCurrentScope.Disabled); }
                catch (InvalidOperationException error) when (error.Message == "portal render fault") { caught = true; }
                check(caught == fail && camera.targetTexture == desktop && RenderTexture.active == desktop &&
                    camera.rect.Equals(new Rect(.1f, .2f, .8f, .7f)) && camera.useOcclusionCulling &&
                    camera.transform.position.Equals(originalPosition) && camera.transform.rotation.Equals(originalRotation) &&
                    camera.projectionMatrix[0] == 19 && camera.worldToCameraMatrix[0] == 23 && camera.cullingMatrix[0] == 29,
                    "portal camera and render target restore after success and failure");
            }
        }
        finally { RenderTexture.active = previous; }
    }

    static Position Project(PortalModeProjection.Eye eye, Position point)
    {
        var local = eye.Pose.Rotation.Inverse().Rotate(point - eye.Pose.Position);
        var matrix = eye.Projection;
        return new Position(matrix[0, 0] * local.X / local.Z - matrix[0, 2],
            matrix[1, 1] * local.Y / local.Z - matrix[1, 2], 0);
    }

    static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 1e-6;
}
