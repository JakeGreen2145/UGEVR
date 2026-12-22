using System;
using Ugevr;

static class NativeInputHapticsRouterChecks
{
    private sealed class FakeControllerSource : INativeInputControllerSource
    {
        public bool Connected = true;
        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            if (!Connected) return false;
            pair.Left.Connected = 1u;
            pair.Right.Connected = 1u;
            return true;
        }
    }

    private sealed class FakeHapticsSink : INativeInputHapticsSink
    {
        public int LeftPulses;
        public int RightPulses;
        public float LastLeftAmp;
        public float LastRightAmp;
        public int StopCalls;
        public bool ThrowOnNextStop;
        public bool ThrowOnNextRightPulse;

        public void EmitPulse(bool rightHand, float amplitude, float durationSeconds, float frequencyHz)
        {
            if (rightHand)
            {
                RightPulses++;
                LastRightAmp = amplitude;
                if (ThrowOnNextRightPulse)
                {
                    ThrowOnNextRightPulse = false;
                    throw new InvalidOperationException("right_pulse_failed");
                }
            }
            else
            {
                LeftPulses++;
                LastLeftAmp = amplitude;
            }
        }

        public void StopAll()
        {
            StopCalls++;
            if (ThrowOnNextStop)
            {
                ThrowOnNextStop = false;
                throw new InvalidOperationException("transient_haptics_stop_error");
            }
        }
    }

    private sealed class FakeNativeInputTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public uint HapticsActive;
        public float LeftAmp;
        public float RightAmp;
        public ulong Sequence;
        public int ReadCalls;
        public int ProfileCalls;
        public int SixDofCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile)
        {
            ProfileCalls++;
            Profile = profile;
            return 0;
        }

        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership)
        {
            SixDofCalls++;
            SixDofFlags = ownership.Flags;
            return 0;
        }

        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }

        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            ReadCalls++;
            diagnostics.Profile = Profile;
            diagnostics.HapticsActive = HapticsActive;
            diagnostics.HapticsLeftAmplitude = LeftAmp;
            diagnostics.HapticsRightAmplitude = RightAmp;
            diagnostics.HapticsSequence = Sequence;
            return 0;
        }

        public void Reset() { Profile = 0u; SixDofFlags = 0u; HapticsActive = 0u; }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Env opt-in defaults OFF.
        string prior = Environment.GetEnvironmentVariable(NativeInputHapticsRouter.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputHapticsRouter.OptInEnvironmentKey, null);
            assert(!NativeInputHapticsRouter.IsEnvOptInEnabled(), "Haptics router env opt-in is OFF by default");
            Environment.SetEnvironmentVariable(NativeInputHapticsRouter.OptInEnvironmentKey, "1");
            assert(NativeInputHapticsRouter.IsEnvOptInEnabled(), "Haptics router env opt-in activates on =1");
            Environment.SetEnvironmentVariable(NativeInputHapticsRouter.OptInEnvironmentKey, "0");
            assert(!NativeInputHapticsRouter.IsEnvOptInEnabled(), "Haptics router env opt-in rejects =0");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputHapticsRouter.OptInEnvironmentKey, prior);
        }

        // 2. 6DOF preset flag resolution.
        assert(NativeInputHapticsRouter.ResolveFlags(NativeInputSixDofPreset.None, false) == NativeInputSixDofFlags.None,
            "None preset resolves to None");
        assert(NativeInputHapticsRouter.ResolveFlags(NativeInputSixDofPreset.RightHandWeapon, false) ==
            (NativeInputSixDofFlags.RightHandAttached | NativeInputSixDofFlags.ManagedRightTrigger | NativeInputSixDofFlags.ManagedRightGrip),
            "RightHandWeapon preset resolves right hand attachment + trigger + grip");
        assert(NativeInputHapticsRouter.ResolveFlags(NativeInputSixDofPreset.LeftHandWeapon, true) ==
            (NativeInputSixDofFlags.LeftHandAttached | NativeInputSixDofFlags.ManagedLeftTrigger |
             NativeInputSixDofFlags.ManagedLeftGrip | NativeInputSixDofFlags.UiPointerActive),
            "LeftHandWeapon + UI pointer composes UiPointerActive cleanly");
        assert(NativeInputHapticsRouter.ResolveFlags(NativeInputSixDofPreset.DualWield, false) ==
            (NativeInputSixDofFlags.LeftHandAttached | NativeInputSixDofFlags.RightHandAttached |
             NativeInputSixDofFlags.ManagedLeftTrigger | NativeInputSixDofFlags.ManagedRightTrigger |
             NativeInputSixDofFlags.ManagedLeftGrip | NativeInputSixDofFlags.ManagedRightGrip),
            "DualWield preset resolves both hands");

        // 3. Disabled router performs zero P/Invokes, zero sink calls, and allocates 0 B.
        var transport = new FakeNativeInputTransport { HapticsActive = 1u, LeftAmp = 0.8f, RightAmp = 0.5f, Sequence = 1UL };
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var sink = new FakeHapticsSink();
        var disabled = new NativeInputHapticsRouter(false, sink);

        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            if (disabled.PollAndDispatch(bridge, true)) throw new Exception("Disabled router must return false");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L, "Disabled NativeInputHapticsRouter allocates 0 B (got " + disabledAlloc + ")");
        assert(transport.ReadCalls == 0 && sink.LeftPulses == 0 && sink.RightPulses == 0 && sink.StopCalls == 0,
            "Disabled NativeInputHapticsRouter performs zero P/Invokes and zero sink calls");

        // 4. Active router dispatches pulses, deduplicates same sequence, stops cleanly on focus loss,
        //    and allocates 0 B in steady state.
        var router = new NativeInputHapticsRouter(true, sink);
        assert(router.PollAndDispatch(bridge, true) &&
            sink.LeftPulses == 1 && sink.RightPulses == 1 &&
            Math.Abs(sink.LastLeftAmp - 0.8f) < 1e-5f && Math.Abs(sink.LastRightAmp - 0.5f) < 1e-5f,
            "Active router dispatches both left and right haptics pulses");

        // Duplicate sequence does not re-emit.
        assert(!router.PollAndDispatch(bridge, true) && sink.LeftPulses == 1 && sink.RightPulses == 1,
            "Unchanged haptics sequence does not emit duplicate pulses");

        // 0 B steady-state allocation across 500 polls with incrementing sequences.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            transport.Sequence = (ulong)(i + 2);
            if (!router.PollAndDispatch(bridge, true)) throw new Exception("Steady-state PollAndDispatch failed");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "NativeInputHapticsRouter.PollAndDispatch allocates 0 B in steady state (got " + steadyAlloc + ")");

        // Focus loss stops active rumble exactly once (never stuck).
        assert(!router.PollAndDispatch(bridge, false) && sink.StopCalls == 1,
            "Focus loss stops active haptics immediately");
        assert(!router.PollAndDispatch(bridge, false) && sink.StopCalls == 1,
            "Repeated focus loss does not spam StopAll");

        // NaN/negative/sub-threshold amplitudes fail closed and stop rumble.
        transport.Sequence = 900UL;
        transport.LeftAmp = float.NaN;
        transport.RightAmp = 0.001f;
        assert(!router.PollAndDispatch(bridge, true), "NaN and sub-threshold amplitudes do not emit pulses");

        // 5. Profile switching & 6DOF ownership synchronization.
        router.SetSixDofPreset(NativeInputSixDofPreset.RightHandWeapon);
        router.SetUiPointerActive(true);
        assert(router.ApplyProfileSwitch(bridge, NativeInputRoutingProfile.HybridAll) &&
            transport.Profile == (uint)NativeInputRoutingProfile.HybridAll &&
            transport.SixDofFlags == (uint)router.EffectiveSixDofFlags,
            "ApplyProfileSwitch updates both routing profile and 6DOF ownership flags");

        // Switching to Disabled clears 6DOF preset and stops active haptics.
        transport.Sequence = 901UL;
        transport.LeftAmp = 0.9f;
        transport.RightAmp = 0.0f;
        assert(router.PollAndDispatch(bridge, true), "Pulse active before Disabled profile switch");
        int stopsBeforeDisable = sink.StopCalls;
        assert(router.ApplyProfileSwitch(bridge, NativeInputRoutingProfile.Disabled) &&
            transport.Profile == (uint)NativeInputRoutingProfile.Disabled &&
            transport.SixDofFlags == 0u &&
            router.EffectiveSixDofFlags == NativeInputSixDofFlags.None &&
            sink.StopCalls == stopsBeforeDisable + 1,
            "Switching profile to Disabled stops haptics and clears 6DOF ownership");

        // 6. Failed StopAll() regression: if StopAll() throws during ApplyProfileSwitch(Disabled),
        //    native profile disable STILL runs AND sinkStopped stays false so the next focus-loss
        //    poll retries StopAll() and succeeds!
        router.SetSixDofPreset(NativeInputSixDofPreset.RightHandWeapon);
        assert(router.ApplyProfileSwitch(bridge, NativeInputRoutingProfile.HybridAll),
            "Re-enable HybridAll before throwing-stop regression");
        transport.Sequence = 902UL;
        transport.LeftAmp = 0.7f;
        assert(router.PollAndDispatch(bridge, true), "Pulse active before throwing StopAll");

        sink.ThrowOnNextStop = true;
        int stopsBeforeThrow = sink.StopCalls;
        bool threwOnDisable = false;
        try
        {
            router.ApplyProfileSwitch(bridge, NativeInputRoutingProfile.Disabled);
        }
        catch (InvalidOperationException)
        {
            threwOnDisable = true;
        }
        assert(threwOnDisable &&
            transport.Profile == (uint)NativeInputRoutingProfile.Disabled &&
            transport.SixDofFlags == 0u &&
            sink.StopCalls == stopsBeforeThrow + 1,
            "ApplyProfileSwitch(Disabled) still disables native routing even when StopAll throws");

        // Because sinkStopped remained false after the throw, the next focus-loss poll retries StopAll and succeeds!
        assert(!router.PollAndDispatch(bridge, false) && sink.StopCalls == stopsBeforeThrow + 2,
            "Subsequent focus-loss poll retries StopAll after prior throw and succeeds");
        assert(!router.PollAndDispatch(bridge, false) && sink.StopCalls == stopsBeforeThrow + 2,
            "Once retry StopAll succeeds, subsequent focus-loss polls do not spam StopAll");

        RunRuntimeHostHapticsIntegrationChecks(assert);
    }

    private static void RunRuntimeHostHapticsIntegrationChecks(Action<bool, string> assert)
    {
        var transport = new FakeNativeInputTransport { HapticsActive = 1u, LeftAmp = 0.6f, RightAmp = 0.4f, Sequence = 1UL };
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var source = new FakeControllerSource();
        var sink = new FakeHapticsSink();
        var cfg = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.HybridAll };

        // 1. Disabled haptics router wired into active host: 0 B steady-state alloc and zero haptics/ReadDiagnostics calls.
        var disabledRouter = new NativeInputHapticsRouter(false, sink);
        var hostDisabledHaptics = new NativeInputRuntimeHost(cfg, bridge, source, disabledRouter, null, null);
        assert(hostDisabledHaptics.Start() && !hostDisabledHaptics.HapticsEnabled,
            "Host starts cleanly with disabled haptics router");
        assert(hostDisabledHaptics.Tick(0.011f, true, NativeInputSixDofFlags.None), "Warm tick succeeds");

        long disabledSteadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 300; i++)
        {
            if (!hostDisabledHaptics.Tick(0.011f, true, NativeInputSixDofFlags.None))
                throw new Exception("Disabled-haptics host Tick failed");
        }
        long disabledSteadyAlloc = GC.GetTotalAllocatedBytes(true) - disabledSteadyBefore;
        assert(disabledSteadyAlloc == 0L && transport.ReadCalls == 0 && sink.LeftPulses == 0 && sink.StopCalls == 0,
            "Disabled haptics in NativeInputRuntimeHost allocates 0 B and makes zero haptics calls (got " + disabledSteadyAlloc + ")");
        hostDisabledHaptics.Shutdown("done");

        // 2. Enabled haptics router wired into active host: 0 B steady-state dispatch, focus-loss stop + throwing-stop retry,
        //    6DOF preset synchronization, and native-reset-before-stop on Dispose().
        var enabledRouter = new NativeInputHapticsRouter(true, sink);
        enabledRouter.SetSixDofPreset(NativeInputSixDofPreset.RightHandWeapon);
        var host = new NativeInputRuntimeHost(cfg, bridge, source, enabledRouter, null, null);
        assert(host.Start() && host.HapticsEnabled, "Host starts with opt-in haptics router");

        transport.HapticsActive = 1u;
        transport.Sequence = 10UL;
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            sink.LeftPulses == 1 && sink.RightPulses == 1 &&
            transport.SixDofFlags == (uint)enabledRouter.EffectiveSixDofFlags,
            "Host Tick dispatches haptics and synchronizes 6DOF preset flags");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 300; i++)
        {
            transport.Sequence = (ulong)(20 + i);
            if (!host.Tick(0.011f, true, NativeInputSixDofFlags.None))
                throw new Exception("Active-haptics host Tick failed");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "NativeInputRuntimeHost.Tick with enabled haptics allocates 0 B in steady state (got " + steadyAlloc + ")");

        // Focus loss with throwing StopAll -> Tick catches safely, quiesces haptics, and retries on next Tick.
        sink.ThrowOnNextStop = true;
        int stopsBefore = sink.StopCalls;
        assert(host.Tick(0.011f, false, NativeInputSixDofFlags.None) &&
            host.HapticsQuiesced && sink.StopCalls == stopsBefore + 2,
            "Focus-loss StopAll throw is caught inside Tick, quiesces haptics, and attempts immediate stop");
        assert(host.Tick(0.011f, false, NativeInputSixDofFlags.None) && sink.StopCalls == stopsBefore + 2,
            "Once stop retry succeeded, subsequent Ticks do not spam StopAll");

        // Regression: left pulse succeeds, right pulse throws during Tick() AND first StopAll() also throws!
        // Tick() MUST NOT throw, must keep native input active, quiesce haptics, attempt StopAll,
        // and retry StopAll on the next Tick() until it succeeds without emitting any further pulses.
        var sink2 = new FakeHapticsSink();
        var router2 = new NativeInputHapticsRouter(true, sink2);
        var host2 = new NativeInputRuntimeHost(cfg, bridge, source, router2, null, null);
        assert(host2.Start() && host2.HapticsEnabled && !host2.HapticsQuiesced,
            "Second host starts cleanly for partial-pulse throw regression");

        transport.HapticsActive = 1u;
        transport.LeftAmp = 0.7f;
        transport.RightAmp = 0.7f;
        transport.Sequence = 500UL;
        sink2.ThrowOnNextRightPulse = true;
        sink2.ThrowOnNextStop = true;
        assert(host2.Tick(0.011f, true, NativeInputSixDofFlags.None),
            "Tick catches right-hand pulse exception without crashing the input frame loop");
        assert(host2.Active && host2.HapticsQuiesced && !host2.HapticsEnabled &&
            sink2.LeftPulses == 1 && sink2.RightPulses == 1 && sink2.StopCalls == 1,
            "Left pulse started, right pulse threw -> haptics quiesced and StopAll attempted immediately");

        // Next Tick retries StopAll (which now succeeds) and emits zero new pulses even with a new sequence.
        transport.Sequence = 501UL;
        assert(host2.Tick(0.011f, true, NativeInputSixDofFlags.None) &&
            sink2.StopCalls == 2 && sink2.LeftPulses == 1 && sink2.RightPulses == 1,
            "Next Tick retries StopAll after prior StopAll throw and emits zero new pulses");
        host2.Dispose();

        // Trigger active pulse on a fresh host, then Dispose() with throwing StopAll -> native bridge Reset() runs FIRST,
        // and a second Dispose() retries StopAll() cleanly!
        var sink3 = new FakeHapticsSink();
        var router3 = new NativeInputHapticsRouter(true, sink3);
        var host3 = new NativeInputRuntimeHost(cfg, bridge, source, router3, null, null);
        assert(host3.Start(), "Third host starts for Dispose throw-retry test");
        transport.HapticsActive = 1u;
        transport.Sequence = 999UL;
        assert(host3.Tick(0.011f, true, NativeInputSixDofFlags.None), "Pulse active before Dispose");
        sink3.ThrowOnNextStop = true;
        int stopsBeforeDispose = sink3.StopCalls;
        bool threwOnDispose = false;
        try { host3.Dispose(); }
        catch (InvalidOperationException) { threwOnDispose = true; }
        assert(threwOnDispose && transport.Profile == 0u && transport.SixDofFlags == 0u &&
            sink3.StopCalls == stopsBeforeDispose + 1,
            "Dispose resets native routing before StopAll even when StopAll throws");

        host3.Dispose();
        assert(sink3.StopCalls == stopsBeforeDispose + 2,
            "Second Dispose retries StopAll after prior throw and succeeds");
        host.Dispose();
    }
}
