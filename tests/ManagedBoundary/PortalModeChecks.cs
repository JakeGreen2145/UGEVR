using System;
using Ugevr;
using UnityEngine;

internal static class PortalModeChecks
{
    internal static void Run(Action<bool, string> check)
    {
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
        locked.Reset();
        locked.Track(moved, 1);
        check(Near(locked.Window.Position.X, recentered.Window.Position.X), "a new activation anchors at its first head pose");
        RestoreCamera(check, recentered, moved);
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
