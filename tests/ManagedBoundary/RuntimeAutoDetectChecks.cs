using System;
using Ugevr;
using UnityEngine.Rendering;
using Kind = Ugevr.RenderPipelineKind;
using Preset = Ugevr.FoveatedRenderingPreset;
using Profile = Ugevr.NativeInputRoutingProfile;
using Auto = Ugevr.RuntimeAutoDetect;

static class RuntimeAutoDetectChecks
{
    sealed class UniversalRenderPipelineAsset { }
    sealed class HDRenderPipelineAsset { }
    static class LegacyGraphics
    {
        public static object renderPipelineAsset => new UniversalRenderPipelineAsset();
    }

    static string Empty(string key) => null;
    static string NoReuse(string key) => key == SrpCoordinatorConfig.EnvStereoReuse ? "0" : null;

    internal static void Run(Action<bool, string> check)
    {
        Pipelines(check);
        RoutingAndHud(check);
        Foveation(check);
        SteadyState(check);
    }

    static void Pipelines(Action<bool, string> check)
    {
        var old = GraphicsSettings.currentRenderPipeline;
        var legacy = GraphicsSettings.renderPipelineAsset;
        try
        {
            GraphicsSettings.renderPipelineAsset = new HDRenderPipelineAsset();
            foreach (var asset in new object[] { null, new UniversalRenderPipelineAsset(), new HDRenderPipelineAsset(), new object() })
            {
                GraphicsSettings.currentRenderPipeline = asset;
                var kind = Auto.Detect(UnityPipelineAccess.GetPipeline);
                bool urp = asset is UniversalRenderPipelineAsset, hdrp = asset is HDRenderPipelineAsset;
                check(kind == (urp ? Kind.Universal : hdrp ? Kind.HighDefinition : asset == null ? Kind.BuiltIn : Kind.CustomSrp),
                    "Effective quality asset takes precedence over the default asset");
                var srp = new Auto.Srp(kind, false, "auto", "auto", "auto", "auto", Empty);
                check(srp.Universal == urp && srp.HighDefinition == hdrp && srp.AutomaticPass == (urp || hdrp) &&
                    srp.Coordinator == srp.AutomaticPass && srp.Reuse == srp.AutomaticPass, "Only the matching SRP is enabled");
                var disabled = new Auto.Srp(kind, false, "false", "false", "auto", "auto", Empty);
                check(!disabled.Universal && !disabled.HighDefinition && !disabled.Coordinator && !disabled.Reuse,
                    "Legacy false camera flags veto automatic SRP");
                var veto = new Auto.Srp(kind, false, "auto", "auto", "auto", "auto", NoReuse);
                check(!veto.AutomaticPass && !veto.Coordinator && !veto.Reuse, "Environment veto suppresses automatic SRP");
            }
        }
        finally
        {
            GraphicsSettings.currentRenderPipeline = old;
            GraphicsSettings.renderPipelineAsset = legacy;
        }
        check(Auto.Detect(SrpReflection.BindPipelineGetter(typeof(LegacyGraphics), true)) == Kind.Universal,
            "Legacy GraphicsSettings.renderPipelineAsset");
        check(Auto.Detect(null) == Kind.CustomSrp && Auto.Detect(() => throw new InvalidOperationException()) == Kind.CustomSrp,
            "A missing or failed getter cannot admit Built-in features");
        var forced = new Auto.Srp(Kind.HighDefinition, false, "True", "auto", "false", "disabled", Empty);
        check(forced.Universal && !forced.HighDefinition && !forced.AutomaticPass && !forced.Coordinator && !forced.Reuse,
            "Explicit selection never adds a second pass");
        var independent = new Auto.Srp(Kind.Universal, false, "auto", "auto", "true", "false", Empty);
        check(independent.Universal && independent.Coordinator && !independent.Reuse, "Independent reuse opt-out");
        foreach (Kind kind in new[] { Kind.Universal, Kind.HighDefinition })
        foreach (string coordinator in new[] { "auto", "true", "false" })
        foreach (string reuse in new[] { "auto", "true", "false" })
        {
            var srp = new Auto.Srp(kind, false, "auto", "auto", coordinator, reuse, Empty);
            var resolved = new SrpCoordinatorConfig(srp.Coordinator, true, srp.Reuse, srp.Reuse, environment: srp.Environment);
            bool active = coordinator != "false", shared = active && reuse != "false";
            check(srp.AutomaticCoordinator == (coordinator == "auto") && resolved.Enabled == active &&
                resolved.SharedStereoCulling == shared && resolved.StereoShadowReuse == shared &&
                resolved.SingleContextStereo == shared, "URP and HDRP honor independent coordinator and reuse selections");
        }
        int reuseReads = 0, coordinatorReads = 0;
        string ReadOnce(string key)
        {
            if (key == SrpCoordinatorConfig.EnvStereoReuse) return ++reuseReads == 1 ? "1" : "0";
            if (key == SrpCoordinatorConfig.EnvEnableCoordinator) return ++coordinatorReads == 1 ? "1" : "0";
            return null;
        }
        var selected = new Auto.Srp(Kind.Universal, false, "auto", "auto", "auto", "auto", ReadOnce);
        var activeConfig = new SrpCoordinatorConfig(selected.Coordinator, true, false, false, environment: selected.Environment);
        check(reuseReads == 1 && coordinatorReads == 1 && !selected.AutomaticCoordinator &&
            activeConfig.Enabled && activeConfig.SharedStereoCulling && activeConfig.StereoShadowReuse,
            "Route selection and service binding use one sample of each master switch");
        var config = new SrpCoordinatorConfig(true, true, true, true, environment: new SrpEnvironment(NoReuse));
        check(config.Enabled && !config.SharedStereoCulling && !config.StereoShadowReuse && !config.SingleContextStereo,
            "Reuse veto survives an explicitly enabled coordinator");
    }

    static void RoutingAndHud(Action<bool, string> check)
    {
        var bridge = new NativeInputFixtures.RecordingTransport();
        check(Auto.InputAvailable(bridge), "An idle native coordinator is available");
        bridge.Profile = (uint)Profile.GamepadFirst;
        check(!Auto.InputAvailable(bridge) && bridge.SetProfileCalls == 0 && bridge.ResetCalls == 0,
            "Leave a cooperating input provider's active profile untouched");
        bridge.ThrowMissingDiagnosticsExport = true;
        check(!Auto.InputAvailable(bridge), "A missing ownership query cannot establish an idle coordinator");
        foreach (var name in new[] { GamePreset.ObservedFirewatch, GamePreset.AnalogOuter })
        {
            var game = GamePreset.Parse(name);
            var srp = new Auto.Srp(Kind.HighDefinition, game != null, "auto", "auto", "auto", "auto", Empty);
            var hud = new OverlayStartup();
            hud.ApplyPreset(game.Render);
            check(!srp.Coordinator && !srp.AutomaticPass && !Auto.Input("auto", true, game != null).Enabled &&
                Auto.Foveation("auto", true, game != null) == Preset.Off && hud.DepthSlice &&
                hud.CaptureOverlayCanvases && !hud.CaptureScreenCameraCanvases, "Preserve named preset " + name);
        }
        foreach (bool present in new[] { false, true })
        foreach (bool claimed in new[] { false, true })
        {
            check(Auto.Input("auto", present, claimed).Profile == (present && !claimed ? Profile.GamepadFirst : Profile.Disabled),
                "Automatic routing requires an unclaimed controller");
            foreach (string value in new[] { "disabled", "gamepad", "kbm", "hybrid", "invalid" })
            {
                var expected = NativeInputRoutingConfig.ParseProfile(value);
                check(Auto.Input(Auto.InputPreference("gamepad", value), present, claimed).Profile == expected &&
                    Auto.Input(Auto.InputPreference(value, null), present, claimed).Profile == expected,
                    "Explicit environment or config routing " + value);
            }
        }
        check(Auto.Input(Auto.InputPreference("disabled", "AUTO"), true, false).Enabled, "Environment can restore auto");
        foreach (string mode in new[] { "auto", "on", "off", "invalid" })
        foreach (bool eligible in new[] { false, true })
        {
            var hud = new Auto.Hud(mode, "auto", "auto", eligible);
            bool expected = eligible && (mode == "auto" || mode == "on");
            check(hud.Screen == expected && hud.Overlay == expected && hud.Automatic == (expected && mode == "auto"),
                "Isolated screen capture requires eligible Built-in rendering");
            check(!new Auto.Hud(mode, "false", "auto", eligible).Screen &&
                !new Auto.Hud(mode, "auto", "false", eligible).Overlay, "Either legacy refusal vetoes automatic capture");
        }
        var overlay = new Auto.Hud("auto", "true", "auto", true);
        check(overlay.Overlay && !overlay.Screen && new Auto.Hud("auto", "auto", "true", true).Overlay,
            "Preserve legacy overlay-only and isolated screen routes");
        check(!new Auto.Hud("off", "true", "true", true).Overlay, "The global opt-out disables both canvas routes");
    }

    static void Foveation(Action<bool, string> check)
    {
        var preset = Auto.Foveation("auto", true, false);
        check(preset == Preset.Balanced && Auto.Foveation("auto", false, false) == Preset.Off,
            "Only D3D11 NVIDIA candidates probe Balanced by default");
        foreach (Preset value in Enum.GetValues<Preset>())
            check(Auto.Foveation(value.ToString(), true, false) == value, "Explicit preset " + value);
        foreach (var value in new[] { "Off", "false", "disabled", "invalid" })
            check(Auto.Foveation(value, true, false) == Preset.Off, "Explicit or invalid mode fails closed");
        var route = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        ResolvedSession Resolve(string gaze, string env) => new ResolvedSession(route, default, preset,
            Auto.Enabled(gaze, true), .005f, false, key => key == D3D11NvapiVrsBridge.OptInEnvironmentKey ? env : null);
        check(Resolve("auto", null).EyeTracked && !Resolve("false", null).EyeTracked &&
            !Resolve("auto", "0").EyeTracked && Resolve("auto", "0").Preset == Preset.Off, "OpenXR gaze requires enabled VRS");
        var fake = new D3D11NvapiVrsChecks.Fake { Status = NvVrsStatus.Unsupported };
        var packet = new D3D11VrsEye { Width = 1024, Height = 1024 };
        using (var failed = D3D11NvapiVrsRuntimeHost.TryStart(preset, true, null, fake))
        {
            check(Auto.VrsMode(failed, true) == "pending" && !failed.QueueEye(new IntPtr(1), ref packet, out _) &&
                Auto.VrsMode(failed, true) == "off" && fake.Calls == 0, "Unsupported hardware never binds shading");
        }
        fake.Status = NvVrsStatus.Ok;
        using var host = D3D11NvapiVrsRuntimeHost.TryStart(preset, true, null, fake);
        check(host.QueueEye(new IntPtr(1), ref packet, out _) && fake.Input.Preset == (uint)Preset.Balanced &&
            Auto.VrsMode(host, true) == "ffr" && Auto.VrsMode(host, false) == "off", "Confirmed device starts in fixed mode");
        var eye = new EyeGazeFoveation();
        var ray = new OpenXrGazeSample { Valid = 1, Generation = 1, Number = 2, DisplayTime = 3, SampleTime = 3, X = .4f, Z = -1 };
        var frustum = new EyeFrustum(-1, 1, -1, 1, 1, 2);
        eye.Update(true, ray, 1, 2, 3, frustum, Orientation.Identity);
        host.SetEyeCenters(eye, eye, .005f);
        check(Auto.VrsMode(host, true) == "etfr" && host.QueueEye(IntPtr.Zero, ref packet, out _) &&
            fake.Input.GazeValid == 1 && fake.Input.X > .5f, "Tracked gaze moves the shading center");
        for (int i = 0; i < 16; i++) eye.Update(true, default, 1, 2, 3, frustum, Orientation.Identity);
        host.SetEyeCenters(eye, eye, .005f);
        check(Auto.VrsMode(host, true) == "ffr" && host.QueueEye(IntPtr.Zero, ref packet, out _) &&
            fake.Input.GazeValid == 0 && fake.Input.X == .5f, "Gaze loss returns to centered FFR");
    }

    static void SteadyState(Action<bool, string> check)
    {
        var telemetry = new Auto.Telemetry();
        var hud = new OverlayStartup { CaptureScreenCameraCanvases = true, CaptureOverlayCanvases = true };
        var session = new ResolvedSession(new SessionRoute(new[] { "game" }), null);
        Func<object> read = () => null;
        session.RefreshPipeline(read);
        var pipeline = session.Pipeline;
        telemetry.Update(pipeline, false, Profile.GamepadFirst, hud, "off");
        string summary = telemetry.Summary("openvr");
        check(summary == "openvr detected_pipeline=builtin auto_srp_enabled=0 auto_input_mode=gamepad auto_ui_mode=screen auto_vrs_mode=off",
            "Stable session fields");
        bool changed = false;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; ++i)
        {
            var routing = Auto.Input("auto", true, false);
            changed |= session.RefreshPipeline(read);
            changed |= telemetry.Update(session.Pipeline, false, routing.Profile, hud, Auto.VrsMode(null, true));
            changed |= !ReferenceEquals(summary, telemetry.Summary("openvr"));
        }
        check(GC.GetAllocatedBytesForCurrentThread() == before && !changed, "Zero-byte steady-state auto routing and telemetry");
        check(telemetry.Update(pipeline, false, Profile.Disabled, hud, "ffr") &&
            telemetry.Summary("openvr").Contains("auto_input_mode=disabled auto_ui_mode=screen auto_vrs_mode=ffr"),
            "Refresh the heartbeat on capability changes");
    }
}
