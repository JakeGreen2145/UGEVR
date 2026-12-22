using System;
using Ugevr;
using UnityEngine;

static class NativeInputRuntimeHostWeaponMountChecks
{
    private sealed class FakeAbiTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public int ResetCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile) { Profile = profile; return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { SixDofFlags = ownership.Flags; return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics) { diagnostics.Profile = Profile; return 0; }
        public void Reset() { ResetCalls++; Profile = 0u; SixDofFlags = 0u; }
    }

    private sealed class FakeControllerSource : INativeInputControllerSource
    {
        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Right.Connected = 1u;
            return true;
        }
    }

    private static NativeInputHandPose MakePose(float x, float y, float z, ulong ts)
    {
        var p = new NativeInputHandPose();
        p.IsTracked = true;
        p.PoseValid = true;
        p.Position = new NativeInputVec3(x, y, z);
        p.Rotation = NativeInputQuat.Identity;
        p.TimestampNs = ts;
        return p;
    }

    public static void Run(Action<bool, string> assert)
    {
        var config = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var controllerSource = new FakeControllerSource();

        var xrAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakePose(0f, 1.6f, 0f, 100UL);
        var left = MakePose(-0.3f, 1.1f, 0.4f, 100UL);
        var right = MakePose(0.5f, 1.2f, 0.6f, 100UL);
        xrAdapter.UpdatePoses(100UL, ref hmd, ref left, ref right);

        var target = new Transform();
        target.position = new Vector3(10f, 20f, 30f);
        target.rotation = new Quaternion(0f, 0f, 0f, 1f);

        // 1. Disabled weapon mount controller: 0 B alloc and zero Transform mutations.
        var disabledMount = new NativeInputWeaponMountController(false, NativeInputWeaponMountConfig.DefaultRightHand());
        var hostDisabled = new NativeInputRuntimeHost(
            config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, xrAdapter),
            disabledMount, null, null);
        assert(hostDisabled.Start() && !hostDisabled.WeaponMountEnabled,
            "Host with disabled weapon mount reports WeaponMountEnabled=false");
        assert(hostDisabled.SetWeaponMountTarget(target), "SetWeaponMountTarget succeeds on disabled mount host");
        assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Warmup tick with disabled mount succeeds");

        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Disabled mount tick succeeds");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L && target.position.x == 10f && hostDisabled.WeaponMountDiagnostics.FramesApplied == 0UL,
            "Disabled weapon mount host allocates 0 B and applies 0 frames (got " + disabledAlloc + ")");
        hostDisabled.Shutdown("disabled_done");

        // 2. Active weapon mount host: 1,000 steady-state ticks allocate 0 B.
        var activeMount = new NativeInputWeaponMountController(true, NativeInputWeaponMountConfig.DefaultRightHand());
        var host = new NativeInputRuntimeHost(
            config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, xrAdapter),
            activeMount, null, null);
        assert(host.Start() && host.Active && host.WeaponMountEnabled && host.SetWeaponMountTarget(target),
            "Active weapon mount host starts with WeaponMountEnabled=true");
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            Math.Abs(target.position.x - 0.5f) < 1e-4f &&
            Math.Abs(target.position.y - 1.2f) < 1e-4f &&
            Math.Abs(target.position.z - 0.6f) < 1e-4f,
            "Active weapon mount host applies right-hand 6DOF pose to bound Transform");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(200 + i);
            right.Position.X = 0.5f + (i & 7) * 0.01f;
            right.TimestampNs = ts;
            xrAdapter.UpdatePoses(ts, ref hmd, ref left, ref right);
            assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Steady-state weapon mount host tick succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L && host.WeaponMountDiagnostics.FramesApplied == 1001UL,
            "1000 steady-state weapon mount host ticks allocate 0 B (got " + steadyAlloc + ")");

        // 3. Focus loss and tracking loss auto-restore recorded baseline cleanly.
        assert(host.Tick(0.011f, false, NativeInputSixDofFlags.None) && !host.WeaponMountRestorePending &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Focus loss auto-restores weapon mount baseline Transform pose");

        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.WeaponMountRestorePending,
            "Focus restore re-applies weapon mount pose");
        right.IsTracked = false;
        xrAdapter.UpdatePoses(5000UL, ref hmd, ref left, ref right);
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && !host.WeaponMountRestorePending &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Tracking loss auto-restores weapon mount baseline Transform pose");
        right.IsTracked = true;
        xrAdapter.UpdatePoses(5001UL, ref hmd, ref left, ref right);
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.WeaponMountRestorePending,
            "Tracking recovery re-applies weapon mount pose");

        // 4. Throwing-restore retry + recovery on TryShutdown().
        bool failFirstRestore = true;
        target.LocalRotationSetter = q =>
        {
            if (failFirstRestore)
            {
                failFirstRestore = false;
                throw new InvalidOperationException("transient_mount_restore_error");
            }
            return q;
        };
        assert(!host.TryShutdown("component_disabled") && !host.Active && host.WeaponMountRestorePending,
            "Failed restore on TryShutdown keeps WeaponMountRestorePending=true without crashing");
        target.LocalRotationSetter = null;
        assert(host.TryShutdown("retry_shutdown") && !host.WeaponMountRestorePending &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Second TryShutdown retries restore, recovers baseline pose, and returns true");

        // 5. Injector teardown helper (NativeInputHapticsWiring.TryShutdownHost) retains host
        // when weapon-mount restore fails once, then clears host once retry succeeds.
        var wiringMount = new NativeInputWeaponMountController(true, NativeInputWeaponMountConfig.DefaultRightHand());
        var wiringHost = new NativeInputRuntimeHost(
            config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, xrAdapter),
            wiringMount, null, null);
        assert(wiringHost.Start() && wiringHost.SetWeaponMountTarget(target) &&
            wiringHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && wiringHost.WeaponMountRestorePending,
            "Wiring host mutates target before TryShutdownHost test");
        bool failWiringRestore = true;
        target.LocalRotationSetter = q =>
        {
            if (failWiringRestore)
            {
                failWiringRestore = false;
                throw new InvalidOperationException("wiring_restore_error");
            }
            return q;
        };
        string wiringWarn = null;
        assert(!NativeInputHapticsWiring.TryShutdownHost(ref wiringHost, "component_disabled", m => { wiringWarn = m; }) &&
            wiringHost != null && !wiringHost.Active && wiringHost.WeaponMountRestorePending &&
            wiringWarn != null && wiringWarn.Contains("weaponMountRestorePending=True"),
            "TryShutdownHost retains host when weapon-mount restore fails");
        target.LocalRotationSetter = null;
        assert(NativeInputHapticsWiring.TryShutdownHost(ref wiringHost, "game_lifecycle_end", m => { wiringWarn = m; }) &&
            wiringHost == null &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "TryShutdownHost retry succeeds, restores baseline pose, and clears host reference");

        // 6. Clean Dispose() restores baseline and clears controller binding.
        var disposeMount = new NativeInputWeaponMountController(true, NativeInputWeaponMountConfig.DefaultRightHand());
        var host2 = new NativeInputRuntimeHost(
            config, bridge, controllerSource, null,
            new NativeInputSixDofPoseProvider(true, xrAdapter),
            disposeMount, null, null);
        assert(host2.Start() && host2.SetWeaponMountTarget(target) &&
            host2.Tick(0.011f, true, NativeInputSixDofFlags.None) && host2.WeaponMountRestorePending,
            "Second host mutates target before Dispose");
        host2.Dispose();
        assert(!host2.Active && !host2.WeaponMountEnabled && !host2.WeaponMountRestorePending &&
            !disposeMount.HasBoundTarget &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Dispose restores baseline pose and clears controller binding cleanly");
    }
}
