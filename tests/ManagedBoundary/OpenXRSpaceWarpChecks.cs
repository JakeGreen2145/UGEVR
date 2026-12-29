using System;
using System.Collections.Generic;
using Ugevr;

static class OpenXRSpaceWarpChecks
{
    public static void Run(Action<bool, string> assert)
    {
        CheckModeAndEnvParsing(assert);
        CheckResolvedSessionAdmission(assert);
        CheckDisplayPeriodInferenceAndTimingMerge(assert);
        CheckUnavailableRuntime(assert);
        CheckAutoDormantAt90FpsAndWarmup(assert);
        CheckAutoHysteresisLifecycle(assert);
        CheckAutoEmaEngagement(assert);
        CheckFailClosedEventsAndDiscontinuities(assert);
        CheckHeadroomRecoveryReengagementAndNativeRejection(assert);
        CheckConsecutiveFaultCircuitBreakerAndReset(assert);
        CheckAlwaysAndOffModes(assert);
        CheckZeroAllocationsSteadyState(assert);
    }

    static void CheckModeAndEnvParsing(Action<bool, string> assert)
    {
        assert(OpenXRSpaceWarp.DefaultConfigValue == "Auto", "Default config token is Auto");
        assert(!string.IsNullOrEmpty(OpenXRSpaceWarp.ConfigDescription) &&
            OpenXRSpaceWarp.ConfigDescription.Contains("(Auto, true, false)") &&
            OpenXRSpaceWarp.ConfigDescription.Contains(OpenXRSpaceWarp.EnvironmentKey),
            "Shared SpaceWarp config description documents tri-state Auto/true/false and env override");
        assert(OpenXRSpaceWarp.ResolveMode(null, null) == OpenXrSpaceWarpMode.Auto, "Null config defaults to Auto");
        assert(OpenXRSpaceWarp.ResolveMode("", null) == OpenXrSpaceWarpMode.Auto, "Empty config defaults to Auto");
        assert(OpenXRSpaceWarp.ResolveMode("Auto", null) == OpenXrSpaceWarpMode.Auto, "Auto config parses");
        assert(OpenXRSpaceWarp.ResolveMode("  aUtO  ", null) == OpenXrSpaceWarpMode.Auto, "Auto config is case-insensitive and trimmed");

        foreach (string token in new[] { "true", "TRUE", "1", "on", "ON", "always", " Always ", "yes", " YeS " })
        {
            assert(OpenXRSpaceWarp.Resolve("false", token, false) && OpenXRSpaceWarp.Enabled(false, token),
                "Legacy APIs agree on enabled token " + token);
            assert(OpenXRSpaceWarp.ResolveMode(token, null) == OpenXrSpaceWarpMode.Always, "Config token " + token + " -> Always");
            assert(OpenXRSpaceWarp.ResolveMode("false", token) == OpenXrSpaceWarpMode.Always, "Env token " + token + " overrides false -> Always");
        }

        foreach (string token in new[] { "false", "FALSE", "0", "off", "OFF", " Off ", "no", " No " })
        {
            assert(!OpenXRSpaceWarp.Resolve("true", token, true) && !OpenXRSpaceWarp.Enabled(true, token),
                "Legacy APIs agree on disabled token " + token);
            assert(OpenXRSpaceWarp.ResolveMode(token, null) == OpenXrSpaceWarpMode.Off, "Config token " + token + " -> Off");
            assert(OpenXRSpaceWarp.ResolveMode("Auto", token) == OpenXrSpaceWarpMode.Off, "Env token " + token + " overrides Auto -> Off");
            assert(OpenXRSpaceWarp.ResolveMode("true", token) == OpenXrSpaceWarpMode.Off, "Env token " + token + " overrides true -> Off");
        }

        assert(OpenXRSpaceWarp.ResolveMode("false", "auto") == OpenXrSpaceWarpMode.Auto, "Env auto overrides false");
        assert(OpenXRSpaceWarp.ResolveMode("true", "AUTO") == OpenXrSpaceWarpMode.Auto, "Env AUTO overrides true");

        // Fail-closed on invalid config or env values.
        foreach (string invalid in new[] { "invalid", "2", "-1", "   ", "enabled" })
        {
            assert(OpenXRSpaceWarp.ResolveMode(invalid, null) == OpenXrSpaceWarpMode.Off, "Invalid config " + invalid + " fails closed to Off");
            assert(OpenXRSpaceWarp.ResolveMode("Auto", invalid) == OpenXrSpaceWarpMode.Off, "Invalid env " + invalid + " overrides Auto and fails closed to Off");
            assert(OpenXRSpaceWarp.ResolveMode("true", invalid) == OpenXrSpaceWarpMode.Off, "Invalid env " + invalid + " overrides true and fails closed to Off");
        }

        // Backward-compatible bool API.
        assert(!OpenXRSpaceWarp.Enabled(false, null), "Legacy Enabled(false, null) == false");
        assert(OpenXRSpaceWarp.Enabled(true, null), "Legacy Enabled(true, null) == true");
        assert(OpenXRSpaceWarp.Enabled(false, "1"), "Legacy Enabled(false, 1) == true");
        assert(OpenXRSpaceWarp.Enabled(false, "auto"), "Legacy Enabled(false, auto) == true");
        assert(!OpenXRSpaceWarp.Enabled(true, "0"), "Legacy Enabled(true, 0) == false");
        assert(!OpenXRSpaceWarp.Enabled(true, "unknown"), "Legacy Enabled(true, unknown) fails closed");
    }

    static void CheckResolvedSessionAdmission(Action<bool, string> assert)
    {
        var env = new Dictionary<string, string>();
        var xrRoute = new SessionRoute(new[] { "game", "-ugevrOpenXR", System.IO.Path.Combine(System.IO.Path.GetTempPath(), "openxr_loader.dll") });
        var vrRoute = new SessionRoute(new[] { "game" });
        ResolvedSession Resolve(SessionRoute route) => new ResolvedSession(route,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Custom, kind, isFrameArm64: arm),
            false, .01f, key => env.TryGetValue(key, out string v) ? v : null);

        var logs = new List<string>();
        var shared = new ResolvedSession(xrRoute, (kind, arm) => UnifiedPerformancePresetInput.Default(),
            false, 0, key => null, logs.Add);
        logs.Clear();
        assert(shared.SpaceWarp("yes", true, true) &&
            shared.ResolveSpaceWarp("always", true, true) == OpenXrSpaceWarpMode.Always &&
            logs.Count == 1 && logs[0].Contains("feature=SpaceWarp requested=1 effective=1"),
            "Both APIs share a single admission record");

        var xrAuto = Resolve(xrRoute);
        assert(xrAuto.ResolveSpaceWarp("Auto", true, true) == OpenXrSpaceWarpMode.Auto &&
            xrAuto.SpaceWarpConfiguredMode == OpenXrSpaceWarpMode.Auto &&
            xrAuto.SpaceWarpUnavailableReason == null &&
            xrAuto.Summary().Contains("SpaceWarp=enabled"),
            "Eligible OpenXR Auto session admits SpaceWarp");

        var xrNoMv = Resolve(xrRoute);
        assert(xrNoMv.ResolveSpaceWarp("Auto", true, false) == OpenXrSpaceWarpMode.Off &&
            xrNoMv.SpaceWarpConfiguredMode == OpenXrSpaceWarpMode.Auto &&
            xrNoMv.SpaceWarpUnavailableReason == "motion_vectors_unsupported" &&
            xrNoMv.Summary().Contains("SpaceWarp=motion_vectors_unsupported"),
            "Missing motion vectors marks Auto session unavailable with structured reason");

        var xrBadPipe = Resolve(xrRoute);
        assert(xrBadPipe.ResolveSpaceWarp("Auto", false, true) == OpenXrSpaceWarpMode.Off &&
            xrBadPipe.SpaceWarpConfiguredMode == OpenXrSpaceWarpMode.Auto &&
            xrBadPipe.SpaceWarpUnavailableReason == "unsupported_pipeline" &&
            xrBadPipe.Summary().Contains("SpaceWarp=unsupported_pipeline"),
            "Unsupported pipeline marks Auto session unavailable with structured reason");

        var vrAuto = Resolve(vrRoute);
        assert(vrAuto.ResolveSpaceWarp("Auto", true, true) == OpenXrSpaceWarpMode.Off &&
            vrAuto.SpaceWarpUnavailableReason == "unsupported_route" &&
            vrAuto.Summary().Contains("SpaceWarp=unsupported_route"),
            "OpenVR route refuses SpaceWarp with unsupported_route");

        env[OpenXRSpaceWarp.EnvironmentKey] = "bogus";
        var xrInvalidEnv = Resolve(xrRoute);
        assert(xrInvalidEnv.ResolveSpaceWarp("Auto", true, true) == OpenXrSpaceWarpMode.Off &&
            xrInvalidEnv.SpaceWarpConfiguredMode == OpenXrSpaceWarpMode.Off &&
            xrInvalidEnv.SpaceWarpUnavailableReason == "disabled_by_config" &&
            xrInvalidEnv.Summary().Contains("SpaceWarp=off"),
            "Invalid UGEVR_OPENXR_SPACE_WARP fails closed to Off");

        env[OpenXRSpaceWarp.EnvironmentKey] = "always";
        var xrForced = Resolve(xrRoute);
        env[OpenXRSpaceWarp.EnvironmentKey] = "0";
        assert(xrForced.ResolveSpaceWarp("false", true, true) == OpenXrSpaceWarpMode.Always &&
            xrForced.SpaceWarpUnavailableReason == null,
            "Launch env override is captured at session startup and admits Always");

        var xrOff = Resolve(xrRoute);
        assert(xrOff.ResolveSpaceWarp("true", true, true) == OpenXrSpaceWarpMode.Off &&
            xrOff.SpaceWarpUnavailableReason == "disabled_by_config",
            "Env 0 overrides true config to Off");

        // D3D12 OpenXR Auto parity: Auto enables Balanced VRS + admits Auto SpaceWarp with 0 idle cost,
        // while explicit false or UGEVR_OPENXR_SPACE_WARP=0 opts out completely.
        env.Clear();
        var xrD3d12Auto = new ResolvedSession(xrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isFrameArm64: arm),
            false, .01f, key => env.TryGetValue(key, out string v) ? v : null);
        assert(xrD3d12Auto.Preset == FoveatedRenderingPreset.Balanced &&
            xrD3d12Auto.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
            xrD3d12Auto.ResolveSpaceWarp(OpenXRSpaceWarp.DefaultConfigValue, true, true) == OpenXrSpaceWarpMode.Auto &&
            xrD3d12Auto.SpaceWarpUnavailableReason == null,
            "D3D12 OpenXR Auto session enables Balanced SafeExtended VRS and admits Auto SpaceWarp");

        var xrD3d12OptOut = new ResolvedSession(xrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isFrameArm64: arm),
            false, .01f, key => env.TryGetValue(key, out string v) ? v : null);
        assert(xrD3d12OptOut.ResolveSpaceWarp("false", true, true) == OpenXrSpaceWarpMode.Off &&
            xrD3d12OptOut.SpaceWarpUnavailableReason == "disabled_by_config",
            "D3D12 OpenXR respects explicit OpenXrSpaceWarp=false opt-out");
    }

    static void CheckDisplayPeriodInferenceAndTimingMerge(Action<bool, string> assert)
    {
        double p120 = 1000.0 / 120.0;
        double pDropped = 1000.0 / 60.0;

        var controller = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto);
        assert(Math.Abs(controller.RefreshPeriodMs - (1000.0 / 90.0)) < 1e-6, "Defaults safely to 90 Hz (11.11 ms)");
        assert(controller.ObserveDisplayPeriodMs(p120) && Math.Abs(controller.RefreshPeriodMs - p120) < 1e-4,
            "Adopts observed 120 Hz period");
        assert(!controller.ObserveDisplayPeriodMs(pDropped) && Math.Abs(controller.RefreshPeriodMs - p120) < 1e-4,
            "Dropped 2x display interval does not overwrite faster headset refresh period");
        assert(!controller.ObserveDisplayPeriodMs(1.0) && !controller.ObserveDisplayPeriodMs(100.0) &&
            !controller.ObserveDisplayPeriodMs(double.NaN),
            "Out-of-range and NaN refresh periods rejected");
        controller.ResetObservedRefreshPeriod();
        assert(controller.ObserveDisplayPeriodMs(1000.0 / 72.0) &&
            Math.Abs(controller.RefreshPeriodMs - (1000.0 / 72.0)) < 1e-4,
            "Generation reset allows adopting a slower headset refresh period");
        assert(controller.UpdateRefreshRateHz(144.0) &&
            Math.Abs(controller.RefreshPeriodMs - (1000.0 / 144.0)) < 1e-4,
            "Explicit refresh rate update sets period");

        double period90 = 1000.0 / 90.0;
        assert(Math.Abs(OpenXrSpaceWarpAdaptiveController.CombineFrameTimingMs(5.0, period90, period90) - 5.0) < 1e-6,
            "Paced 90 FPS frame uses active stereo render work instead of VSync wall period");
        assert(Math.Abs(OpenXrSpaceWarpAdaptiveController.CombineFrameTimingMs(4.0, 22.22, period90) - 22.22) < 1e-6,
            "Async GPU stall exceeding refresh cadence promotes completed-pair duration");
    }

    static void CheckUnavailableRuntime(Action<bool, string> assert)
    {
        var c = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto);
        c.SetRuntimeAvailability(false, "runtime_extension_unavailable");
        assert(c.State == OpenXrSpaceWarpState.Unavailable && !c.IsEngaged &&
            c.Reason == "runtime_extension_unavailable",
            "Missing XR_FB_space_warp keeps Auto permanently Unavailable");
        for (int i = 0; i < 200; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(22.0);
        }
        var d = c.ReadDiagnostics();
        assert(d.State == OpenXrSpaceWarpState.Unavailable && d.Engagements == 0 && d.Disengagements == 0 &&
            d.FallbackFrames == 0 && d.FormatSummary() ==
            "mode=Auto state=Unavailable reason=runtime_extension_unavailable engagements=0 disengagements=0 fallbackFrames=0",
            "Unavailable Auto session stays dormant with structured telemetry: " + d.FormatSummary());
    }

    static void CheckAutoDormantAt90FpsAndWarmup(Action<bool, string> assert)
    {
        var c = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto);
        c.SetRuntimeAvailability(true);
        assert(c.State == OpenXrSpaceWarpState.Dormant && !c.IsEngaged && c.Reason == "warmup",
            "Eligible Auto starts Dormant in warmup");

        // Loading spikes during warmup must not trigger engagement or poison post-warmup EMA.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(50.0);
            assert(c.State == OpenXrSpaceWarpState.Dormant && !c.IsEngaged, "Warmup absorbs startup/loading spikes");
        }
        assert(c.Reason == "headroom_ok", "Warmup completion reports headroom_ok");

        // Steady 90 FPS with comfortable GPU headroom (~6.5 ms vs 11.11 ms budget) stays 100% Dormant.
        for (int i = 0; i < 500; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(6.5);
            assert(c.State == OpenXrSpaceWarpState.Dormant && !c.IsEngaged, "Cruising at 90 FPS stays Dormant");
        }
        var d = c.ReadDiagnostics();
        assert(d.Engagements == 0 && d.Disengagements == 0 && d.FallbackFrames == 0,
            "Zero engagements during healthy 90 FPS operation");
    }

    static void CheckAutoHysteresisLifecycle(Action<bool, string> assert)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs; // 11.111 ms
        var c = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto);
        c.SetRuntimeAvailability(true);
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultWarmupFrames; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(6.0, period90);
        }

        // 19 consecutive frames > 92% (10.5 ms = 94.5%) must stay Dormant.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames - 1; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(10.5, period90);
            assert(!c.IsEngaged && c.State == OpenXrSpaceWarpState.Dormant, "Below consecutive engage threshold stays Dormant");
        }
        // 20th consecutive frame engages!
        c.BeginFrame();
        c.EvaluateFrame(10.5, period90);
        assert(c.IsEngaged && c.State == OpenXrSpaceWarpState.Active && c.Reason == "sustained_frame_pressure",
            "20th consecutive over-budget frame engages Auto SpaceWarp");

        // Minimum dwell/cooldown (180 frames) prevents thrashing even if frame time immediately drops.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultMinDwellFrames - 1; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(5.0, period90); // 45% < 72%
            assert(c.IsEngaged && c.State == OpenXrSpaceWarpState.Active, "Minimum dwell prevents premature disengage at frame " + i);
        }
        // On frame 180 of Active (with 180 >= 120 consecutive recovered frames), disengage cleanly!
        c.BeginFrame();
        c.EvaluateFrame(5.0, period90);
        assert(!c.IsEngaged && c.State == OpenXrSpaceWarpState.Dormant && c.Reason == "headroom_recovered",
            "Disengages cleanly once dwell expires and recovery streak is satisfied");

        // Re-engage, stay under pressure past dwell, verify brief dips do NOT disengage.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(11.0, period90);
        }
        assert(c.IsEngaged, "Second engagement succeeds");
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultMinDwellFrames + 20; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(10.8, period90);
        }
        // Brief dip of 60 recovered frames interrupted by one 85% frame (9.4 ms).
        for (int i = 0; i < 60; ++i) { c.BeginFrame(); c.EvaluateFrame(5.5, period90); }
        c.BeginFrame(); c.EvaluateFrame(9.4, period90);
        assert(c.IsEngaged, "Brief headroom dip does not disengage SpaceWarp");

        // Sustained recovery: 119 frames < 72% (7.0 ms = 63%) stays Active, 120th disengages.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultDisengageConsecutiveFrames - 1; ++i)
        {
            c.BeginFrame();
            c.EvaluateFrame(7.0, period90);
            assert(c.IsEngaged, "Recovery streak below M=120 stays Active");
        }
        c.BeginFrame();
        c.EvaluateFrame(7.0, period90);
        assert(!c.IsEngaged && c.State == OpenXrSpaceWarpState.Dormant, "120th recovered frame disengages");
        var d = c.ReadDiagnostics();
        assert(d.Engagements == 2 && d.Disengagements == 2 && d.FallbackFrames == 0,
            "Diagnostics accurately track engagements and disengagements: " + d.FormatSummary());
    }

    static void CheckAutoEmaEngagement(Action<bool, string> assert)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        var c = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        c.SetRuntimeAvailability(true);

        // Intermittent heavy frames (never 20 consecutive > 92% because every 10th frame is 88%),
        // yet rolling EMA exceeds 95% over 30 frames -> EMA trigger must engage.
        bool engagedByEma = false;
        for (int i = 0; i < 60; ++i)
        {
            c.BeginFrame();
            double ms = (i % 10 == 9) ? period90 * 0.88 : period90 * 1.15;
            c.EvaluateFrame(ms, period90);
            if (c.IsEngaged)
            {
                engagedByEma = c.Reason == "ema_frame_pressure";
                break;
            }
        }
        assert(engagedByEma, "Rolling EMA > 95% engages even when consecutive streak is interrupted");
    }

    static void CheckFailClosedEventsAndDiscontinuities(Action<bool, string> assert)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        var c = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        c.SetRuntimeAvailability(true);

        foreach (string reason in new[] { "motion_vector_invalid", "camera_cut", "camera_teleport", "target_resize", "vr_paused", "submission_fault" })
        {
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                c.BeginFrame();
                c.EvaluateFrame(12.0, period90);
            }
            assert(c.IsEngaged, "Engaged prior to fail-closed " + reason);
            long beforeFallbacks = c.ReadDiagnostics().FallbackFrames;
            c.BeginFrame();
            c.FailClosed(reason);
            c.FailClosed(reason); // duplicate within same frame must count only once
            var d = c.ReadDiagnostics();
            assert(!c.IsEngaged && c.State == OpenXrSpaceWarpState.Dormant && c.Reason == reason &&
                d.FallbackFrames == beforeFallbacks + 1,
                "FailClosed(" + reason + ") immediately disengages and counts one fallback frame");

            // Hysteresis must be reset: 19 pressure frames must NOT immediately re-engage.
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames - 1; ++i)
            {
                c.BeginFrame();
                c.EvaluateFrame(12.0, period90);
                assert(!c.IsEngaged, "Hysteresis reset after " + reason + " prevents immediate re-engage");
            }
            // Clear partial streak before next loop iteration.
            c.BeginFrame();
            c.EvaluateFrame(5.0, period90);
        }

        // OpenXRSpaceWarp pose discontinuity / teleport detection.
        var warp = new OpenXRSpaceWarp();
        var origin = new TrackingOrigin();
        var p0 = new RigidPose(new Position(0, 0, 0), Orientation.Identity);
        var p1 = new RigidPose(new Position(0.1, 0, 0), Orientation.Identity);
        var pTeleport = new RigidPose(new Position(10.0, 0, 0), Orientation.Identity);
        var pTurn120 = new RigidPose(new Position(10.0, 0, 0), Orientation.Yaw(Math.PI * 2.0 / 3.0));

        assert(warp.Sample(p0, origin, 1.0, true, 1, 1, true).Continuity == 1 && !warp.LastSampleWasDiscontinuity,
            "Initial sample seeds without discontinuity");
        assert(warp.Sample(p1, origin, 1.0, true, 1, 2, true).Continuity == 2 && !warp.LastSampleWasDiscontinuity,
            "Small step produces continuous warp sample");
        assert(warp.Sample(pTeleport, origin, 1.0, true, 1, 3, true).Continuity == 1 &&
            warp.LastSampleWasDiscontinuity && warp.LastDiscontinuityReason == "camera_teleport",
            "Large translation jump flags camera_teleport");
        assert(warp.Sample(pTurn120, origin, 1.0, true, 1, 4, true).Continuity == 1 &&
            warp.LastSampleWasDiscontinuity && warp.LastDiscontinuityReason == "camera_teleport",
            "Large snap rotation flags camera_teleport");
        assert(warp.Sample(pTurn120, origin, 1.0, true, 2, 5, true).Continuity == 1 &&
            warp.LastSampleWasDiscontinuity && warp.LastDiscontinuityReason == "camera_cut",
            "Camera switch flags camera_cut");
        assert(warp.Sample(pTurn120, origin, 1.0, true, 2, 6, false).Continuity == 0 &&
            warp.LastSampleWasDiscontinuity && warp.LastDiscontinuityReason == "vr_paused",
            "Pause flags vr_paused and returns Continuity=0");
    }

    static void CheckHeadroomRecoveryReengagementAndNativeRejection(Action<bool, string> assert)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        var controller = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        controller.SetRuntimeAvailability(true);
        var warp = new OpenXRSpaceWarp();
        var origin = new TrackingOrigin();
        var pose = new RigidPose(new Position(1, 0, 0), Orientation.Identity);
        int unityFrame = 0;

        // 1) Dormant -> Active under sustained GPU pressure.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
        {
            ++unityFrame;
            controller.BeginFrame();
            controller.EvaluateFrame(11.0, period90);
        }
        assert(controller.IsEngaged && controller.State == OpenXrSpaceWarpState.Active,
            "P2 #14: Auto engages under initial GPU pressure");

        // Run active frames so OpenXRSpaceWarp builds pose/frame history.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultMinDwellFrames; ++i)
        {
            ++unityFrame;
            controller.BeginFrame();
            var sample = warp.Sample(pose, origin, 1.0, true, 1, unityFrame, true);
            assert(sample.Continuity == (i == 0 ? 1u : 2u) && !warp.LastSampleWasDiscontinuity,
                "P2 #14: Active frames seed then sustain continuous motion");
            bool wasActive = controller.State == OpenXrSpaceWarpState.Active;
            var next = controller.EvaluateFrame(5.0, period90);
            if (wasActive && next != OpenXrSpaceWarpState.Active)
                warp.ResetHistory();
        }
        assert(!controller.IsEngaged && controller.State == OpenXrSpaceWarpState.Dormant &&
            controller.Reason == "headroom_recovered",
            "P2 #14: Auto disengages cleanly after headroom recovery");

        // 2) 200 dormant frames (OpenXRSpaceWarp is not sampled while Dormant).
        for (int i = 0; i < 200; ++i)
        {
            ++unityFrame;
            controller.BeginFrame();
            controller.EvaluateFrame(5.0, period90);
            assert(!controller.IsEngaged, "P2 #14: Stays Dormant across 200 recovered frames");
        }

        // 3) GPU pressure returns -> Auto re-engages!
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
        {
            ++unityFrame;
            controller.BeginFrame();
            controller.EvaluateFrame(11.0, period90);
        }
        assert(controller.IsEngaged && controller.State == OpenXrSpaceWarpState.Active,
            "P2 #14: Auto re-engages when GPU pressure returns");

        // First re-engaged frame MUST seed cleanly (Continuity == 1, NO frame_gap discontinuity!).
        ++unityFrame;
        controller.BeginFrame();
        var reengageSeed = warp.Sample(pose, origin, 1.0, true, 1, unityFrame, true);
        assert(reengageSeed.Continuity == 1 && !warp.LastSampleWasDiscontinuity &&
            warp.LastDiscontinuityReason == null && controller.IsEngaged,
            "P2 #14: First frame after headroom-recovery re-engage establishes fresh baseline without frame_gap");

        // Second re-engaged frame produces continuous valid motion (Continuity == 2).
        ++unityFrame;
        controller.BeginFrame();
        var reengageCont = warp.Sample(pose, origin, 1.0, true, 1, unityFrame, true);
        assert(reengageCont.Continuity == 2 && !warp.LastSampleWasDiscontinuity && controller.IsEngaged,
            "P2 #14: Second re-engaged frame sustains continuous motion");

        // 4) P1 #9: Native motion rejection fails closed immediately, increments fallbackFrames,
        // resets hysteresis, and clears motion history.
        long fallbacksBefore = controller.ReadDiagnostics().FallbackFrames;
        controller.FailClosed("native_motion_rejected", true);
        warp.ResetHistory();
        var afterReject = controller.ReadDiagnostics();
        assert(!controller.IsEngaged && controller.State == OpenXrSpaceWarpState.Dormant &&
            controller.Reason == "native_motion_rejected" &&
            afterReject.FallbackFrames == fallbacksBefore + 1,
            "P1 #9: Native motion rejection immediately disengages Auto and increments fallbackFrames");

        // Hysteresis was reset: 19 pressure frames stay Dormant, 20th re-engages.
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames - 1; ++i)
        {
            ++unityFrame;
            controller.BeginFrame();
            controller.EvaluateFrame(11.0, period90);
            assert(!controller.IsEngaged, "P1 #9: Hysteresis reset prevents early re-engagement");
        }
        ++unityFrame;
        controller.BeginFrame();
        controller.EvaluateFrame(11.0, period90);
        assert(controller.IsEngaged, "P1 #9: Re-engages after full hysteresis window");
        ++unityFrame;
        var postRejectSeed = warp.Sample(pose, origin, 1.0, true, 1, unityFrame, true);
        assert(postRejectSeed.Continuity == 1 && !warp.LastSampleWasDiscontinuity,
            "P1 #9: Motion history reset allows clean re-seed after native rejection");

        // 0 B allocations across steady-state Dormant -> Active -> Dormant -> 200 dormant -> Active cycle.
        var allocCtrl = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        allocCtrl.SetRuntimeAvailability(true);
        var allocWarp = new OpenXRSpaceWarp();
        int allocFrame = 1;
        // Prime JIT paths.
        for (int i = 0; i < 20; ++i) { allocCtrl.BeginFrame(); allocCtrl.EvaluateFrame(11.0, period90); }
        allocWarp.Sample(pose, origin, 1.0, true, 1, ++allocFrame, true);
        allocWarp.Sample(pose, origin, 1.0, true, 1, ++allocFrame, true);
        for (int i = 0; i < 180; ++i)
        {
            allocCtrl.BeginFrame();
            bool wasActive = allocCtrl.State == OpenXrSpaceWarpState.Active;
            if (wasActive && allocCtrl.EvaluateFrame(5.0, period90) != OpenXrSpaceWarpState.Active)
                allocWarp.ResetHistory();
        }
        NoAllocations.OnCurrentThread(assert, 1, _ =>
        {
            for (int i = 0; i < 200; ++i)
            {
                ++allocFrame;
                allocCtrl.BeginFrame();
                allocCtrl.EvaluateFrame(5.0, period90);
            }
            for (int i = 0; i < 20; ++i)
            {
                ++allocFrame;
                allocCtrl.BeginFrame();
                allocCtrl.EvaluateFrame(11.0, period90);
            }
            if (!allocCtrl.IsEngaged) throw new Exception("Expected re-engagement in allocation test");
            for (int i = 0; i < 10; ++i)
            {
                ++allocFrame;
                allocCtrl.BeginFrame();
                var s = allocWarp.Sample(pose, origin, 1.0, true, 1, allocFrame, true);
                if (s.Continuity != (i == 0 ? 1u : 2u) || allocWarp.LastSampleWasDiscontinuity)
                    throw new Exception("Unexpected discontinuity on re-engagement");
                allocCtrl.EvaluateFrame(11.0, period90);
            }
        });
    }

    static void CheckConsecutiveFaultCircuitBreakerAndReset(Action<bool, string> assert)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;

        // 1. 3 consecutive motion_vector_invalid faults on engagement latch off Auto SpaceWarp.
        var mvCtrl = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        mvCtrl.SetRuntimeAvailability(true);
        for (int attempt = 1; attempt <= OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults; ++attempt)
        {
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                mvCtrl.BeginFrame();
                mvCtrl.EvaluateFrame(14.0, period90);
            }
            assert(mvCtrl.IsEngaged && mvCtrl.State == OpenXrSpaceWarpState.Active,
                "Circuit breaker test engaged on attempt " + attempt);
            mvCtrl.BeginFrame();
            mvCtrl.FailClosed("motion_vector_invalid", true);
            mvCtrl.EvaluateFrame(14.0, period90); // Same faulted frame must not count toward re-engage.
            assert(!mvCtrl.IsEngaged && mvCtrl.State == OpenXrSpaceWarpState.Dormant,
                "Disengaged on motion_vector_invalid attempt " + attempt);
            if (attempt < OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults)
                assert(!mvCtrl.FaultLatched && mvCtrl.ConsecutiveEngagementFaults == attempt,
                    "Not yet latched before threshold at attempt " + attempt);
        }
        var mvDiag = mvCtrl.ReadDiagnostics();
        assert(mvCtrl.FaultLatched && mvDiag.FaultLatched &&
            mvDiag.ConsecutiveFaults == OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults &&
            mvDiag.State == OpenXrSpaceWarpState.Dormant &&
            mvDiag.Reason == "motion_vector_fault_latched" &&
            mvDiag.Engagements == 3 && mvDiag.Disengagements == 3 && mvDiag.FallbackFrames == 3,
            "3 consecutive motion_vector_invalid engagements latch off: " + mvDiag.FormatSummary());

        // Sustained pressure across 500 frames stays strictly Dormant with 0 new engagements and 0 B alloc.
        NoAllocations.OnCurrentThread(assert, 500, _ =>
        {
            mvCtrl.BeginFrame();
            mvCtrl.EvaluateFrame(18.0, period90);
            if (mvCtrl.IsEngaged || mvCtrl.State != OpenXrSpaceWarpState.Dormant)
                throw new Exception("Latched circuit breaker re-engaged unexpectedly");
        });
        assert(mvCtrl.ReadDiagnostics().Engagements == 3, "Zero re-engagements while fault circuit breaker is latched");

        // Session/camera reset cleanly unlatches the circuit breaker.
        mvCtrl.ResetFaultCircuitBreaker();
        assert(!mvCtrl.FaultLatched && mvCtrl.ConsecutiveEngagementFaults == 0 && mvCtrl.Reason == "headroom_ok",
            "ResetFaultCircuitBreaker clears latch and restores headroom_ok");
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
        {
            mvCtrl.BeginFrame();
            mvCtrl.EvaluateFrame(14.0, period90);
        }
        assert(mvCtrl.IsEngaged && mvCtrl.State == OpenXrSpaceWarpState.Active,
            "Auto re-engages cleanly after circuit breaker reset");

        // 2. 3 consecutive native_motion_rejected engagements latch off with native_motion_fault_latched,
        //    and ResetObservedRefreshPeriod (session generation change) clears the latch.
        var nativeCtrl = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        nativeCtrl.SetRuntimeAvailability(true);
        for (int attempt = 0; attempt < OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults; ++attempt)
        {
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                nativeCtrl.BeginFrame();
                nativeCtrl.EvaluateFrame(14.0, period90);
            }
            assert(nativeCtrl.IsEngaged, "Native rejection test engaged");
            // Simulate 1 seed frame before Frame 2 native rejection.
            nativeCtrl.BeginFrame();
            nativeCtrl.EvaluateFrame(14.0, period90);
            nativeCtrl.BeginFrame();
            nativeCtrl.FailClosed("native_motion_rejected", true);
        }
        assert(nativeCtrl.FaultLatched && nativeCtrl.Reason == "native_motion_fault_latched" &&
            !nativeCtrl.IsEngaged && nativeCtrl.State == OpenXrSpaceWarpState.Dormant,
            "3 consecutive native_motion_rejected engagements latch off with native_motion_fault_latched");
        nativeCtrl.ResetObservedRefreshPeriod();
        assert(!nativeCtrl.FaultLatched && nativeCtrl.ConsecutiveEngagementFaults == 0,
            "Session generation refresh-period reset clears fault circuit breaker");

        // 3. A sustained healthy run (>= DefaultHealthyRunFrames active frames) resets the consecutive fault streak.
        var healthyCtrl = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        healthyCtrl.SetRuntimeAvailability(true);
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                healthyCtrl.BeginFrame();
                healthyCtrl.EvaluateFrame(14.0, period90);
            }
            healthyCtrl.BeginFrame();
            healthyCtrl.FailClosed("native_motion_rejected", true);
        }
        assert(healthyCtrl.ConsecutiveEngagementFaults == 2 && !healthyCtrl.FaultLatched,
            "Two faults accumulate streak without latching");
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
        {
            healthyCtrl.BeginFrame();
            healthyCtrl.EvaluateFrame(14.0, period90);
        }
        for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultHealthyRunFrames; ++i)
        {
            healthyCtrl.BeginFrame();
            healthyCtrl.EvaluateFrame(14.0, period90);
        }
        assert(healthyCtrl.IsEngaged && healthyCtrl.ConsecutiveEngagementFaults == 0 && !healthyCtrl.FaultLatched,
            "Sustained healthy active run resets consecutive engagement fault counter");

        // 4. Repeated transient events (teleport, camera_cut, vr_paused, target_resize, session_unfocused, frame_gap)
        //    must NEVER trip the persistent-fault circuit breaker.
        var transientCtrl = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        transientCtrl.SetRuntimeAvailability(true);
        string[] transientReasons = { "camera_teleport", "camera_cut", "vr_paused", "target_resize", "session_unfocused", "frame_skipped", "frame_gap" };
        for (int t = 0; t < transientReasons.Length; ++t)
        {
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                transientCtrl.BeginFrame();
                transientCtrl.EvaluateFrame(14.0, period90);
            }
            assert(transientCtrl.IsEngaged, "Engaged before transient " + transientReasons[t]);
            transientCtrl.BeginFrame();
            transientCtrl.FailClosed(transientReasons[t], true);
            assert(!transientCtrl.FaultLatched && transientCtrl.ConsecutiveEngagementFaults == 0,
                "Transient event " + transientReasons[t] + " must not increment persistent fault streak");
        }

        // 5. Repeated consecutive frame_gap interruptions (>= DefaultMaxConsecutiveEngagementFaults + 1)
        //    must never latch Auto SpaceWarp when motion vectors are otherwise valid.
        var gapCtrl = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        gapCtrl.SetRuntimeAvailability(true);
        for (int attempt = 0; attempt < OpenXrSpaceWarpAdaptiveController.DefaultMaxConsecutiveEngagementFaults + 2; ++attempt)
        {
            for (int i = 0; i < OpenXrSpaceWarpAdaptiveController.DefaultEngageConsecutiveFrames; ++i)
            {
                gapCtrl.BeginFrame();
                gapCtrl.EvaluateFrame(14.0, period90);
            }
            assert(gapCtrl.IsEngaged, "Engaged before repeated frame_gap attempt " + attempt);
            gapCtrl.BeginFrame();
            gapCtrl.FailClosed("frame_gap", true);
            assert(!gapCtrl.FaultLatched && gapCtrl.ConsecutiveEngagementFaults == 0 && gapCtrl.Reason == "frame_gap",
                "Repeated frame_gap must not latch Auto SpaceWarp on attempt " + attempt);
        }
    }

    static void CheckAlwaysAndOffModes(Action<bool, string> assert)
    {
        var always = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Always);
        always.SetRuntimeAvailability(true);
        assert(always.State == OpenXrSpaceWarpState.Active && always.IsEngaged && always.Reason == "forced_always",
            "Always engages immediately once runtime is ready");
        for (int i = 0; i < 400; ++i)
        {
            always.BeginFrame();
            always.EvaluateFrame(3.0);
            assert(always.IsEngaged, "Always remains engaged even with abundant headroom");
        }
        always.BeginFrame();
        always.FailClosed("motion_vector_invalid");
        assert(!always.IsEngaged && always.ReadDiagnostics().FallbackFrames == 1,
            "Always suppresses only the invalid frame and records fallback");
        always.BeginFrame();
        assert(always.IsEngaged && always.State == OpenXrSpaceWarpState.Active,
            "Always resumes on the next valid frame");

        var off = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Off);
        off.SetRuntimeAvailability(true);
        for (int i = 0; i < 100; ++i)
        {
            off.BeginFrame();
            off.EvaluateFrame(25.0);
            assert(!off.IsEngaged && off.State == OpenXrSpaceWarpState.Unavailable,
                "Off stays permanently disabled under any load");
        }
        assert(off.ReadDiagnostics().Engagements == 0, "Off records zero engagements");
    }

    static void CheckZeroAllocationsSteadyState(Action<bool, string> assert)
    {
        double period90 = OpenXrSpaceWarpAdaptiveController.DefaultRefreshPeriodMs;
        var dormant = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        dormant.SetRuntimeAvailability(true);
        dormant.BeginFrame();
        dormant.EvaluateFrame(6.0, period90);

        NoAllocations.OnCurrentThread(assert, 1000, _ =>
        {
            dormant.BeginFrame();
            dormant.EvaluateFrame(6.0, period90);
            var d = dormant.ReadDiagnostics();
            if (d.State != OpenXrSpaceWarpState.Dormant || dormant.IsEngaged)
                throw new Exception("Unexpected state in dormant allocation check");
        });

        var cycling = new OpenXrSpaceWarpAdaptiveController(OpenXrSpaceWarpMode.Auto, warmupFrames: 0);
        cycling.SetRuntimeAvailability(true);
        // Prime JIT for both engage and disengage paths before measuring.
        for (int i = 0; i < 20; ++i) { cycling.BeginFrame(); cycling.EvaluateFrame(12.0, period90); }
        for (int i = 0; i < 180; ++i) { cycling.BeginFrame(); cycling.EvaluateFrame(5.0, period90); }
        assert(!cycling.IsEngaged && cycling.ReadDiagnostics().Engagements == 1 && cycling.ReadDiagnostics().Disengagements == 1,
            "Cycling controller primed cleanly");

        NoAllocations.OnCurrentThread(assert, 1000, i =>
        {
            cycling.BeginFrame();
            // Alternate sustained pressure and sustained headroom to cross Dormant <-> Active multiple times with 0 B allocated.
            double ms = (i % 250) < 50 ? 12.0 : 5.0;
            cycling.EvaluateFrame(ms, period90);
            _ = cycling.IsEngaged;
            _ = cycling.ReadDiagnostics();
        });
        assert(cycling.ReadDiagnostics().Engagements >= 4 && cycling.ReadDiagnostics().Disengagements >= 4,
            "Zero-allocation loop exercised multiple Dormant <-> Active transitions");

        var warp = new OpenXRSpaceWarp();
        var origin = new TrackingOrigin();
        var pose = new RigidPose(new Position(1, 2, 3), Orientation.Identity);
        warp.Sample(pose, origin, 1.0, true, 1, 1, true);
        NoAllocations.OnCurrentThread(assert, 1000, i =>
        {
            var s = warp.Sample(pose, origin, 1.0, true, 1, i + 2, true);
            if (s.Continuity != 2) throw new Exception("Expected continuous sample");
        });
    }
}
