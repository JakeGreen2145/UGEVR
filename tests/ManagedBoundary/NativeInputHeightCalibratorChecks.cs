using System;
using Ugevr;

static class NativeInputHeightCalibratorChecks
{
    private static NativeInputHandPose MakeYawPitchRollPose(
        float px, float py, float pz,
        double yawDeg, double pitchDeg, double rollDeg,
        ulong ts)
    {
        double hy = yawDeg * Math.PI / 360.0;
        double hp = pitchDeg * Math.PI / 360.0;
        double hr = rollDeg * Math.PI / 360.0;
        var qYaw = new NativeInputQuat(0f, (float)Math.Sin(hy), 0f, (float)Math.Cos(hy));
        var qPitch = new NativeInputQuat((float)Math.Sin(hp), 0f, 0f, (float)Math.Cos(hp));
        var qRoll = new NativeInputQuat(0f, 0f, (float)Math.Sin(hr), (float)Math.Cos(hr));
        var qYP = NativeInputQuat.Multiply(ref qYaw, ref qPitch);
        var qAll = NativeInputQuat.Multiply(ref qYP, ref qRoll);

        var pose = new NativeInputHandPose();
        pose.IsTracked = true;
        pose.PoseValid = true;
        pose.Position = new NativeInputVec3(px, py, pz);
        pose.Rotation = qAll;
        pose.TimestampNs = ts;
        return pose;
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Env opt-in defaults OFF and disabled calibrator allocates 0 B.
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputSeatedStandingHeightCalibrator.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputSeatedStandingHeightCalibrator.OptInEnvironmentKey, null);
            assert(!NativeInputSeatedStandingHeightCalibrator.IsEnvOptInEnabled(),
                "NativeInputSeatedStandingHeightCalibrator env opt-in defaults OFF");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputSeatedStandingHeightCalibrator.OptInEnvironmentKey, priorEnv);
        }

        var hmd = MakeYawPitchRollPose(1.0f, 1.2f, -0.5f, 90.0, 0.0, 0.0, 100UL);
        var disabled = new NativeInputSeatedStandingHeightCalibrator(false, NativeInputHeightCalibratorConfig.DefaultStanding());
        assert(!disabled.Enabled, "Disabled height calibrator reports Enabled=false");
        NativeInputRigCalibrationOffset offset;
        NativeInputHandPose calibrated;
        NativeInputHeightCalibratorDiagnostics diag;
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!disabled.RecalibrateHeight(ref hmd), "Disabled RecalibrateHeight returns false");
            assert(!disabled.RecenterYawAndPosition(ref hmd), "Disabled RecenterYawAndPosition returns false");
            assert(!disabled.ApplyToPose(ref hmd, out calibrated), "Disabled ApplyToPose returns false");
            disabled.ReadOffset(out offset);
            assert(!offset.Valid, "Disabled ReadOffset reports Valid=false");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        disabled.ReadDiagnostics(out diag);
        assert(disAlloc == 0L && diag.HeightCalibrations == 0UL && diag.YawRecenters == 0UL,
            "Disabled height calibrator allocates 0 B and performs 0 calibrations (got " + disAlloc + ")");

        // 2. Seated/Standing height calibration + clamping to [-1.5m, +1.5m].
        var cfg = NativeInputHeightCalibratorConfig.DefaultStanding();
        cfg.TargetStandingEyeHeightMeters = 1.65f;
        cfg.SeatedHeightOffsetMeters = 0.45f;
        var cal = new NativeInputSeatedStandingHeightCalibrator(true, cfg);

        assert(cal.RecalibrateHeight(ref hmd), "Height recalibration succeeds for valid HMD");
        cal.ReadOffset(out offset);
        assert(offset.Valid && offset.Mode == NativeInputPlayspaceMode.Standing &&
            Math.Abs(offset.PositionOffset.Y - 0.45f) < 1e-4f,
            "Standing height offset aligns HMD Y=1.20m to target 1.65m (+0.45m)");

        assert(cal.ToggleMode() && cal.Mode == NativeInputPlayspaceMode.Seated, "ToggleMode switches to Seated");
        cal.ReadOffset(out offset);
        assert(Math.Abs(offset.PositionOffset.Y - 0.90f) < 1e-4f,
            "Seated mode adds SeatedHeightOffsetMeters (+0.45m -> +0.90m)");

        assert(cal.ToggleMode() && cal.Mode == NativeInputPlayspaceMode.Standing, "ToggleMode returns to Standing");
        cal.ReadOffset(out offset);
        assert(Math.Abs(offset.PositionOffset.Y - 0.45f) < 1e-4f,
            "Returning to Standing restores exact standing height offset");

        // Clamping test: extreme HMD Y=-5.0m clamps to +1.50m; Y=+10.0m clamps to -1.50m.
        var lowHmd = MakeYawPitchRollPose(0f, -5.0f, 0f, 0.0, 0.0, 0.0, 200UL);
        assert(cal.RecalibrateHeight(ref lowHmd), "Extreme low HMD height calibrates cleanly");
        cal.ReadOffset(out offset);
        assert(Math.Abs(offset.PositionOffset.Y - 1.50f) < 1e-4f, "Vertical offset clamps to +1.50m upper bound");

        var highHmd = MakeYawPitchRollPose(0f, 10.0f, 0f, 0.0, 0.0, 0.0, 201UL);
        assert(cal.RecalibrateHeight(ref highHmd), "Extreme high HMD height calibrates cleanly");
        cal.ReadOffset(out offset);
        assert(Math.Abs(offset.PositionOffset.Y - (-1.50f)) < 1e-4f, "Vertical offset clamps to -1.50m lower bound");

        // 3. Yaw & XZ Position Recenter across cardinal and diagonal headings (ignoring pitch & roll).
        double[] testHeadings = new double[] { 0.0, 90.0, -90.0, 180.0, 45.0, -135.0 };
        var unitZ = new NativeInputVec3(0f, 0f, 1f);
        for (int i = 0; i < testHeadings.Length; i++)
        {
            var pose = MakeYawPitchRollPose(1.5f, 1.65f, -0.75f, testHeadings[i], 20.0, -15.0, (ulong)(300 + i));
            assert(cal.RecalibrateHeight(ref pose) && cal.RecenterYawAndPosition(ref pose),
                "Height + yaw recenter succeeds for heading " + testHeadings[i]);
            assert(cal.ApplyToPose(ref pose, out calibrated) && calibrated.PoseValid,
                "ApplyToPose succeeds after recenter for heading " + testHeadings[i]);
            assert(Math.Abs(calibrated.Position.X) < 1e-4f &&
                Math.Abs(calibrated.Position.Z) < 1e-4f &&
                Math.Abs(calibrated.Position.Y - 1.65f) < 1e-4f,
                "Recentered HMD sits at XZ=(0,0) and Y=1.65m for heading " + testHeadings[i]);
            var fwd = NativeInputQuat.RotateVector(ref calibrated.Rotation, ref unitZ);
            assert(Math.Abs(fwd.X) < 1e-3f && fwd.Z > 0.5f,
                "Recentered HMD horizontal forward aligns with +Z for heading " + testHeadings[i]);
        }

        // 4. Straight-up / straight-down gimbal-lock & NaN/Inf fail-closed rejection.
        cal.ReadOffset(out NativeInputRigCalibrationOffset priorOffset);
        var straightUp = MakeYawPitchRollPose(0f, 1.6f, 0f, 0.0, -89.5, 0.0, 400UL);
        var straightDown = MakeYawPitchRollPose(0f, 1.6f, 0f, 0.0, 89.5, 0.0, 401UL);
        assert(!cal.RecenterYawAndPosition(ref straightUp), "Straight-up gimbal-locked gaze is rejected fail-closed");
        assert(!cal.RecenterYawAndPosition(ref straightDown), "Straight-down gimbal-locked gaze is rejected fail-closed");

        var nanHmd = MakeYawPitchRollPose(float.NaN, 1.6f, 0f, 0.0, 0.0, 0.0, 402UL);
        var zeroQuatHmd = MakeYawPitchRollPose(0f, 1.6f, 0f, 0.0, 0.0, 0.0, 403UL);
        zeroQuatHmd.Rotation = new NativeInputQuat(0f, 0f, 0f, 0f);
        assert(!cal.RecalibrateHeight(ref nanHmd) && !cal.RecenterYawAndPosition(ref zeroQuatHmd),
            "NaN position and zero-norm quaternion are rejected fail-closed");

        cal.ReadOffset(out offset);
        assert(offset.YawOffsetRadians == priorOffset.YawOffsetRadians &&
            offset.PositionOffset.Y == priorOffset.PositionOffset.Y,
            "Rejected poses preserve prior valid calibration state");
        cal.ReadDiagnostics(out diag);
        assert(diag.GimbalLockRejections == 2UL && diag.InvalidPosesRejected == 4UL,
            "Diagnostics accurately count gimbal-lock and invalid-pose rejections");

        // 5. 1,200 steady-state frames allocate 0 B.
        var steadyHmd = MakeYawPitchRollPose(0.5f, 1.6f, 0.25f, 30.0, 5.0, 0.0, 1000UL);
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1200; i++)
        {
            steadyHmd.TimestampNs = (ulong)(1000 + i);
            steadyHmd.Position.X = 0.5f + (i & 7) * 0.01f;
            assert(cal.ApplyToPose(ref steadyHmd, out calibrated) && calibrated.PoseValid,
                "Steady-state ApplyToPose succeeds");
            cal.ReadOffset(out offset);
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "1200 steady-state height/recenter ApplyToPose frames allocate 0 B (got " + steadyAlloc + ")");

        // 6. Reset() clears all offsets and diagnostics cleanly.
        cal.Reset();
        cal.ReadOffset(out offset);
        cal.ReadDiagnostics(out diag);
        assert(offset.Valid && offset.PositionOffset.X == 0f && offset.PositionOffset.Y == 0f && offset.PositionOffset.Z == 0f &&
            offset.YawOffsetRadians == 0f && offset.YawOffsetDegrees == 0f &&
            diag.HeightCalibrations == 0UL && diag.YawRecenters == 0UL && diag.InvalidPosesRejected == 0UL,
            "Reset clears all calibration offsets and diagnostics cleanly");
    }
}
