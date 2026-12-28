using System;
using System.Collections.Generic;
using Ugevr;
using static NativeInputFixtures;

static class NativeInputRuntimeHostChecks
{
    static void CheckProfileSwitch(Action<bool, string> assert, NativeInputHapticsRouter feedback)
    {
        var transport = new RecordingTransport();
        var config = NativeInputRoutingConfig.Resolve("gamepad", null);
        NativeInputRuntimeHost Start() => NativeInputRuntimeHost.TryStart(config, new FakeControllerSource(),
            transport, null, null, feedback);
        const NativeInputSixDofFlags menu = NativeInputSixDofFlags.UiPointerActive;
        feedback?.SetSixDofPreset(NativeInputSixDofPreset.RightHandWeapon);
        using (var host = Start())
        {
            assert(host.Tick(.01f, true, menu) && host.ApplyProfileSwitch(NativeInputRoutingProfile.HybridAll) &&
                transport.SixDofFlags == (uint)(menu | (feedback?.EffectiveSixDofFlags ?? 0)),
                "Profile changes preserve menu and hand ownership together");
            assert(host.ApplyProfileSwitch(NativeInputRoutingProfile.Disabled) && !host.Active &&
                transport.Profile == 0 && transport.SixDofFlags == 0,
                "Disabling routing releases ownership even without a feedback device");
            using (var replacement = Start())
            {
                host.Shutdown("late_retry");
                assert(transport.Profile == (uint)replacement.Profile && transport.ResetCalls == 1,
                    "Late teardown of a disabled host cannot reset its replacement");
            }
        }

        using (var host = Start())
        {
            transport.RejectOwnership = true;
            assert(!host.ApplyProfileSwitch(NativeInputRoutingProfile.HybridAll) && host.Faulted &&
                !host.Active && transport.Profile == 0 && transport.SixDofFlags == 0,
                "A rejected ownership update cannot leave a partially switched native profile active");
        }
    }

    static void CheckSession(Action<bool, string> assert)
    {
        var values = new Dictionary<string, string> {
            [D3D11NvapiVrsBridge.OptInEnvironmentKey] = "1",
            [SrpVrsPolicyWiring.EnvEnableDynamicVrs] = "true",
            [OpenXrDepthMotionBridge.OptInEnvironmentKey] = "1",
            [NativeInputRoutingConfig.RoutingEnvironmentKey] = "kbm"
        };
        var route = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        ResolvedSession Resolve(SessionRoute target) => new ResolvedSession(target, SrpCoordinatorConfig.Disabled,
            FoveatedRenderingPreset.Off, true, .01f, false, key => values.GetValueOrDefault(key));
        var xr = Resolve(route);
        var vr = Resolve(new SessionRoute(new[] { "game" }));
        assert(!vr.EyeTracked && !vr.DepthMotion && xr.EyeTracked && xr.DepthMotion,
            "OpenXR-only capabilities require the matching session route");
        assert(xr.Routing("gamepad", false).Profile == NativeInputRoutingProfile.KeyboardMouseOnly,
            "Input routing respects environment precedence");
        values.Clear();
        assert(xr.Preset == FoveatedRenderingPreset.Balanced && xr.Adaptive && xr.ExplicitAdaptive &&
            !Resolve(route).Adaptive && !Resolve(route).EyeTracked,
            "Restart-only feature settings survive a retry and refresh on launch");
        assert(!xr.Routing("disabled", false).Enabled &&
            xr.Routing("disabled", true).Profile == NativeInputRoutingProfile.GamepadFirst,
            "A resumed input host reevaluates routing and motion defaults");

        var logs = new List<string>();
        var decisions = new SessionDecisions(route.Name, logs.Add);
        assert(!decisions.Pacing(false, false, true), "Automatic pacing requires a steady pose");
        var first = decisions.Summary();
        decisions.Pacing(false, false, true);
        assert(ReferenceEquals(first, decisions.Summary()) && logs.Count == 1 &&
            first.Contains("Pacing=steady_pose_required"), "Repeated decisions reuse the cached heartbeat");
        decisions.Input(InputAdmission.Enabled, poses: true, haptics: false);
        assert(decisions.Summary().Contains("Poses=enabled Haptics=missing_haptics_output"),
            "Partial input admission reports independent outcomes");
        decisions.Input(InputAdmission.Off);
        assert(decisions.Summary().EndsWith("Input=off Poses=off Haptics=off"),
            "Disabling input clears stale dependent decisions");
        decisions.Failure(true, new InvalidOperationException("sensitive path"));
        assert(logs[logs.Count - 1].EndsWith("operation=startup error=InvalidOperationException action=refuse"),
            "Failure diagnostics report the operation and response without error payloads");
    }

    public static void Run(Action<bool, string> assert)
    {
        CheckSession(assert);
        CheckProfileSwitch(assert, new NativeInputHapticsRouter(true, null));
        CheckProfileSwitch(assert, null);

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
        var transport = new RecordingTransport();
        var source = new FakeControllerSource { LeftY = 1, RightTrigger = .85f };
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
        assert(activeHost.Active && transport.Profile == (uint)NativeInputRoutingProfile.KeyboardMouseOnly,
            "Enabled host sets requested routing profile");
        assert(infos.Count == 1 && infos[0].StartsWith("NATIVE_INPUT_ENABLED"), "Emits one-line startup diagnostic");

        assert(activeHost.Tick(0.016f, true, NativeInputSixDofFlags.UiPointerActive), "Tick 1 succeeds");
        assert(transport.SetSixDofCalls == 1 && transport.SixDofFlags == (uint)NativeInputSixDofFlags.UiPointerActive,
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

        source.LeftOnly = true;
        assert(activeHost.Tick(.016f, true, NativeInputSixDofFlags.None) && transport.LastPair.Left.Connected == 1 &&
            transport.LastPair.Right.Connected == 0 && transport.LastPair.Right.Trigger == 0,
            "A partial sample after resume cannot replay the other hand");
        source.Connected = false;
        assert(activeHost.Tick(.016f, true, NativeInputSixDofFlags.None) && transport.LastPair.Left.Connected == 0 &&
            activeHost.Tick(.016f, true, NativeInputSixDofFlags.None) && transport.UpdateCalls == 5,
            "Failed partial reads send one neutral release");
        source.Connected = true;
        source.LeftOnly = false;

        // 4. Zero-allocation hot-path check over 500 live ticks.
        activeHost.Tick(0.016f, true, NativeInputSixDofFlags.None); // warm
        NoAllocations.OnAnyThread(assert, 500, i => activeHost.Tick(0.016f, true, NativeInputSixDofFlags.None));

        // Clean shutdown resets native coordinator and emits one-line shutdown diagnostic (idempotent).
        activeHost.Shutdown("game_lifecycle_end");
        activeHost.Dispose();
        assert(!activeHost.Active && transport.ResetCalls == 1 && transport.Profile == 0u,
            "Shutdown resets native coordinator once");
        assert(infos.Count == 2 && infos[1].StartsWith("NATIVE_INPUT_SHUTDOWN reason=game_lifecycle_end"),
            "Emits single one-line shutdown diagnostic");

        // 5. Native DLL fault mid-session fails closed cleanly and stops further native calls.
        var faultTransport = new RecordingTransport();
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

        foreach (string reason in new[] { "source_shutdown", "controller_source_exception", "set_sixdof_failed" })
        {
            var calls = new RecordingTransport();
            var lines = new List<string>();
            var host = NativeInputRuntimeHost.TryStart(resolvedEnvOverride, source, calls, lines.Add, null);
            if (reason == "source_shutdown") source.OnSample = () => host.Shutdown(reason);
            else if (reason == "controller_source_exception") source.OnSample = () => throw new InvalidOperationException();
            else calls.ReturnStatus = -3;
            assert(!host.Tick(.016f, true, NativeInputSixDofFlags.None) && !host.Active &&
                calls.ResetCalls == 1 && calls.UpdateCalls == 0 && calls.BeginFrameCalls == 0 &&
                lines.Count == 2 && lines[1].Contains("reason=" + reason) && lines[1].Contains("lastStatus=" + calls.ReturnStatus),
                "Stop before publishing and report the original cause on " + reason);
            source.OnSample = null;
        }

        // 6. Missing diagnostics export during Shutdown must NOT skip native Reset().
        var partialTransport = new RecordingTransport { ThrowMissingDiagnosticsExport = true };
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
        assert(partialTransport.Profile == (uint)NativeInputRoutingProfile.KeyboardMouseOnly,
            "Routing profile active before shutdown");
        partialHost.Shutdown("game_lifecycle_end");
        assert(partialTransport.ResetCalls == 1 && partialTransport.Profile == 0u,
            "Shutdown still calls native Reset() when ReadDiagnostics export is missing");
        assert(!partialBridge.Available && partialBridge.LastStatus == -5,
            "Missing diagnostics export preserves unavailable/fault status after Reset()");
    }
}
