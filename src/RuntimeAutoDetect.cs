using System;

namespace Ugevr
{
    // Resolve preferences once per activation. Never write a detected value
    // back to the config, which may be reused on another GPU or quality level.
    internal static class RuntimeAutoDetect
    {
        static bool Is(string value, string token) => string.Equals(value, token, StringComparison.OrdinalIgnoreCase);
        internal static bool Auto(string value) => Is(value, "auto");
        internal static bool Enabled(string value, bool automatic) =>
            Auto(value) ? automatic : Is(value, "on") || RuntimeSettings.ParseFlag(value) == true;

        internal static RenderPipelineKind Detect(Func<object> getter)
        {
            // UnityPipelineAccess binds currentRenderPipeline or the legacy
            // renderPipelineAsset once. Only a successful null means Built-in.
            if (getter == null || !UnityPipelineAccess.TryRead(getter, out var asset))
                return RenderPipelineKind.CustomSrp;
            return SrpPipelineClassifier.ClassifyAsset(asset);
        }

        internal readonly struct Srp
        {
            internal readonly bool Universal, HighDefinition, AutomaticPass, Coordinator, AutomaticCoordinator, Reuse;

            internal Srp(RenderPipelineKind pipeline, bool suppressAuto, string universal, string highDefinition,
                string coordinator, string reuse, Func<string, string> read = null)
            {
                suppressAuto |= !RuntimeSettings.Flag(SrpCoordinatorConfig.EnvStereoReuse, true, read);
                bool urp = Enabled(universal, false), hdrp = Enabled(highDefinition, false);
                bool match = !suppressAuto && !urp && !hdrp;
                Universal = urp || (match && Auto(universal) && pipeline == RenderPipelineKind.Universal);
                HighDefinition = hdrp || (match && Auto(highDefinition) && pipeline == RenderPipelineKind.HighDefinition);
                AutomaticPass = match && (Universal || HighDefinition);
                bool selected = !suppressAuto && (pipeline == RenderPipelineKind.Universal && Universal ||
                    pipeline == RenderPipelineKind.HighDefinition && HighDefinition);
                Coordinator = Enabled(coordinator, selected);
                AutomaticCoordinator = Coordinator && Auto(coordinator) &&
                    RuntimeSettings.ParseFlag(RuntimeSettings.Read(SrpCoordinatorConfig.EnvEnableCoordinator, read)) == null;
                Reuse = Enabled(reuse, selected);
            }
        }

        internal readonly struct Hud
        {
            internal readonly bool Overlay, Screen, Automatic;

            internal Hud(string mode, string overlay, string screen, bool eligible)
            {
                bool enabled = Enabled(mode, true);
                bool legacyOverlay = enabled && Enabled(overlay, false);
                // A legacy overlay-only setup keeps its original render path.
                // The isolated screen-camera pass necessarily includes overlays.
                bool request = Enabled(mode, !legacyOverlay) && Enabled(overlay, true);
                Screen = enabled && Enabled(screen, request && eligible);
                Overlay = legacyOverlay || Screen;
                Automatic = Screen && Auto(mode) && Auto(screen);
            }
        }

        internal static string InputPreference(string configured, string environment) =>
            string.IsNullOrEmpty(environment) ? configured : environment.Trim();

        // The native coordinator is process-wide. A cooperating owner can
        // already have a profile even when this injector has no input host.
        internal static bool InputAvailable(INativeInputAbiTransport transport)
        {
            var probe = new NativeInputCoordinatorBridge(true, transport);
            return probe.TryReadDiagnostics(out var status) && status.Profile == (uint)NativeInputRoutingProfile.Disabled;
        }

        internal static NativeInputRoutingConfig Input(string value, bool controllers, bool claimed)
        {
            if (Auto(value)) value = controllers && !claimed ? "gamepad" : "disabled";
            return NativeInputRoutingConfig.Resolve(value, null);
        }

        internal static FoveatedRenderingPreset Foveation(string mode, string legacy, bool d3d11Nvidia, bool preset)
        {
            string value = Auto(mode) ? legacy : mode;
            if (Auto(value)) return d3d11Nvidia && !preset ? FoveatedRenderingPreset.Balanced : FoveatedRenderingPreset.Off;
            if (Is(value, "Conservative") || value == "1") return FoveatedRenderingPreset.Conservative;
            if (Is(value, "Balanced") || value == "2" || Is(value, "true") || Is(value, "on")) return FoveatedRenderingPreset.Balanced;
            if (Is(value, "Performance") || value == "3") return FoveatedRenderingPreset.Performance;
            return FoveatedRenderingPreset.Off;
        }

        // The NVAPI bridge probes the actual device on the first live eye.
        // Host construction alone proves neither VRS nor tracked gaze.
        internal static string VrsMode(D3D11NvapiVrsRuntimeHost host, bool supported)
        {
            if (!supported || host == null || !host.IsAvailable) return "off";
            if (host.NeedsTexture) return "pending";
            return host.EyeTrackingActive ? "etfr" : "ffr";
        }

        internal sealed class Telemetry
        {
            string pipeline, input, ui, vrs;
            string previousSummary, combined;
            bool srp;
            internal string Fields { get; private set; }

            internal string Summary(string session)
            {
                if (combined == null || previousSummary != session)
                {
                    previousSummary = session;
                    combined = session + " " + Fields;
                }
                return combined;
            }

            internal bool Update(PipelineCapabilities current, bool coordinator, NativeInputRoutingProfile profile,
                OverlayStartup hud, string shading)
            {
                string kind = !current.Available ? "unavailable" : current.IsBuiltIn ? "builtin" :
                    current.Kind == RenderPipelineKind.Universal ? "urp" :
                    current.Kind == RenderPipelineKind.HighDefinition ? "hdrp" : "custom";
                string routing = profile == NativeInputRoutingProfile.GamepadFirst ? "gamepad" :
                    profile == NativeInputRoutingProfile.KeyboardMouseOnly ? "kbm" :
                    profile == NativeInputRoutingProfile.HybridAll ? "hybrid" : "disabled";
                string capture = hud.CaptureScreenCameraCanvases ? "screen" : hud.CaptureOverlayCanvases ? "overlay" : "off";
                if (pipeline == kind && srp == coordinator && input == routing && ui == capture && vrs == shading)
                    return false;
                pipeline = kind;
                srp = coordinator;
                input = routing;
                ui = capture;
                vrs = shading;
                combined = null;
                Fields = "detected_pipeline=" + pipeline + " auto_srp_enabled=" + (srp ? "1" : "0") +
                    " auto_input_mode=" + input + " auto_ui_mode=" + ui + " auto_vrs_mode=" + vrs;
                return true;
            }
        }
    }
}
