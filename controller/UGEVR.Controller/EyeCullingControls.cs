using Ugevr;

namespace UGEVR.Controller;

// Describe configuration edits only. An omitted option says nothing about
// the value in the player's existing configuration.
internal static class EyeCullingControls
{
    internal static int Describe(Options options)
    {
        const string matrix = "use-eye-culling-matrix";
        const string occlusion = "disable-occlusion-culling";
        options.Allow("route", "pipeline", "game-preset", "render-preset", "outer-wilds-taa", matrix, occlusion);
        bool preview = options.Has(matrix) || options.Has(occlusion);
        var (route, pipeline, reason) = SceneEyeRoute.Read(options, preview, "The eye culling preview");
        bool taa = options.Boolean("outer-wilds-taa", false);
        if (options.Has("game-preset") && options.Has("render-preset"))
            throw new ArgumentException("Declare one game or render preset.");
        if (options.Has("game-preset")) GamePreset.Parse(options.Required("game-preset"));
        if (options.Has("render-preset")) RenderPreset.Validate(options.Required("render-preset"));
        if (options.Has("game-preset") || options.Has("render-preset"))
            reason ??= "Game and render presets bypass both scene culling settings.";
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
            ["setting_type"] = "Boolean",
            ["use_eye_culling_matrix_default"] = "false",
            ["disable_occlusion_culling_default"] = "false",
            ["culling_apply"] = reason == null ? "startup" : "unavailable"
        };
        if (reason != null) result["reason"] = reason;
        else
        {
            result["section"] = "Rendering";
            result["matrix_setting"] = "UseEyeCullingMatrix";
            result["occlusion_setting"] = "DisableOcclusionCulling";
            result["matrix_effect"] = "Replace a fixed desktop frustum with automatic culling for each scene eye.";
            result["matrix_check"] = "One scene pre-render callback per eye. A missing or repeated callback or matrix mismatch rejects the pair.";
            result["matrix_incompatible"] = "OuterWildsSeparateTaaHistory";
            result["matrix_enable_available"] = taa ? "false" : "true";
            result["occlusion_effect"] = "Skip scene camera occlusion culling. More objects may draw.";
            result["layer_mask"] = "unchanged_by_these_settings";
            result["restore"] = "restore_desktop_camera_on_pair_disposal";
            if (options.Has(matrix))
            {
                bool enable = options.Boolean(matrix);
                if (enable && taa)
                    throw new ArgumentException("UseEyeCullingMatrix conflicts with OuterWildsSeparateTaaHistory.");
                result["use_eye_culling_matrix"] = enable ? "true" : "false";
            }
            if (options.Has(occlusion))
                result["disable_occlusion_culling"] = options.Boolean(occlusion) ? "true" : "false";
        }
        FlatYaml.Print(result);
        return 0;
    }
}
