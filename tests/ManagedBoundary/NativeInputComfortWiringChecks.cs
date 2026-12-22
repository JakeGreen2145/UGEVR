using System;
using Ugevr;

static class NativeInputComfortWiringChecks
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

    private sealed class FakeStickControllerSource : INativeInputControllerSource
    {
        public float LeftX = 0.0f;
        public float LeftY = 0.0f;
        public float RightX = 0.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.ThumbstickX = LeftX;
            pair.Left.ThumbstickY = LeftY;
            pair.Right.Connected = 1u;
            pair.Right.ThumbstickX = RightX;
            return true;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        var routing = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeStickControllerSource();

        // 1. Disabled opt-in allocates 0 B and returns false without attaching.
        var disabledHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, null);
        assert(disabledHost.Start() && disabledHost.Active, "Host starts cleanly for disabled comfort check");
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!NativeInputComfortWiring.TryAttachComfortController(disabledHost, false, "openvr", null, null),
                "Disabled comfort wiring returns false");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && disabledHost.ComfortController == null && !disabledHost.ComfortEnabled,
            "Disabled comfort wiring allocates 0 B (got " + disAlloc + ")");
        disabledHost.Shutdown("done");

        // 2. Opted-in with inactive/null host fails closed with NATIVE_INPUT_COMFORT_DISABLED diagnostic.
        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        assert(!NativeInputComfortWiring.TryAttachComfortController(null, true, "openvr", info, warn) &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_COMFORT_DISABLED") &&
            lastWarn.Contains("route=openvr") && lastWarn.Contains("host_inactive"),
            "Null host fails closed with NATIVE_INPUT_COMFORT_DISABLED diagnostic");

        lastWarn = null;
        assert(!NativeInputComfortWiring.TryAttachComfortController(disabledHost, true, "openxr", info, warn) &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_COMFORT_DISABLED") &&
            lastWarn.Contains("route=openxr") && lastWarn.Contains("host_inactive"),
            "Stopped host fails closed with NATIVE_INPUT_COMFORT_DISABLED diagnostic");

        // 3. OpenVR route: attach -> duplicate-attach no-op -> snap-turn & vignette output ->
        // 1,000 steady-state 0 B ticks -> focus-loss reset -> clean TryShutdownHost teardown.
        var vrHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, null);
        assert(vrHost.Start() && vrHost.Active, "OpenVR host starts cleanly");

        lastInfo = null;
        assert(NativeInputComfortWiring.TryAttachComfortController(vrHost, true, "openvr", info, warn) &&
            vrHost.ComfortEnabled && vrHost.ComfortController != null &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_COMFORT_ENABLED route=openvr"),
            "OpenVR comfort wiring attaches and logs enabled diagnostic");

        // Duplicate attach must be a clean no-op with 0 logs and 0 B alloc.
        lastInfo = null;
        lastWarn = null;
        long dupBefore = GC.GetTotalAllocatedBytes(true);
        assert(!NativeInputComfortWiring.TryAttachComfortController(vrHost, true, "openvr", info, warn),
            "Duplicate comfort attach returns false");
        long dupAlloc = GC.GetTotalAllocatedBytes(true) - dupBefore;
        assert(dupAlloc == 0L && lastInfo == null && lastWarn == null,
            "Duplicate comfort attach allocates 0 B and emits no duplicate logs");

        // Trigger a crisp snap-turn + locomotion vignette on OpenVR route.
        ctrlSource.LeftY = 1.0f;
        ctrlSource.RightX = 0.90f;
        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        var vrOut = vrHost.LastComfortOutput;
        assert(vrOut.Valid && vrOut.SnapTurnTriggered && vrOut.YawDeltaDegrees > 25.0f && vrOut.VignetteIntensity > 0.0f,
            "OpenVR route emits snap-turn and vignette output on focused tick");

        // 1,000 steady-state ticks allocate 0 B.
        ctrlSource.RightX = 0.0f;
        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None); // warm up release
        long vrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ctrlSource.RightX = (i % 40 == 0) ? 0.90f : 0.0f;
            ctrlSource.LeftY = 0.80f;
            vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long vrAlloc = GC.GetTotalAllocatedBytes(true) - vrBefore;
        assert(vrAlloc == 0L && vrHost.LastComfortOutput.Valid && vrHost.LastComfortOutput.VignetteIntensity > 0.0f,
            "OpenVR comfort 1,000 steady-state ticks allocate 0 B (got " + vrAlloc + ")");

        // Focus loss resets snap latch and decays vignette toward 0.
        ctrlSource.RightX = 0.95f;
        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(vrHost.ComfortController.SnapLatched, "Precondition: snap latched while focused");
        for (int i = 0; i < 40; i++)
        {
            vrHost.Tick(0.05f, false, NativeInputSixDofFlags.None);
        }
        assert(!vrHost.ComfortController.SnapLatched && vrHost.LastComfortOutput.VignetteIntensity == 0.0f,
            "Focus loss clears snap latch and decays vignette to zero");

        // Clean teardown via TryShutdownHost resets comfort state and clears host reference.
        NativeInputRuntimeHost vrRef = vrHost;
        assert(NativeInputHapticsWiring.TryShutdownHost(ref vrRef, "openvr_stop", null) && vrRef == null,
            "TryShutdownHost cleanly shuts down OpenVR comfort host");
        assert(!vrHost.Active && !vrHost.LastComfortOutput.Valid &&
            vrHost.ComfortController.CurrentVignetteIntensity == 0.0f && !vrHost.ComfortController.SnapLatched,
            "OpenVR teardown clears comfort output and resets controller state");

        // 4. OpenXR route: TryStartHost -> attach comfort -> 1,000 steady-state 0 B ticks ->
        // snap-turn + vignette -> clean TryShutdownHost teardown.
        var xrSource = new OpenXrNativeInputControllerSource();
        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing, true, xrSource, transport, null, null, null, null);
        assert(xrHost != null && xrHost.Active, "OpenXR host starts cleanly");

        lastInfo = null;
        assert(NativeInputComfortWiring.TryAttachComfortController(xrHost, true, "openxr", info, warn) &&
            xrHost.ComfortEnabled &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_COMFORT_ENABLED route=openxr"),
            "OpenXR comfort wiring attaches and logs enabled diagnostic");

        xrSource.UpdateFromActionValues(true, 1000L, true, 0.0f, 1.0f, 0.0f, 0.0f, 0u, true, 0.90f, 0.0f, 0.0f, 0.0f, 0u);
        xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        var xrOut = xrHost.LastComfortOutput;
        assert(xrOut.Valid && xrOut.SnapTurnTriggered && xrOut.YawDeltaDegrees > 25.0f && xrOut.VignetteIntensity > 0.0f,
            "OpenXR route emits snap-turn and vignette output");

        xrSource.UpdateFromActionValues(true, 2000L, true, 0.0f, 0.75f, 0.0f, 0.0f, 0u, true, 0.0f, 0.0f, 0.0f, 0.0f, 0u);
        xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long xrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            float rx = (i % 40 == 0) ? -0.90f : 0.0f;
            xrSource.UpdateFromActionValues(true, 3000L + i, true, 0.0f, 0.75f, 0.0f, 0.0f, 0u, true, rx, 0.0f, 0.0f, 0.0f, 0u);
            xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long xrAlloc = GC.GetTotalAllocatedBytes(true) - xrBefore;
        assert(xrAlloc == 0L && xrHost.LastComfortOutput.Valid,
            "OpenXR comfort 1,000 steady-state ticks allocate 0 B (got " + xrAlloc + ")");

        NativeInputRuntimeHost xrRef = xrHost;
        assert(NativeInputHapticsWiring.TryShutdownHost(ref xrRef, "openxr_stop", null) && xrRef == null,
            "TryShutdownHost cleanly shuts down OpenXR comfort host");
        assert(!xrHost.Active && !xrHost.LastComfortOutput.Valid &&
            xrHost.ComfortController.CurrentVignetteIntensity == 0.0f,
            "OpenXR teardown clears comfort output and resets controller state");
    }
}
