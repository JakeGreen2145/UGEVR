using System;
using Ugevr;

static class NativeInputLocomotionComfortControllerChecks
{
    public static void Run(Action<bool, string> assert)
    {
        // 1. Env opt-in defaults OFF and disabled controller allocates 0 B.
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputLocomotionComfortController.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputLocomotionComfortController.OptInEnvironmentKey, null);
            assert(!NativeInputLocomotionComfortController.IsEnvOptInEnabled(),
                "NativeInputLocomotionComfortController env opt-in defaults OFF");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputLocomotionComfortController.OptInEnvironmentKey, priorEnv);
        }

        var disabled = new NativeInputLocomotionComfortController(false, NativeInputLocomotionComfortConfig.DefaultSnapTurn());
        assert(!disabled.Enabled, "Disabled comfort controller reports Enabled=false");
        NativeInputComfortOutput output;
        NativeInputComfortDiagnostics diag;
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!disabled.Step(0.011f, true, 0.5f, 0.5f, 0.9f, out output) && !output.Valid,
                "Disabled comfort controller returns false");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        disabled.ReadDiagnostics(out diag);
        assert(disAlloc == 0L && diag.FramesStepped == 0UL,
            "Disabled comfort controller allocates 0 B and steps 0 frames (got " + disAlloc + ")");

        // 2. Snap-turn hysteresis latch + cooldown.
        var snapCfg = NativeInputLocomotionComfortConfig.DefaultSnapTurn();
        snapCfg.SnapAngleDegrees = 45.0f;
        snapCfg.SnapEngageThreshold = 0.70f;
        snapCfg.SnapReleaseThreshold = 0.35f;
        snapCfg.SnapCooldownSeconds = 0.20f;
        var snap = new NativeInputLocomotionComfortController(true, snapCfg);

        // Engage right -> triggers exactly one +45 deg snap.
        assert(snap.Step(0.011f, true, 0f, 0f, 0.85f, out output) && output.Valid &&
            output.SnapTurnTriggered && Math.Abs(output.YawDeltaDegrees - 45.0f) < 1e-4f && snap.SnapLatched,
            "Snap-turn triggers one +45 deg step on engage");

        // Holding stick above release threshold does NOT re-trigger even after cooldown expires.
        for (int i = 0; i < 30; i++)
        {
            assert(snap.Step(0.02f, true, 0f, 0f, 0.50f, out output) && !output.SnapTurnTriggered &&
                output.YawDeltaDegrees == 0.0f && snap.SnapLatched,
                "Snap-turn hysteresis latch suppresses repeat while stick stays above release threshold");
        }

        // Release below release threshold -> unlatches.
        assert(snap.Step(0.011f, true, 0f, 0f, 0.20f, out output) && !output.SnapTurnTriggered && !snap.SnapLatched,
            "Snap-turn unlatches when stick drops below release threshold");

        // Engage left -> triggers -45 deg snap, then immediate release + re-engage blocked by cooldown.
        assert(snap.Step(0.011f, true, 0f, 0f, -0.90f, out output) && output.SnapTurnTriggered &&
            Math.Abs(output.YawDeltaDegrees - (-45.0f)) < 1e-4f,
            "Snap-turn triggers -45 deg step on left engage");
        assert(snap.Step(0.011f, true, 0f, 0f, 0.0f, out output) && !snap.SnapLatched,
            "Snap-turn unlatches immediately on neutral");
        assert(snap.Step(0.05f, true, 0f, 0f, -0.90f, out output) && !output.SnapTurnTriggered,
            "Snap-turn cooldown blocks rapid re-trigger within cooldown window");
        assert(snap.Step(0.20f, true, 0f, 0f, -0.90f, out output) && output.SnapTurnTriggered &&
            Math.Abs(output.YawDeltaDegrees - (-45.0f)) < 1e-4f,
            "Snap-turn re-triggers once cooldown expires");

        // 3. Smooth-turn deadzone & strict dt clamping [0, 0.25s].
        var smoothCfg = NativeInputLocomotionComfortConfig.DefaultSmoothTurn();
        smoothCfg.SmoothTurnDegreesPerSecond = 100.0f;
        smoothCfg.TurnDeadzone = 0.20f;
        var smooth = new NativeInputLocomotionComfortController(true, smoothCfg);

        assert(smooth.Step(0.05f, true, 0f, 0f, 0.15f, out output) && output.YawDeltaDegrees == 0.0f,
            "Smooth-turn ignores stick input inside deadzone");
        // Huge dt=5.0s must be clamped to MaxDeltaSeconds=0.25s -> 100 deg/s * 0.25s = 25 deg!
        assert(smooth.Step(5.0f, true, 0f, 0f, 1.0f, out output) &&
            Math.Abs(output.YawDeltaDegrees - 25.0f) < 1e-4f,
            "Smooth-turn clamps excessive deltaSeconds to MaxDeltaSeconds (0.25s)");

        // 4. Dynamic comfort vignette attack/release + focus-loss decay.
        var vigCfg = NativeInputLocomotionComfortConfig.DefaultSmoothTurn();
        vigCfg.MaxVignetteIntensity = 0.60f;
        vigCfg.VignetteAttackRatePerSecond = 4.0f;
        vigCfg.VignetteReleaseRatePerSecond = 2.0f;
        var vig = new NativeInputLocomotionComfortController(true, vigCfg);

        assert(vig.Step(0.10f, true, 0f, 1.0f, 0f, out output) &&
            Math.Abs(output.VignetteIntensity - 0.40f) < 1e-4f,
            "Vignette ramps up at attack rate during full forward locomotion");
        assert(vig.Step(0.10f, true, 0f, 1.0f, 0f, out output) &&
            Math.Abs(output.VignetteIntensity - 0.60f) < 1e-4f,
            "Vignette caps cleanly at MaxVignetteIntensity");
        // Focus loss decays vignette cleanly to 0 and clears yaw output.
        assert(vig.Step(0.15f, false, 0f, 1.0f, 1.0f, out output) && output.YawDeltaDegrees == 0.0f &&
            Math.Abs(output.VignetteIntensity - 0.30f) < 1e-4f,
            "Focus loss suppresses turn and decays vignette at release rate");
        assert(vig.Step(0.20f, false, 0f, 1.0f, 1.0f, out output) && output.VignetteIntensity == 0.0f,
            "Sustained focus loss decays vignette cleanly to 0");
        vig.ReadDiagnostics(out diag);
        assert(diag.FocusLossResets == 1UL, "Focus loss increments FocusLossResets once per transition");

        // 5. NaN/Inf and negative dt rejected fail-closed.
        assert(!vig.Step(float.NaN, true, 0f, 0f, 0f, out output) && !output.Valid,
            "NaN deltaSeconds rejected fail-closed");
        assert(!vig.Step(-0.01f, true, 0f, 0f, 0f, out output) && !output.Valid,
            "Negative deltaSeconds rejected fail-closed");
        assert(!vig.Step(0.011f, true, float.PositiveInfinity, 0f, 0f, out output) && !output.Valid,
            "Infinite moveX rejected fail-closed");
        assert(!vig.Step(0.011f, true, 0f, 0f, float.NaN, out output) && !output.Valid,
            "NaN turnX rejected fail-closed");
        vig.ReadDiagnostics(out diag);
        assert(diag.InvalidInputsRejected == 4UL, "All 4 invalid inputs increment InvalidInputsRejected");

        // 6. Focus loss with invalid input (NaN axes or invalid dt) still clears snap latch & cooldown,
        // only decays vignette when dt is valid, and recovers cleanly on refocus.
        var flCfg = NativeInputLocomotionComfortConfig.DefaultSnapTurn();
        flCfg.SnapCooldownSeconds = 1.0f;
        flCfg.VignetteAttackRatePerSecond = 10.0f;
        flCfg.VignetteReleaseRatePerSecond = 2.0f;
        var fl = new NativeInputLocomotionComfortController(true, flCfg);
        assert(fl.Step(0.10f, true, 0f, 1.0f, 0.90f, out output) && output.SnapTurnTriggered && fl.SnapLatched,
            "Focus-loss invalid-input test latches snap turn and raises vignette");
        float vigBeforeLoss = fl.CurrentVignetteIntensity;
        // Focus loss with NaN dt: clears snap latch + cooldown, increments FocusLossResets & InvalidInputsRejected, does NOT decay vignette.
        assert(!fl.Step(float.NaN, false, float.NaN, float.NaN, float.NaN, out output) &&
            !output.Valid && !fl.SnapLatched && Math.Abs(fl.CurrentVignetteIntensity - vigBeforeLoss) < 1e-5f,
            "Focus loss with NaN dt clears snap latch without advancing vignette decay");
        // Focus loss with valid dt + NaN axes: advances vignette decay cleanly.
        assert(!fl.Step(0.10f, false, float.NaN, 0f, 0f, out output) && !output.Valid &&
            fl.CurrentVignetteIntensity < vigBeforeLoss,
            "Focus loss with valid dt and NaN axes still decays vignette");
        fl.ReadDiagnostics(out diag);
        assert(diag.FocusLossResets == 1UL && diag.InvalidInputsRejected == 2UL,
            "Focus loss with invalid input increments FocusLossResets once and InvalidInputsRejected twice");
        // Recovery: since latch and 1.0s cooldown were cleared on disconnect, fresh snap turn engages immediately.
        assert(fl.Step(0.011f, true, 0f, 0f, 0.90f, out output) && output.Valid && output.SnapTurnTriggered,
            "Refocus after disconnect with invalid input recovers cleanly and accepts fresh snap turn");

        // 7. Reset() clears state and diagnostics with zero carryover.
        vig.Step(0.10f, true, 0f, 1.0f, 0f, out output);
        assert(vig.CurrentVignetteIntensity > 0.0f, "Vignette active before Reset");
        vig.Reset();
        vig.ReadDiagnostics(out diag);
        assert(vig.CurrentVignetteIntensity == 0.0f && !vig.SnapLatched &&
            diag.FramesStepped == 0UL && diag.InvalidInputsRejected == 0UL && diag.FocusLossResets == 0UL,
            "Reset clears vignette, snap latch, and diagnostics with zero carryover");

        // 7. 1,200 steady-state frames allocate 0 B.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1200; i++)
        {
            float turn = (i & 31) < 16 ? 0.85f : 0.0f;
            float moveY = (i & 15) < 8 ? 0.8f : 0.0f;
            assert(snap.Step(0.011f, true, 0f, moveY, turn, out output) && output.Valid,
                "Steady-state comfort step succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "1200 steady-state comfort frames allocate 0 B (got " + steadyAlloc + ")");
    }
}
