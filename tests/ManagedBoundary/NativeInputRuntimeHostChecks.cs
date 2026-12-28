using System;
using System.Collections.Generic;
using Ugevr;

static class NativeInputRuntimeHostChecks
{
    private sealed class MockTransport : INativeInputAbiTransport
    {
        public bool ThrowOnCall;
        public bool ThrowMissingDiagnosticsExport;
        public int ReturnStatus = 0;
        public uint ActiveProfile;
        public uint ActiveSixDof;
        public int SetProfileCalls;
        public int SetSixDofCalls;
        public int UpdateCalls;
        public int BeginFrameCalls;
        public int ResetCalls;
        public NativeInputControllerPair LastPair;

        public int SetRoutingProfile(uint abiVersion, uint profile)
        {
            SetProfileCalls++;
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            ActiveProfile = profile;
            return ReturnStatus;
        }

        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership)
        {
            SetSixDofCalls++;
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            ActiveSixDof = ownership.Flags;
            return ReturnStatus;
        }

        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds)
        {
            UpdateCalls++;
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            LastPair = state;
            return ReturnStatus;
        }

        public int BeginUnityFrame(uint abiVersion, float deltaSeconds)
        {
            BeginFrameCalls++;
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            return ReturnStatus;
        }

        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            if (ThrowMissingDiagnosticsExport) throw new EntryPointNotFoundException("UgevrInput_ReadDiagnostics");
            diagnostics.Profile = ActiveProfile;
            diagnostics.ActiveXInputSuppressionMask = ActiveSixDof;
            diagnostics.PendingRawInputEvents = (ulong)UpdateCalls;
            return ReturnStatus;
        }

        public void Reset()
        {
            ResetCalls++;
            if (ThrowOnCall) throw new DllNotFoundException("missing");
            ActiveProfile = 0u;
            ActiveSixDof = 0u;
            LastPair = default(NativeInputControllerPair);
        }
    }

    private sealed class MockControllerSource : INativeInputControllerSource
    {
        public bool Connected = true;
        public float RightTrigger = 0.85f;
        public float LeftStickY = 1.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            if (!Connected) return false;
            pair.TimestampNs += 16000000UL;
            pair.Left.Connected = 1u;
            pair.Left.ThumbstickY = LeftStickY;
            pair.Right.Connected = 1u;
            pair.Right.Trigger = RightTrigger;
            return true;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Routing config resolution defaults to Disabled and honors env override.
        assert(NativeInputRoutingConfig.ParseProfile(null) == NativeInputRoutingProfile.Disabled, "Null routing parses to Disabled");
        assert(NativeInputRoutingConfig.ParseProfile("") == NativeInputRoutingProfile.Disabled, "Empty routing parses to Disabled");
        assert(NativeInputRoutingConfig.ParseProfile("disabled") == NativeInputRoutingProfile.Disabled, "disabled parses to Disabled");
        assert(NativeInputRoutingConfig.ParseProfile("gamepad") == NativeInputRoutingProfile.GamepadFirst, "gamepad parses to GamepadFirst");
        assert(NativeInputRoutingConfig.ParseProfile("KBM") == NativeInputRoutingProfile.KeyboardMouseOnly, "KBM parses to KeyboardMouseOnly");
        assert(NativeInputRoutingConfig.ParseProfile("Hybrid") == NativeInputRoutingProfile.HybridAll, "Hybrid parses to HybridAll");
        assert(NativeInputRoutingConfig.ParseProfile("unknown-mode") == NativeInputRoutingProfile.Disabled, "Unknown routing fails closed");

        string enabledKey = NativeInputHapticsRouter.OptInEnvironmentKey;
        Func<string, string> readOption = key => key == enabledKey ? "1" : "true";
        assert(!RuntimeSettings.OptIn("feature", readOption) && RuntimeSettings.Flag("feature", false, readOption),
            "A friendly SRP preference cannot opt in to a native hook");
        var initial = new NativeInputSessionOptions(readOption);
        enabledKey = NativeInputSixDofPoseProvider.OptInEnvironmentKey;
        var resumed = new NativeInputSessionOptions(readOption);
        assert(initial.Haptics && !initial.Poses && !resumed.Haptics && resumed.Poses,
            "Late devices use startup opt-ins while a resumed session reads them again");

        var resolvedEnvOverride = NativeInputRoutingConfig.Resolve("disabled", "kbm");
        assert(resolvedEnvOverride.Profile == NativeInputRoutingProfile.KeyboardMouseOnly && resolvedEnvOverride.Enabled,
            "Env var overrides config when set");
        var resolvedDefault = NativeInputRoutingConfig.Resolve("disabled", null);
        assert(resolvedDefault.Profile == NativeInputRoutingProfile.Disabled && !resolvedDefault.Enabled,
            "Default routing stays Disabled");

        // 2. Disabled host is a strict no-op (zero native calls, zero logs).
        var transport = new MockTransport();
        var source = new MockControllerSource();
        var infos = new List<string>();
        var warns = new List<string>();
        var disabledBridge = new NativeInputCoordinatorBridge(false, transport);
        var disabledHost = new NativeInputRuntimeHost(resolvedDefault, disabledBridge, source, infos.Add, warns.Add);
        assert(!disabledHost.Start(), "Disabled host Start returns false");
        assert(!disabledHost.Active, "Disabled host is inactive");
        assert(!disabledHost.Tick(0.016f, true, NativeInputSixDofFlags.None), "Disabled host Tick returns false");
        disabledHost.Shutdown("game_lifecycle_end");
        assert(transport.SetProfileCalls == 0 && transport.UpdateCalls == 0 &&
               transport.BeginFrameCalls == 0 && transport.ResetCalls == 0,
            "Disabled host makes zero native calls");
        assert(infos.Count == 0 && warns.Count == 0, "Disabled host emits zero diagnostics");

        // 3. Enabled host activates routing, ticks live controllers + frame advance, handles pause & shutdown cleanly.
        var activeBridge = new NativeInputCoordinatorBridge(true, transport);
        var activeHost = new NativeInputRuntimeHost(
            NativeInputRoutingConfig.Resolve("kbm", null),
            activeBridge,
            source,
            infos.Add,
            warns.Add);
        assert(activeHost.Start(), "Enabled host starts cleanly");
        assert(activeHost.Active && transport.ActiveProfile == (uint)NativeInputRoutingProfile.KeyboardMouseOnly,
            "Enabled host sets requested routing profile");
        assert(infos.Count == 1 && infos[0].StartsWith("NATIVE_INPUT_ENABLED"), "Emits one-line startup diagnostic");

        assert(activeHost.Tick(0.016f, true, NativeInputSixDofFlags.UiPointerActive), "Tick 1 succeeds");
        assert(transport.SetSixDofCalls == 1 && transport.ActiveSixDof == (uint)NativeInputSixDofFlags.UiPointerActive,
            "SixDof ownership sent on first tick");
        assert(transport.UpdateCalls == 1 && transport.LastPair.Right.Trigger > 0.8f, "Live VR sample forwarded");
        assert(transport.BeginFrameCalls == 1 && activeHost.TickCount == 1UL, "BeginUnityFrame called once per tick");

        // Unchanged SixDof flags should not re-send SetSixDofOwnership.
        assert(activeHost.Tick(0.016f, true, NativeInputSixDofFlags.UiPointerActive), "Tick 2 succeeds");
        assert(transport.SetSixDofCalls == 1 && transport.UpdateCalls == 2 && transport.BeginFrameCalls == 2,
            "Unchanged SixDof skips redundant P/Invoke");

        // Pause/unfocus sends one neutral release sample and does not repeat it while paused.
        assert(activeHost.Tick(0.016f, false, NativeInputSixDofFlags.None), "Paused tick 1 succeeds");
        assert(transport.UpdateCalls == 3 && transport.LastPair.Right.Connected == 0u && transport.LastPair.Right.Trigger == 0.0f,
            "Pause sends neutral release sample");
        assert(activeHost.Tick(0.016f, false, NativeInputSixDofFlags.None), "Paused tick 2 succeeds");
        assert(transport.UpdateCalls == 3 && transport.BeginFrameCalls == 4,
            "Subsequent paused ticks do not spam neutral updates");

        // 4. Zero-allocation hot-path check over 500 live ticks.
        activeHost.Tick(0.016f, true, NativeInputSixDofFlags.None); // warm
        long beforeBytes = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            activeHost.Tick(0.016f, true, NativeInputSixDofFlags.None);
        }
        long allocatedBytes = GC.GetTotalAllocatedBytes(true) - beforeBytes;
        assert(allocatedBytes == 0L, "NativeInputRuntimeHost.Tick allocates 0 bytes on hot path (got " + allocatedBytes + ")");

        // Clean shutdown resets native coordinator and emits one-line shutdown diagnostic (idempotent).
        activeHost.Shutdown("game_lifecycle_end");
        activeHost.Dispose();
        assert(!activeHost.Active && transport.ResetCalls == 1 && transport.ActiveProfile == 0u,
            "Shutdown resets native coordinator once");
        assert(infos.Count == 2 && infos[1].StartsWith("NATIVE_INPUT_SHUTDOWN reason=game_lifecycle_end"),
            "Emits single one-line shutdown diagnostic");

        // 5. Native DLL fault mid-session fails closed cleanly and stops further native calls.
        var faultTransport = new MockTransport();
        var faultInfos = new List<string>();
        var faultWarns = new List<string>();
        var faultBridge = new NativeInputCoordinatorBridge(true, faultTransport);
        var faultHost = new NativeInputRuntimeHost(
            NativeInputRoutingConfig.Resolve("gamepad", null),
            faultBridge,
            source,
            faultInfos.Add,
            faultWarns.Add);
        assert(faultHost.Start(), "Fault test host starts");
        faultTransport.ThrowOnCall = true;
        assert(!faultHost.Tick(0.016f, true, NativeInputSixDofFlags.None), "Faulted tick returns false");
        assert(faultHost.Faulted && !faultHost.Active && !faultBridge.Available, "Fault latches fail-closed");
        int callsAtFault = faultTransport.UpdateCalls + faultTransport.BeginFrameCalls;
        assert(!faultHost.Tick(0.016f, true, NativeInputSixDofFlags.None), "Subsequent ticks stay no-op after fault");
        assert(faultTransport.UpdateCalls + faultTransport.BeginFrameCalls == callsAtFault,
            "No further native calls after fault");
        assert(faultInfos.Count == 2 && faultInfos[1].Contains("NATIVE_INPUT_SHUTDOWN"),
            "Fault emits shutdown diagnostic");

        // 6. Missing diagnostics export during Shutdown must NOT skip native Reset().
        var partialTransport = new MockTransport { ThrowMissingDiagnosticsExport = true };
        var partialInfos = new List<string>();
        var partialWarns = new List<string>();
        var partialBridge = new NativeInputCoordinatorBridge(true, partialTransport);
        var partialHost = new NativeInputRuntimeHost(
            NativeInputRoutingConfig.Resolve("kbm", null),
            partialBridge,
            source,
            partialInfos.Add,
            partialWarns.Add);
        assert(partialHost.Start(), "Partial-export host starts");
        assert(partialTransport.ActiveProfile == (uint)NativeInputRoutingProfile.KeyboardMouseOnly,
            "Routing profile active before shutdown");
        partialHost.Shutdown("game_lifecycle_end");
        assert(partialTransport.ResetCalls == 1 && partialTransport.ActiveProfile == 0u,
            "Shutdown still calls native Reset() when ReadDiagnostics export is missing");
        assert(!partialBridge.Available && partialBridge.LastStatus == -5,
            "Missing diagnostics export preserves unavailable/fault status after Reset()");
    }
}
