using System;
using Ugevr;
using UnityEngine;
using static NativeInputFixtures;

static class Universal6DofInteractionChecks
{
    sealed class Sink : INativeInputHapticsSink
    {
        internal int Count;
        internal bool Right;
        internal float Amplitude, Seconds;
        public void EmitPulse(bool right, float amplitude, float seconds, float hz)
        {
            ++Count;
            Right = right;
            Amplitude = amplitude;
            Seconds = seconds;
        }
        public void StopAll() {}
    }

    static readonly Quaternion Identity = new Quaternion(0, 0, 0, 1);
    static Vector3 Z(float z) => new Vector3(0, 0, z);
    static Bounds Box(float center, float size) => new Bounds { center = Z(center), size = new Vector3(size, size, size) };

    static MeshRenderer MeshAt(GameObject obj, float z, float size)
    {
        var renderer = new MeshRenderer { gameObject = obj, bounds = Box(z, size), sharedMaterial = new Material() };
        obj.AdditionalComponents = new Component[] { renderer, new MeshFilter { gameObject = obj, sharedMesh = new Mesh() } };
        return renderer;
    }

    static void Surfaces(Action<bool, string> check)
    {
        var resolver = new VisibleSurfaceResolver();
        var wall = new Collider { bounds = Box(3, 5) };
        var trigger = new Collider { bounds = Box(3, 4) };
        var mesh = MeshAt(trigger.gameObject, 3, 1);
        var ray = new Ray { direction = Z(1) };
        check(float.IsPositiveInfinity(resolver.RayDistance(wall, ray, .5f, -1, 0)), "Invisible wall skipped");
        check(resolver.RayDistance(trigger, ray, 1, -1, 0) == 2.5f, "Snap oversized trigger to visible box");
        check(resolver.RayDistance(trigger, ray, 2.7f, -1, 0) == 2.7f, "Preserve actual mesh hit inside its bounds");
        check(!resolver.Contact(trigger, Z(1), .05f, -1, 0, out _) &&
            resolver.Contact(trigger, Z(2.46f), .05f, -1, 0, out var point) && point.z == 2.5f,
            "Trigger shell doesn't count as hand contact");
        mesh.enabled = false;
        check(!resolver.Contact(trigger, Z(3), .05f, -1, 0, out _), "Cached renderer must still be enabled");
        mesh.enabled = true;
        mesh.sharedMaterial.Alpha = 0;
        check(float.IsPositiveInfinity(resolver.RayDistance(trigger, ray, 1, -1, 0)), "Transparent material skipped");
        mesh.sharedMaterial.Alpha = 1;
        check(float.IsPositiveInfinity(resolver.RayDistance(trigger, ray, 1, 2, 0)), "Culling mask respected");
        mesh.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
        check(!resolver.Contact(trigger, Z(3), .05f, -1, 0, out _), "Shadows alone are not a surface");
        mesh.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        ray.origin = new Vector3(.8f, 0, 0);
        check(float.IsPositiveInfinity(resolver.RayDistance(trigger, ray, 1, -1, 0)), "Ray beside mesh passes through");
        ray.origin = default;
        check(resolver.RayDistance(new TerrainCollider(), ray, 7, -1, 0) == 7, "Terrain doesn't require a Renderer");
        check(trigger.ComponentInventoryQueries == 1, "One inventory on repeated probes");
        MeshAt(wall.gameObject, 2, 1);
        check(float.IsPositiveInfinity(resolver.RayDistance(wall, ray, .5f, -1, 1)) &&
            resolver.RayDistance(wall, ray, .5f, -1, 2) == 1.5f, "Negative cache expires");
        for (int i = 0; i < VisibleSurfaceResolver.Capacity; ++i)
            resolver.RayDistance(new Collider(), ray, 0, -1, 2);
        resolver.RayDistance(wall, ray, .5f, -1, 2);
        check(wall.ComponentInventoryQueries == 3, "Oldest key evicted at fixed capacity");
        var replacement = new Collider { InstanceIdOverride = wall.GetInstanceID() };
        check(float.IsPositiveInfinity(resolver.RayDistance(replacement, ray, .5f, -1, 2)), "Recycled IDs never borrow old meshes");
    }

    static void Discovery(Action<bool, string> check, NativeInputRuntimeHost host)
    {
        var camera = new Camera();
        var eye = camera.transform;
        eye.rotation = Identity;
        Transform Child(string name, float z, float size)
        {
            var go = new GameObject(name);
            go.transform.localRotation = Identity;
            go.transform.SetParent(eye, false);
            MeshAt(go, z, size);
            return go.transform;
        }
        var ui = Child("panel", .4f, .5f);
        ui.gameObject.layer = 5;
        var rig = Child("avatar", .45f, .55f);
        var human = new Animator { gameObject = rig.gameObject, isHuman = true };
        rig.gameObject.AdditionalComponents = [..rig.gameObject.AdditionalComponents, human];
        var tool = Child("anonymous", .45f, .2f);
        tool.localPosition = Z(.11f);
        var animator = new Animator { gameObject = tool.gameObject, cullingMode = AnimatorCullingMode.CullCompletely };
        tool.gameObject.AdditionalComponents = [..tool.gameObject.AdditionalComponents, animator];
        eye.gameObject.HierarchyTransforms = [Child("Skybox", .45f, .55f), ui, rig, Child("body", .4f, 1.7f),
            Child("far", 3, .6f), Child("rear", -.3f, .5f), tool];
        var discovery = new AutoHeldObjectDiscovery();
        check(!discovery.Select(camera, false, 1, 1), "Authored override prevents discovery");
        check(discovery.Select(camera, true, 1, 1) == tool && animator.cullingMode == AnimatorCullingMode.AlwaysAnimate,
            "Near unnamed mesh preferred over UI, sky, body, humanoid and distant geometry");
        var aim = new RigidPose(new Position(2, 0, 1), Orientation.Identity);
        var first = discovery.Follow(aim, 1);
        aim.Position.X = 3;
        var second = discovery.Follow(aim, 1.01);
        check(second.Position.X > 2 && second.Position.X < 3 && host.ApplyWorldAim(tool, second) &&
            tool.localPosition.x > 2, "Smooth world pose drives existing transactional mount");
        discovery.Release();
        host.Tick(.01f, false, 0);
        check(animator.cullingMode == AnimatorCullingMode.CullCompletely && tool.localPosition == Z(.11f) &&
            tool.localRotation == Identity, "Suspension restores animator and original camera-local pose");
        host.Tick(.01f, true, 0);
        var selected = discovery.Select(camera, true, 1, 2);
        check(host.ApplyWorldAim(selected, discovery.Follow(aim, 2)), "Rebind after suspension");
        var nextCamera = new Camera();
        check(!discovery.Select(nextCamera, true, 1, 2.1) && host.SetWeaponMountTarget(null) &&
            tool.localPosition == Z(.11f) && animator.cullingMode == AnimatorCullingMode.CullCompletely,
            "Scene camera replacement releases pose and liveness");
        discovery.Select(camera, true, 1, 3);
        tool.Destroyed = true;
        tool.gameObject.activeInHierarchy = false;
        check(!discovery.Select(camera, true, 1, 3.1) && animator.cullingMode == AnimatorCullingMode.CullCompletely,
            "Destroyed branch releases surviving animators");
    }

    static void Contacts(Action<bool, string> check, NativeInputRuntimeHost host, Sink output)
    {
        var world = new UniversalWorldInteraction();
        var camera = new Camera();
        var button = new Collider { bounds = Box(3, 4) };
        MeshAt(button.gameObject, 3, 1);
        var wall = new Collider();
        var scene = new PhysicsScene { Contacts = [wall, button],
            Rays = [new RaycastHit { collider = button, distance = 1 }, new RaycastHit { collider = wall, distance = .3f }] };
        var ray = new Ray { direction = Z(1) };
        var hand = world.Right;
        UniversalWorldInteraction.Hit Probe() => world.Touch(scene, camera, null, Z(2.49f), .045f, 1, hand.Hover);
        var hit = Probe();
        check(hit.Target == button.gameObject && world.Aim(scene, camera, null, ray, 10, 1).Point.z == 2.5f,
            "Unordered query skips invisible foreground");
        check(!world.Touch(scene, camera, button.gameObject.transform, Z(2.49f), .045f, 1, null).Target,
            "Ignore the player's own hierarchy");
        var full = new PhysicsScene { Rays = new RaycastHit[48], Contacts = new Collider[32] };
        full.Rays[0] = scene.Rays[0];
        full.Contacts[0] = button;
        check(!world.Aim(full, camera, null, ray, 10, 1).Target &&
            !world.Touch(full, camera, null, Z(2.49f), .045f, 1, null).Target, "Saturated queries abstain");
        int downs = 0, ups = 0;
        InteractionScene.Message = (obj, name) => { if (name == "OnMouseDown") ++downs; else if (name == "OnMouseUp") ++ups; };
        try
        {
            hand.Process(hit, host, false, 1);
            check(hand.Hover == button.gameObject && downs == 1 && ups == 1 && output.Count == 1 &&
                output.Right && output.Amplitude == .22f && output.Seconds == .025f, "One click and bounded pulse on entry");
            for (int i = 0; i < 100; ++i) hand.Process(Probe(), host, false, 1.01);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 5000; ++i)
            {
                world.Aim(scene, camera, null, ray, 10, 1);
                hand.Process(Probe(), host, false, 1.5);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            check(allocated == 0 && output.Count == 1 && downs == 1, "Sustained contact and aim allocate zero and never repeat");
            hand.Process(default, host, false, 1.51);
            check(!hand.Hover, "Exit clears hover");
            hand.Process(hit, host, false, 1.52);
            hand.Process(default, host, false, 1.53);
            hand.Process(hit, host, false, 1.54);
            check(output.Count == 2 && downs == 2, "Contact chatter debounced");
            button.gameObject.Destroyed = true;
            hand.Process(hit, host, false, 2);
            check(ReferenceEquals(hand.Hover, null) && downs == 2, "Destroyed contact cleared without dispatch");
            hit.Target = new GameObject();
            var state = new NativeInputHandState { Trigger = 1, Grip = 1 };
            hand.Step(default, state, "trigger", 3, out _);
            check(!hand.Step(hit, state, "trigger", 3.1, out _), "Carried trigger does not click");
            hand.Step(hit, default, "trigger", 3.2, out _);
            check(hand.Step(hit, state, "trigger", 3.3, out _) && !hand.Step(hit, state, "trigger", 4, out _),
                "Trigger clicks on edge only");
            hand.Step(hit, default, "grip", 4.1, out _);
            check(hand.Step(hit, state, "grip", 4.2, out _), "Grip mapped independently");
            world.Clear();
            check(!hand.Hover && !hand.Step(hit, state, "off", 5, out _), "Default action never clicks");
            hand.Reset();
            check(!hand.Step(hit, state, "grip", 5.5, out _), "Tracking recovery requires an actual press");
            InteractionScene.Message = (obj, name) => { if (name == "OnMouseDown") obj.Destroyed = true; else ++ups; };
            UniversalWorldInteraction.Dispatch(hit);
            check(!hit.Target && ups == 2, "Mouse-down destruction prevents a stale mouse-up");
        }
        finally { InteractionScene.Message = null; }
    }

    public static void Run(Action<bool, string> check)
    {
        var modes = new RuntimeAutoDetect.Motion(new MotionSettings((_, fallback) => fallback));
        var defaults = modes.Resolve(false);
        check(!defaults.Enabled && defaults.AutoHeldAttachment && defaults.HandBumpInteraction &&
            defaults.VisibleSurfaceSnapping && defaults.HandBumpHaptics && defaults.HandBumpAction == "off",
            "Dormant aim, automatic discovery, no unsolicited clicks");
        var settings = new MotionSettings((key, fallback) => key switch {
            "Aim" => "right", "Haptics" => "true", "HandBumpAction" => "bump", _ => fallback });
        var explicitPath = new MotionSettings((key, fallback) => key switch {
            "Aim" => "right", "AimTarget" => "Arms/Rifle", _ => fallback });
        check(AutoHeldObjectDiscovery.Allowed(settings, false, false) &&
            !AutoHeldObjectDiscovery.Allowed(defaults, false, false) &&
            AutoHeldObjectDiscovery.Allowed(modes.Resolve(true), false, false) &&
            !AutoHeldObjectDiscovery.Allowed(settings, true, false) &&
            !AutoHeldObjectDiscovery.Allowed(settings, false, true) &&
            !AutoHeldObjectDiscovery.Allowed(explicitPath, false, false), "Explicit path, adapter and authoring win");
        check(new MotionSettings(settings, "head", "snap", 30, 90).HandBumpAction == "bump", "Stick reload preserves action");
        Surfaces(check);
        var source = new FakeControllerSource();
        var poses = new OpenXrSixDofPoseAdapter();
        var head = MakeYawPose(0, 1, 0, 0, 1);
        var left = MakeYawPose(-.3f, 1, -.4f, 0, 1);
        var right = MakeYawPose(.3f, 1, -.4f, 0, 1);
        poses.UpdatePoses(1, ref head, ref left, ref right);
        var output = new Sink();
        var mount = NativeInputWeaponMountConfig.DefaultRightHand();
        mount.RestoreLocalBaseline = true;
        var host = new NativeInputRuntimeHost(
            new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst },
            new NativeInputCoordinatorBridge(true, new RecordingTransport()),
            source,
            optionalHapticsRouter: new NativeInputHapticsRouter(true, output),
            optionalSixDofProvider: new NativeInputSixDofPoseProvider(true, poses),
            optionalWeaponMountController: new NativeInputWeaponMountController(true, mount));
        host.Motion = new MotionInput(settings);
        check(host.Start() && host.Tick(.01f, true, 0) && host.Motion.Admitted, "Admitted tracked hands");
        Discovery(check, host);
        Contacts(check, host, output);
        host.Shutdown("test");
    }
}
