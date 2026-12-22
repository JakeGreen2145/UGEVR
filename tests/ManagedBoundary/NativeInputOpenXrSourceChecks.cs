using System;
using System.Collections.Generic;
using Ugevr;

static class NativeInputOpenXrSourceChecks
{
    private sealed class MockAbiTransport : INativeInputAbiTransport
    {
        public uint ActiveProfile;
        public int SetProfileCalls;
        public int UpdateCalls;
        public int BeginFrameCalls;
        public int ResetCalls;
        public NativeInputControllerPair LastPair;

        public int SetRoutingProfile(uint abiVersion, uint profile)
        {
            SetProfileCalls++;
            ActiveProfile = profile;
            return 0;
        }

        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { return 0; }

        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds)
        {
            UpdateCalls++;
            LastPair = state;
            return 0;
        }

        public int BeginUnityFrame(uint abiVersion, float deltaSeconds)
        {
            BeginFrameCalls++;
            return 0;
        }

        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.Profile = ActiveProfile;
            diagnostics.PendingRawInputEvents = (ulong)UpdateCalls;
            return 0;
        }

        public void Reset()
        {
            ResetCalls++;
            ActiveProfile = 0u;
            LastPair = default(NativeInputControllerPair);
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        var transport = new MockAbiTransport();
        var xrSource = new OpenXrNativeInputControllerSource();
        var infos = new List<string>();
        var warns = new List<string>();

        // 1. Disabled routing host is a strict no-op (0 native calls, 0 logs).
        var disabledConfig = NativeInputRoutingConfig.Resolve("disabled", null);
        var disabledHost = new NativeInputRuntimeHost(
            disabledConfig,
            new NativeInputCoordinatorBridge(false, transport),
            xrSource,
            infos.Add,
            warns.Add);
        assert(!disabledHost.Start(), "Disabled OpenXR input host Start returns false");
        assert(!disabledHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "Disabled OpenXR input host Tick is no-op");
        disabledHost.Shutdown("openxr_stop");
        assert(transport.SetProfileCalls == 0 && transport.UpdateCalls == 0 &&
               transport.BeginFrameCalls == 0 && transport.ResetCalls == 0,
            "Disabled OpenXR input host performs zero native calls");

        // 2. Enabled host forwards OpenXR action snapshots, sanitizes non-finite/out-of-range axes, and releases on Clear().
        var activeConfig = NativeInputRoutingConfig.Resolve("gamepad", null);
        var activeHost = new NativeInputRuntimeHost(
            activeConfig,
            new NativeInputCoordinatorBridge(true, transport),
            xrSource,
            infos.Add,
            warns.Add);
        assert(activeHost.Start() && activeHost.Active, "Enabled OpenXR input host starts cleanly");

        xrSource.UpdateFromActionValues(
            true,
            1234567890L,
            true, 0.75f, float.NaN, 1.4f, -0.2f, 1u,
            true, -1.5f, 0.5f, 0.9f, 0.6f, 0u);
        assert(activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "OpenXR host tick 1 succeeds");
        assert(transport.UpdateCalls == 1 && transport.BeginFrameCalls == 1, "Tick forwards controllers and advances Unity frame");
        assert(transport.LastPair.TimestampNs == 1234567890UL, "OpenXR display time forwarded");
        assert(transport.LastPair.Left.Connected == 1u &&
               Math.Abs(transport.LastPair.Left.ThumbstickX - 0.75f) < 1e-5f &&
               transport.LastPair.Left.ThumbstickY == 0.0f &&
               transport.LastPair.Left.Trigger == 1.0f &&
               transport.LastPair.Left.Grip == 0.0f &&
               transport.LastPair.Left.Buttons == (uint)NativeInputHandButtons.Primary,
            "Left OpenXR hand sanitized and mapped accurately");
        assert(transport.LastPair.Right.Connected == 1u &&
               transport.LastPair.Right.ThumbstickX == -1.0f &&
               Math.Abs(transport.LastPair.Right.ThumbstickY - 0.5f) < 1e-5f &&
               Math.Abs(transport.LastPair.Right.Trigger - 0.9f) < 1e-5f &&
               Math.Abs(transport.LastPair.Right.Grip - 0.6f) < 1e-5f &&
               transport.LastPair.Right.Buttons == 0u,
            "Right OpenXR hand sanitized and mapped accurately");

        // Clearing OpenXR source on session loss/unfocus emits a neutral release once.
        xrSource.Clear();
        assert(activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "Tick after Clear succeeds");
        assert(transport.UpdateCalls == 2 &&
               transport.LastPair.Left.Connected == 0u && transport.LastPair.Right.Connected == 0u,
            "Clear() sends neutral release");

        // 3. Steady-state 0 B allocation check over 500 OpenXR snapshot updates + ticks.
        xrSource.UpdateFromActionValues(true, 2000000L, true, 0.2f, 0.4f, 0.5f, 0.1f, 0u, true, -0.3f, 0.1f, 0.8f, 0.0f, 1u);
        activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None); // warm
        long beforeBytes = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            xrSource.UpdateFromActionValues(
                true, 2000000L + i * 11111111L,
                true, 0.2f, 0.4f, 0.5f, 0.1f, 0u,
                true, -0.3f, 0.1f, 0.8f, 0.0f, 1u);
            activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long allocatedBytes = GC.GetTotalAllocatedBytes(true) - beforeBytes;
        assert(allocatedBytes == 0L,
            "OpenXrNativeInputControllerSource + NativeInputRuntimeHost allocates 0 B in steady state (got " + allocatedBytes + ")");

        // 4. Clean teardown resets native coordinator once.
        activeHost.Shutdown("openxr_stop");
        assert(!activeHost.Active && transport.ResetCalls == 1 && transport.ActiveProfile == 0u,
            "Shutdown cleanly resets native coordinator");

        // 5. Injector OpenXR startup gate: routing opted in WITHOUT paired OpenXR action route
        //    must refuse startup with a clear diagnostic and zero native calls.
        var gatedTransport = new MockAbiTransport();
        var gatedInfos = new List<string>();
        var gatedWarns = new List<string>();
        var gatedSource = new OpenXrNativeInputControllerSource();
        var refused = OpenXrNativeInputControllerSource.TryStartHost(
            NativeInputRoutingConfig.Resolve("kbm", null),
            false,
            gatedSource,
            gatedTransport,
            gatedInfos.Add,
            gatedWarns.Add);
        assert(refused == null, "TryStartHost refuses when OpenXR action route is missing");
        assert(gatedInfos.Count == 0 && gatedWarns.Count == 1 &&
               gatedWarns[0].Contains("NATIVE_INPUT_DISABLED reason=missing_openxr_action_route"),
            "Missing OpenXR action route emits clear refusal diagnostic without NATIVE_INPUT_ENABLED");
        assert(gatedTransport.SetProfileCalls == 0 && gatedTransport.UpdateCalls == 0 && gatedTransport.ResetCalls == 0,
            "Refused startup performs zero native calls");

        // With paired OpenXR action route present, TryStartHost activates cleanly.
        var started = OpenXrNativeInputControllerSource.TryStartHost(
            NativeInputRoutingConfig.Resolve("kbm", null),
            true,
            gatedSource,
            gatedTransport,
            gatedInfos.Add,
            gatedWarns.Add);
        assert(started != null && started.Active && gatedTransport.SetProfileCalls == 1,
            "TryStartHost activates when OpenXR action route is present");
        started.Shutdown("openxr_stop");
        assert(gatedTransport.ResetCalls == 1, "Started host resets on shutdown");
    }
}
