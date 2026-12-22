using System;
using Ugevr;
using Valve.VR;

static class NativeInputSixDofPoseProviderChecks
{
    private static NativeInputHandPose MakeValidPose(
        float px, float py, float pz,
        float qx, float qy, float qz, float qw,
        ulong timestampNs)
    {
        var pose = new NativeInputHandPose();
        pose.IsTracked = true;
        pose.PoseValid = true;
        pose.Position = new NativeInputVec3(px, py, pz);
        pose.Rotation = new NativeInputQuat(qx, qy, qz, qw);
        pose.LinearVelocity = new NativeInputVec3(0.1f, 0.2f, 0.3f);
        pose.AngularVelocity = new NativeInputVec3(0.0f, 1.0f, 0.0f);
        pose.VelocityValid = true;
        pose.TimestampNs = timestampNs;
        return pose;
    }

    private static TrackedDevicePose_t MakeOpenVrPose(
        float px, float py, float pz,
        bool yaw90Deg,
        bool connected,
        bool valid,
        ETrackingResult result)
    {
        var p = new TrackedDevicePose_t();
        p.bDeviceIsConnected = connected;
        p.bPoseIsValid = valid;
        p.eTrackingResult = result;
        if (yaw90Deg)
        {
            // +90 deg around Y: [0 0 1; 0 1 0; -1 0 0]
            p.mDeviceToAbsoluteTracking.m0 = 0.0f;
            p.mDeviceToAbsoluteTracking.m1 = 0.0f;
            p.mDeviceToAbsoluteTracking.m2 = 1.0f;
            p.mDeviceToAbsoluteTracking.m4 = 0.0f;
            p.mDeviceToAbsoluteTracking.m5 = 1.0f;
            p.mDeviceToAbsoluteTracking.m6 = 0.0f;
            p.mDeviceToAbsoluteTracking.m8 = -1.0f;
            p.mDeviceToAbsoluteTracking.m9 = 0.0f;
            p.mDeviceToAbsoluteTracking.m10 = 0.0f;
        }
        else
        {
            p.mDeviceToAbsoluteTracking.m0 = 1.0f;
            p.mDeviceToAbsoluteTracking.m5 = 1.0f;
            p.mDeviceToAbsoluteTracking.m10 = 1.0f;
        }
        p.mDeviceToAbsoluteTracking.m3 = px;
        p.mDeviceToAbsoluteTracking.m7 = py;
        p.mDeviceToAbsoluteTracking.m11 = pz;
        p.vVelocity.v0 = 0.25f;
        p.vVelocity.v1 = -0.5f;
        p.vVelocity.v2 = 0.75f;
        p.vAngularVelocity.v0 = 0.1f;
        p.vAngularVelocity.v1 = 0.2f;
        p.vAngularVelocity.v2 = 0.3f;
        return p;
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Env opt-in defaults OFF, performs zero source calls & 0 B allocations when disabled.
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputSixDofPoseProvider.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputSixDofPoseProvider.OptInEnvironmentKey, null);
            assert(!NativeInputSixDofPoseProvider.IsEnvOptInEnabled(),
                "NativeInputSixDofPoseProvider env opt-in defaults OFF");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputSixDofPoseProvider.OptInEnvironmentKey, priorEnv);
        }

        var xrAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakeValidPose(0.0f, 1.6f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 1000UL);
        var left = MakeValidPose(-0.3f, 1.1f, 0.4f, 0.0f, 0.0f, 0.0f, 1.0f, 1000UL);
        var right = MakeValidPose(0.3f, 1.1f, 0.4f, 0.0f, 0.0f, 0.0f, 1.0f, 1000UL);
        xrAdapter.UpdatePoses(1000UL, ref hmd, ref left, ref right);

        var disabledProvider = new NativeInputSixDofPoseProvider(false, xrAdapter);
        assert(!disabledProvider.Enabled && !disabledProvider.Available,
            "Disabled 6DOF provider reports Enabled=false and Available=false");

        NativeInputSixDofSnapshot snap;
        NativeInputSixDofDiagnostics diag;
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!disabledProvider.Sample(out snap), "Disabled 6DOF provider returns false");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        disabledProvider.ReadDiagnostics(out diag);
        assert(disabledAlloc == 0L && diag.FramesSampled == 0UL,
            "Disabled 6DOF provider performs 0 samples and allocates 0 B (got " + disabledAlloc + ")");

        // 2. Active OpenXR provider: 1,200 steady-state frames allocate 0 B.
        var provider = new NativeInputSixDofPoseProvider(true, xrAdapter);
        assert(provider.Enabled && provider.Available, "Active 6DOF provider is available");
        assert(provider.Sample(out snap) && snap.Valid && snap.Hmd.PoseValid &&
            snap.LeftHand.PoseValid && snap.RightHand.PoseValid,
            "Warmup 6DOF sample succeeds for HMD + both hands");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1200; i++)
        {
            ulong ts = (ulong)(2000 + i);
            left.Position.X = -0.3f + (i & 7) * 0.01f;
            left.TimestampNs = ts;
            right.Position.X = 0.3f + (i & 7) * 0.01f;
            right.TimestampNs = ts;
            xrAdapter.UpdatePoses(ts, ref hmd, ref left, ref right);
            assert(provider.Sample(out snap) && snap.Valid && snap.LeftHand.IsTracked && snap.RightHand.IsTracked,
                "Steady-state 6DOF sample succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        provider.ReadDiagnostics(out diag);
        assert(steadyAlloc == 0L && diag.FramesSampled == 1201UL && diag.InvalidPosesRejected == 0UL,
            "1200 steady-state 6DOF frames allocate 0 B (got " + steadyAlloc + ")");

        // 3. Tracking loss & recovery: zero stale pose carryover, exact loss counters.
        var untrackedLeft = left;
        untrackedLeft.IsTracked = false;
        xrAdapter.UpdatePoses(5000UL, ref hmd, ref untrackedLeft, ref right);
        assert(provider.Sample(out snap) && snap.Valid &&
            !snap.LeftHand.IsTracked && !snap.LeftHand.PoseValid &&
            snap.LeftHand.Position.X == 0.0f && snap.LeftHand.Position.Y == 0.0f && snap.LeftHand.Position.Z == 0.0f &&
            snap.RightHand.PoseValid,
            "Left tracking loss zeroes LeftHand pose with zero stale carryover while keeping RightHand");

        // Second frame still untracked should NOT double-count LeftTrackingLosses.
        provider.Sample(out snap);
        provider.ReadDiagnostics(out diag);
        assert(diag.LeftTrackingLosses == 1UL && diag.RightTrackingLosses == 0UL,
            "Repeated untracked frame does not double-count LeftTrackingLosses");

        // Recover left hand, then lose right hand.
        xrAdapter.UpdatePoses(5002UL, ref hmd, ref left, ref right);
        assert(provider.Sample(out snap) && snap.LeftHand.PoseValid, "Left hand recovers tracking cleanly");

        var invalidRight = right;
        invalidRight.PoseValid = false;
        xrAdapter.UpdatePoses(5003UL, ref hmd, ref left, ref invalidRight);
        assert(provider.Sample(out snap) && !snap.RightHand.PoseValid && snap.RightHand.Position.X == 0.0f,
            "Right tracking loss zeroes RightHand pose");
        provider.ReadDiagnostics(out diag);
        assert(diag.LeftTrackingLosses == 1UL && diag.RightTrackingLosses == 1UL,
            "Right tracking loss increments RightTrackingLosses once");

        // 4. NaN, Inf, zero-norm quaternion, and non-unit quaternion rejection (fail-closed).
        var nanPosLeft = MakeValidPose(float.NaN, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 6000UL);
        var zeroQuatRight = MakeValidPose(0.3f, 1.0f, 0.4f, 0.0f, 0.0f, 0.0f, 0.0f, 6000UL);
        var infVelHmd = MakeValidPose(0.0f, 1.6f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 6000UL);
        infVelHmd.LinearVelocity.X = float.PositiveInfinity;
        xrAdapter.UpdatePoses(6000UL, ref infVelHmd, ref nanPosLeft, ref zeroQuatRight);
        assert(!provider.Sample(out snap) && !snap.Valid &&
            !snap.Hmd.PoseValid && !snap.LeftHand.PoseValid && !snap.RightHand.PoseValid,
            "NaN position, zero-norm quaternion, and Inf velocity are all rejected fail-closed");
        provider.ReadDiagnostics(out diag);
        assert(diag.InvalidPosesRejected == 3UL,
            "All three invalid poses increment InvalidPosesRejected (got " + diag.InvalidPosesRejected + ")");

        var unnormalizedLeft = MakeValidPose(-0.3f, 1.0f, 0.4f, 0.0f, 0.0f, 0.0f, 3.0f, 6001UL);
        xrAdapter.UpdatePoses(6001UL, ref hmd, ref unnormalizedLeft, ref right);
        assert(provider.Sample(out snap) && !snap.LeftHand.PoseValid && snap.RightHand.PoseValid,
            "Grossly non-unit quaternion is rejected fail-closed");
        provider.ReadDiagnostics(out diag);
        assert(diag.InvalidPosesRejected == 4UL, "Non-unit quaternion increments InvalidPosesRejected");

        // 5. Weapon-mount local offset composition (+90 deg Y hand rotation + local forward offset).
        float invSqrt2 = (float)(1.0 / Math.Sqrt(2.0));
        var handYaw90 = MakeValidPose(1.0f, 2.0f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2, 7000UL);
        handYaw90.LinearVelocity = new NativeInputVec3(0.0f, 0.0f, 0.0f);
        handYaw90.AngularVelocity = new NativeInputVec3(0.0f, 2.0f, 0.0f); // omega = (0, 2, 0)
        var localOffset = new NativeInputVec3(0.0f, 0.0f, 0.5f); // +0.5m along local Z -> rotates to (+0.5, 0, 0)
        var pitchOffset = new NativeInputQuat(invSqrt2, 0.0f, 0.0f, invSqrt2); // +90 deg X local pitch
        NativeInputHandPose mounted;
        assert(NativeInputSixDofPoseProvider.ComposeWeaponMountPose(
            ref handYaw90, ref localOffset, ref pitchOffset, out mounted),
            "ComposeWeaponMountPose succeeds for valid hand and offset");
        assert(mounted.IsTracked && mounted.PoseValid && mounted.TimestampNs == 7000UL &&
            Math.Abs(mounted.Position.X - 1.5f) < 1e-4f &&
            Math.Abs(mounted.Position.Y - 2.0f) < 1e-4f &&
            Math.Abs(mounted.Position.Z - 3.0f) < 1e-4f,
            "ComposeWeaponMountPose rotates local offset into world space accurately");
        // Verify angular velocity lever arm: omega=(0,2,0) x r=(0.5,0,0) = (0, 0, -1.0)
        assert(mounted.VelocityValid &&
            Math.Abs(mounted.LinearVelocity.X) < 1e-4f &&
            Math.Abs(mounted.LinearVelocity.Y) < 1e-4f &&
            Math.Abs(mounted.LinearVelocity.Z - (-1.0f)) < 1e-4f,
            "ComposeWeaponMountPose adds omega x r lever-arm velocity");
        // Verify composed quaternion is unit length.
        double qLenSq = (double)mounted.Rotation.X * mounted.Rotation.X +
                        (double)mounted.Rotation.Y * mounted.Rotation.Y +
                        (double)mounted.Rotation.Z * mounted.Rotation.Z +
                        (double)mounted.Rotation.W * mounted.Rotation.W;
        assert(Math.Abs(qLenSq - 1.0) < 1e-5, "Composed weapon-mount rotation is unit quaternion");

        // Invalid offset / untracked hand refused fail-closed.
        var badOffset = new NativeInputVec3(float.NaN, 0.0f, 0.0f);
        assert(!NativeInputSixDofPoseProvider.ComposeWeaponMountPose(
            ref handYaw90, ref badOffset, ref pitchOffset, out mounted) && !mounted.PoseValid,
            "ComposeWeaponMountPose rejects NaN local position offset");
        var badRot = new NativeInputQuat(0.0f, 0.0f, 0.0f, 0.0f);
        assert(!NativeInputSixDofPoseProvider.ComposeWeaponMountPose(
            ref handYaw90, ref localOffset, ref badRot, out mounted) && !mounted.PoseValid,
            "ComposeWeaponMountPose rejects zero-norm local rotation offset");
        assert(!NativeInputSixDofPoseProvider.ComposeWeaponMountPose(
            ref untrackedLeft, ref localOffset, ref pitchOffset, out mounted) && !mounted.PoseValid,
            "ComposeWeaponMountPose rejects untracked hand pose");

        // 6. OpenVR TrackedDevicePose_t adapter: matrix -> unit quaternion + 0 B steady-state.
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var vrProvider = new NativeInputSixDofPoseProvider(true, vrAdapter);
        var vrPoses = new TrackedDevicePose_t[4];
        vrPoses[0] = MakeOpenVrPose(0.0f, 1.7f, 0.0f, false, true, true, ETrackingResult.Running_OK);
        vrPoses[1] = MakeOpenVrPose(-0.25f, 1.0f, 0.35f, true, true, true, ETrackingResult.Running_OK);
        vrPoses[2] = MakeOpenVrPose(0.25f, 1.0f, 0.35f, false, true, false, ETrackingResult.Running_OutOfRange);

        vrAdapter.UpdateFromTrackedPoses(vrPoses, 1u, 2u, 9000UL);
        assert(vrProvider.Sample(out snap) && snap.Valid &&
            snap.Hmd.PoseValid && snap.LeftHand.PoseValid && !snap.RightHand.PoseValid &&
            Math.Abs(snap.LeftHand.Position.X - (-0.25f)) < 1e-5f &&
            Math.Abs(snap.LeftHand.Rotation.Y - invSqrt2) < 1e-4f &&
            Math.Abs(snap.LeftHand.Rotation.W - invSqrt2) < 1e-4f,
            "OpenVR adapter extracts valid HMD + 90-deg yaw LeftHand and rejects out-of-range RightHand");

        // Degenerate zero matrix rejected fail-closed.
        vrPoses[1].mDeviceToAbsoluteTracking = default(HmdMatrix34_t);
        vrAdapter.UpdateFromTrackedPoses(vrPoses, 1u, 2u, 9001UL);
        assert(vrProvider.Sample(out snap) && snap.Hmd.PoseValid && !snap.LeftHand.PoseValid,
            "OpenVR adapter rejects degenerate zero rotation matrix fail-closed");

        // 0 B steady-state OpenVR sampling.
        vrPoses[1] = MakeOpenVrPose(-0.25f, 1.0f, 0.35f, true, true, true, ETrackingResult.Running_OK);
        vrPoses[2] = MakeOpenVrPose(0.25f, 1.0f, 0.35f, false, true, true, ETrackingResult.Running_OK);
        long vrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            vrAdapter.UpdateFromTrackedPoses(vrPoses, 1u, 2u, (ulong)(10000 + i));
            assert(vrProvider.Sample(out snap) && snap.Valid && snap.LeftHand.PoseValid && snap.RightHand.PoseValid,
                "OpenVR steady-state sample succeeds");
        }
        long vrAlloc = GC.GetTotalAllocatedBytes(true) - vrBefore;
        assert(vrAlloc == 0L, "1000 steady-state OpenVR 6DOF frames allocate 0 B (got " + vrAlloc + ")");
    }
}
