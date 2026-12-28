using System;

namespace Ugevr
{
    internal enum HdrpStereoRoute
    {
        Sequential = 0,
        MultiPassXrLayout = 1,
        SinglePassInstanced = 2
    }

    internal struct HdrpStereoProbeInput
    {
        public bool IsUnity6;
        public bool IsHdrp;
        public bool IsD3D11;
        public bool Supports2DArray;
        public int XrMaxViews;
        public bool KeywordApiAvailable;
        public bool HasGlobalStereoInstancingKeyword;
        public bool HasDefaultShader;
        public bool DefaultShaderSupportsStereoInstancing;
        public int InspectedSceneShaders;
        public int StereoInstancingSceneShaders;
        public bool SpiRequested;
        public bool MultiPassRequested;
    }

    internal struct HdrpStereoDecision
    {
        public HdrpStereoRoute Route;
        public HdrpStereoRoute FallbackRoute;
        public bool SpiAdmitted;
        public bool MultiPassAdmitted;
        public string Reason;
    }

    // Pure capability and route-selection policy for Unity 6 HDRP stereo on OpenVR.
    // Single-Pass Instanced (SPI) is an opportunistic fast path that requires positive
    // keyword-space pre-filter evidence on both HDRP's default shader and loaded scene shaders,
    // followed by live runtime verification that XRPass is enabled and both slices
    // contain distinct rendered content (automatically falling back to Multi-Pass XRLayout if compiled
    // STEREO_INSTANCING_ON variants were stripped).
    internal static class HdrpStereoCapability
    {
        internal const string StereoInstancingKeyword = "STEREO_INSTANCING_ON";
        internal const int MinHudInterval = 1;
        internal const int MaxHudInterval = 12;

        internal static bool IsSupportedHdrpUnityVersion(string unityVersion)
        {
            if (string.IsNullOrEmpty(unityVersion)) return false;
            return unityVersion.StartsWith("6000.", StringComparison.Ordinal) ||
                   unityVersion.StartsWith("2022.3.", StringComparison.Ordinal);
        }

        internal static int ClampHudInterval(int value)
        {
            if (value < MinHudInterval) return MinHudInterval;
            if (value > MaxHudInterval) return MaxHudInterval;
            return value;
        }

        // Decides whether FrameHud.Present() should submit a newly drawn HUD texture,
        // keep the existing visible overlay without re-uploading, or hide a stale overlay.
        // Tracking presentedFrame separately from drawnFrame ensures mismatched capture
        // and stereo-submission cadences (e.g., captures on even frames, submits on odd)
        // never drop pending HUD updates.
        internal static bool ShouldPresentHudUpdate(
            int currentFrame, int drawnFrame, int presentedFrame, int interval, bool visible,
            out bool shouldHide)
        {
            if (drawnFrame < 0)
            {
                shouldHide = true;
                return false;
            }
            int age = unchecked(currentFrame - drawnFrame);
            int staleLimit = interval > 1 ? interval + 2 : 1;
            if (age < 0 || age >= staleLimit)
            {
                shouldHide = true;
                return false;
            }
            shouldHide = false;
            return !visible || presentedFrame != drawnFrame;
        }

        internal static bool IsSceneShaderName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Internal", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("UI/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Sprites/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("GUI/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("TextMeshPro/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Unlit/Internal", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        // Apply the same complete shader inventory requirement before passing
        // the live Frame probe to the route selector.
        internal static HdrpStereoProbeInput FrameProbe(HdrpStereoProbeInput input)
        {
            input.SpiRequested &= SrpSinglePassStereoCapabilityDetector.CanProbeSlices(
                RenderPipelineKind.HighDefinition, input);
            return input;
        }

        internal static HdrpStereoDecision Evaluate(HdrpStereoProbeInput input)
        {
            if (!input.IsUnity6)
                return Refused("unity_version_not_6000");
            if (!input.IsHdrp)
                return Refused("pipeline_not_hdrp");
            if (!input.IsD3D11)
                return Refused("graphics_api_not_d3d11");
            if (!input.SpiRequested && !input.MultiPassRequested)
                return Refused("not_requested");

            bool multiPassAdmitted = input.MultiPassRequested;
            if (!input.SpiRequested)
            {
                return new HdrpStereoDecision
                {
                    Route = HdrpStereoRoute.MultiPassXrLayout,
                    FallbackRoute = HdrpStereoRoute.Sequential,
                    SpiAdmitted = false,
                    MultiPassAdmitted = true,
                    Reason = "multipass_selected"
                };
            }

            string spiRefusal = CheckSpiRefusal(input);
            if (spiRefusal != null)
            {
                return new HdrpStereoDecision
                {
                    Route = multiPassAdmitted ? HdrpStereoRoute.MultiPassXrLayout : HdrpStereoRoute.Sequential,
                    FallbackRoute = HdrpStereoRoute.Sequential,
                    SpiAdmitted = false,
                    MultiPassAdmitted = multiPassAdmitted,
                    Reason = spiRefusal
                };
            }

            return new HdrpStereoDecision
            {
                Route = HdrpStereoRoute.SinglePassInstanced,
                FallbackRoute = multiPassAdmitted ? HdrpStereoRoute.MultiPassXrLayout : HdrpStereoRoute.Sequential,
                SpiAdmitted = true,
                MultiPassAdmitted = multiPassAdmitted,
                Reason = "spi_stereo_instancing_verified"
            };
        }

        static string CheckSpiRefusal(HdrpStereoProbeInput input)
        {
            if (!input.Supports2DArray)
                return "spi_no_2d_array_textures";
            if (input.XrMaxViews < 2)
                return "spi_shader_config_xr_max_views_lt_2";
            if (!input.KeywordApiAvailable)
                return "spi_shader_keyword_api_unavailable";
            if (!input.HasGlobalStereoInstancingKeyword)
                return "spi_global_stereo_instancing_keyword_missing";
            if (input.HasDefaultShader && !input.DefaultShaderSupportsStereoInstancing)
                return "spi_default_shader_missing_stereo_instancing";
            if (input.InspectedSceneShaders <= 0 || input.StereoInstancingSceneShaders <= 0)
                return "spi_scene_shaders_missing_stereo_instancing";
            return null;
        }

        static HdrpStereoDecision Refused(string reason)
        {
            return new HdrpStereoDecision
            {
                Route = HdrpStereoRoute.Sequential,
                FallbackRoute = HdrpStereoRoute.Sequential,
                SpiAdmitted = false,
                MultiPassAdmitted = false,
                Reason = reason
            };
        }
    }
}
