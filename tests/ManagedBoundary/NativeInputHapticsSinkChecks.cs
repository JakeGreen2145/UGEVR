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

    sealed class Output : IOpenXrHapticsOutput, IOpenVrHapticsOutput
    {
        public bool IsAvailable { get; set; } = true;
        public bool ThrowOnLeftStop, ReturnFalseOnLeftStop, ReturnFalseOnRightStop, RejectPulse;
        public int ApplyCalls, TriggerCalls, LeftStopCalls, RightStopCalls;
        public bool LastRightHand;
        public float LastAmplitude, LastFrequencyHz;
        public long LastDurationNs;
        public ushort LastDurationMicros;

        public bool ApplyHapticFeedback(bool rightHand, float amplitude, long durationNs, float frequencyHz)
        {
            ++ApplyCalls;
            LastDurationNs = durationNs;
            return Record(rightHand, amplitude, frequencyHz);
        }

        public bool TriggerPulse(bool rightHand, ushort durationMicroseconds, float amplitude, float frequencyHz)
        {
            ++TriggerCalls;
            LastDurationMicros = durationMicroseconds;
            return Record(rightHand, amplitude, frequencyHz);
        }

        bool Record(bool rightHand, float amplitude, float frequencyHz)
        {
            LastRightHand = rightHand;
            LastAmplitude = amplitude;
            LastFrequencyHz = frequencyHz;
            return !RejectPulse;
        }

        public bool StopPulse(bool rightHand) { return StopHapticFeedback(rightHand); }
        public bool StopHapticFeedback(bool rightHand)
        {
            if (rightHand)
            {
                ++RightStopCalls;
                bool failed = ReturnFalseOnRightStop;
                ReturnFalseOnRightStop = false;
                return !failed;
            }
            ++LeftStopCalls;
            if (ThrowOnLeftStop)
            {
                ThrowOnLeftStop = false;
                throw new InvalidOperationException("left_stop_failed");
            }
            bool rejected = ReturnFalseOnLeftStop;
            ReturnFalseOnLeftStop = false;
            return !rejected;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        var xr = new Output();
        CheckRoute(assert, "OpenXR", xr, new NativeInputOpenXrHapticsSink(null), new NativeInputOpenXrHapticsSink(xr));
        var vr = new Output();
        CheckRoute(assert, "OpenVR", vr, new NativeInputOpenVrHapticsSink((Valve.VR.CVRSystem)null),
            new NativeInputOpenVrHapticsSink(vr));
    }

    static void CheckRoute(Action<bool, string> assert, string route, Output fake,
        NativeInputHapticsSink nullSink, NativeInputHapticsSink sink)
    {
        bool xr = sink is NativeInputOpenXrHapticsSink;
        assert(!nullSink.Available && sink.Available, route + " availability follows the transport");
        long nullBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 100; i++)
        {
            nullSink.EmitPulse(false, 0.5f, 0.02f, 160.0f);
            nullSink.StopAll();
        }
        long nullBytes = GC.GetTotalAllocatedBytes(true) - nullBefore;
        assert(nullBytes == 0 && nullSink.DroppedCalls == 100, route + " unavailable drops without allocating");

        sink.EmitPulse(false, 2.5f, 5f, 999f);
        assert(!fake.LastRightHand && fake.LastAmplitude == 1f && fake.LastFrequencyHz == 500f &&
            sink.LeftPulses == 1 && (xr ? fake.LastDurationNs == 500000000 : fake.LastDurationMicros == 3999),
            route + " clamps amplitude, duration and frequency");
        sink.EmitPulse(true, 0.5f, 0.0000001f, float.NaN);
        assert(fake.LastRightHand && fake.LastFrequencyHz == 0f && sink.RightPulses == 1 &&
            (xr ? fake.LastDurationNs == 1000000 : fake.LastDurationMicros == 1),
            route + " clamps min duration and maps NaN frequency to zero");
        sink.EmitPulse(true, 0.5f, 0.002f, 160f);
        assert(xr ? fake.LastDurationNs == 2000000 : fake.LastDurationMicros == 1000,
            route + " converts seconds and accounts for transport amplitude support");

        sink.EmitPulse(false, 0f, 0.02f, 160f);
        sink.EmitPulse(false, float.NaN, 0.02f, 160f);
        sink.EmitPulse(true, 0.5f, 0f, 160f);
        sink.EmitPulse(true, 0.5f, -0.01f, 160f);
        sink.EmitPulse(true, 0.5f, float.PositiveInfinity, 160f);
        fake.IsAvailable = false;
        sink.EmitPulse(false, 1f, 0.02f, 160f);
        fake.IsAvailable = true;
        fake.RejectPulse = true;
        sink.EmitPulse(true, 1f, 0.02f, 160f);
        fake.RejectPulse = false;
        assert(fake.ApplyCalls == (xr ? 4 : 0) && fake.TriggerCalls == (xr ? 0 : 4) &&
            sink.DroppedCalls == 7 && sink.RightPulses == 2, route + " rejects invalid and unconfirmed pulses");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            sink.EmitPulse((i & 1) != 0, 0.7f, 0.02f, 160.0f);
        }
        sink.StopAll();
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L && fake.LeftStopCalls == 1 && fake.RightStopCalls == 1 && sink.StopCalls == 1UL,
            route + " sink steady-state EmitPulse + StopAll allocates 0 B (got " + steadyAlloc + ")");

        ulong stopsBeforeThrow = sink.StopCalls;
        fake.ThrowOnLeftStop = true;
        bool threw = false;
        try { sink.StopAll(); } catch (InvalidOperationException) { threw = true; }
        assert(threw && fake.LeftStopCalls == 2 && fake.RightStopCalls == 2 && sink.StopCalls == stopsBeforeThrow,
            route + " sink StopAll still stops right hand and throws when left stop throws");

        // False return from StopHapticFeedback attempts both hands and throws so router retries.
        fake.ReturnFalseOnLeftStop = true;
        bool falseThrew = false;
        try { sink.StopAll(); } catch (InvalidOperationException) { falseThrew = true; }
        assert(falseThrew && fake.LeftStopCalls == 3 && fake.RightStopCalls == 3 && sink.StopCalls == stopsBeforeThrow,
            route + " sink StopAll attempts both hands and throws when left stop returns false");

        // Router retry regression: unconfirmed false stop leaves sinkStopped=false so next poll retries.
        var bridge = new NativeInputCoordinatorBridge(true, new FakeHapticsBridgeTransport());
        var router = new NativeInputHapticsRouter(true, sink);
        assert(router.PollAndDispatch(bridge, true), route + " router dispatches active haptics pulse");
        fake.ReturnFalseOnRightStop = true;
        bool routerStopThrew = false;
        try { router.PollAndDispatch(bridge, false); } catch (InvalidOperationException) { routerStopThrew = true; }
        assert(routerStopThrew && fake.LeftStopCalls == 4 && fake.RightStopCalls == 4 && sink.StopCalls == stopsBeforeThrow,
            route + " router surfaces unconfirmed StopAll failure on focus loss");
        router.PollAndDispatch(bridge, false);
        assert(fake.LeftStopCalls == 5 && fake.RightStopCalls == 5 && sink.StopCalls == stopsBeforeThrow + 1UL,
            route + " router retries StopAll on next focus-loss poll and succeeds once confirmed");
        router.PollAndDispatch(bridge, false);
        assert(fake.LeftStopCalls == 5 && fake.RightStopCalls == 5,
            route + " router does not repeat StopAll after confirmed stop");
    }
}
