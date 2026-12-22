using System;
using Ugevr;
using Valve.VR;

static class NativeInputHapticsWiringChecks
{
    private sealed class FakeAbiTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public uint HapticsActive = 1u;
        public float LeftAmp = 0.6f;
        public float RightAmp = 0.4f;
        public ulong Sequence = 1UL;
        public int ResetCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile) { Profile = profile; return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { SixDofFlags = ownership.Flags; return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.Profile = Profile;
            diagnostics.HapticsActive = HapticsActive;
            diagnostics.HapticsLeftAmplitude = LeftAmp;
            diagnostics.HapticsRightAmplitude = RightAmp;
            diagnostics.HapticsSequence = Sequence;
            return 0;
        }
        public void Reset() { ResetCalls++; Profile = 0u; SixDofFlags = 0u; HapticsActive = 0u; }
    }

    private sealed class FakeControllerSource : INativeInputControllerSource
    {
        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Right.Connected = 1u;
            return true;
        }
    }

    private sealed class FakeOpenVrOutput : IOpenVrHapticsOutput
    {
        public bool Available = true;
        public bool FailNextStop;
        public int Pulses;
        public int Stops;

        public bool IsAvailable { get { return Available; } }

        public bool TriggerPulse(bool rightHand, ushort durationMicroseconds, float amplitude, float frequencyHz)
        {
            Pulses++;
            return true;
        }

        public bool StopPulse(bool rightHand)
        {
            Stops++;
            if (FailNextStop && rightHand)
            {
                FailNextStop = false;
                return false;
            }
            return true;
        }
    }

    private sealed class FakeOpenXrOutput : IOpenXrHapticsOutput
    {
        public bool Available = true;
        public bool FailNextStop;
        public int Pulses;
        public int Stops;

        public bool IsAvailable { get { return Available; } }

        public bool ApplyHapticFeedback(bool rightHand, float amplitude, long durationNs, float frequencyHz)
        {
            Pulses++;
            return true;
        }

        public bool StopHapticFeedback(bool rightHand)
        {
            Stops++;
            if (FailNextStop && rightHand)
            {
                FailNextStop = false;
                return false;
            }
            return true;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Disabled opt-in returns null with 0 B allocations for both OpenVR and OpenXR.
        var vrOut = new FakeOpenVrOutput();
        var xrOut = new FakeOpenXrOutput();
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 100; i++)
        {
            assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(false, vrOut, null, null) == null,
                "Disabled OpenVR haptics wiring returns null");
            assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(false, (CVRSystem)null, null, null) == null,
                "Disabled OpenVR CVRSystem haptics wiring returns null");
            assert(NativeInputHapticsWiring.TryCreateOpenXrRouter(false, true, xrOut, null, null) == null,
                "Disabled OpenXR haptics wiring returns null");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L,
            "Disabled OpenVR/OpenXR haptics wiring allocates 0 B (got " + disabledAlloc + ")");

        // 2. Opted-in with missing prerequisites fails closed with clear warnings.
        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(true, (CVRSystem)null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openvr_system"),
            "OpenVR haptics wiring fails closed when CVRSystem is null");

        vrOut.Available = false;
        assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(true, vrOut, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openvr_haptics_output"),
            "OpenVR haptics wiring fails closed when output is unavailable");
        vrOut.Available = true;

        assert(NativeInputHapticsWiring.TryCreateOpenXrRouter(true, false, xrOut, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_action_route"),
            "OpenXR haptics wiring fails closed when action route is absent");

        assert(NativeInputHapticsWiring.TryCreateOpenXrRouter(true, true, null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_haptics_output"),
            "OpenXR haptics wiring fails closed when OpenXR haptics output is null");

        // 3. OpenVR active wiring: steady-state 0 B alloc + retryable TryShutdownHost on failed stop.
        var vrRouter = NativeInputHapticsWiring.TryCreateOpenVrRouter(true, vrOut, info, warn);
        assert(vrRouter != null && vrRouter.Enabled && lastInfo == "NATIVE_INPUT_HAPTICS_ENABLED route=openvr",
            "OpenVR haptics wiring creates enabled router");

        var vrTransport = new FakeAbiTransport();
        var vrBridge = new NativeInputCoordinatorBridge(true, vrTransport);
        var vrConfig = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var vrHost = new NativeInputRuntimeHost(vrConfig, vrBridge, new FakeControllerSource(), vrRouter, null, null);
        assert(vrHost.Start() && vrHost.Active && vrHost.HapticsEnabled,
            "OpenVR NativeInputRuntimeHost starts with wired haptics router");

        // Warmup tick + 200 steady-state ticks with 0 B allocation.
        assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenVR warmup tick succeeds");
        assert(vrOut.Pulses == 2, "OpenVR warmup tick emitted left+right pulses");
        long vrSteadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            vrTransport.Sequence++;
            assert(vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenVR steady-state tick succeeds");
        }
        long vrSteadyAlloc = GC.GetTotalAllocatedBytes(true) - vrSteadyBefore;
        assert(vrSteadyAlloc == 0L && vrOut.Pulses == 402,
            "OpenVR wired host steady-state haptics ticks allocate 0 B (got " + vrSteadyAlloc + ")");

        // Failed stop during TryShutdownHost retains host for retry without throwing!
        vrOut.FailNextStop = true;
        lastWarn = null;
        bool firstShutdownOk = NativeInputHapticsWiring.TryShutdownHost(ref vrHost, "component_disabled", warn);
        assert(!firstShutdownOk && vrHost != null && !vrHost.Active && vrTransport.ResetCalls == 1 &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_HAPTICS_STOP_RETRY_PENDING"),
            "TryShutdownHost catches unconfirmed StopAll failure, resets native bridge, and retains host for retry");

        // Second TryShutdownHost succeeds and clears host reference.
        bool secondShutdownOk = NativeInputHapticsWiring.TryShutdownHost(ref vrHost, "game_lifecycle_end", warn);
        assert(secondShutdownOk && vrHost == null && vrOut.Stops == 4,
            "Retry TryShutdownHost confirms StopAll on both hands and clears host reference");

        // 4. OpenXR active wiring through OpenXrNativeInputControllerSource.TryStartHost + 0 B steady-state.
        var xrRouter = NativeInputHapticsWiring.TryCreateOpenXrRouter(true, true, xrOut, info, warn);
        assert(xrRouter != null && xrRouter.Enabled && lastInfo == "NATIVE_INPUT_HAPTICS_ENABLED route=openxr",
            "OpenXR haptics wiring creates enabled router");

        var xrTransport = new FakeAbiTransport();
        var xrSource = new OpenXrNativeInputControllerSource();
        xrSource.UpdateFromActionValues(true, 1000L, true, 0f, 0f, 0f, 0f, 0u, true, 0f, 0f, 0f, 0f, 0u);
        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            vrConfig, true, xrSource, xrTransport, xrRouter, null, null);
        assert(xrHost != null && xrHost.Active && xrHost.HapticsEnabled,
            "OpenXrNativeInputControllerSource.TryStartHost starts host with wired OpenXR haptics router");

        assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenXR warmup tick succeeds");
        assert(xrOut.Pulses == 2, "OpenXR warmup tick emitted left+right pulses");
        long xrSteadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            xrTransport.Sequence++;
            assert(xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenXR steady-state tick succeeds");
        }
        long xrSteadyAlloc = GC.GetTotalAllocatedBytes(true) - xrSteadyBefore;
        assert(xrSteadyAlloc == 0L && xrOut.Pulses == 402,
            "OpenXR wired host steady-state haptics ticks allocate 0 B (got " + xrSteadyAlloc + ")");

        xrOut.FailNextStop = true;
        assert(!NativeInputHapticsWiring.TryShutdownHost(ref xrHost, "openxr_stop", warn) && xrHost != null,
            "OpenXR TryShutdownHost retains host when StopAll is unconfirmed");
        assert(NativeInputHapticsWiring.TryShutdownHost(ref xrHost, "openxr_resume_retry", warn) && xrHost == null,
            "OpenXR TryShutdownHost retries cleanly and clears host once confirmed");

        // 5. Startup-order regression: host starts at Awake() BEFORE OpenVR.Init(), then
        // OpenVR becomes ready and TryAttachOpenVrRouter binds haptics onto the active host.
        var lateVrOut = new FakeOpenVrOutput();
        var lateTransport = new FakeAbiTransport();
        var lateBridge = new NativeInputCoordinatorBridge(true, lateTransport);
        var lateHost = new NativeInputRuntimeHost(vrConfig, lateBridge, new FakeControllerSource(), null, null, null);
        assert(lateHost.Start() && lateHost.Active && !lateHost.HapticsEnabled && lateHost.HapticsRouter == null,
            "Host started at Awake() before OpenVR.Init() has no haptics router yet");
        assert(lateHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && lateVrOut.Pulses == 0,
            "Pre-OpenVR.Init() ticks run cleanly without haptics");

        // OpenVR.Init() succeeds -> late-attach haptics router.
        lastInfo = null;
        assert(NativeInputHapticsWiring.TryAttachOpenVrRouter(lateHost, true, lateVrOut, info, warn) &&
            lateHost.HapticsEnabled && lateHost.HapticsRouter != null &&
            lastInfo == "NATIVE_INPUT_HAPTICS_ENABLED route=openvr",
            "TryAttachOpenVrRouter attaches OpenVR haptics sink onto already-active host after OpenVR.Init()");
        assert(!NativeInputHapticsWiring.TryAttachOpenVrRouter(lateHost, true, lateVrOut, info, warn),
            "Repeated TryAttachOpenVrRouter does not replace an already-attached router");

        lateTransport.Sequence++;
        assert(lateHost.Tick(0.011f, true, NativeInputSixDofFlags.None) && lateVrOut.Pulses == 2,
            "Late-attached OpenVR haptics router dispatches pulses on subsequent ticks");

        assert(NativeInputHapticsWiring.TryShutdownHost(ref lateHost, "late_attach_done", warn) &&
            lateHost == null && lateVrOut.Stops == 2,
            "Late-attached OpenVR haptics router stops both hands cleanly on shutdown");
    }
}
