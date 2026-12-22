using System;
using Ugevr;
using Valve.VR;

static class NativeInputSixDofWiringChecks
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
        // 1. Disabled opt-in returns null with 0 B allocations for both OpenVR and OpenXR.
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var xrAdapter = new OpenXrSixDofPoseAdapter();
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 100; i++)
        {
            OpenVrSixDofPoseAdapter outAdapter;
            assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(false, (CVRSystem)null, null, null, out outAdapter) == null && outAdapter == null,
                "Disabled OpenVR CVRSystem 6DOF wiring returns null");
            assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(false, vrAdapter, null, null) == null,
                "Disabled OpenVR source 6DOF wiring returns null");
            assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(false, true, xrAdapter, null, null) == null,
                "Disabled OpenXR 6DOF wiring returns null");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L,
            "Disabled OpenVR/OpenXR 6DOF wiring allocates 0 B (got " + disabledAlloc + ")");

        // 2. Opted-in with missing prerequisites fails closed with clear warnings.
        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        OpenVrSixDofPoseAdapter missingAdapter;
        assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(true, (CVRSystem)null, info, warn, out missingAdapter) == null &&
            missingAdapter == null && lastWarn != null && lastWarn.Contains("missing_openvr_system"),
            "OpenVR 6DOF wiring fails closed when CVRSystem is null");

        assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(true, (ISixDofPoseSource)null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openvr_pose_source"),
            "OpenVR 6DOF wiring fails closed when pose source is null");

        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(true, false, xrAdapter, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_action_route"),
            "OpenXR 6DOF wiring fails closed when action route is absent");

        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_sixdof_pose_feed"),
            "OpenXR 6DOF wiring fails closed when OpenXR pose feed is null");

        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, xrAdapter, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_sixdof_pose_feed"),
            "OpenXR 6DOF wiring fails closed when OpenXR pose adapter is unfed / unavailable");

        // 3. OpenVR startup-order test: host starts at Awake() BEFORE OpenVR.Init(),
        // then OpenVR becomes ready and TryAttachOpenVrProvider late-attaches 6DOF.
        var config = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var vrTransport = new FakeAbiTransport();
        var vrBridge = new NativeInputCoordinatorBridge(true, vrTransport);
        var vrHost = new NativeInputRuntimeHost(config, vrBridge, new FakeControllerSource(), null, null, null, null);
        assert(vrHost.Start() && vrHost.Active && !vrHost.SixDofEnabled && vrHost.SixDofProvider == null,
            "OpenVR host started at Awake() before OpenVR.Init() has no 6DOF provider yet");
        assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && !vrHost.LastSixDofSnapshot.Valid,
            "Pre-OpenVR.Init() ticks run cleanly without 6DOF");

        // OpenVR.Init() succeeds -> late-attach 6DOF provider.
        var poses = new TrackedDevicePose_t[4];
        poses[0] = MakeOpenVrPose(0f, 1.6f, 0f);
        poses[1] = MakeOpenVrPose(-0.3f, 1.0f, 0.4f);
        poses[2] = MakeOpenVrPose(0.3f, 1.0f, 0.4f);
        vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, 1000UL);

        lastInfo = null;
        assert(NativeInputSixDofWiring.TryAttachOpenVrProvider(vrHost, true, vrAdapter, info, warn) &&
            vrHost.SixDofEnabled && vrHost.SixDofProvider != null &&
            lastInfo == "NATIVE_INPUT_SIXDOF_ENABLED route=openvr",
            "TryAttachOpenVrProvider attaches OpenVR 6DOF provider onto already-active host");
        assert(!NativeInputSixDofWiring.TryAttachOpenVrProvider(vrHost, true, vrAdapter, info, warn),
            "Duplicate TryAttachOpenVrProvider is a safe no-op");

        // Warmup + 1,000 steady-state OpenVR ticks allocate 0 B.
        assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && vrHost.LastSixDofSnapshot.Valid &&
            vrHost.LastSixDofSnapshot.LeftHand.PoseValid && vrHost.LastSixDofSnapshot.RightHand.PoseValid,
            "Late-attached OpenVR 6DOF provider samples valid snapshot on Tick()");
        long vrSteadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(2000 + i);
            vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, ts);
            assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && vrHost.LastSixDofSnapshot.Valid &&
                vrHost.LastSixDofSnapshot.TimestampNs == ts,
                "OpenVR steady-state 6DOF host tick succeeds");
        }
        long vrSteadyAlloc = GC.GetTotalAllocatedBytes(true) - vrSteadyBefore;
        assert(vrSteadyAlloc == 0L,
            "1000 steady-state OpenVR 6DOF host ticks allocate 0 B (got " + vrSteadyAlloc + ")");

        vrHost.Shutdown("openvr_done");
        assert(!vrHost.Active && !vrHost.LastSixDofSnapshot.Valid,
            "OpenVR host Shutdown clears LastSixDofSnapshot");

        // 4. OpenXR active wiring through OpenXrNativeInputControllerSource.TryStartHost + 0 B steady-state.
        var hmd = MakePose(0f, 1.6f, 0f, 5000UL);
        var left = MakePose(-0.3f, 1.1f, 0.4f, 5000UL);
        var right = MakePose(0.3f, 1.1f, 0.4f, 5000UL);
        xrAdapter.UpdatePoses(5000UL, ref hmd, ref left, ref right);

        lastInfo = null;
        var xrProvider = NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, xrAdapter, info, warn);
        assert(xrProvider != null && xrProvider.Enabled && lastInfo == "NATIVE_INPUT_SIXDOF_ENABLED route=openxr",
            "OpenXR 6DOF wiring creates enabled provider once pose feed is available");

        var xrTransport = new FakeAbiTransport();
        var xrSource = new OpenXrNativeInputControllerSource();
        xrSource.UpdateFromActionValues(true, 1000L, true, 0f, 0f, 0f, 0f, 0u, true, 0f, 0f, 0f, 0f, 0u);
        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            config, true, xrSource, xrTransport, null, xrProvider, null, null);
        assert(xrHost != null && xrHost.Active && xrHost.SixDofEnabled,
            "OpenXrNativeInputControllerSource.TryStartHost starts host with wired OpenXR 6DOF provider");

        assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && xrHost.LastSixDofSnapshot.Valid,
            "OpenXR warmup 6DOF tick populates LastSixDofSnapshot");

        long xrSteadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(6000 + i);
            left.TimestampNs = ts;
            right.TimestampNs = ts;
            xrAdapter.UpdatePoses(ts, ref hmd, ref left, ref right);
            assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && xrHost.LastSixDofSnapshot.Valid &&
                xrHost.LastSixDofSnapshot.TimestampNs == ts,
                "OpenXR steady-state 6DOF host tick succeeds");
        }
        long xrSteadyAlloc = GC.GetTotalAllocatedBytes(true) - xrSteadyBefore;
        assert(xrSteadyAlloc == 0L,
            "1000 steady-state OpenXR 6DOF host ticks allocate 0 B (got " + xrSteadyAlloc + ")");

        xrHost.Shutdown("openxr_stop");
        assert(!xrHost.Active && !xrHost.LastSixDofSnapshot.Valid,
            "OpenXR host Shutdown clears LastSixDofSnapshot");
    }
}
