using System;
using Ugevr;
using static NativeInputFixtures;

static class NativeInputRuntimeHostHeightCalibrationChecks
{
    public static void Run(Action<bool, string> assert)
    {
        var config = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new RecordingTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeControllerSource();

        var xrAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakeYawPose(1.0f, 1.2f, -0.5f, 90.0, 100UL);
        var left = MakeYawPose(0.7f, 1.0f, -0.5f, 90.0, 100UL);
        var right = MakeYawPose(1.3f, 1.0f, -0.5f, 90.0, 100UL);
        xrAdapter.UpdatePoses(100UL, ref hmd, ref left, ref right);

        // 1. Disabled calibrator: 0 B alloc and zero calibration calls.
        var disabledCal = new NativeInputSeatedStandingHeightCalibrator(false, NativeInputHeightCalibratorConfig.DefaultStanding());
        var hostDisabled = new NativeInputRuntimeHost(
            config, bridge, ctrlSource, null,
            new NativeInputSixDofPoseProvider(true, xrAdapter),
            null, disabledCal, null, null);
        assert(hostDisabled.Start() && !hostDisabled.HeightCalibrationEnabled,
            "Host with disabled height calibrator reports HeightCalibrationEnabled=false");
        assert(!hostDisabled.TryRecenterPlayspace() && !hostDisabled.TryRecalibrateHeight() && !hostDisabled.SetStandingMode(false),
            "Disabled height calibrator refuses recenter/recalibrate/mode switch");
        assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Warmup tick with disabled calibrator succeeds");
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Disabled calibrator tick succeeds");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && hostDisabled.HeightCalibratorDiagnostics.YawRecenters == 0UL,
            "Disabled height calibrator host allocates 0 B (got " + disAlloc + ")");
        hostDisabled.Shutdown("disabled_done");

        // 2. Active calibrator: TryRecenterPlayspace + TryRecalibrateHeight + SetStandingMode(Seated/Standing).
        var activeCal = new NativeInputSeatedStandingHeightCalibrator(true, NativeInputHeightCalibratorConfig.DefaultStanding());
        var host = new NativeInputRuntimeHost(
            config, bridge, ctrlSource, null,
            new NativeInputSixDofPoseProvider(true, xrAdapter),
            null, null, null, null);
        assert(host.Start() && host.AttachHeightCalibrator(activeCal) && host.HeightCalibrationEnabled,
            "Host starts and attaches active height calibrator");
        assert(!host.AttachHeightCalibrator(activeCal), "Duplicate AttachHeightCalibrator is a safe no-op");

        // Before first tick (no HMD sample yet), recenter/recalibrate fail closed.
        assert(!host.TryRecenterPlayspace() && !host.TryRecalibrateHeight(),
            "Recenter and recalibrate fail closed before an HMD pose is sampled");

        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.LastSixDofSnapshot.Hmd.PoseValid,
            "First tick samples raw HMD pose");
        assert(host.TryRecalibrateHeight() && host.TryRecenterPlayspace(),
            "RecalibrateHeight and RecenterPlayspace succeed on valid HMD pose");

        // Verify raw snapshot is untouched while calibrated snapshot sits at (0, 1.65, 0) facing +Z!
        assert(Math.Abs(host.LastSixDofSnapshot.Hmd.Position.X - 1.0f) < 1e-4f &&
            Math.Abs(host.LastSixDofSnapshot.Hmd.Position.Y - 1.2f) < 1e-4f,
            "Raw LastSixDofSnapshot is never mutated by height/yaw calibration");
        var calSnap = host.LastCalibratedSixDofSnapshot;
        assert(calSnap.Valid &&
            Math.Abs(calSnap.Hmd.Position.X) < 1e-4f &&
            Math.Abs(calSnap.Hmd.Position.Y - 1.65f) < 1e-4f &&
            Math.Abs(calSnap.Hmd.Position.Z) < 1e-4f,
            "LastCalibratedSixDofSnapshot aligns HMD to (0, 1.65, 0)");

        // Seated toggle shifts calibrated Y by +0.45m -> 2.10m; Standing returns to 1.65m.
        assert(host.SetStandingMode(false) &&
            Math.Abs(host.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 2.10f) < 1e-4f,
            "SetStandingMode(false) applies SeatedHeightOffsetMeters to calibrated snapshot");
        assert(host.SetStandingMode(true) &&
            Math.Abs(host.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 1.65f) < 1e-4f,
            "SetStandingMode(true) restores standing height offset");

        // 3. 1,000 steady-state calibrated ticks allocate 0 B.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ulong ts = (ulong)(200 + i);
            hmd.TimestampNs = ts;
            left.TimestampNs = ts;
            right.TimestampNs = ts;
            xrAdapter.UpdatePoses(ts, ref hmd, ref left, ref right);
            assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.LastCalibratedSixDofSnapshot.Valid,
                "Steady-state calibrated tick succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "1000 steady-state height-calibrated ticks allocate 0 B (got " + steadyAlloc + ")");

        // 4. Untracked HMD fails closed on TryRecenterPlayspace / TryRecalibrateHeight.
        hmd.IsTracked = false;
        xrAdapter.UpdatePoses(5000UL, ref hmd, ref left, ref right);
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && !host.LastSixDofSnapshot.Hmd.PoseValid,
            "Untracked HMD clears raw HMD pose");
        assert(!host.TryRecenterPlayspace() && !host.TryRecalibrateHeight(),
            "Recenter and recalibrate fail closed when HMD is untracked");

        // 5. Shutdown and Dispose reset calibrator state cleanly with zero carryover,
        // and SetStandingMode() fails closed after disposal without mutating reset state.
        host.Dispose();
        assert(!host.Active && !host.LastCalibratedSixDofSnapshot.Valid &&
            host.HeightCalibrationOffset.YawOffsetRadians == 0f &&
            host.HeightCalibrationOffset.PositionOffset.Y == 0f &&
            host.HeightCalibratorDiagnostics.YawRecenters == 0UL,
            "Dispose resets height calibrator offsets and clears calibrated snapshot cleanly");
        assert(!host.SetStandingMode(false) &&
            host.HeightCalibrationOffset.Mode == NativeInputPlayspaceMode.Standing &&
            host.HeightCalibrationOffset.PositionOffset.Y == 0f &&
            host.HeightCalibratorDiagnostics.ModeToggles == 0UL,
            "SetStandingMode returns false after Dispose and preserves reset state");
    }
}
