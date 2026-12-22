using System;
using Ugevr;

static class NativeInputPointerRayRouterChecks
{
    public static void Run(Action<bool, string> assert)
    {
        CheckDisabledZeroCostAndZeroAlloc(assert);
        CheckRayOriginDirectionAndLocalOffsetMath(assert);
        CheckTremorSmoothingStability(assert);
        CheckTriggerPressHoldReleaseHysteresis(assert);
        CheckFocusLossAutoReleaseIncludingInvalidDisconnectInput(assert);
        CheckTrackingLossAutoRelease(assert);
        CheckNaNInfAndOutOfRangeFailClosedRejection(assert);
        CheckResetAutoReleaseAndStateClear(assert);
        CheckHandChangeReleasesOldHandAndRequiresFreshPress(assert);
        CheckSnapshotHandSelection(assert);
        CheckSteadyStateZeroAlloc(assert);
    }

    private static NativeInputHandPose MakeHand(
        float x, float y, float z,
        NativeInputQuat rot,
        bool tracked = true,
        bool valid = true)
    {
        return new NativeInputHandPose
        {
            IsTracked = tracked,
            PoseValid = valid,
            Position = new NativeInputVec3(x, y, z),
            Rotation = rot,
            LinearVelocity = NativeInputVec3.Zero,
            AngularVelocity = NativeInputVec3.Zero,
            VelocityValid = true,
            TimestampNs = 1000,
        };
    }

    private static NativeInputQuat YawDegrees(float degrees)
    {
        double half = degrees * Math.PI / 360.0;
        return new NativeInputQuat(0.0f, (float)Math.Sin(half), 0.0f, (float)Math.Cos(half));
    }

    private static NativeInputQuat PitchDegrees(float degrees)
    {
        double half = degrees * Math.PI / 360.0;
        return new NativeInputQuat((float)Math.Sin(half), 0.0f, 0.0f, (float)Math.Cos(half));
    }

    private static bool Near(float actual, float expected, float eps = 1e-4f)
    {
        return Math.Abs(actual - expected) <= eps;
    }

    private static void CheckDisabledZeroCostAndZeroAlloc(Action<bool, string> assert)
    {
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputPointerRayRouter.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputPointerRayRouter.OptInEnvironmentKey, null);
            assert(!NativeInputPointerRayRouter.IsEnvOptInEnabled(), "Pointer ray router must be disabled by default");

            var router = new NativeInputPointerRayRouter(NativeInputPointerRayConfig.Default());
            assert(!router.Enabled, "Router constructed without opt-in must report Enabled=false");

            var hand = MakeHand(0.2f, 1.1f, 0.3f, NativeInputQuat.Identity);
            // Warm up JIT
            var warm = router.Step(ref hand, 1.0f, 0.011f, true);
            assert(!warm.Valid && !warm.Pressed && !warm.JustPressed && !warm.JustReleased,
                "Disabled router must return empty invalid ray state");

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; ++i)
            {
                var state = router.Step(ref hand, 1.0f, 0.011f, true);
                if (state.Valid || state.Pressed)
                {
                    assert(false, "Disabled router must never produce valid or pressed state");
                }
            }
            long after = GC.GetAllocatedBytesForCurrentThread();
            assert(after - before == 0, "Disabled pointer ray router must allocate 0 bytes");

            var diag = router.ReadDiagnostics();
            assert(diag.FramesStepped == 0 && diag.ValidRayFrames == 0 && diag.PressTransitions == 0,
                "Disabled router must perform zero updates");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputPointerRayRouter.OptInEnvironmentKey, priorEnv);
        }
    }

    private static void CheckRayOriginDirectionAndLocalOffsetMath(Action<bool, string> assert)
    {
        var cfg = NativeInputPointerRayConfig.DefaultRightHand();
        cfg.SmoothingEnabled = false;
        cfg.LocalOriginOffset = new NativeInputVec3(0.0f, 0.05f, 0.10f);
        // Pitch down 30 deg locally, hand rotated +90 deg yaw (+Z -> +X)
        cfg.LocalRotationOffset = PitchDegrees(30.0f);
        cfg.MaxRayDistanceMeters = 12.0f;

        var router = new NativeInputPointerRayRouter(true, cfg);
        var hand = MakeHand(1.0f, 1.2f, -0.5f, YawDegrees(90.0f));
        var state = router.Step(ref hand, 0.0f, 0.011f, true);

        assert(state.Valid, "Valid hand pose must produce valid ray state");
        assert(state.Hand == NativeInputMountHand.Right, "Ray state must report configured hand");
        assert(Near(state.MaxDistanceMeters, 12.0f), "Ray state must report configured max distance");

        // Hand yaw +90 deg rotates local (0, 0.05, 0.10) -> (+0.10, 0.05, 0)
        assert(Near(state.Origin.X, 1.10f, 1e-4f), "World ray origin X mismatch");
        assert(Near(state.Origin.Y, 1.25f, 1e-4f), "World ray origin Y mismatch");
        assert(Near(state.Origin.Z, -0.50f, 1e-4f), "World ray origin Z mismatch");

        // Local +Z pitched +30 deg around X -> (0, -sin(30), cos(30)), then yawed +90 deg around Y -> (cos(30), -sin(30), 0)
        float expectedX = (float)Math.Cos(Math.PI / 6.0);
        float expectedY = -(float)Math.Sin(Math.PI / 6.0);
        assert(Near(state.Direction.X, expectedX, 1e-4f), "World ray direction X mismatch");
        assert(Near(state.Direction.Y, expectedY, 1e-4f), "World ray direction Y mismatch");
        assert(Near(state.Direction.Z, 0.0f, 1e-4f), "World ray direction Z mismatch");

        double lenSq = (double)state.Direction.X * state.Direction.X +
                       (double)state.Direction.Y * state.Direction.Y +
                       (double)state.Direction.Z * state.Direction.Z;
        assert(Math.Abs(lenSq - 1.0) < 1e-5, "Ray direction must be unit length");
    }

    private static void CheckTremorSmoothingStability(Action<bool, string> assert)
    {
        var cfg = NativeInputPointerRayConfig.DefaultRightHand();
        cfg.SmoothingEnabled = true;
        cfg.PositionSmoothingCutoffHz = 5.0f;
        cfg.DirectionSmoothingCutoffHz = 5.0f;

        var router = new NativeInputPointerRayRouter(true, cfg);

        // First frame snaps to initial pose
        var baseHand = MakeHand(0.0f, 1.0f, 0.0f, NativeInputQuat.Identity);
        var first = router.Step(ref baseHand, 0.0f, 1.0f / 90.0f, true);
        assert(first.Valid && Near(first.Origin.X, 0.0f) && Near(first.Direction.Z, 1.0f),
            "Initial smoothed frame must match exact initial pose");

        // Inject high-frequency alternating hand tremor (+/- 2 cm, +/- 4 deg yaw at 90 Hz)
        float maxSmoothedPosExcursion = 0.0f;
        float maxSmoothedDirXExcursion = 0.0f;
        float rawDirX = (float)Math.Sin(4.0 * Math.PI / 180.0);

        for (int i = 0; i < 60; ++i)
        {
            float sign = (i % 2 == 0) ? 1.0f : -1.0f;
            var jittered = MakeHand(sign * 0.02f, 1.0f, 0.0f, YawDegrees(sign * 4.0f));
            var s = router.Step(ref jittered, 0.0f, 1.0f / 90.0f, true);
            assert(s.Valid, "Tremor frame must remain valid");
            double dirLenSq = (double)s.Direction.X * s.Direction.X +
                              (double)s.Direction.Y * s.Direction.Y +
                              (double)s.Direction.Z * s.Direction.Z;
            assert(Math.Abs(dirLenSq - 1.0) < 1e-4, "Smoothed direction must stay unit length");

            if (i >= 10)
            {
                maxSmoothedPosExcursion = Math.Max(maxSmoothedPosExcursion, Math.Abs(s.Origin.X));
                maxSmoothedDirXExcursion = Math.Max(maxSmoothedDirXExcursion, Math.Abs(s.Direction.X));
            }
        }

        assert(maxSmoothedPosExcursion < 0.008f,
            "Exponential smoothing must attenuate high-frequency position tremor");
        assert(maxSmoothedDirXExcursion < rawDirX * 0.45f,
            "Exponential smoothing must attenuate high-frequency angular tremor");

        // Large dt is clamped to MaxDeltaSeconds without NaN/Inf
        var stepped = MakeHand(1.0f, 1.0f, 0.0f, YawDegrees(90.0f));
        var largeDt = router.Step(ref stepped, 0.0f, 5.0f, true);
        assert(largeDt.Valid && largeDt.Origin.IsFinite() && largeDt.Direction.IsFinite(),
            "Large positive dt must clamp safely without non-finite output");
    }

    private static void CheckTriggerPressHoldReleaseHysteresis(Action<bool, string> assert)
    {
        var cfg = NativeInputPointerRayConfig.DefaultRightHand();
        cfg.SmoothingEnabled = false;
        cfg.PressThreshold = 0.75f;
        cfg.ReleaseThreshold = 0.45f;

        var router = new NativeInputPointerRayRouter(true, cfg);
        var hand = MakeHand(0.0f, 1.0f, 0.0f, NativeInputQuat.Identity);

        // Below press threshold -> not pressed
        var s0 = router.Step(ref hand, 0.74f, 0.011f, true);
        assert(s0.Valid && !s0.Pressed && !s0.JustPressed && !s0.JustReleased,
            "Trigger below PressThreshold must not press");

        // Cross press threshold -> JustPressed once
        var s1 = router.Step(ref hand, 0.75f, 0.011f, true);
        assert(s1.Valid && s1.Pressed && s1.JustPressed && !s1.JustReleased,
            "Trigger reaching PressThreshold must emit JustPressed=true and Pressed=true");

        // Stay in hysteresis deadband (0.50 > 0.45) -> remains held, JustPressed=false
        var s2 = router.Step(ref hand, 0.50f, 0.011f, true);
        assert(s2.Valid && s2.Pressed && !s2.JustPressed && !s2.JustReleased,
            "Trigger inside hysteresis band must stay pressed without re-triggering JustPressed");

        // Drop to ReleaseThreshold -> JustReleased once
        var s3 = router.Step(ref hand, 0.45f, 0.011f, true);
        assert(s3.Valid && !s3.Pressed && !s3.JustPressed && s3.JustReleased,
            "Trigger at ReleaseThreshold must emit JustReleased=true and Pressed=false");

        // Stay below PressThreshold -> remains released, JustReleased=false
        var s4 = router.Step(ref hand, 0.60f, 0.011f, true);
        assert(s4.Valid && !s4.Pressed && !s4.JustPressed && !s4.JustReleased,
            "Trigger below PressThreshold after release must remain released");

        var diag = router.ReadDiagnostics();
        assert(diag.PressTransitions == 1 && diag.ReleaseTransitions == 1,
            "Diagnostics must count exact press and release transitions");
    }

    private static void CheckFocusLossAutoReleaseIncludingInvalidDisconnectInput(Action<bool, string> assert)
    {
        var router = new NativeInputPointerRayRouter(true, NativeInputPointerRayConfig.DefaultRightHand());
        var hand = MakeHand(0.0f, 1.0f, 0.0f, NativeInputQuat.Identity);

        var pressed = router.Step(ref hand, 0.90f, 0.011f, true);
        assert(pressed.Valid && pressed.Pressed && pressed.JustPressed, "Precondition: button pressed");

        // Focus lost with NaN pose, NaN trigger, and NaN dt (disconnect garbage)
        var garbageHand = MakeHand(float.NaN, float.PositiveInfinity, 0.0f,
            new NativeInputQuat(float.NaN, 0.0f, 0.0f, 0.0f));
        var lost1 = router.Step(ref garbageHand, float.NaN, float.NaN, false);
        assert(!lost1.Valid && !lost1.Pressed && !lost1.JustPressed && lost1.JustReleased,
            "Focus loss with invalid disconnect input must auto-release with JustReleased=true once");
        assert(!router.IsPressed, "Router IsPressed must be false after focus loss");

        // Second unfocused frame must NOT re-emit JustReleased
        var lost2 = router.Step(ref garbageHand, 1.0f, 0.011f, false);
        assert(!lost2.Valid && !lost2.Pressed && !lost2.JustReleased,
            "Subsequent unfocused frames must not re-emit JustReleased");

        // Recovery to focused at a new position should snap cleanly without stale smoothing
        var recoveredHand = MakeHand(2.0f, 1.5f, 0.5f, NativeInputQuat.Identity);
        var recovered = router.Step(ref recoveredHand, 0.0f, 0.011f, true);
        assert(recovered.Valid && Near(recovered.Origin.X, 2.0f) && !recovered.Pressed,
            "Recovery after focus loss must snap cleanly to new hand pose");

        var diag = router.ReadDiagnostics();
        assert(diag.FocusLossAutoReleases == 1 && diag.ReleaseTransitions == 1,
            "Focus-loss auto-release diagnostic must increment once");
    }

    private static void CheckTrackingLossAutoRelease(Action<bool, string> assert)
    {
        var router = new NativeInputPointerRayRouter(true, NativeInputPointerRayConfig.DefaultRightHand());
        var hand = MakeHand(0.0f, 1.0f, 0.0f, NativeInputQuat.Identity);

        var pressed = router.Step(ref hand, 0.85f, 0.011f, true);
        assert(pressed.Valid && pressed.Pressed, "Precondition: pressed while tracked");

        var untracked = MakeHand(float.NaN, 0.0f, 0.0f, new NativeInputQuat(0, 0, 0, 0), tracked: false, valid: false);
        var lost1 = router.Step(ref untracked, 0.90f, 0.011f, true);
        assert(!lost1.Valid && !lost1.Pressed && lost1.JustReleased,
            "Tracking loss must auto-release held trigger once");

        var lost2 = router.Step(ref untracked, 0.90f, 0.011f, true);
        assert(!lost2.Valid && !lost2.Pressed && !lost2.JustReleased,
            "Repeated untracked frame must not re-emit JustReleased");

        var diag = router.ReadDiagnostics();
        assert(diag.TrackingLossAutoReleases == 1 && diag.ReleaseTransitions == 1,
            "Tracking-loss auto-release diagnostic must increment once");
    }

    private static void CheckNaNInfAndOutOfRangeFailClosedRejection(Action<bool, string> assert)
    {
        var router = new NativeInputPointerRayRouter(true, NativeInputPointerRayConfig.DefaultRightHand());
        var good = MakeHand(0.0f, 1.0f, 0.0f, NativeInputQuat.Identity);

        // Press first, then feed invalid dt -> fail closed and auto-release
        assert(router.Step(ref good, 0.9f, 0.011f, true).Pressed, "Precondition: pressed");
        var badDt = router.Step(ref good, 0.9f, -0.01f, true);
        assert(!badDt.Valid && !badDt.Pressed && badDt.JustReleased,
            "Negative dt must be rejected fail-closed and auto-release held press");

        // NaN dt
        assert(!router.Step(ref good, 0.0f, float.NaN, true).Valid, "NaN dt must be rejected");
        // Inf dt
        assert(!router.Step(ref good, 0.0f, float.PositiveInfinity, true).Valid, "Inf dt must be rejected");
        // Out-of-range trigger (< 0 and > 1 and NaN)
        assert(!router.Step(ref good, -0.1f, 0.011f, true).Valid, "Negative trigger must be rejected");
        assert(!router.Step(ref good, 1.05f, 0.011f, true).Valid, "Trigger > 1.0 must be rejected");
        assert(!router.Step(ref good, float.NaN, 0.011f, true).Valid, "NaN trigger must be rejected");

        // Non-finite position
        var badPos = MakeHand(float.NaN, 1.0f, 0.0f, NativeInputQuat.Identity);
        assert(!router.Step(ref badPos, 0.0f, 0.011f, true).Valid, "NaN position must be rejected");

        // Zero-norm / non-unit quaternion
        var zeroQuat = MakeHand(0.0f, 1.0f, 0.0f, new NativeInputQuat(0.0f, 0.0f, 0.0f, 0.0f));
        assert(!router.Step(ref zeroQuat, 0.0f, 0.011f, true).Valid, "Zero-norm quaternion must be rejected");
        var scaledQuat = MakeHand(0.0f, 1.0f, 0.0f, new NativeInputQuat(0.0f, 0.0f, 0.0f, 2.0f));
        assert(!router.Step(ref scaledQuat, 0.0f, 0.011f, true).Valid, "Non-unit quaternion must be rejected");

        var diag = router.ReadDiagnostics();
        assert(diag.InvalidInputsRejected == 9, "All 9 invalid frames must be counted in diagnostics");
    }

    private static void CheckResetAutoReleaseAndStateClear(Action<bool, string> assert)
    {
        var router = new NativeInputPointerRayRouter(true, NativeInputPointerRayConfig.DefaultRightHand());
        var hand = MakeHand(0.0f, 1.0f, 0.0f, NativeInputQuat.Identity);

        assert(router.Step(ref hand, 0.95f, 0.011f, true).Pressed, "Precondition: pressed");
        var reset1 = router.Reset();
        assert(!reset1.Valid && !reset1.Pressed && reset1.JustReleased,
            "Reset while pressed must emit JustReleased=true once");
        assert(!router.IsPressed, "IsPressed must be false after Reset");

        var reset2 = router.Reset();
        assert(!reset2.Valid && !reset2.Pressed && !reset2.JustReleased,
            "Second Reset must not re-emit JustReleased");

        // Next valid frame at different pose snaps cleanly (smoothing cleared by Reset)
        var hand2 = MakeHand(3.0f, 2.0f, 1.0f, NativeInputQuat.Identity);
        var afterReset = router.Step(ref hand2, 0.0f, 0.011f, true);
        assert(afterReset.Valid && Near(afterReset.Origin.X, 3.0f),
            "First valid frame after Reset must snap directly to new pose");

        var diag = router.ReadDiagnostics();
        assert(diag.Resets == 2 && diag.ReleaseTransitions == 1,
            "Reset diagnostics must record both resets and single release transition");
    }

    private static void CheckHandChangeReleasesOldHandAndRequiresFreshPress(Action<bool, string> assert)
    {
        var rightCfg = NativeInputPointerRayConfig.DefaultRightHand();
        rightCfg.SmoothingEnabled = false;
        rightCfg.PressThreshold = 0.75f;
        rightCfg.ReleaseThreshold = 0.45f;

        var router = new NativeInputPointerRayRouter(true, rightCfg);
        var rightHand = MakeHand(0.3f, 1.1f, 0.2f, NativeInputQuat.Identity);

        var pressedRight = router.Step(ref rightHand, 0.90f, 0.011f, true);
        assert(pressedRight.Valid && pressedRight.Hand == NativeInputMountHand.Right &&
            pressedRight.Pressed && pressedRight.JustPressed,
            "Precondition: right hand pressed");

        // Switch active hand from Right -> Left while right hand was pressed.
        var leftCfg = rightCfg;
        leftCfg.Hand = NativeInputMountHand.Left;
        var handoffRelease = router.UpdateConfig(leftCfg);
        assert(!handoffRelease.Valid && handoffRelease.Hand == NativeInputMountHand.Right &&
            !handoffRelease.Pressed && handoffRelease.JustReleased,
            "Hand change while pressed must emit a release for the old hand");
        assert(!router.IsPressed, "IsPressed must be cleared immediately on hand change");

        // Step new Left hand with trigger strictly between release (0.45) and press (0.75):
        // must NOT carry over the old hand's press latch.
        var leftHand = MakeHand(-0.3f, 1.1f, 0.2f, NativeInputQuat.Identity);
        var midTrigger = router.Step(ref leftHand, 0.60f, 0.011f, true);
        assert(midTrigger.Valid && midTrigger.Hand == NativeInputMountHand.Left &&
            !midTrigger.Pressed && !midTrigger.JustPressed && !midTrigger.JustReleased,
            "New hand below PressThreshold must not inherit old hand's press latch");

        // Fresh press on the new Left hand (>= 0.75) presses cleanly.
        var freshPress = router.Step(ref leftHand, 0.80f, 0.011f, true);
        assert(freshPress.Valid && freshPress.Hand == NativeInputMountHand.Left &&
            freshPress.Pressed && freshPress.JustPressed && !freshPress.JustReleased,
            "New hand crossing PressThreshold must emit a fresh press");

        var diag = router.ReadDiagnostics();
        assert(diag.PressTransitions == 2 && diag.ReleaseTransitions == 1,
            "Diagnostics must count old hand release and new hand fresh press");
    }

    private static void CheckSnapshotHandSelection(Action<bool, string> assert)
    {
        var cfg = NativeInputPointerRayConfig.DefaultLeftHand();
        cfg.SmoothingEnabled = false;
        var router = new NativeInputPointerRayRouter(true, cfg);

        var snap = new NativeInputSixDofSnapshot
        {
            Valid = true,
            LeftHand = MakeHand(-0.4f, 1.1f, 0.2f, NativeInputQuat.Identity),
            RightHand = MakeHand(0.4f, 1.1f, 0.2f, NativeInputQuat.Identity),
        };

        var state = router.Step(ref snap, 0.85f, 0.011f, true);
        assert(state.Valid && state.Hand == NativeInputMountHand.Left && Near(state.Origin.X, -0.4f) && state.Pressed,
            "Snapshot overload must route configured left hand");

        snap.Valid = false;
        var invalidSnap = router.Step(ref snap, 0.85f, 0.011f, true);
        assert(!invalidSnap.Valid && !invalidSnap.Pressed && invalidSnap.JustReleased,
            "Invalid snapshot must auto-release held press as tracking loss");
    }

    private static void CheckSteadyStateZeroAlloc(Action<bool, string> assert)
    {
        var router = new NativeInputPointerRayRouter(true, NativeInputPointerRayConfig.DefaultRightHand());
        var hand = MakeHand(0.1f, 1.2f, 0.3f, NativeInputQuat.Identity);

        // Warm up JIT
        router.Step(ref hand, 0.8f, 1.0f / 90.0f, true);
        router.Step(ref hand, 0.2f, 1.0f / 90.0f, true);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            float t = (i % 40) < 20 ? 0.85f : 0.15f;
            hand.Position.X = 0.1f + (i % 7) * 0.001f;
            var s = router.Step(ref hand, t, 1.0f / 90.0f, true);
            if (!s.Valid)
            {
                assert(false, "Steady-state frame must be valid");
            }
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        assert(after - before == 0, "1200 steady-state pointer ray frames must allocate 0 bytes");

        var diag = router.ReadDiagnostics();
        assert(diag.ValidRayFrames == 1202, "Diagnostics must count all valid steady-state frames");
    }
}
