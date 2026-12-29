using System;
using System.Collections.Generic;
using Ugevr;
using static NativeInputFixtures;

static class ResolvedSessionChecks
{
    sealed class HDRenderPipelineAsset { }
    sealed class UniversalRenderPipelineAsset { }

    static void CheckLaunchFeatures(SessionRoute route, Action<bool, string> assert)
    {
        var env = new Dictionary<string, string>();
        var logs = new List<string>();
        var session = new ResolvedSession(route,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, kind),
            false, 0, key => env.GetValueOrDefault(key), logs.Add);
        session.RefreshPipeline(() => null);
        session.ReportVrs(true, false);
        assert(!session.ExtendedPasses && session.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
            session.Summary().Contains("ExtendedVrs=enabled"), "Safe passes count as extended without full-pass opt-in");

        const string mesh = "UGEVR_HIDDEN_AREA_MESH";
        foreach (var token in new[] { "1", "TRUE", " On " })
        {
            env[mesh] = token;
            session.BindHiddenArea(false);
            assert(session.HiddenArea, "Launch setting enables mesh for " + token);
        }
        foreach (var token in new[] { "0", "False", "OFF", "invalid", "yes" })
        {
            env[mesh] = token;
            session.BindHiddenArea(true);
            assert(!session.HiddenArea, "Disabled or malformed launch setting refuses mesh for " + token);
        }
        env[mesh] = "  ";
        session.BindHiddenArea(true);
        assert(session.HiddenArea, "Blank mesh setting defers to config");

        const string sharpness = "UGEVR_DYNAMIC_RESOLUTION_SHARPNESS";
        foreach (var token in new[] { "NaN", "Infinity", "-.01", "1.01", "invalid", "0,5" })
        {
            env[sharpness] = token;
            assert(session.ResolveSharpness(.4f) == .4f, "Invalid sharpness preserves config for " + token);
        }
        foreach (float value in new[] { 0f, .82f, 1f })
        {
            env[sharpness] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            assert(session.ResolveSharpness(.4f) == value, "Invariant sharpness overrides config");
        }

        logs.Clear();
        session.ReportBuiltInShadows(true, true, null);
        session.ReportSpatialUpscaler(true, true, "Cas");
        session.ReportSpatialUpscaler(true, true, "Cas");
        assert(logs.Count == 2 && logs[0].Contains("feature=BuiltInShadows requested=1 effective=1") &&
            logs[1].Contains("feature=SpatialUpscaler requested=1 effective=1") &&
            session.Summary().Contains("BuiltInShadows=enabled SpatialUpscaler=Cas"),
            "Active shadow reuse and spatial mode publish once");
        session.ReportBuiltInShadows(true, false, "source_attachment_unverified");
        session.ReportSpatialUpscaler(true, false, "cas_native_unavailable");
        assert(session.Summary().Contains("BuiltInShadows=source_attachment_unverified SpatialUpscaler=cas_native_unavailable"),
            "Refusals replace active outcomes");
        session.ReportBuiltInShadows(false, false, null);
        session.ReportSpatialUpscaler(false, false, null);
        session.ReportPipeline(null);
        assert(session.Summary().Contains("BuiltInShadows=off SpatialUpscaler=off SrpXrLayout="),
            "Disabled features clear stale outcomes and layout reports independently");
    }

    static void PipelineChanges(ResolvedSession session, Action<bool, string> assert)
    {
        object asset = new HDRenderPipelineAsset();
        Func<object> read = () => asset;
        session.BindHiddenArea(true);
        assert(session.RefreshPipeline(read) && session.Pipeline.Kind == RenderPipelineKind.HighDefinition &&
            ReferenceEquals(session.Pipeline.Asset, asset) && session.HiddenArea && !session.Pipeline.IsBuiltIn,
            "Classify the live HDRP asset without a configured camera adapter");
        session.ReportVrs(true, true);
        assert(session.Summary().Contains("ExtendedVrs=enabled"), "Extended VRS is supported on HDRP/URP routes");
        var before = GC.GetAllocatedBytesForCurrentThread();
        bool changed = false;
        for (int i = 0; i < 10000; ++i) changed |= session.RefreshPipeline(read);
        assert(!changed && GC.GetAllocatedBytesForCurrentThread() == before, "Steady pipeline checks allocate nothing");
        asset = new HDRenderPipelineAsset();
        assert(session.RefreshPipeline(read) && ReferenceEquals(session.Pipeline.Asset, asset),
            "Same-kind quality overrides retire the previous asset");
        asset = new UniversalRenderPipelineAsset();
        assert(session.RefreshPipeline(read) && session.Pipeline.Kind == RenderPipelineKind.Universal && session.HiddenArea,
            "URP selects SRP draw callbacks");
        asset = new object();
        assert(session.RefreshPipeline(read) && session.Pipeline.Available && !session.Pipeline.Supported &&
            !session.HiddenArea && session.Summary().Contains("HiddenArea=unsupported_pipeline"),
            "A custom pipeline refuses unsupported hooks");
        assert(session.RefreshPipeline(() => throw new InvalidOperationException()) &&
            !session.Pipeline.Available && !session.Pipeline.IsBuiltIn && !session.HiddenArea,
            "A failed getter does not turn on Built-in callbacks");
        session.ReportVrs(true, true);
        assert(session.Summary().Contains("Vrs=pipeline_unavailable") &&
            session.Summary().Contains("ExtendedVrs=pipeline_unavailable") && !session.RefreshPipeline(null),
            "An unavailable asset suppresses VRS and Extended VRS even when the native device is present");
        asset = null;
        assert(session.RefreshPipeline(read) && session.Pipeline.IsBuiltIn && session.HiddenArea,
            "A successful null read restores Built-in feature requests");
        session.ReportHiddenArea("no_mesh");
        assert(session.Summary().Contains("HiddenArea=no_mesh") && session.HiddenArea,
            "A missing runtime mask updates diagnostics without losing the request");
        session.ReportHiddenArea(null);
        assert(session.Summary().Contains("HiddenArea=enabled"), "A later mask can recover");
        session.ReportVrs(true, false);
        assert(session.Summary().Contains("ExtendedVrs=enabled"), "Extended VRS resumes on Built-in");
    }

    public static void Run(Action<bool, string> assert)
    {
        var values = new Dictionary<string, string> {
            [D3D11NvapiVrsBridge.OptInEnvironmentKey] = "1",
            [SrpVrsPolicyWiring.EnvEnableDynamicVrs] = "true",
            [OpenXrDepthMotionBridge.OptInEnvironmentKey] = "1",
            [NativeInputRoutingConfig.RoutingEnvironmentKey] = "kbm"
        };
        var route = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        ResolvedSession Resolve(SessionRoute target) => new ResolvedSession(target,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Custom, kind, isFrameArm64: arm),
            true, .01f, key => values.GetValueOrDefault(key));
        CheckLaunchFeatures(route, assert);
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
        assert(portal.PortalRequested(false) && xr.PortalRequested(true) &&
            portal.Portal((_, fallback) => fallback, PortalModeSettings.WorldLocked).Width == 3.25 &&
            !portal.AllowPortal(false) && portal.AllowPortal(true) && xr.AllowPortal(true) &&
            !xr.SpaceWarp(true, true, true) && xr.SpaceWarpUnavailableReason == "portal_color_only",
            "OpenVR and OpenXR portals use launch geometry and require a shader without submitting scene motion");
        assert(!xr.Performance("Auto").Dynamic.Enabled, "Initial performance owner uses the launch snapshot");
        values["UGEVR_SRP_DYNAMIC_RESOLUTION"] = "1";
        assert(xr.Performance("Auto").Dynamic.Enabled,
            "Performance activation uses the same session setting source");
        values.Clear();
        assert(!xr.Performance("Auto").Dynamic.Enabled,
            "A performance replacement refreshes the dynamic override");
        int bindings = 0;
        var stable = new ResolvedSession(vr.Route, (_, _) =>
        {
            bindings++;
            var input = UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance,
                RenderPipelineKind.HighDefinition, isUnity6: true);
            input.DynamicResolutionMaxScale = 1.2f;
            input.TargetFrameRateHz = 120;
            input.FoveatedAlphaAndPostFxOverride = false;
            return input;
        }, false, 0, key => values.GetValueOrDefault(key));
        values[UnifiedPerformancePreset.EnvironmentKey] = "Quality";
        values[UnifiedPerformancePreset.HdrpModeEnvironmentKey] = "Off";
        assert(stable.Performance("Auto").Dynamic.Enabled, "Performance launch enables dynamic resolution");
        var paused = stable.Performance("false");
        var resumed = stable.Performance("Auto");
        assert(bindings == 1 && !paused.Dynamic.Enabled && resumed.Dynamic.Enabled &&
            resumed.Dynamic.MaxScale == 1.2f && resumed.TargetHz == 120 && resumed.Preset == VrQualityPreset.Performance &&
            stable.PerformancePreset.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Performance &&
            stable.Preset == FoveatedRenderingPreset.Performance && !stable.ExtendedPasses,
            "Owner replacement refreshes only the live dynamic toggle and preserves the launch snapshot");
        assert(stable.Srp.Enabled && stable.PerformancePreset.FormatStartupLog(true).Contains("srpReuse=false singleContext=false") &&
            stable.PerformancePreset.FormatStartupLog().Contains("srpReuse=true singleContext=true"),
            "Late HDRP ownership suppresses hooks without losing the requested policy");

        // Repeated live Performance() calls preserve strict fail-closed parsing for both dynamic env keys.
        foreach (var badPair in new[] {
            new[] { (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "bogus") },
            new[] {
                (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "   "),
                (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "1")
            },
            new[] { (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "bogus") },
            new[] { (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "\t  ") }
        })
        {
            values.Clear();
            foreach (var entry in badPair) values[entry.Item1] = entry.Item2;
            var autoStrict = new ResolvedSession(vr.Route,
                (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, kind, isD3d11: true, isFrameArm64: arm),
                false, 0, key => values.GetValueOrDefault(key));
            assert(!autoStrict.Performance("Auto").Dynamic.Enabled &&
                !autoStrict.Performance("Auto").Dynamic.Enabled &&
                !autoStrict.Performance("true").Dynamic.Enabled,
                "Invalid or whitespace dynamic resolution env values stay fail-closed across repeated live Performance() calls");
        }
        values.Clear();
        var options = vr.InputOptions(new MotionSettings((key, fallback) => key == "Haptics" ? "true" : key == "Aim" ? "off" : fallback));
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
        values["UGEVR_FRAME_RUNTIME"] = "openxr";
        var steamXr = Resolve(route);
        assert(steamXr.FrameArm64, "Steam Frame ARM64 detection applies to OpenXR sessions as well");
        values["UGEVR_LINUX_HOST_ARCH"] = "x64";
        assert(!Resolve(route).FrameArm64, "x64 Linux OpenXR sessions do not enable ARM64 Steam Frame defaults");
        values["UGEVR_LINUX_HOST_ARCH"] = "ARM64";
        values["UGEVR_FRAME_RUNTIME"] = "openvr";
        var steam = Resolve(vr.Route);
        var autoFrame = new ResolvedSession(vr.Route,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, kind, isFrameArm64: arm),
            false, 0, key => values.GetValueOrDefault(key));
        assert(autoFrame.Performance("Auto").Dynamic.Enabled && !autoFrame.Performance("false").Dynamic.Enabled &&
            autoFrame.Performance("Auto").Dynamic.Enabled, "Steam Frame returns to automatic scaling after a live override");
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

        foreach (var target in new[] { vr.Route, xr.Route })
            PipelineChanges(new ResolvedSession(target,
                (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, kind, isFrameArm64: arm),
                false, 0, key => null), assert);

        var logs = new List<string>();
        var decisions = new ResolvedSession(route, logs.Add);
        assert(!decisions.Pacing(false, true), "Automatic pacing requires a steady pose");
        var first = decisions.Summary();
        decisions.Pacing(false, true);
        assert(ReferenceEquals(first, decisions.Summary()) && logs.Count == 1 &&
            first.Contains("Pacing=steady_pose_required"), "Repeated decisions reuse the cached heartbeat");
        var requests = new NativeInputSessionOptions(key => "1");
        using (var host = NativeInputRuntimeHost.TryStart(SessionRoute.OpenVr, NativeInputRoutingConfig.Resolve("gamepad", null),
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

        var srpRequested = new ResolvedSession(vr.Route,
            (_, _) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition),
            false, .01f, _ => null);
        srpRequested.ReportPipeline(null, frameHdrpOwned: true);
        assert(srpRequested.Summary().Contains("Coordinator=frame_hdrp_owned") &&
               !srpRequested.Summary().Contains("startup_failed"),
            "Intentional SRP suppression under Steam Frame HDRP ownership reports frame_hdrp_owned rather than startup_failed");
    }
}
