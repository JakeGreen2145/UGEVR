using System;
using Ugevr;
using static NativeInputFixtures;
using Valve.VR;

static class NativeInputHapticsWiringChecks
{
    static void CheckPlayback(Action<bool, string> assert, string route, NativeInputRuntimeHost host,
        RecordingTransport transport, HapticsOutput output)
    {
        assert(host != null && host.Active && host.HapticsEnabled, route + " starts with wired haptics");
        assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None) && output.Pulses == 2,
            route + " warmup emits left and right pulses");
        string tickMessage = route + " steady-state tick succeeds";
        NoAllocations.OnAnyThread(assert, 200, i =>
        {
            transport.Sequence++;
            assert(host.Tick(0.011f, true, NativeInputSixDofFlags.None), tickMessage);
        });
        assert(output.Pulses == 402,
            route + " emits both pulses on every tick");

        string warning = null;
        Action<string> warn = message => warning = message;
        output.ReturnFalseOnRightStop = true;
        assert(!NativeInputRuntimeHost.TryRelease(ref host, "component_disabled", warn) &&
            host != null && !host.Active && transport.ResetCalls == 1 &&
            warning != null && warning.Contains("NATIVE_INPUT_HAPTICS_STOP_RETRY_PENDING"),
            route + " failed stop resets the bridge and retains the host for retry");
        assert(NativeInputRuntimeHost.TryRelease(ref host, "game_lifecycle_end", warn) &&
            host == null && output.Stops == 4, route + " retry stops both hands and clears the host");
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Disabled opt-in returns null with 0 B allocations for both OpenVR and OpenXR.
        var vrOut = new HapticsOutput();
        var xrOut = new HapticsOutput();
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(false, vrOut, null, null) == null,
            "Disabled OpenVR haptics wiring returns null");
        assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(false, (CVRSystem)null, null, null) == null,
            "Disabled OpenVR CVRSystem haptics wiring returns null");
        assert(NativeInputHapticsWiring.TryCreateOpenXrRouter(false, true, xrOut, null, null) == null,
            "Disabled OpenXR haptics wiring returns null");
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

        vrOut.IsAvailable = false;
        assert(NativeInputHapticsWiring.TryCreateOpenVrRouter(true, vrOut, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openvr_haptics_output"),
            "OpenVR haptics wiring fails closed when output is unavailable");
        vrOut.IsAvailable = true;

        assert(NativeInputHapticsWiring.TryCreateOpenXrRouter(true, false, xrOut, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_action_route"),
            "OpenXR haptics wiring fails closed when action route is absent");

        assert(NativeInputHapticsWiring.TryCreateOpenXrRouter(true, true, null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_haptics_output"),
            "OpenXR haptics wiring fails closed when OpenXR haptics output is null");

        // 3. OpenVR active wiring: steady-state 0 B alloc + retryable TryRelease on failed stop.
        var vrRouter = NativeInputHapticsWiring.TryCreateOpenVrRouter(true, vrOut, info, warn);
        assert(vrRouter != null && vrRouter.Enabled && lastInfo == "NATIVE_INPUT_HAPTICS_ENABLED route=openvr",
            "OpenVR haptics wiring creates enabled router");

        var vrTransport = RecordingTransport.WithHaptics(.6f, .4f);
        var vrConfig = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var vrHost = NativeInputRuntimeHost.TryStart(SessionRoute.OpenVr, vrConfig,
            new FakeControllerSource(), vrTransport, null, null, vrRouter);
        assert(vrHost.Active && vrHost.HapticsRouter == vrRouter, "OpenVR host starts with its router");
        CheckPlayback(assert, "OpenVR", vrHost, vrTransport, vrOut);

        // 4. OpenXR active wiring through NativeInputRuntimeHost.TryStart + 0 B steady-state.
        var xrRouter = NativeInputHapticsWiring.TryCreateOpenXrRouter(true, true, xrOut, info, warn);
        assert(xrRouter != null && xrRouter.Enabled && lastInfo == "NATIVE_INPUT_HAPTICS_ENABLED route=openxr",
            "OpenXR haptics wiring creates enabled router");

        var xrTransport = RecordingTransport.WithHaptics(.6f, .4f);
        var xrSource = new OpenXrNativeInputControllerSource();
        xrSource.UpdateFromActionValues(true, 1000L, true, 0f, 0f, 0f, 0f, 0u, true, 0f, 0f, 0f, 0f, 0u);
        var xrHost = NativeInputRuntimeHost.TryStart(
            SessionRoute.OpenXr, vrConfig, xrSource, xrTransport, null, null, xrRouter, hasActions: true);
        CheckPlayback(assert, "OpenXR", xrHost, xrTransport, xrOut);
    }
}
