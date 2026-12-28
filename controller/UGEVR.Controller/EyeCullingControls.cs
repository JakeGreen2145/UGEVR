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
        bool taa = options.Boolean("outer-wilds-taa", false);
        bool available = SceneEyeControls.Describe(options, preview, "The eye culling preview", "culling_apply", out var result,
            "Game and render presets bypass both scene culling settings.");
        result["setting_type"] = "Boolean";
        result["use_eye_culling_matrix_default"] = "false";
        result["disable_occlusion_culling_default"] = "false";
        if (available)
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
