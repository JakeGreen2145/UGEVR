using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using Ugevr;
using Xr = Ugevr.OpenXRD3D11Handoff;

class OpenXRStereoContract
{
    static void Near(double actual, double expected)
    {
        if (!(Math.Abs(actual - expected) < 1e-6))
            throw new Exception("Expected " + expected + ", got " + actual);
    }

    static void Vector(Position p, double x, double y, double z)
    {
        Near(p.X, x); Near(p.Y, y); Near(p.Z, z);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new Exception("Invalid input accepted");
    }

    static readonly Position Forward = new Position(0, 0, 1);
    static readonly Position Up = new Position(0, 1, 0);
    static readonly RigidPose Identity = new RigidPose(new Position(), Orientation.Identity);

    static Xr.Eye View(double left, double right, double down, double up)
    {
        return new Xr.Eye {
            Qw = 1, AngleLeft = (float)Math.Atan(left), AngleRight = (float)Math.Atan(right),
            AngleDown = (float)Math.Atan(down), AngleUp = (float)Math.Atan(up)
        };
    }

    static void SpaceWarp()
    {
        if (OpenXRSpaceWarp.Enabled(false, null) || OpenXRSpaceWarp.Enabled(true, "0") ||
            !OpenXRSpaceWarp.Enabled(false, "1") || !OpenXRSpaceWarp.Enabled(true, null) ||
            OpenXRSpaceWarp.Enabled(true, "unknown")) throw new Exception("Warp override");
        Near(System.Runtime.InteropServices.Marshal.SizeOf(typeof(WarpSample)), 32);
        var warp = new OpenXRSpaceWarp();
        var origin = new TrackingOrigin();
        var pose = new RigidPose(new Position(1, 2, 3), Orientation.Yaw(Math.PI / 2));
        Near(warp.Sample(pose, origin, 2, true, 1, 1, true).Continuity, 1);
        var stationary = warp.Sample(pose, origin, 2, true, 1, 2, true);
        Near(stationary.Continuity, 2);
        Near(stationary.Qw, 1); Near(stationary.X, 0); Near(stationary.Y, 0); Near(stationary.Z, 0);
        var moved = new RigidPose(new Position(1.4, 2.2, 3), Orientation.Yaw(Math.PI / 2 + .2));
        var delta = warp.Sample(moved, origin, 2, true, 1, 3, true);
        Near(delta.X, 0); Near(delta.Y, .1); Near(delta.Z, -.2);
        Near(delta.Qy, -Math.Sin(.1)); Near(delta.Qw, Math.Cos(.1));
        Near(warp.Sample(moved, origin, 2, true, 2, 4, true).Continuity, 1);
        Near(warp.Sample(moved, origin, 2, true, 2, 6, true).Continuity, 1);
        Near(warp.Sample(moved, origin, 2, true, 2, 7, false).Continuity, 0);
        Near(warp.Sample(moved, origin, 2, true, 2, 8, true).Continuity, 1);
        origin.RecenterPosition(new Position(0, 1, 0));
        Near(warp.Sample(moved, origin, 2, true, 2, 9, true).Continuity, 1);
    }

    static void KnownPair()
    {
        var p = new Xr.Prediction {
            Id = new Xr.Frame { Generation = 0x100000001, Number = 0x200000002, DisplayTime = 0x300000003 },
            Width = 1234, Height = 567,
            Left = View(-1.5, .75, -.5, 1), Right = View(-.8, 1.2, -1.25, .25)
        };
        // Facing Unity +X, left eye on +Z. Opposite quaternion signs describe the same yaw.
        p.Left.X = p.Right.X = 1;
        p.Left.Y = p.Right.Y = 2;
        p.Left.Z = -3.032f; p.Right.Z = -2.968f;
        p.Left.Qy = p.Right.Qw = -.70710678f;
        p.Left.Qw = p.Right.Qy = .70710678f;
        var pair = new OpenXRStereo(p);
        p = new Xr.Prediction();
        if (pair.Id.Generation != 0x100000001 || pair.Id.Number != 0x200000002 ||
            pair.Id.DisplayTime != 0x300000003 || pair.Width != 1234 || pair.Height != 567)
            throw new Exception("Prediction identity lost");
        Vector(pair.Head.Position, 1, 2, 3);
        Vector(pair.Head.Rotation.Rotate(Forward), 1, 0, 0);
        Vector(pair.Left.EyeToHead.Position, -.032, 0, 0);
        Vector(pair.Right.EyeToHead.Position, .032, 0, 0);
        var l = pair[0].Frustum(.2, 80);
        Near(l.Left, -.3); Near(l.Right, .15); Near(l.Bottom, -.1); Near(l.Top, .2);
        Near(l.Near, .2); Near(l.Far, 80);
        var r = pair[1].Frustum(.4, 90);
        Near(r.Left, -.32); Near(r.Right, .48); Near(r.Bottom, -.5); Near(r.Top, .1);
        Near(pair.Left.Frustum(1, 2).Left, -1.5);

        var origin = new TrackingOrigin();
        origin.Recenter("true", pair.Head);
        Vector(pair.ComposeEye(0, Identity, origin, 1, true).Position, -.032, 0, 0);
        origin.RecenterPosition(new Position(0, 1, 1));
        origin.Offset = CameraOffset.Parse("custom:100,200,300");
        var anchor = new RigidPose(new Position(10, 20, 30), new Orientation(0, 0, 1, 1));
        // Undo yaw, then scale, add local offset and optionally roll the game basis 90 degrees.
        var tilted = pair.ComposeEye(0, anchor, origin, 2, true);
        Vector(tilted.Position, 7.6, 16.136, 32.6);
        Vector(tilted.Rotation.Rotate(Up), -1, 0, 0);
        var upright = pair.ComposeEye(1, anchor, origin, 2, false);
        Vector(upright.Position, 6.264, 22.4, 32.6);
        Vector(upright.Rotation.Rotate(Up), 0, 1, 0);
        Reject(() => pair.ComposeEye(2, anchor, origin, 1, false));
        Reject(() => pair.ComposeEye(0, anchor, origin, 0, false));
        Reject(() => pair.Left.Frustum(.2, .2));
    }

    static void MixedAxes()
    {
        var eye = View(-1, 1, -1, 1);
        var p = new Xr.Prediction { Left = eye, Right = eye };
        // XR cyclic rotation X -> Y -> Z -> X on only one side.
        p.Right.Qx = p.Right.Qy = p.Right.Qz = p.Right.Qw = .5f;
        p.Right.Y = .02f; p.Right.Z = -.03f;
        var pair = new OpenXRStereo(p);
        var right = pair.ComposeEye(1, Identity, new TrackingOrigin(), 1, true);
        Vector(right.Position, 0, .02, .03);
        Vector(right.Rotation.Rotate(Forward), -1, 0, 0);
        Vector(right.Rotation.Rotate(Up), 0, 0, -1);
        Vector(pair.ComposeEye(0, Identity, new TrackingOrigin(), 1, true).Rotation.Rotate(Forward), 0, 0, 1);
        p.Right = eye; p.Right.Qw = 0;
        Reject(() => new OpenXRStereo(p));
        p.Right = eye; p.Right.Qz = float.NaN;
        Reject(() => new OpenXRStereo(p));
        p.Right = eye; p.Left.Z = float.PositiveInfinity;
        Reject(() => new OpenXRStereo(p));
        p.Left = eye; p.Left.AngleDown = eye.AngleUp;
        Reject(() => new OpenXRStereo(p));
        p.Left = eye; p.Right.AngleRight = 4;
        Reject(() => new OpenXRStereo(p));
        p.Right.AngleRight = float.NaN;
        Reject(() => new OpenXRStereo(p));
    }

    public class Profile
    {
        public double[][] eyeToHead { get; set; }
        public Dictionary<string, double>[] projectionRaw { get; set; }
    }

    static Xr.Eye ProfileView(Profile profile, int side)
    {
        var m = profile.eyeToHead[side];
        var f = profile.projectionRaw[side];
        var eye = View(f["left"], f["right"], f["top"], f["bottom"]);
        eye.X = (float)m[3]; eye.Y = (float)m[7]; eye.Z = (float)m[11];
        double halfYaw = Math.Atan2(m[2], m[0]) / 2;
        eye.Qy = (float)Math.Sin(halfYaw); eye.Qw = (float)Math.Cos(halfYaw);
        return eye;
    }

    static void Main(string[] args)
    {
        SpaceWarp();
        KnownPair();
        MixedAxes();
        var profiles = new JavaScriptSerializer().Deserialize<Dictionary<string, Profile>>(File.ReadAllText(args[0]));
        foreach (string name in new[] { "quest3", "quest2", "quest3s", "index", "frame" })
        {
            var profile = profiles[name];
            var pair = new OpenXRStereo(new Xr.Prediction {
                Left = ProfileView(profile, 0), Right = ProfileView(profile, 1)
            });
            Vector(pair.Head.Rotation.Rotate(Forward), 0, 0, 1);
            for (int i = 0; i < 2; ++i)
            {
                var m = profile.eyeToHead[i];
                var pose = pair.ComposeEye(i, Identity, new TrackingOrigin(), 10, true);
                Vector(pose.Position, 10*m[3], 10*m[7], -10*m[11]);
                Vector(pose.Rotation.Rotate(Forward), -m[2], -m[6], m[10]);
                Vector(pair[i].EyeToHead.Rotation.Rotate(Forward), -m[2], -m[6], m[10]);
                var f = profile.projectionRaw[i];
                var bounds = pair[i].Frustum(1, 2);
                Near(bounds.Left, f["left"]); Near(bounds.Right, f["right"]);
                Near(bounds.Bottom, f["top"]); Near(bounds.Top, f["bottom"]);
            }
            Console.WriteLine(name + " passed");
        }
        Console.WriteLine("Managed OpenXR stereo checks passed");
    }
}
