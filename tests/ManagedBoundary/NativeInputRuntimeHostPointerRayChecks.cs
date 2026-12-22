using System;
using Ugevr;

static class NativeInputRuntimeHostPointerRayChecks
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

    private sealed class FakeTriggerControllerSource : INativeInputControllerSource
    {
        public float LeftTrigger = 0.0f;
        public float RightTrigger = 0.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.Trigger = LeftTrigger;
            pair.Right.Connected = 1u;
            pair.Right.Trigger = RightTrigger;
            return true;
        }
    }

    private sealed class FakeSixDofPoseSource : ISixDofPoseSource
    {
        public NativeInputSixDofSnapshot Snapshot;
        public Action OnSample;

        public bool IsAvailable { get { return true; } }

        public bool TrySampleRawSnapshot(out NativeInputSixDofSnapshot rawSnapshot)
        {
            if (OnSample != null) OnSample();
            rawSnapshot = Snapshot;
            return rawSnapshot.Valid;
        }
    }

    private static NativeInputSixDofSnapshot MakeValidSnapshot(float rightX, float rightY, float rightZ)
    {
        var snap = new NativeInputSixDofSnapshot();
        snap.Valid = true;
        snap.TimestampNs = 1000UL;
        snap.Hmd = new NativeInputHandPose
        {
            IsTracked = true,
            PoseValid = true,
            Position = new NativeInputVec3(0.0f, 1.6f, 0.0f),
            Rotation = NativeInputQuat.Identity,
            TimestampNs = 1000UL,
        };
        snap.LeftHand = new NativeInputHandPose
        {
            IsTracked = true,
            PoseValid = true,
            Position = new NativeInputVec3(-0.3f, 1.1f, 0.2f),
            Rotation = NativeInputQuat.Identity,
            TimestampNs = 1000UL,
        };
        snap.RightHand = new NativeInputHandPose
        {
            IsTracked = true,
            PoseValid = true,
            Position = new NativeInputVec3(rightX, rightY, rightZ),
            Rotation = NativeInputQuat.Identity,
            TimestampNs = 1000UL,
        };
        return snap;
    }

    public static void Run(Action<bool, string> assert)
    {
        var routing = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeTriggerControllerSource();
        var poseSource = new FakeSixDofPoseSource { Snapshot = MakeValidSnapshot(0.3f, 1.2f, 0.4f) };
        var sixDof = new NativeInputSixDofPoseProvider(true, poseSource);

        // 1. Disabled by default: null router, 0 B alloc across ticks, disabled router refused.
        var disabledHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, sixDof, null, null);
        assert(disabledHost.Start() && disabledHost.Active, "Host starts cleanly without pointer ray");
        assert(disabledHost.PointerRayRouter == null && !disabledHost.PointerRayEnabled &&
            !disabledHost.LastPointerRayState.Valid,
            "Pointer ray must be null and disabled by default");

        var disabledRouter = new NativeInputPointerRayRouter(false, NativeInputPointerRayConfig.DefaultRightHand());
        assert(!disabledHost.AttachPointerRayRouter(disabledRouter) && !disabledHost.PointerRayEnabled,
            "AttachPointerRayRouter must refuse disabled router");

        disabledHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 400; i++)
        {
            disabledHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && !disabledHost.LastPointerRayState.Valid &&
            disabledHost.PointerRayDiagnostics.FramesStepped == 0,
            "Disabled pointer ray host allocates 0 B (got " + disAlloc + ")");
        disabledHost.Shutdown("done");

        // 2. Active host: attach -> duplicate attach refused -> press/hold/release hysteresis ->
        // focus-loss auto-release -> 1,000 steady-state 0 B ticks -> ApplyProfileSwitch(Disabled) reset.
        var host = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, sixDof, null, null);
        assert(host.Start() && host.Active, "Active host starts cleanly");

        var ptrCfg = NativeInputPointerRayConfig.DefaultRightHand();
        ptrCfg.SmoothingEnabled = false;
        var router = new NativeInputPointerRayRouter(true, ptrCfg);
        assert(host.AttachPointerRayRouter(router) && host.PointerRayEnabled && host.PointerRayRouter == router,
            "AttachPointerRayRouter succeeds on active host");
        assert(!host.AttachPointerRayRouter(new NativeInputPointerRayRouter(true, ptrCfg)),
            "Duplicate AttachPointerRayRouter must be refused");

        // Trigger below threshold -> valid ray, not pressed
        ctrlSource.RightTrigger = 0.50f;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Focused tick succeeds");
        var s0 = host.LastPointerRayState;
        assert(s0.Valid && !s0.Pressed && !s0.JustPressed && !s0.JustReleased &&
            Math.Abs(s0.Origin.X - 0.3f) < 1e-4f && Math.Abs(s0.Direction.Z - 1.0f) < 1e-4f,
            "Pointer ray produces valid world ray without pressing below threshold");

        // Cross press threshold -> Pressed & JustPressed
        ctrlSource.RightTrigger = 0.85f;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Press tick succeeds");
        var s1 = host.LastPointerRayState;
        assert(s1.Valid && s1.Pressed && s1.JustPressed && !s1.JustReleased,
            "Trigger crossing PressThreshold emits JustPressed=true");

        // Hold inside hysteresis deadband (0.55 > 0.45) -> stays Pressed
        ctrlSource.RightTrigger = 0.55f;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Hold tick succeeds");
        var s2 = host.LastPointerRayState;
        assert(s2.Valid && s2.Pressed && !s2.JustPressed && !s2.JustReleased,
            "Trigger inside hysteresis deadband stays pressed");

        // Release below ReleaseThreshold -> JustReleased
        ctrlSource.RightTrigger = 0.40f;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Release tick succeeds");
        var s3 = host.LastPointerRayState;
        assert(s3.Valid && !s3.Pressed && !s3.JustPressed && s3.JustReleased,
            "Trigger below ReleaseThreshold emits JustReleased=true");

        // Press again, then lose focus -> auto-release once
        ctrlSource.RightTrigger = 0.90f;
        host.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(host.LastPointerRayState.Pressed, "Precondition: pressed before focus loss");

        host.Tick(0.011f, false, NativeInputSixDofFlags.None);
        var focusLost1 = host.LastPointerRayState;
        assert(!focusLost1.Valid && !focusLost1.Pressed && focusLost1.JustReleased,
            "Focus loss auto-releases held pointer button once");
        host.Tick(0.011f, false, NativeInputSixDofFlags.None);
        assert(!host.LastPointerRayState.Valid && !host.LastPointerRayState.JustReleased,
            "Second unfocused tick does not re-emit JustReleased");

        // 1,000 steady-state 0 B ticks
        ctrlSource.RightTrigger = 0.0f;
        host.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long ssBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ctrlSource.RightTrigger = (i % 40) < 20 ? 0.85f : 0.15f;
            host.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long ssAlloc = GC.GetTotalAllocatedBytes(true) - ssBefore;
        assert(ssAlloc == 0L && host.LastPointerRayState.Valid,
            "1,000 steady-state pointer ray host ticks allocate 0 B (got " + ssAlloc + ")");

        // ApplyProfileSwitch(Disabled) resets pointer ray, clears press latch, and preserves JustReleased
        ctrlSource.RightTrigger = 0.90f;
        host.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(router.IsPressed && host.LastPointerRayState.Pressed, "Precondition: pressed before ApplyProfileSwitch(Disabled)");
        assert(host.ApplyProfileSwitch(NativeInputRoutingProfile.Disabled), "ApplyProfileSwitch(Disabled) succeeds");
        assert(!host.Active && !host.LastPointerRayState.Valid && !host.LastPointerRayState.Pressed &&
            host.LastPointerRayState.JustReleased && !router.IsPressed &&
            host.PointerRayDiagnostics.Resets >= 1,
            "ApplyProfileSwitch(Disabled) resets pointer ray and preserves JustReleased=true for UI consumer");

        // 3. Reentrant Shutdown() during 6DOF sampling must NOT republish a valid pointer ray.
        var reentrantHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, sixDof, null, null);
        assert(reentrantHost.Start() && reentrantHost.Active, "Reentrant host starts cleanly");
        var reentrantRouter = new NativeInputPointerRayRouter(true, ptrCfg);
        assert(reentrantHost.AttachPointerRayRouter(reentrantRouter), "Attach pointer ray on reentrant host");
        ctrlSource.RightTrigger = 0.90f;
        reentrantHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(reentrantHost.LastPointerRayState.Valid && reentrantRouter.IsPressed,
            "Precondition: reentrant host has valid pressed ray");

        poseSource.OnSample = () => { reentrantHost.Shutdown("reentrant_from_sixdof"); };
        try
        {
            reentrantHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        finally
        {
            poseSource.OnSample = null;
        }
        assert(!reentrantHost.Active && !reentrantHost.LastPointerRayState.Valid &&
            !reentrantHost.LastPointerRayState.Pressed && reentrantHost.LastPointerRayState.JustReleased &&
            !reentrantRouter.IsPressed,
            "Reentrant Shutdown() during 6DOF sampling must leave LastPointerRayState.Valid == false and preserve JustReleased=true");

        // 4. Clean Dispose() resets pressed pointer ray and preserves JustReleased=true.
        var disposeHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, sixDof, null, null);
        assert(disposeHost.Start() && disposeHost.Active, "Dispose host starts cleanly");
        var disposeRouter = new NativeInputPointerRayRouter(true, ptrCfg);
        assert(disposeHost.AttachPointerRayRouter(disposeRouter), "Attach pointer ray on dispose host");
        ctrlSource.RightTrigger = 0.90f;
        disposeHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(disposeRouter.IsPressed && disposeHost.LastPointerRayState.Valid && disposeHost.LastPointerRayState.JustPressed,
            "Precondition: pressed with JustPressed before Dispose()");
        disposeHost.Dispose();
        assert(!disposeHost.Active && !disposeHost.LastPointerRayState.Valid &&
            !disposeHost.LastPointerRayState.Pressed && disposeHost.LastPointerRayState.JustReleased &&
            !disposeRouter.IsPressed && disposeRouter.ReadDiagnostics().Resets == 1,
            "Dispose() resets pointer ray state and preserves JustReleased=true for UI consumer");

        // 5. Press -> ApplyProfileSwitch(Disabled) -> Dispose() / TryShutdown() retry must preserve
        // the terminal JustReleased without counting a second release transition.
        var retryHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, sixDof, null, null);
        assert(retryHost.Start() && retryHost.Active, "Retry teardown host starts cleanly");
        var retryRouter = new NativeInputPointerRayRouter(true, ptrCfg);
        assert(retryHost.AttachPointerRayRouter(retryRouter), "Attach pointer ray on retry teardown host");
        ctrlSource.RightTrigger = 0.90f;
        retryHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(retryRouter.IsPressed && retryHost.LastPointerRayState.JustPressed,
            "Precondition: pressed before disable+dispose sequence");
        assert(retryHost.ApplyProfileSwitch(NativeInputRoutingProfile.Disabled),
            "ApplyProfileSwitch(Disabled) succeeds before Dispose()");
        retryHost.Dispose();
        retryHost.TryShutdown("retry_after_dispose");
        var retryFinal = retryHost.LastPointerRayState;
        var retryDiag = retryRouter.ReadDiagnostics();
        assert(!retryHost.Active && !retryFinal.Valid && !retryFinal.Pressed && retryFinal.JustReleased &&
            !retryRouter.IsPressed && retryDiag.ReleaseTransitions == 1,
            "Press -> Disable -> Dispose -> TryShutdown retry must preserve terminal JustReleased with single release transition");

        // 6. Press -> normal release during Tick() -> Shutdown() must NOT leave Valid=true ray published,
        // while preserving JustReleased and Hand on the invalid terminal state.
        var normalRelHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, sixDof, null, null);
        assert(normalRelHost.Start() && normalRelHost.Active, "Normal-release host starts cleanly");
        var normalRelRouter = new NativeInputPointerRayRouter(true, ptrCfg);
        assert(normalRelHost.AttachPointerRayRouter(normalRelRouter), "Attach pointer ray on normal-release host");
        ctrlSource.RightTrigger = 0.90f;
        normalRelHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(normalRelHost.LastPointerRayState.Valid && normalRelHost.LastPointerRayState.Pressed,
            "Precondition: pressed on normal-release host");
        ctrlSource.RightTrigger = 0.20f;
        normalRelHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(normalRelHost.LastPointerRayState.Valid && !normalRelHost.LastPointerRayState.Pressed &&
            normalRelHost.LastPointerRayState.JustReleased,
            "Precondition: normal Tick() emitted Valid=true with JustReleased=true");
        normalRelHost.Shutdown("after_normal_release");
        var termState = normalRelHost.LastPointerRayState;
        assert(!normalRelHost.Active && !termState.Valid && !termState.Pressed && !termState.JustPressed &&
            termState.JustReleased && termState.Hand == NativeInputMountHand.Right &&
            termState.Origin.X == 0.0f && termState.Origin.Y == 0.0f && termState.Origin.Z == 0.0f &&
            termState.Direction.X == 0.0f && termState.Direction.Y == 0.0f && termState.Direction.Z == 0.0f &&
            termState.TriggerValue == 0.0f && termState.MaxDistanceMeters == 0.0f &&
            normalRelRouter.ReadDiagnostics().ReleaseTransitions == 1,
            "Shutdown after normal release must publish invalid zeroed terminal ray while preserving JustReleased and Hand");
    }
}
