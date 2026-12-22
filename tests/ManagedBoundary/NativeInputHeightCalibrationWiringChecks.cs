using System;
using Ugevr;
using Valve.VR;

static class NativeInputHeightCalibrationWiringChecks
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

    private static NativeInputHandPose MakeYawPose(float x, float y, float z, double yawDeg, ulong ts)
    {
        double hy = yawDeg * Math.PI / 360.0;
        var p = new NativeInputHandPose();
        p.IsTracked = true;
        p.PoseValid = true;
        p.Position = new NativeInputVec3(x, y, z);
        p.Rotation = new NativeInputQuat(0f, (float)Math.Sin(hy), 0f, (float)Math.Cos(hy));
        p.TimestampNs = ts;
        return p;
    }

    private static TrackedDevicePose_t MakeOpenVrPose(float x, float y, float z, bool yaw90)
    {
        var p = new TrackedDevicePose_t();
        p.bDeviceIsConnected = true;
        p.bPoseIsValid = true;
        p.eTrackingResult = ETrackingResult.Running_OK;
        if (yaw90)
        {
            p.mDeviceToAbsoluteTracking.m2 = 1.0f;
            p.mDeviceToAbsoluteTracking.m5 = 1.0f;
            p.mDeviceToAbsoluteTracking.m8 = -1.0f;
        }
        else
        {
            p.mDeviceToAbsoluteTracking.m0 = 1.0f;
            p.mDeviceToAbsoluteTracking.m5 = 1.0f;
            p.mDeviceToAbsoluteTracking.m10 = 1.0f;
        }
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
            assert(!NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(noSixDofHost, false, "openvr", null, null),
                "Disabled height calibration wiring returns false");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && noSixDofHost.HeightCalibrator == null,
            "Disabled height calibration wiring allocates 0 B (got " + disAlloc + ")");

        // 2. Opted-in without active 6DOF provider fails closed on both OpenVR & OpenXR.
        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        assert(!NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(noSixDofHost, true, "openvr", info, warn) &&
            noSixDofHost.HeightCalibrator == null &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_HEIGHT_CALIBRATION_DISABLED") &&
            lastWarn.Contains("route=openvr") && lastWarn.Contains("missing_sixdof_provider"),
            "OpenVR height calibration wiring fails closed when 6DOF provider is absent");

        assert(!NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(noSixDofHost, true, "openxr", info, warn) &&
            lastWarn != null && lastWarn.Contains("route=openxr") && lastWarn.Contains("missing_sixdof_provider"),
            "OpenXR height calibration wiring fails closed when 6DOF provider is absent");
        noSixDofHost.Shutdown("done");

        // 3. OpenVR late-attach after OpenVR.Init(): 6DOF attaches -> height calibrator attaches ->
        // duplicate-attach no-op -> recenter + seated/standing toggle -> 1,000 steady-state 0 B ticks -> clean teardown.
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var poses = new TrackedDevicePose_t[4];
        poses[0] = MakeOpenVrPose(1.0f, 1.2f, -0.5f, true);
        poses[1] = MakeOpenVrPose(0.7f, 1.0f, -0.5f, true);
        poses[2] = MakeOpenVrPose(1.3f, 1.0f, -0.5f, true);
        vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, 1000UL);

        var vrHost = new NativeInputRuntimeHost(config, bridge, ctrlSource, null, null);
        assert(vrHost.Start() && NativeInputSixDofWiring.TryAttachOpenVrProvider(vrHost, true, vrAdapter, null, null),
            "OpenVR host late-attaches 6DOF provider");

        lastInfo = null;
        assert(NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(vrHost, true, "openvr", info, warn) &&
            vrHost.HeightCalibrationEnabled && vrHost.HeightCalibrator != null &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_HEIGHT_CALIBRATION_ENABLED route=openvr"),
            "OpenVR height calibration wiring attaches after 6DOF is enabled");
        assert(!NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(vrHost, true, "openvr", info, warn),
            "Duplicate TryAttachHeightCalibrator is a safe no-op");

        assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            vrHost.TryRecalibrateHeight() && vrHost.TryRecenterPlayspace() &&
            Math.Abs(vrHost.LastCalibratedSixDofSnapshot.Hmd.Position.X) < 1e-4f &&
            Math.Abs(vrHost.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 1.65f) < 1e-4f &&
            Math.Abs(vrHost.LastCalibratedSixDofSnapshot.Hmd.Position.Z) < 1e-4f,
            "OpenVR live recenter & height calibration align HMD to (0, 1.65, 0)");

        assert(vrHost.SetStandingMode(false) &&
            Math.Abs(vrHost.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 2.10f) < 1e-4f &&
            vrHost.SetStandingMode(true) &&
            Math.Abs(vrHost.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 1.65f) < 1e-4f,
            "OpenVR SetStandingMode toggles cleanly between Seated and Standing");

        long vrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, (ulong)(2000 + i));
            assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && vrHost.LastCalibratedSixDofSnapshot.Valid,
                "OpenVR steady-state height-calibrated tick succeeds");
        }
        long vrAlloc = GC.GetTotalAllocatedBytes(true) - vrBefore;
        assert(vrAlloc == 0L,
            "1000 steady-state OpenVR height-calibrated ticks allocate 0 B (got " + vrAlloc + ")");

        assert(NativeInputHapticsWiring.TryShutdownHost(ref vrHost, "openvr_stop", warn) && vrHost == null,
            "OpenVR host tears down cleanly via TryShutdownHost");

        // 4. OpenXR active route: 6DOF feed + TryAttachHeightCalibrator + 1,000 steady-state 0 B ticks + clean teardown.
        var xrAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakeYawPose(0.5f, 1.3f, 0.25f, -90.0, 5000UL);
        var left = MakeYawPose(0.2f, 1.1f, 0.25f, -90.0, 5000UL);
        var right = MakeYawPose(0.8f, 1.1f, 0.25f, -90.0, 5000UL);
        xrAdapter.UpdatePoses(5000UL, ref hmd, ref left, ref right);

        var xrSixDof = NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, xrAdapter, null, null);
        var xrSource = new OpenXrNativeInputControllerSource();
        xrSource.UpdateFromActionValues(true, 5000L, true, 0f, 0f, 0f, 0f, 0u, true, 0f, 0f, 0f, 0f, 0u);
        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            config, true, xrSource, transport, null, xrSixDof, null, null);
        assert(xrHost != null && xrHost.Active && xrHost.SixDofEnabled, "OpenXR host starts with active 6DOF");

        lastInfo = null;
        assert(NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator(xrHost, true, "openxr", info, warn) &&
            xrHost.HeightCalibrationEnabled &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_HEIGHT_CALIBRATION_ENABLED route=openxr"),
            "OpenXR height calibration wiring attaches onto active 6DOF host");

        assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            xrHost.TryRecalibrateHeight() && xrHost.TryRecenterPlayspace() &&
            Math.Abs(xrHost.LastCalibratedSixDofSnapshot.Hmd.Position.X) < 1e-4f &&
            Math.Abs(xrHost.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 1.65f) < 1e-4f &&
            Math.Abs(xrHost.LastCalibratedSixDofSnapshot.Hmd.Position.Z) < 1e-4f,
            "OpenXR live recenter & height calibration align HMD to (0, 1.65, 0)");

        long xrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(6000 + i);
            hmd.TimestampNs = ts;
            left.TimestampNs = ts;
            right.TimestampNs = ts;
            xrAdapter.UpdatePoses(ts, ref hmd, ref left, ref right);
            assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && xrHost.LastCalibratedSixDofSnapshot.Valid,
                "OpenXR steady-state height-calibrated tick succeeds");
        }
        long xrAlloc = GC.GetTotalAllocatedBytes(true) - xrBefore;
        assert(xrAlloc == 0L,
            "1000 steady-state OpenXR height-calibrated ticks allocate 0 B (got " + xrAlloc + ")");

        assert(NativeInputHapticsWiring.TryShutdownHost(ref xrHost, "openxr_stop", warn) && xrHost == null,
            "OpenXR host tears down cleanly via TryShutdownHost");
    }
}
