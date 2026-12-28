using System;
using System.Collections.Generic;
using Ugevr;
using static NativeInputFixtures;

static class ResolvedSessionChecks
{
    public static void Run(Action<bool, string> assert)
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
        assert(!vr.EyeTracked && !vr.SpaceWarp(true, true, true) && xr.EyeTracked && xr.SpaceWarp(true, true, true) &&
            xr.Summary().Contains("DepthMotion=external_provider_unavailable"),
            "OpenXR-only capabilities require the matching session route");
        assert(xr.Routing("gamepad", false).Profile == NativeInputRoutingProfile.KeyboardMouseOnly,
            "Input routing respects environment precedence");
        values.Clear();
        assert(xr.Preset == FoveatedRenderingPreset.Balanced && xr.Adaptive &&
            !Resolve(route).Adaptive && !Resolve(route).EyeTracked,
            "Restart-only feature settings survive a retry and refresh on launch");
        assert(!xr.Routing("disabled", false).Enabled &&
            xr.Routing("disabled", true).Profile == NativeInputRoutingProfile.GamepadFirst,
            "A resumed input host reevaluates routing and motion defaults");

        values["UGEVR_OPENXR_SPACE_WARP"] = "0";
        assert(xr.SpaceWarp(true, true, true) && !Resolve(route).SpaceWarp(true, true, true) &&
            !xr.SpaceWarp(true, false, true) && !xr.SpaceWarp(true, true, false),
            "Warp launch preference is stable while pipeline and device admission stay live");
        values["UGEVR_PORTAL_MODE"] = "1";
        values["UGEVR_PORTAL_WIDTH_METERS"] = "3.25";
        var portal = Resolve(vr.Route);
        values.Clear();
        assert(portal.PortalRequested(false) && !xr.PortalRequested(true) &&
            portal.Portal((_, fallback) => fallback, PortalModeSettings.WorldLocked).Width == 3.25 &&
            !portal.AllowPortal(false, false, true) && !portal.AllowPortal(true, true, true) &&
            !portal.AllowPortal(true, false, false) && portal.AllowPortal(true, false, true),
            "Portal uses launch geometry and rechecks pipeline, camera stack and shader");
        values["UGEVR_SRP_DYNAMIC_RESOLUTION"] = "1";
        assert(xr.Performance(false, .7f, 1, VrQualityPreset.Off, 0).Dynamic.Enabled,
            "Performance activation uses the same session setting source");
        values.Clear();
        assert(!xr.Performance(false, .7f, 1, VrQualityPreset.Off, 0).Dynamic.Enabled,
            "A performance replacement refreshes the dynamic override");
        var options = vr.InputOptions(new MotionSettings((key, fallback) => key == "Haptics" ? "true" : fallback));
        assert(options.Haptics && options.Poses && options.Profiles && !options.WeaponMount,
            "Motion dependencies and explicit input opt-ins resolve together");
        values["UGEVR_FRAME_STANDALONE"] = "1";
        values["UGEVR_FRAME_RUNTIME"] = "openxr";
        values["UGEVR_FRAME_OPENXR_ID"] = Guid.NewGuid().ToString();
        values["UGEVR_SESSION_DIRECTORY"] = System.IO.Path.GetTempPath();
        var frame = Resolve(route);
        var report = frame.CreateReporter(12, frame.FrameReportingId());
        assert(report.OpenXrFrame && report.StartupValue("UGEVR_FRAME_RUNTIME") == "openxr" &&
            report.FeatureSummary() == frame.Summary(), "Reporter shares session identity, options and outcomes");
        bool refused = false;
        try { Resolve(vr.Route).FrameReportingId(); }
        catch (InvalidOperationException) { refused = true; }
        assert(refused, "Frame reporting cannot silently cross runtime routes");
        values["UGEVR_LINUX_HOST_ARCH"] = "ARM64";
        values["UGEVR_FRAME_RUNTIME"] = "openvr";
        var steam = Resolve(vr.Route);
        string reportingId = values["UGEVR_FRAME_OPENXR_ID"];
        values.Clear();
        assert(steam.FrameArm64 && !Resolve(vr.Route).FrameArm64 && !frame.FrameArm64 &&
            frame.FrameReportingId() == reportingId && steam.FrameReportingId() == null,
            "Frame host, runtime and reporting identity survive a restart of frame services");
        steam.BindHiddenArea(false);
        steam.BindFrame(new ResolvedSession.FrameSettings(true, 20, true, true, HdrpVrPerformanceMode.Off, .1f));
        assert(steam.Frame.Interval == 12 && steam.Frame.LodBias == .2f && !steam.HiddenArea &&
            steam.Summary().Contains("FrameHud=enabled") && steam.Summary().Contains("HiddenArea=off"),
            "Frame settings share the session occlusion decision and clamp HUD interval and LOD");
        assert(new ResolvedSession.FrameSettings(false, 0, false, false, HdrpVrPerformanceMode.Off, float.NaN).LodBias == 0,
            "Invalid HDRP LOD overrides use profile defaults");

        var logs = new List<string>();
        var decisions = new ResolvedSession(route, logs.Add);
        assert(!decisions.Pacing(false, true), "Automatic pacing requires a steady pose");
        var first = decisions.Summary();
        decisions.Pacing(false, true);
        assert(ReferenceEquals(first, decisions.Summary()) && logs.Count == 1 &&
            first.Contains("Pacing=steady_pose_required"), "Repeated decisions reuse the cached heartbeat");
        var requests = new NativeInputSessionOptions(key => "1");
        using (var host = NativeInputRuntimeHost.TryStart(NativeInputRoutingConfig.Resolve("gamepad", null),
            new FakeControllerSource(), new RecordingTransport(), null, null, new NativeInputHapticsRouter(true, null)))
        {
            decisions.Input(InputAdmission.Enabled, requests, host);
            assert(decisions.Summary().Contains("Poses=missing_pose_feed Haptics=enabled"),
                "Input outcomes describe attached devices, independently of requests");
        }
        decisions.Input(InputAdmission.Off);
        assert(decisions.Summary().EndsWith("Input=off Poses=off Haptics=off Profiles=off Comfort=off WeaponMount=off Height=off Pointer=off"),
            "Disabling input clears stale dependent decisions");
        decisions.Failure(true, new InvalidOperationException("sensitive path"));
        assert(logs[logs.Count - 1].EndsWith("operation=startup error=InvalidOperationException action=refuse"),
            "Failure diagnostics report the operation and response without error payloads");

        var srpRequested = new ResolvedSession(vr.Route, new SrpCoordinatorConfig(true, true, true, true, true),
            FoveatedRenderingPreset.Off, false, .01f, false);
        srpRequested.ReportPipeline(null, frameHdrpOwned: true);
        assert(srpRequested.Summary().Contains("Coordinator=frame_hdrp_owned") &&
               !srpRequested.Summary().Contains("startup_failed"),
            "Intentional SRP suppression under Steam Frame HDRP ownership reports frame_hdrp_owned rather than startup_failed");
    }
}
