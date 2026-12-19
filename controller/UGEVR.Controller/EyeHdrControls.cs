namespace UGEVR.Controller;

// Player inspection cannot prove Built-in. Only bare discovery defaults to the supported route.
internal readonly record struct SceneEyeRoute(string Route, string Pipeline, string? Reason)
{
    internal static SceneEyeRoute Read(Options options, bool preview, string effect)
    {
        bool discover = !preview && !options.Has("route") && !options.Has("pipeline");
        string route = discover ? "openvr" : options.Required("route");
        string pipeline = discover ? "builtin" : options.Has("pipeline") ? options.Required("pipeline") : "unknown";
        if (pipeline is not ("builtin" or "urp" or "hdrp" or "unknown"))
            throw new ArgumentException("Expected --pipeline builtin, urp, hdrp or unknown.");
        string? reason = route switch
        {
            "openvr" when pipeline == "builtin" => null,
            "openvr" when pipeline == "unknown" => "Confirm the Built-in pipeline with --pipeline builtin before previewing.",
            "openvr" => effect + " is unavailable on scriptable render pipelines.",
            DepthControls.Standalone or "openxr-v5" or "hosted-il2cpp" => effect + " requires Built-in OpenVR.",
            _ => throw new ArgumentException("Unknown scene eye route. Expected openvr, standalone-openxr-d3d11, openxr-v5 or hosted-il2cpp.")
        };
        return new(route, pipeline, reason);
    }
}

internal static class EyeHdrControls
{
    internal static int Describe(Options options)
    {
        options.Allow("route", "pipeline", "disable-eye-hdr");
        bool preview = options.Has("disable-eye-hdr");
        var (route, pipeline, reason) = SceneEyeRoute.Read(options, preview, "Scene eye HDR suppression");
        if (preview && reason != null) throw new ArgumentException(reason);

        var result = new Dictionary<string,string>
        {
            ["schema_version"] = "1",
            ["operation"] = preview ? "preview" : "describe",
            ["route"] = route,
            ["pipeline"] = pipeline,
            ["supported_route"] = "openvr",
            ["supported_pipeline"] = "builtin",
            ["runtime_verified"] = "false",
            ["disable_eye_hdr_default"] = "false",
            ["disable_eye_hdr_apply"] = reason == null ? "startup" : "unavailable"
        };
        if (reason != null) result["reason"] = reason;
        else
        {
            result["disable_eye_hdr_type"] = "Boolean";
            result["scope"] = "each_scene_eye_draw";
            result["restore"] = "after_each_draw_if_owned";
            result["quality_warning"] = "Highlights may clip and bloom or exposure may change.";
            result["incompatible"] = "game_preset,render_preset,camera_stack,pipeline_adapter,desktop_jitter,outer_wilds_taa";
            if (preview)
            {
                bool disable = options.Boolean("disable-eye-hdr");
                result["disable_eye_hdr"] = disable ? "true" : "false";
                if (disable) result["player_argument"] = "-ugevrDisableEyeHDR";
            }
        }
        FlatYaml.Print(result);
        return 0;
    }
}
