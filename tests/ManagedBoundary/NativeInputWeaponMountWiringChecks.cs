using System;
using Ugevr;
using UnityEngine;
using Valve.VR;

static class NativeInputWeaponMountWiringChecks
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

    private static TrackedDevicePose_t MakeOpenVrPose(float x, float y, float z)
    {
        var p = new TrackedDevicePose_t();
        p.bDeviceIsConnected = true;
        p.bPoseIsValid = true;
        p.eTrackingResult = ETrackingResult.Running_OK;
        p.mDeviceToAbsoluteTracking.m0 = 1.0f;
        p.mDeviceToAbsoluteTracking.m5 = 1.0f;
        p.mDeviceToAbsoluteTracking.m10 = 1.0f;
        p.mDeviceToAbsoluteTracking.m3 = x;
        p.mDeviceToAbsoluteTracking.m7 = y;
        p.mDeviceToAbsoluteTracking.m11 = z;
        return p;
    }

    public static void Run(Action<bool, string> assert)
    {
        var config = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeControllerSource();

        // 1. Disabled opt-in allocates 0 B and returns false.
        var noSixDofHost = new NativeInputRuntimeHost(config, bridge, ctrlSource, null, null);
        assert(noSixDofHost.Start() && noSixDofHost.Active, "Host without 6DOF starts cleanly");
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!NativeInputWeaponMountWiring.TryAttachWeaponMount(noSixDofHost, false, "openvr", null, null),
                "Disabled weapon mount wiring returns false");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && noSixDofHost.WeaponMountController == null,
            "Disabled weapon mount wiring allocates 0 B (got " + disAlloc + ")");

        // 2. Opted-in without active 6DOF provider fails closed with explicit warning.
        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        assert(!NativeInputWeaponMountWiring.TryAttachWeaponMount(noSixDofHost, true, "openvr", info, warn) &&
            noSixDofHost.WeaponMountController == null &&
            lastWarn != null && lastWarn.Contains("missing_sixdof_provider"),
            "OpenVR weapon mount wiring fails closed when 6DOF provider is absent");

        assert(!NativeInputWeaponMountWiring.TryAttachWeaponMount(noSixDofHost, true, "openxr", info, warn) &&
            lastWarn != null && lastWarn.Contains("route=openxr") && lastWarn.Contains("missing_sixdof_provider"),
            "OpenXR weapon mount wiring fails closed when 6DOF provider is absent");
        noSixDofHost.Shutdown("done");

        // 3. OpenVR late-attach after OpenVR.Init(): 6DOF attaches -> weapon mount attaches ->
        // duplicate-attach is no-op -> 1,000 steady-state 0 B ticks -> retryable TryShutdownHost recovery.
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var poses = new TrackedDevicePose_t[4];
        poses[0] = MakeOpenVrPose(0f, 1.6f, 0f);
        poses[1] = MakeOpenVrPose(-0.3f, 1.0f, 0.4f);
        poses[2] = MakeOpenVrPose(0.4f, 1.1f, 0.5f);
        vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, 1000UL);

        var vrHost = new NativeInputRuntimeHost(config, bridge, ctrlSource, null, null);
        assert(vrHost.Start() && NativeInputSixDofWiring.TryAttachOpenVrProvider(vrHost, true, vrAdapter, null, null),
            "OpenVR host late-attaches 6DOF provider");

        lastInfo = null;
        assert(NativeInputWeaponMountWiring.TryAttachWeaponMount(vrHost, true, "openvr", info, warn) &&
            vrHost.WeaponMountEnabled && vrHost.WeaponMountController != null &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_WEAPON_MOUNT_WAITING_FOR_TARGET route=openvr") &&
            lastInfo.Contains("targetBound=False"),
            "OpenVR weapon mount wiring reports WAITING_FOR_TARGET until a game Transform is bound");
        assert(!NativeInputWeaponMountWiring.TryAttachWeaponMount(vrHost, true, "openvr", info, warn),
            "Duplicate TryAttachWeaponMount is a safe no-op");

        var vrTarget = new Transform();
        vrTarget.position = new Vector3(10f, 20f, 30f);
        vrTarget.rotation = new Quaternion(0f, 0f, 0f, 1f);
        lastInfo = null;
        assert(NativeInputWeaponMountWiring.TryBindWeaponMountTarget(vrHost, vrTarget, "openvr", info, warn) &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_WEAPON_MOUNT_ENABLED route=openvr") &&
            lastInfo.Contains("targetBound=True"),
            "TryBindWeaponMountTarget binds target and transitions OpenVR mount to ENABLED");
        assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            Math.Abs(vrTarget.position.x - 0.4f) < 1e-4f,
            "OpenVR warmup tick applies 6DOF hand pose to bound weapon target");

        long vrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, (ulong)(2000 + i));
            assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenVR steady-state mount tick succeeds");
        }
        long vrAlloc = GC.GetTotalAllocatedBytes(true) - vrBefore;
        assert(vrAlloc == 0L && vrHost.WeaponMountDiagnostics.FramesApplied == 1001UL,
            "1000 steady-state OpenVR weapon mount ticks allocate 0 B (got " + vrAlloc + ")");

        // Retryable teardown via NativeInputHapticsWiring.TryShutdownHost:
        bool failFirst = true;
        vrTarget.LocalRotationSetter = q =>
        {
            if (failFirst) { failFirst = false; throw new InvalidOperationException("openvr_restore_fail"); }
            return q;
        };
        assert(!NativeInputHapticsWiring.TryShutdownHost(ref vrHost, "component_disabled", warn) &&
            vrHost != null && vrHost.WeaponMountRestorePending,
            "TryShutdownHost retains OpenVR host while weapon mount restore is pending");
        vrTarget.LocalRotationSetter = null;
        assert(NativeInputHapticsWiring.TryShutdownHost(ref vrHost, "game_lifecycle_end", warn) &&
            vrHost == null && vrTarget.position.x == 10f && vrTarget.position.y == 20f && vrTarget.position.z == 30f,
            "TryShutdownHost retry restores OpenVR target baseline and clears host");

        // 4. OpenXR active route: 6DOF feed + TryAttachWeaponMount + 1,000 steady-state 0 B ticks + clean teardown.
        var xrAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakePose(0f, 1.6f, 0f, 5000UL);
        var left = MakePose(-0.3f, 1.1f, 0.4f, 5000UL);
        var right = MakePose(0.5f, 1.2f, 0.6f, 5000UL);
        xrAdapter.UpdatePoses(5000UL, ref hmd, ref left, ref right);

        var xrSixDof = NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, xrAdapter, null, null);
        var xrSource = new OpenXrNativeInputControllerSource();
        xrSource.UpdateFromActionValues(true, 5000L, true, 0f, 0f, 0f, 0f, 0u, true, 0f, 0f, 0f, 0f, 0u);
        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            config, true, xrSource, transport, null, xrSixDof, null, null);
        assert(xrHost != null && xrHost.Active && xrHost.SixDofEnabled, "OpenXR host starts with active 6DOF");

        lastInfo = null;
        assert(NativeInputWeaponMountWiring.TryAttachWeaponMount(xrHost, true, "openxr", info, warn) &&
            xrHost.WeaponMountEnabled && lastInfo != null &&
            lastInfo.Contains("NATIVE_INPUT_WEAPON_MOUNT_WAITING_FOR_TARGET route=openxr") &&
            lastInfo.Contains("targetBound=False"),
            "OpenXR weapon mount wiring reports WAITING_FOR_TARGET until a game Transform is bound");

        var xrTarget = new Transform();
        xrTarget.position = new Vector3(1f, 2f, 3f);
        xrTarget.rotation = new Quaternion(0f, 0f, 0f, 1f);
        lastInfo = null;
        assert(NativeInputWeaponMountWiring.TryBindWeaponMountTarget(xrHost, xrTarget, "openxr", info, warn) &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_WEAPON_MOUNT_ENABLED route=openxr") &&
            lastInfo.Contains("targetBound=True") &&
            xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            Math.Abs(xrTarget.position.x - 0.5f) < 1e-4f,
            "OpenXR TryBindWeaponMountTarget transitions to ENABLED and applies 6DOF hand pose");

        long xrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(6000 + i);
            right.TimestampNs = ts;
            xrAdapter.UpdatePoses(ts, ref hmd, ref left, ref right);
            assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenXR steady-state mount tick succeeds");
        }
        long xrAlloc = GC.GetTotalAllocatedBytes(true) - xrBefore;
        assert(xrAlloc == 0L && xrHost.WeaponMountDiagnostics.FramesApplied == 1001UL,
            "1000 steady-state OpenXR weapon mount ticks allocate 0 B (got " + xrAlloc + ")");

        assert(NativeInputHapticsWiring.TryShutdownHost(ref xrHost, "openxr_stop", warn) &&
            xrHost == null && xrTarget.position.x == 1f && xrTarget.position.y == 2f && xrTarget.position.z == 3f,
            "OpenXR TryShutdownHost restores baseline pose and clears host cleanly");
    }
}
