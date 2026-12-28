using System;
using Ugevr;
using static NativeInputFixtures;

static class NativeInputRuntimeHostComfortChecks
{
    private sealed class FakeStickControllerSource : INativeInputControllerSource
    {
        public float LeftX = 0.0f;
        public float LeftY = 0.0f;
        public float RightX = 0.0f;
        public bool MissingRight;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.ThumbstickX = LeftX;
            pair.Left.ThumbstickY = LeftY;
            var state = new Valve.VR.VRControllerState_t();
            state.rAxis0.x = RightX;
            OpenVrNativeInputControllerSource.TryDecode(state, out pair.Right);
            if (MissingRight) pair.Right = default;
            return true;
        }
    }
    private sealed class ReentrantShutdownPoseSource : ISixDofPoseSource
    {
        public Action OnSample;
        public bool IsAvailable { get { return true; } }

        public bool TrySampleRawSnapshot(out NativeInputSixDofSnapshot rawSnapshot)
        {
            rawSnapshot = default(NativeInputSixDofSnapshot);
            if (OnSample != null) OnSample();
            return false;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        var config = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new RecordingTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeStickControllerSource();

        // 1. Default OFF (null comfort controller): 0 B alloc and zero comfort calls.
        var hostDisabled = new NativeInputRuntimeHost(config, bridge, ctrlSource, null, null);
        assert(hostDisabled.Start() && !hostDisabled.ComfortEnabled && hostDisabled.ComfortController == null,
            "Host defaults to ComfortEnabled=false with null controller");
        var disabledComfort = new NativeInputLocomotionComfortController(false, NativeInputLocomotionComfortConfig.DefaultSnapTurn());
        assert(!hostDisabled.AttachComfortController(disabledComfort),
            "AttachComfortController rejects disabled comfort controller");
        assert(!hostDisabled.StepComfort(0f, 1f, 0.9f, 0.011f),
            "StepComfort returns false when no comfort controller is attached");
        assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Warmup tick without comfort succeeds");
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(hostDisabled.Tick(0.011f, true, NativeInputSixDofFlags.None), "Disabled comfort tick succeeds");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && !hostDisabled.LastComfortOutput.Valid,
            "Host without comfort controller allocates 0 B (got " + disAlloc + ")");
        hostDisabled.Shutdown("disabled_done");

        // 2. Active snap-turn + vignette via Tick(), duplicate attach no-op, focus-loss reset.
        var snapCfg = NativeInputLocomotionComfortConfig.DefaultSnapTurn();
        snapCfg.SnapAngleDegrees = 45.0f;
        var comfort = new NativeInputLocomotionComfortController(true, snapCfg);
        var host = new NativeInputRuntimeHost(config, bridge, ctrlSource, null, null);
        assert(host.Start() && host.AttachComfortController(comfort) && host.ComfortEnabled,
            "Host attaches active comfort controller");
        assert(!host.AttachComfortController(comfort), "Duplicate AttachComfortController is a safe no-op");

        ctrlSource.LeftY = 1.0f;
        ctrlSource.RightX = 0.90f;
        assert(host.Tick(0.05f, true, NativeInputSixDofFlags.None) && host.LastComfortOutput.Valid &&
            host.LastComfortOutput.SnapTurnTriggered &&
            Math.Abs(host.LastComfortOutput.YawDeltaDegrees - 45.0f) < 1e-4f &&
            host.LastComfortOutput.VignetteIntensity > 0.0f,
            "Tick() drives snap-turn and vignette from sampled thumbsticks");

        // Focus loss resets snap latch and decays vignette cleanly.
        float vigBeforeLoss = host.LastComfortOutput.VignetteIntensity;
        assert(host.Tick(0.05f, false, NativeInputSixDofFlags.None) &&
            host.LastComfortOutput.YawDeltaDegrees == 0.0f &&
            !comfort.SnapLatched &&
            host.LastComfortOutput.VignetteIntensity < vigBeforeLoss,
            "Focus loss clears snap latch and decays vignette");
        assert(!host.StepComfort(0, 0, 1, .05f) && !comfort.SnapLatched,
            "Explicit turn input cannot bypass focus loss");

        assert(host.Tick(.05f, true, NativeInputSixDofFlags.None) && !host.LastComfortOutput.SnapTurnTriggered,
            "A held turn cannot repeat immediately on refocus");
        ctrlSource.RightX = .2f;
        host.Tick(.05f, true, NativeInputSixDofFlags.None);
        ctrlSource.RightX = -.95f;
        assert(host.Tick(.05f, true, NativeInputSixDofFlags.UiPointerActive) &&
            host.LastComfortOutput.YawDeltaDegrees == 0 && !host.StepComfort(0, 0, 1, .05f),
            "A menu pointer suppresses both sampled and explicit comfort turns");
        ctrlSource.MissingRight = true;
        ctrlSource.RightX = 0;
        host.Tick(.05f, true, NativeInputSixDofFlags.None);
        ctrlSource.MissingRight = false;
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            ctrlSource.RightX = invalid;
            host.Tick(.05f, true, NativeInputSixDofFlags.None);
            ctrlSource.RightX = -.95f;
            assert(host.Tick(.05f, true, NativeInputSixDofFlags.None) && !host.LastComfortOutput.SnapTurnTriggered,
                "Invalid OpenVR stick readings cannot rearm a held turn");
        }
        ctrlSource.RightX = -.95f;
        assert(host.Tick(.05f, true, NativeInputSixDofFlags.None) && !host.LastComfortOutput.SnapTurnTriggered,
            "Menu release requires real centering even across right hand loss");
        assert(!host.StepComfort(0, 0, 0, .05f) && !host.StepComfort(0, 0, -1, .05f) &&
            host.LastComfortOutput.YawDeltaDegrees == 0,
            "An explicit zero cannot stand in for a centered controller sample after capture");
        ctrlSource.RightX = snapCfg.SnapReleaseThreshold;
        host.Tick(.05f, true, NativeInputSixDofFlags.None);
        ctrlSource.RightX = -.95f;
        assert(host.Tick(.05f, true, NativeInputSixDofFlags.None) && host.LastComfortOutput.YawDeltaDegrees == -45,
            "Returning through calibrated snap release restores turning");

        // 3. Smooth-turn via StepComfort() + 1,000 steady-state 0 B ticks.
        comfort.UpdateConfig(NativeInputLocomotionComfortConfig.DefaultSmoothTurn());
        assert(host.StepComfort(0f, 0f, 1.0f, 0.10f) && host.LastComfortOutput.Valid &&
            host.LastComfortOutput.YawDeltaDegrees > 0.0f,
            "StepComfort produces smooth-turn yaw delta on active host");

        ctrlSource.LeftY = 0.75f;
        ctrlSource.RightX = 0.50f;
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && host.LastComfortOutput.Valid,
                "Steady-state comfort host tick succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L && host.ComfortDiagnostics.SmoothTurnFrames >= 1000UL,
            "1000 steady-state comfort host ticks allocate 0 B (got " + steadyAlloc + ")");

        // 4. Dispose resets comfort state cleanly and post-dispose StepComfort fails closed.
        host.Dispose();
        assert(!host.Active && !host.LastComfortOutput.Valid &&
            comfort.CurrentVignetteIntensity == 0.0f &&
            host.ComfortDiagnostics.FramesStepped == 0UL,
            "Dispose resets comfort controller state and clears LastComfortOutput");
        assert(!host.StepComfort(0f, 1f, 0.9f, 0.05f) &&
            comfort.CurrentVignetteIntensity == 0.0f &&
            host.ComfortDiagnostics.FramesStepped == 0UL,
            "Post-dispose StepComfort fails closed without mutating reset comfort state");

        // 5. Re-entrant Shutdown() from a 6DOF sampling callback during Tick() must NOT
        // republish a valid comfort output on the stopped host.
        var reentrantPoseSource = new ReentrantShutdownPoseSource();
        var reentrantSixDof = new NativeInputSixDofPoseProvider(true, reentrantPoseSource);
        var reentrantComfort = new NativeInputLocomotionComfortController(true, NativeInputLocomotionComfortConfig.DefaultSnapTurn());
        NativeInputRuntimeHost reentrantHost = null;
        reentrantPoseSource.OnSample = () => { if (reentrantHost != null) reentrantHost.Shutdown("reentrant_during_tick"); };
        reentrantHost = new NativeInputRuntimeHost(config, bridge, ctrlSource, null, reentrantSixDof, null, null, null);
        assert(reentrantHost.Start() && reentrantHost.AttachComfortController(reentrantComfort),
            "Reentrant comfort host starts and attaches comfort controller");
        reentrantHost.Tick(0.05f, true, NativeInputSixDofFlags.None);
        assert(!reentrantHost.Active && !reentrantHost.LastComfortOutput.Valid &&
            reentrantHost.ComfortDiagnostics.FramesStepped == 0UL,
            "Reentrant Shutdown() during Tick() skips comfort stepping and keeps LastComfortOutput.Valid=false");
    }
}
