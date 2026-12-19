using Ugevr;
using UnityEngine;
using Position3 = System.Numerics.Vector3;

static class MountedStereoChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static void CheckPosition(Camera camera, Position3 expected)
    {
        var p = camera.transform.position;
        Check(Position3.Distance(new(p.x, p.y, p.z), expected) < .0001f, "independently predicted eye position");
    }

    static void CheckForward(Camera camera, Position3 expected)
    {
        var q = camera.transform.rotation;
        var rotation = new System.Numerics.Quaternion(q.x, q.y, q.z, q.w);
        var forward = Position3.Transform(Position3.UnitZ, rotation);
        Check(Position3.Distance(forward, expected) < .0001f, "independently predicted eye orientation");
    }

    sealed class RenderCamera
    {
        public readonly GameObject Root = new("RenderRig");
        public readonly Camera Camera;
        public readonly GameObject[] Roots;
        public readonly AuthoringBrowser Browser = new(Thread.CurrentThread, true);
        public readonly AuthoringSelector Selector = new("MountRoom", new[] { "RenderRig", "View" },
            typeof(Camera).AssemblyQualifiedName);
        public readonly AuthoringHandle Handle;

        public RenderCamera()
        {
            Root.transform.LocalPosition = new(1, 2, 3);
            var cameraObject = new GameObject("View", Root);
            Camera = new Camera { gameObject = cameraObject };
            cameraObject.Attached.Add(Camera);
            Camera.transform.LocalPosition = new(3, 2, 1);
            Roots = new[] { Root };
            Check(Browser.Resolve(Roots, Selector, out Handle) == AuthoringStatus.Unique, "approved render camera");
        }

        public (Vector3, Quaternion, bool) Pose => (Camera.transform.localPosition,
            Camera.transform.localRotation, Camera.transform.hasChanged);
    }

    public static void CheckBone(CameraMount mount, GameObject[] roots,
        RigidPose head, RigidPose left, RigidPose right, TrackingOrigin origin)
    {
        var render = new RenderCamera();
        var baseline = render.Pose;
        int draws = 0;
        Check(mount.TryRenderStereo(roots, render.Browser, render.Roots, render.Handle, 1, 1, true,
              head, left, right, origin, 2, true, (camera, eye) =>
              {
                  Check(ReferenceEquals(camera, render.Camera) && eye == draws++, "exact camera, left then right");
                  CheckPosition(camera, eye == 0 ? new(10.05f, 22.4f, 36.4f) : new(9.55f, 22.4f, 36.4f));
                  CheckForward(camera, eye == 0 ? Position3.UnitY : -Position3.UnitZ);
              }) && draws == 2 && render.Pose == baseline, "bone pair restores the original local pose and flag");
    }

    public static void CheckObject(CameraMount mount, GameObject[] roots,
        RigidPose head, RigidPose left, RigidPose right, TrackingOrigin origin)
    {
        var render = new RenderCamera();
        var baseline = render.Pose;
        Action<Camera, int> forbidden = (_, _) => throw new Exception("unexpected draw");
        bool Draw(long frame, Action<Camera, int> draw) => mount.TryRenderStereo(roots, render.Browser,
            render.Roots, render.Handle, frame, frame, true, head, left, right, origin, 2, true, draw);
        void Renew()
        {
            Check(mount.ResolveTarget(roots, out var candidate) == AuthoringStatus.Unique &&
                  mount.TryAttach(roots, candidate), "renew explicit mount approval");
        }

        render.Camera.enabled = true;
        Check(!Draw(7, forbidden) && render.Camera.transform.PoseWrites == 0, "enabled camera refused");
        render.Camera.enabled = false;
        int draws = 0;
        Check(Draw(7, (camera, eye) =>
        {
            Check(eye == draws++ && !Draw(8, forbidden), "coherent pair and nested refusal");
            CheckPosition(camera, eye == 0 ? new(26.4f, 29.95f, 37.6f) : new(26.4f, 30.45f, 37.6f));
            CheckForward(camera, eye == 0 ? -Position3.UnitZ : -Position3.UnitX);
        }) && draws == 2 && render.Pose == baseline && !Draw(7, forbidden), "object pair restored once");

        var fault = new ApplicationException("first draw failed");
        try
        {
            Draw(8, (_, eye) => { Check(eye == 0, "stop before right eye"); throw fault; });
            throw new Exception("draw fault lost");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, fault)) { }
        Check(render.Pose == baseline && !Draw(9, forbidden), "draw fault restored and detached");

        Renew();
        var setter = new ApplicationException("setter failed after moving");
        render.Camera.transform.AfterWorldWrite = () => throw setter;
        try
        {
            Draw(9, forbidden);
            throw new Exception("setter failure lost");
        }
        catch (ApplicationException error) when (ReferenceEquals(error, setter)) { }
        render.Camera.transform.AfterWorldWrite = null;
        Check(render.Pose == baseline && !Draw(10, forbidden), "partial camera setter restored and detached");

        Renew();
        try
        {
            Draw(10, (_, eye) =>
            {
                Check(eye == 0, "stale camera skips second eye");
                render.Root.scene = new("MountRoom", 8);
            });
            throw new Exception("camera scope change accepted");
        }
        catch (InvalidOperationException error) when
            (error.Message == "Mounted stereo target changed during the draw. Discard the pair.") { }
        Check(render.Pose == baseline && !Draw(11, forbidden), "old camera restored, stale handle refused");

        var replacement = new RenderCamera();
        var replacementBaseline = replacement.Pose;
        Renew();
        int writes = replacement.Camera.transform.PoseWrites;
        Check(!mount.TryRenderStereo(roots, replacement.Browser, replacement.Roots, render.Handle, 11, 11, true,
              head, left, right, origin, 2, true, forbidden) && replacement.Camera.transform.PoseWrites == writes,
              "replacement camera cannot inherit approval");
        var foreign = new Vector3(20, 21, 22);
        try
        {
            mount.TryRenderStereo(roots, replacement.Browser, replacement.Roots, replacement.Handle, 11, 11, true,
                head, left, right, origin, 2, true, (camera, eye) =>
                {
                    if (eye == 0) return;
                    camera.transform.localPosition = foreign;
                    throw fault;
                });
            throw new Exception("foreign camera pose was not reported");
        }
        catch (CameraMountRestorationException error)
        {
            Check(ReferenceEquals(error.Operation, fault) && error.Restoration.Message.Contains("owned_eye"),
                "draw and guarded restoration failures both retained");
        }
        Check(replacement.Camera.transform.localPosition == foreign && render.Pose == baseline &&
              replacement.Pose != replacementBaseline, "foreign replacement pose preserved, old camera untouched");

        Renew();
        var newBaseline = replacement.Pose;
        try
        {
            mount.TryRenderStereo(roots, replacement.Browser, replacement.Roots, replacement.Handle, 12, 12, true,
                head, left, right, origin, 2, true, (_, eye) =>
                {
                    Check(eye == 0, "stale anchor skips second eye");
                    roots[0].scene = new("MountRoom", 9);
                });
            throw new Exception("anchor scene change accepted");
        }
        catch (InvalidOperationException error) when
            (error.Message == "Mounted stereo target changed during the draw. Discard the pair.") { }
        Check(replacement.Pose == newBaseline && !mount.TryRenderStereo(roots, replacement.Browser,
              replacement.Roots, replacement.Handle, 13, 13, true, head, left, right, origin, 2, true, forbidden),
              "camera restored and old anchor approval retired");
    }
}
