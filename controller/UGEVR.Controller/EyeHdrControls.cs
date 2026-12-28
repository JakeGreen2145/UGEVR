using Ugevr;

namespace UGEVR.Controller;

internal static class EyeHdrControls
{
    internal static int Describe(Options options)
    {
        options.Allow("route", "pipeline", "disable-eye-hdr");
        bool preview = options.Has("disable-eye-hdr");
        bool available = SceneEyeControls.Describe(options, preview, "Scene eye HDR suppression", "disable_eye_hdr_apply", out var result);
        result["disable_eye_hdr_default"] = "false";
        if (available)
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
                if (disable) result["player_argument"] = SessionRoute.DisableHdr;
            }
        }
        FlatYaml.Print(result);
        return 0;
    }
}
