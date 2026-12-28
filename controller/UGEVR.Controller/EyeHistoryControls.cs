using Ugevr;
using System.Globalization;

namespace UGEVR.Controller;

// Static prediction of the reset request in HighDefinitionCameraPass.TemporalHistory.Prepare.
// The player alone can check retained APIs, history identity and the effective TAA pass.
internal static class EyeHistoryControls
{
    internal static int Describe(Options options)
    {
        string[] incompatible = ["dynamic-resolution", "custom-render", "fullscreen-passthrough",
            "camera-stack", "capture-overlay-canvases", "desktop-jitter", "use-eye-culling-matrix",
            "restore-borrowed-camera-current", "outer-wilds-taa", "use-universal-camera-pass"];
        options.Allow(["route", "pipeline", "unity-version", "hdrp-major", "aa",
            "reset-on-frame-gap", "frame-delta", ..incompatible]);
        bool preview = options.Has("reset-on-frame-gap") || options.Has("frame-delta");
        bool discover = options.Arguments.Length == 0;
        string route = discover ? SessionRoute.OpenVr : options.Required("route");
        string Declared(string key, string supported) =>
            discover ? supported : options.Has(key) ? options.Required(key) : "unknown";
        string pipeline = Declared("pipeline", "hdrp");
        string version = Declared("unity-version", SessionRoute.CameraUnityVersion);
        string major = Declared("hdrp-major", SessionRoute.CameraPipelineMajor);
        string aa = Declared("aa", "taa");
        string? reason = SessionRoute.CameraPassRefusal(route, universal: false, highDefinition: true,
            hasViewport: true, stacked: false, conflictingAdapters: false);
        if (reason == "") reason = pipeline != "hdrp" ? "The frame-gap reset requires HDRP."
            : version != SessionRoute.CameraUnityVersion || major != SessionRoute.CameraPipelineMajor
                ? $"Only Unity {SessionRoute.CameraUnityVersion} with HDRP {SessionRoute.CameraPipelineMajor} is covered."
            : aa != "taa" ? "The private cameras only request history resets when the source uses TAA."
            : null;
        foreach (string key in incompatible)
            if (options.Boolean(key, false)) reason ??= $"The HDRP camera pass is incompatible with --{key} true.";
        if (preview && reason != null) throw new ArgumentException(reason);

        var result = new Dictionary<string,string>
        {
            ["schema_version"] = "1",
            ["operation"] = preview ? "preview" : "describe",
            ["route"] = route,
            ["pipeline"] = pipeline,
            ["unity_version"] = version,
            ["hdrp_major"] = major,
            ["aa"] = aa,
            ["runtime_verified"] = "false",
            ["reset_default"] = "false",
            ["reset_apply"] = reason == null ? "startup" : "unavailable"
        };
        if (reason != null) result["reason"] = reason;
        else
        {
            result["setting"] = "Rendering.ResetHdrpHistoryOnFrameGap";
            result["setting_type"] = "Boolean";
            result["requires"] = "Rendering.UseHighDefinitionCameraPass, one CameraViewport, standard HD camera data and active TAA";
            result["incompatible"] = string.Join(",", incompatible);
            result["scope"] = "private_eye_post_processing_before_render";
            result["frame_delta_units"] = "Unity frames since the same private eye last wrote history";
            result["quality_warning"] = "Repeated resets reduce temporal smoothing and can affect exposure and motion blur.";
            result["pose_prediction_changed"] = "false";
            if (preview)
            {
                bool enabled = options.Boolean("reset-on-frame-gap");
                string text = options.Required("frame-delta");
                bool first = text == "first";
                int delta = 0;
                if (!first && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out delta)
                    || text != delta.ToString(CultureInfo.InvariantCulture)))
                    throw new ArgumentException("--frame-delta requires first or a nonnegative integer.");
                result["reset_on_frame_gap"] = enabled ? "true" : "false";
                result["frame_delta"] = text;
                bool gap = SessionRoute.HistoryGap(!first, delta);
                result["reset_requested"] = enabled && gap ? "true" : "false";
                result["decision"] = first ? "no_prior_write" : !enabled ? "disabled"
                    : gap ? "nonconsecutive" : "consecutive";
            }
        }
        FlatYaml.Print(result);
        return 0;
    }
}
