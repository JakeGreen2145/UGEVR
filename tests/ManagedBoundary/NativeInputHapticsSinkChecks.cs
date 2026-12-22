using System;
using Ugevr;

static class NativeInputHapticsSinkChecks
{
    private sealed class FakeHapticsBridgeTransport : INativeInputAbiTransport
    {
        public float LeftAmp = 0.6f;
        public float RightAmp = 0.6f;
        public ulong Sequence = 1UL;
        public uint Active = 1u;

        public int SetRoutingProfile(uint abiVersion, uint profile) { return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.HapticsActive = Active;
            diagnostics.HapticsLeftAmplitude = LeftAmp;
            diagnostics.HapticsRightAmplitude = RightAmp;
            diagnostics.HapticsSequence = Sequence;
            return 0;
        }
        public void Reset() { Active = 0u; }
    }

    private sealed class FakeOpenXrOutput : IOpenXrHapticsOutput
    {
        public bool Available = true;
        public bool ThrowOnLeftStop;
        public bool ReturnFalseOnLeftStop;
        public bool ReturnFalseOnRightStop;
        public int ApplyCalls;
        public int LeftStopCalls;
        public int RightStopCalls;
        public bool LastRightHand;
        public float LastAmplitude;
        public long LastDurationNs;
        public float LastFrequencyHz;

        public bool IsAvailable { get { return Available; } }

        public bool ApplyHapticFeedback(bool rightHand, float amplitude, long durationNs, float frequencyHz)
        {
            ApplyCalls++;
            LastRightHand = rightHand;
            LastAmplitude = amplitude;
            LastDurationNs = durationNs;
            LastFrequencyHz = frequencyHz;
            return true;
        }

        public bool StopHapticFeedback(bool rightHand)
        {
            if (rightHand)
            {
                RightStopCalls++;
                if (ReturnFalseOnRightStop)
                {
                    ReturnFalseOnRightStop = false;
                    return false;
                }
            }
            else
            {
                LeftStopCalls++;
                if (ThrowOnLeftStop)
                {
                    ThrowOnLeftStop = false;
                    throw new InvalidOperationException("left_stop_failed");
                }
                if (ReturnFalseOnLeftStop)
                {
                    ReturnFalseOnLeftStop = false;
                    return false;
                }
            }
            return true;
        }
    }

    private sealed class FakeOpenVrOutput : IOpenVrHapticsOutput
    {
        public bool Available = true;
        public bool ThrowOnLeftStop;
        public bool ReturnFalseOnLeftStop;
        public bool ReturnFalseOnRightStop;
        public int TriggerCalls;
        public int LeftStopCalls;
        public int RightStopCalls;
        public bool LastRightHand;
        public ushort LastDurationMicros;
        public float LastAmplitude;
        public float LastFrequencyHz;

        public bool IsAvailable { get { return Available; } }

        public bool TriggerPulse(bool rightHand, ushort durationMicroseconds, float amplitude, float frequencyHz)
        {
            TriggerCalls++;
            LastRightHand = rightHand;
            LastDurationMicros = durationMicroseconds;
            LastAmplitude = amplitude;
            LastFrequencyHz = frequencyHz;
            return true;
        }

        public bool StopPulse(bool rightHand)
        {
            if (rightHand)
            {
                RightStopCalls++;
                if (ReturnFalseOnRightStop)
                {
                    ReturnFalseOnRightStop = false;
                    return false;
                }
            }
            else
            {
                LeftStopCalls++;
                if (ThrowOnLeftStop)
                {
                    ThrowOnLeftStop = false;
                    throw new InvalidOperationException("openvr_left_stop_failed");
                }
                if (ReturnFalseOnLeftStop)
                {
                    ReturnFalseOnLeftStop = false;
                    return false;
                }
            }
            return true;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        RunOpenXrSinkChecks(assert);
        RunOpenVrSinkChecks(assert);
    }

    private static void RunOpenXrSinkChecks(Action<bool, string> assert)
    {
        // 1. Missing / unavailable route fails closed with 0 B alloc.
        var nullSink = new NativeInputOpenXrHapticsSink(null);
        assert(!nullSink.Available, "Null OpenXR haptics sink is unavailable");
        long nullBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 100; i++)
        {
            nullSink.EmitPulse(false, 0.5f, 0.02f, 160.0f);
            nullSink.StopAll();
        }
        assert(GC.GetTotalAllocatedBytes(true) - nullBefore == 0L && nullSink.DroppedCalls == 100UL,
            "Null OpenXR haptics sink fails closed with 0 B allocations");

        // 2. Active OpenXR sink: left/right dispatch, clamping, NaN/zero refusal, StopAll, 0 B steady-state.
        var fake = new FakeOpenXrOutput();
        var sink = new NativeInputOpenXrHapticsSink(fake);
        assert(sink.Available, "Active OpenXR haptics sink is available");

        // Clamping: amplitude > 1 -> 1, duration > 0.5s -> 500_000_000 ns, freq > 500 -> 500.
        sink.EmitPulse(false, 2.5f, 5.0f, 999.0f);
        assert(fake.ApplyCalls == 1 && !fake.LastRightHand &&
            Math.Abs(fake.LastAmplitude - 1.0f) < 1e-6f &&
            fake.LastDurationNs == NativeInputOpenXrHapticsSink.MaxDurationNanoseconds &&
            Math.Abs(fake.LastFrequencyHz - NativeInputOpenXrHapticsSink.MaxFrequencyHz) < 1e-5f &&
            sink.LeftPulses == 1UL,
            "OpenXR sink clamps amplitude, duration, and frequency for left hand");

        // Lower-bound duration clamp + negative/NaN frequency -> 0 (XR_FREQUENCY_UNSPECIFIED).
        sink.EmitPulse(true, 0.5f, 0.0001f, float.NaN);
        assert(fake.ApplyCalls == 2 && fake.LastRightHand &&
            fake.LastDurationNs == NativeInputOpenXrHapticsSink.MinDurationNanoseconds &&
            fake.LastFrequencyHz == 0.0f && sink.RightPulses == 1UL,
            "OpenXR sink clamps min duration and maps NaN frequency to 0 for right hand");

        // NaN/zero/negative amplitude or duration rejected cleanly with zero calls.
        int callsBeforeInvalid = fake.ApplyCalls;
        sink.EmitPulse(false, 0.0f, 0.02f, 160.0f);
        sink.EmitPulse(false, float.NaN, 0.02f, 160.0f);
        sink.EmitPulse(true, 0.5f, 0.0f, 160.0f);
        sink.EmitPulse(true, 0.5f, float.PositiveInfinity, 160.0f);
        assert(fake.ApplyCalls == callsBeforeInvalid && sink.DroppedCalls == 4UL,
            "OpenXR sink rejects zero/NaN/infinite amplitude or duration");

        // 0 B steady-state allocation across 500 pulses + StopAll.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            sink.EmitPulse((i & 1) != 0, 0.7f, 0.02f, 160.0f);
        }
        sink.StopAll();
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L && fake.LeftStopCalls == 1 && fake.RightStopCalls == 1 && sink.StopCalls == 1UL,
            "OpenXR sink steady-state EmitPulse + StopAll allocates 0 B (got " + steadyAlloc + ")");

        // Throwing left StopHapticFeedback still stops right hand!
        ulong stopsBeforeThrow = sink.StopCalls;
        fake.ThrowOnLeftStop = true;
        bool threw = false;
        try { sink.StopAll(); } catch (InvalidOperationException) { threw = true; }
        assert(threw && fake.LeftStopCalls == 2 && fake.RightStopCalls == 2 && sink.StopCalls == stopsBeforeThrow,
            "OpenXR sink StopAll still stops right hand and throws when left stop throws");

        // False return from StopHapticFeedback attempts both hands and throws so router retries.
        fake.ReturnFalseOnLeftStop = true;
        bool falseThrew = false;
        try { sink.StopAll(); } catch (InvalidOperationException) { falseThrew = true; }
        assert(falseThrew && fake.LeftStopCalls == 3 && fake.RightStopCalls == 3 && sink.StopCalls == stopsBeforeThrow,
            "OpenXR sink StopAll attempts both hands and throws when left stop returns false");

        // Router retry regression: unconfirmed false stop leaves sinkStopped=false so next poll retries.
        var bridge = new NativeInputCoordinatorBridge(true, new FakeHapticsBridgeTransport());
        var router = new NativeInputHapticsRouter(true, sink);
        assert(router.PollAndDispatch(bridge, true), "OpenXR router dispatches active haptics pulse");
        fake.ReturnFalseOnRightStop = true;
        bool routerStopThrew = false;
        try { router.PollAndDispatch(bridge, false); } catch (InvalidOperationException) { routerStopThrew = true; }
        assert(routerStopThrew && fake.LeftStopCalls == 4 && fake.RightStopCalls == 4 && sink.StopCalls == stopsBeforeThrow,
            "OpenXR router surfaces unconfirmed StopAll failure on focus loss");
        router.PollAndDispatch(bridge, false);
        assert(fake.LeftStopCalls == 5 && fake.RightStopCalls == 5 && sink.StopCalls == stopsBeforeThrow + 1UL,
            "OpenXR router retries StopAll on next focus-loss poll and succeeds once confirmed");
        router.PollAndDispatch(bridge, false);
        assert(fake.LeftStopCalls == 5 && fake.RightStopCalls == 5,
            "OpenXR router does not repeat StopAll after confirmed stop");
    }

    private static void RunOpenVrSinkChecks(Action<bool, string> assert)
    {
        // 1. Missing / null CVRSystem fails closed with 0 B alloc.
        var nullSink = new NativeInputOpenVrHapticsSink((Valve.VR.CVRSystem)null);
        assert(!nullSink.Available, "Null OpenVR haptics sink is unavailable");
        long nullBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 100; i++)
        {
            nullSink.EmitPulse(true, 0.5f, 0.02f, 160.0f);
            nullSink.StopAll();
        }
        assert(GC.GetTotalAllocatedBytes(true) - nullBefore == 0L && nullSink.DroppedCalls == 100UL,
            "Null OpenVR haptics sink fails closed with 0 B allocations");

        // 2. Active OpenVR sink: left/right dispatch, [1, 3999] us clamp, NaN/zero refusal, StopAll, 0 B steady-state.
        var fake = new FakeOpenVrOutput();
        var sink = new NativeInputOpenVrHapticsSink(fake);
        assert(sink.Available, "Active OpenVR haptics sink is available");

        sink.EmitPulse(false, 2.0f, 1.0f, 800.0f);
        assert(fake.TriggerCalls == 1 && !fake.LastRightHand &&
            fake.LastDurationMicros == NativeInputOpenVrHapticsSink.MaxDurationMicroseconds &&
            Math.Abs(fake.LastAmplitude - 1.0f) < 1e-6f &&
            Math.Abs(fake.LastFrequencyHz - NativeInputOpenVrHapticsSink.MaxFrequencyHz) < 1e-5f &&
            sink.LeftPulses == 1UL,
            "OpenVR sink clamps duration to 3999 us, amplitude to 1, and frequency to 500 Hz");

        // Amplitude scaling: 0.002s * 1_000_000 * 0.5 = 1000 us.
        sink.EmitPulse(true, 0.5f, 0.002f, 160.0f);
        assert(fake.TriggerCalls == 2 && fake.LastRightHand &&
            fake.LastDurationMicros == 1000 && sink.RightPulses == 1UL,
            "OpenVR sink scales duration microseconds by amplitude for right hand");

        // NaN/zero/negative rejected.
        int callsBeforeInvalid = fake.TriggerCalls;
        sink.EmitPulse(false, 0.0f, 0.01f, 160.0f);
        sink.EmitPulse(false, float.NaN, 0.01f, 160.0f);
        sink.EmitPulse(true, 0.5f, -0.01f, 160.0f);
        assert(fake.TriggerCalls == callsBeforeInvalid && sink.DroppedCalls == 3UL,
            "OpenVR sink rejects zero/NaN/negative amplitude or duration");

        // 0 B steady-state allocation across 500 pulses + StopAll.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            sink.EmitPulse((i & 1) != 0, 0.6f, 0.003f, 160.0f);
        }
        sink.StopAll();
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L && fake.LeftStopCalls == 1 && fake.RightStopCalls == 1 && sink.StopCalls == 1UL,
            "OpenVR sink steady-state EmitPulse + StopAll allocates 0 B (got " + steadyAlloc + ")");

        // Throwing left StopPulse still stops right hand!
        ulong stopsBeforeThrow = sink.StopCalls;
        fake.ThrowOnLeftStop = true;
        bool threw = false;
        try { sink.StopAll(); } catch (InvalidOperationException) { threw = true; }
        assert(threw && fake.LeftStopCalls == 2 && fake.RightStopCalls == 2 && sink.StopCalls == stopsBeforeThrow,
            "OpenVR sink StopAll still stops right hand and throws when left stop throws");

        // False return from StopPulse attempts both hands and throws so router retries.
        fake.ReturnFalseOnLeftStop = true;
        bool falseThrew = false;
        try { sink.StopAll(); } catch (InvalidOperationException) { falseThrew = true; }
        assert(falseThrew && fake.LeftStopCalls == 3 && fake.RightStopCalls == 3 && sink.StopCalls == stopsBeforeThrow,
            "OpenVR sink StopAll attempts both hands and throws when left stop returns false");

        // Router retry regression: unconfirmed false stop leaves sinkStopped=false so next poll retries.
        var bridge = new NativeInputCoordinatorBridge(true, new FakeHapticsBridgeTransport());
        var router = new NativeInputHapticsRouter(true, sink);
        assert(router.PollAndDispatch(bridge, true), "OpenVR router dispatches active haptics pulse");
        fake.ReturnFalseOnRightStop = true;
        bool routerStopThrew = false;
        try { router.PollAndDispatch(bridge, false); } catch (InvalidOperationException) { routerStopThrew = true; }
        assert(routerStopThrew && fake.LeftStopCalls == 4 && fake.RightStopCalls == 4 && sink.StopCalls == stopsBeforeThrow,
            "OpenVR router surfaces unconfirmed StopAll failure on focus loss");
        router.PollAndDispatch(bridge, false);
        assert(fake.LeftStopCalls == 5 && fake.RightStopCalls == 5 && sink.StopCalls == stopsBeforeThrow + 1UL,
            "OpenVR router retries StopAll on next focus-loss poll and succeeds once confirmed");
        router.PollAndDispatch(bridge, false);
        assert(fake.LeftStopCalls == 5 && fake.RightStopCalls == 5,
            "OpenVR router does not repeat StopAll after confirmed stop");
    }
}
