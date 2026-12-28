using System;

namespace Ugevr
{
    // Resolve preferences once per activation. Never write a detected value
    // back to the config, which may be reused on another GPU or quality level.
    internal static class RuntimeAutoDetect
    {
        internal const uint VendorIdNvidia = 0x10DEu;
        internal const uint VendorIdAmd = 0x1002u;
        internal const uint VendorIdAmdAlt = 0x1022u;
        internal const uint VendorIdIntel = 0x8086u;
        internal const uint VendorIdQualcommPci = 0x5143u;
        internal const uint VendorIdQualcommAcpi = 0x4D4F4351u;
        internal const uint VendorIdMicrosoftWarp = 0x1414u;

        internal enum GpuVendorKind
        {
            Unknown = 0,
            Nvidia = 1,
            Amd = 2,
            Intel = 3,
            Qualcomm = 4,
            SoftwareWarp = 5
        }

        internal enum GraphicsApiKind
        {
            Unknown = 0,
            D3D11 = 1,
            D3D12 = 2,
            Vulkan = 3
        }

        internal enum RuntimeEnvironmentKind
        {
            WindowsNative = 0,
            ProtonDxvk = 1,
            SteamFrameLinux = 2
        }

        internal enum VrsRouteBackend
        {
            None = 0,
            NvapiD3D11 = 1,
            DxvkVulkanFsr = 2,
            D3D12Tier2Vrs = 3,
            VulkanFsr = 4
        }

        internal readonly struct VrsCapabilityRoute
        {
            internal readonly GpuVendorKind Vendor;
            internal readonly GraphicsApiKind GraphicsApi;
            internal readonly RuntimeEnvironmentKind Environment;
            internal readonly VrsRouteBackend Backend;
            internal readonly bool HardwareVrsEligible;
            internal readonly bool RequiresRuntimeProbe;
            internal readonly bool RecommendsD3D12VrsOrCas;
            internal readonly string BackendToken;
            internal readonly string Reason;

            internal VrsCapabilityRoute(GpuVendorKind vendor, GraphicsApiKind graphicsApi,
                RuntimeEnvironmentKind environment, VrsRouteBackend backend, bool hardwareVrsEligible,
                bool requiresRuntimeProbe, bool recommendsD3D12VrsOrCas, string backendToken, string reason)
            {
                Vendor = vendor;
                GraphicsApi = graphicsApi;
                Environment = environment;
                Backend = backend;
                HardwareVrsEligible = hardwareVrsEligible;
                RequiresRuntimeProbe = requiresRuntimeProbe;
                RecommendsD3D12VrsOrCas = recommendsD3D12VrsOrCas;
                BackendToken = backendToken;
                Reason = reason;
            }
        }

        static bool Is(string value, string token) => string.Equals(value, token, StringComparison.OrdinalIgnoreCase);
        internal static bool Auto(string value) => Is(value, "auto");
        internal static bool Enabled(string value, bool automatic) =>
            Auto(value) ? automatic : Is(value, "on") || RuntimeSettings.ParseFlag(value) == true;

        internal static GpuVendorKind ClassifyGpuVendor(int vendorId) => ClassifyGpuVendor(unchecked((uint)vendorId));

        internal static GpuVendorKind ClassifyGpuVendor(uint vendorId)
        {
            switch (vendorId)
            {
                case VendorIdNvidia: return GpuVendorKind.Nvidia;
                case VendorIdAmd:
                case VendorIdAmdAlt: return GpuVendorKind.Amd;
                case VendorIdIntel: return GpuVendorKind.Intel;
                case VendorIdQualcommPci:
                case VendorIdQualcommAcpi: return GpuVendorKind.Qualcomm;
                case VendorIdMicrosoftWarp: return GpuVendorKind.SoftwareWarp;
                default: return GpuVendorKind.Unknown;
            }
        }

        internal static GraphicsApiKind ClassifyGraphicsApi(bool isD3d11, bool isD3d12, bool isVulkan = false)
        {
            if (isD3d12) return GraphicsApiKind.D3D12;
            if (isD3d11) return GraphicsApiKind.D3D11;
            if (isVulkan) return GraphicsApiKind.Vulkan;
            return GraphicsApiKind.Unknown;
        }

        internal static GraphicsApiKind ClassifyGraphicsApi(string graphicsDeviceTypeName)
        {
            if (string.IsNullOrEmpty(graphicsDeviceTypeName)) return GraphicsApiKind.Unknown;
            if (Is(graphicsDeviceTypeName, "Direct3D11") || Is(graphicsDeviceTypeName, "D3D11"))
                return GraphicsApiKind.D3D11;
            if (Is(graphicsDeviceTypeName, "Direct3D12") || Is(graphicsDeviceTypeName, "D3D12"))
                return GraphicsApiKind.D3D12;
            if (Is(graphicsDeviceTypeName, "Vulkan"))
                return GraphicsApiKind.Vulkan;
            return GraphicsApiKind.Unknown;
        }

        internal static RuntimeEnvironmentKind DetectRuntimeEnvironment(Func<string, string> read = null)
        {
            var env = read ?? System.Environment.GetEnvironmentVariable;
            if (RuntimeSettings.Read(UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, env) == "1" ||
                RuntimeSettings.Read("STEAM_FRAME_STANDALONE", env) == "1")
            {
                return RuntimeEnvironmentKind.SteamFrameLinux;
            }
            if (!string.IsNullOrEmpty(RuntimeSettings.Read("STEAM_COMPAT_DATA_PATH", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read("PROTON_LOG", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read("WINEPREFIX", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read("WINEDLLOVERRIDES", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read("DXVK_HUD", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read("DXVK_STATE_CACHE", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read("DXVK_LOG_LEVEL", env)) ||
                !string.IsNullOrEmpty(RuntimeSettings.Read(UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, env)))
            {
                return RuntimeEnvironmentKind.ProtonDxvk;
            }
            return RuntimeEnvironmentKind.WindowsNative;
        }

        internal static VrsCapabilityRoute ResolveVrsCapability(int vendorId, GraphicsApiKind graphicsApi,
            Func<string, string> readEnv = null) =>
            ResolveVrsCapability(ClassifyGpuVendor(vendorId), graphicsApi, DetectRuntimeEnvironment(readEnv));

        internal static VrsCapabilityRoute ResolveVrsCapability(GpuVendorKind vendor, GraphicsApiKind graphicsApi,
            RuntimeEnvironmentKind environment)
        {
            if (graphicsApi == GraphicsApiKind.D3D12)
            {
                if (vendor == GpuVendorKind.SoftwareWarp)
                {
                    return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.None,
                        false, false, false, "none", "warp_adapter");
                }
                return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.D3D12Tier2Vrs,
                    true, true, false, "d3d12_vrs", "d3d12_tier2_vrs_eligible");
            }

            if (graphicsApi == GraphicsApiKind.Vulkan)
            {
                if (vendor == GpuVendorKind.SoftwareWarp)
                {
                    return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.None,
                        false, false, false, "none", "warp_adapter");
                }
                return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.VulkanFsr,
                    true, true, false, "vk_fsr", "vulkan_fsr_eligible");
            }

            if (graphicsApi == GraphicsApiKind.D3D11)
            {
                if (vendor == GpuVendorKind.SoftwareWarp)
                {
                    return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.None,
                        false, false, false, "none", "warp_adapter");
                }
                if (environment == RuntimeEnvironmentKind.ProtonDxvk ||
                    environment == RuntimeEnvironmentKind.SteamFrameLinux)
                {
                    return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.DxvkVulkanFsr,
                        true, true, false, "dxvk_vk_fsr", "dxvk_vk_fsr_probe");
                }
                if (vendor == GpuVendorKind.Nvidia)
                {
                    return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.NvapiD3D11,
                        true, true, false, "nvapi", "nvapi_d3d11_eligible");
                }
                return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.None,
                    false, false, true, "none", "d3d11_vendor_no_vrs_api");
            }

            return new VrsCapabilityRoute(vendor, graphicsApi, environment, VrsRouteBackend.None,
                false, false, false, "none", "unsupported_graphics_api");
        }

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
            internal readonly SrpEnvironment Environment;
            internal readonly bool Universal, HighDefinition, AutomaticPass, Coordinator, AutomaticCoordinator, Reuse;

            internal Srp(RenderPipelineKind pipeline, bool suppressAuto, string universal, string highDefinition,
                string coordinator, string reuse, Func<string, string> read = null)
            {
                Environment = new SrpEnvironment(read ?? System.Environment.GetEnvironmentVariable);
                suppressAuto |= Environment.Reuse == false;
                bool urp = Enabled(universal, false), hdrp = Enabled(highDefinition, false);
                bool match = !suppressAuto && !urp && !hdrp;
                Universal = urp || (match && Auto(universal) && pipeline == RenderPipelineKind.Universal);
                HighDefinition = hdrp || (match && Auto(highDefinition) && pipeline == RenderPipelineKind.HighDefinition);
                AutomaticPass = match && (Universal || HighDefinition);
                bool selected = !suppressAuto && (pipeline == RenderPipelineKind.Universal && Universal ||
                    pipeline == RenderPipelineKind.HighDefinition && HighDefinition);
                Coordinator = Enabled(coordinator, selected);
                AutomaticCoordinator = Coordinator && Auto(coordinator) && Environment.Coordinator == null;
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

        internal readonly struct Motion
        {
            readonly MotionSettings idle, active;
            internal Motion(MotionSettings preferences)
            {
                idle = new MotionSettings(preferences, false);
                active = new MotionSettings(preferences, true);
            }

            internal bool Automatic => idle != null && !idle.Controls && active.Controls;
            internal MotionSettings Resolve(bool tracked) => tracked ? active : idle;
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

        // The D3D11 VRS bridge probes the actual device (NVAPI or DXVK Vulkan FSR)
        // on the first live eye. Host construction alone proves neither VRS nor tracked gaze.
        internal static string VrsMode(D3D11NvapiVrsRuntimeHost host, bool supported)
        {
            if (!supported || host == null || !host.IsAvailable) return "off";
            if (host.NeedsTexture) return "pending";
            return host.EyeTrackingActive ? "etfr" : "ffr";
        }

        internal static string VrsBackend(D3D11NvapiVrsRuntimeHost host)
        {
            if (host == null || !host.IsAvailable || host.NeedsTexture) return "none";
            return host.BackendName;
        }

        internal static string VrsReason(D3D11NvapiVrsRuntimeHost host)
        {
            if (host == null) return "none";
            return host.TelemetryReason;
        }

        internal sealed class Telemetry
        {
            string pipeline, input, ui, vrs, vrsBackend, vrsReason;
            string previousSummary, combined;
            bool srp, hasVrsDetails;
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
                return UpdateInternal(current, coordinator, profile, hud, shading, false, null, null);
            }

            internal bool Update(PipelineCapabilities current, bool coordinator, NativeInputRoutingProfile profile,
                OverlayStartup hud, string shading, string backend, string reason)
            {
                return UpdateInternal(current, coordinator, profile, hud, shading, true, backend ?? "none", reason ?? "none");
            }

            bool UpdateInternal(PipelineCapabilities current, bool coordinator, NativeInputRoutingProfile profile,
                OverlayStartup hud, string shading, bool includeVrsDetails, string backend, string reason)
            {
                string kind = !current.Available ? "unavailable" : current.IsBuiltIn ? "builtin" :
                    current.Kind == RenderPipelineKind.Universal ? "urp" :
                    current.Kind == RenderPipelineKind.HighDefinition ? "hdrp" : "custom";
                string routing = profile == NativeInputRoutingProfile.GamepadFirst ? "gamepad" :
                    profile == NativeInputRoutingProfile.KeyboardMouseOnly ? "kbm" :
                    profile == NativeInputRoutingProfile.HybridAll ? "hybrid" : "disabled";
                string capture = hud.CaptureScreenCameraCanvases ? "screen" : hud.CaptureOverlayCanvases ? "overlay" : "off";
                if (pipeline == kind && srp == coordinator && input == routing && ui == capture && vrs == shading &&
                    hasVrsDetails == includeVrsDetails && (!includeVrsDetails || (vrsBackend == backend && vrsReason == reason)))
                    return false;
                pipeline = kind;
                srp = coordinator;
                input = routing;
                ui = capture;
                vrs = shading;
                hasVrsDetails = includeVrsDetails;
                vrsBackend = backend;
                vrsReason = reason;
                combined = null;
                Fields = "detected_pipeline=" + pipeline + " auto_srp_enabled=" + (srp ? "1" : "0") +
                    " auto_input_mode=" + input + " auto_ui_mode=" + ui + " auto_vrs_mode=" + vrs;
                if (includeVrsDetails)
                    Fields += " auto_vrs_backend=" + vrsBackend + " auto_vrs_reason=" + vrsReason;
                return true;
            }
        }
    }
}
