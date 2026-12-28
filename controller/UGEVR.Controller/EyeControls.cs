using Ugevr;

namespace UGEVR.Controller;

internal static partial class Program
{
    // Only the OpenVR controller route publishes this heartbeat. Never infer
    // an OpenXR extension or successful eye submission from startup settings.
    static void CheckEyeControls(Dictionary<string, string> producer, Dictionary<string, string> view,
                                 string game, string preset)
    {
        var requested = view.GetValueOrDefault("requested_eye_near_clip_limit_meters", "");
        if (!producer.TryGetValue("eye_near_clip_limit_meters", out var limit))
        {
            if (requested.Length > 0)
                throw new FormatException("Injector did not acknowledge the requested eye near clip limit.");
            return;
        }
        if ((requested.Length > 0 && requested != limit) || (game.Length > 0 && limit != "0"))
            throw new FormatException("Injector eye near clip limit conflicts with the launch request.");

        view["eye_near_clip_limit_meters"] = Ugevr.EyeClipLimit.Validate(limit);
        view["eye_near_clip_control"] = game.Length == 0 ? "restart" : "disabled_by_game_preset";
        view["eye_projection"] = preset == Ugevr.RenderPreset.CopyEyeFov
            ? "asymmetric_with_eye_fov" : "asymmetric";
        view["matched_depth"] = "unavailable_openvr";
        view["depth_check_apply"] = "unavailable";
        view["depth_check_supported_route"] = SessionRoute.OpenXr;
    }
}

// File inspection cannot prove Built-in. Only discovery may default to it.
// A refused description explains availability. A refused preview emits no settings.
internal static class SceneEyeControls
{
    internal static bool Describe(Options options, bool preview, string effect, string apply,
        out Dictionary<string, string> result, string? presetConflict = null, string? adapterConflict = null,
        bool clipLimits = false)
    {
        bool discover = !preview && !options.Has("route") && !options.Has("pipeline");
        string route = discover ? SessionRoute.OpenVr : options.Required("route");
        string pipeline = discover ? "builtin" : options.Has("pipeline") ? options.Required("pipeline") : "unknown";
        if (pipeline is not ("builtin" or "urp" or "hdrp" or "unknown"))
            throw new ArgumentException("Expected --pipeline builtin, urp, hdrp or unknown.");

        bool predicted = clipLimits && route == SessionRoute.OpenXr;
        string? reason = SessionRoute.SceneEyeRefusal(route, pipeline, effect, clipLimits);
        if (reason == "") reason = null;
        if (options.Has("game-preset") && options.Has("render-preset"))
            throw new ArgumentException("Declare one game or render preset.");
        if (options.Has("game-preset")) GamePreset.Parse(options.Required("game-preset"));
        if (options.Has("render-preset")) RenderPreset.Validate(options.Required("render-preset"));
        if (options.Has("game-preset") || options.Has("render-preset")) reason ??= presetConflict;
        reason ??= adapterConflict;
        if (preview && reason != null) throw new ArgumentException(reason);

        result = new()
        {
            ["schema_version"] = "1",
            ["operation"] = preview ? "preview" : "describe",
            ["route"] = route,
            ["pipeline"] = pipeline,
            ["supported_route"] = predicted ? SessionRoute.OpenXr : SessionRoute.OpenVr,
            ["supported_pipeline"] = predicted ? "builtin,urp,hdrp" : "builtin",
            ["runtime_verified"] = "false",
            [apply] = reason == null ? "startup" : "unavailable"
        };
        if (reason != null) result["reason"] = reason;
        return reason == null;
    }
}
