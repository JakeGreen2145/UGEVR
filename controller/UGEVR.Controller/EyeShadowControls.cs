using System.Globalization;
using Ugevr;

namespace UGEVR.Controller;

internal static class EyeShadowControls
{
    static float Distance(Options options, string key)
    {
        string text = options.Required(key);
        if (text.Any(c => !char.IsAsciiDigit(c) && c != '.') ||
            !float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            !float.IsFinite(value) || (value == 0 && text.Any(c => c != '0' && c != '.')))
            throw new ArgumentException($"--{key} requires a finite nonnegative decimal distance.");
        return value;
    }

    internal static int Describe(Options options)
    {
        options.Allow("route", "pipeline", "game-preset", "cap-meters", "units-per-meter", "current-distance-units");
        bool preview = options.Has("cap-meters") || options.Has("units-per-meter") || options.Has("current-distance-units");
        var (route, pipeline, reason) = SceneEyeRoute.Read(options, preview, "The shadow cap preview");
        if (options.Has("game-preset"))
        {
            GamePreset.Parse(options.Required("game-preset"));
            reason ??= "Game presets force EyeShadowDistanceMeters to zero.";
        }
        if (preview && reason != null) throw new ArgumentException(reason);

        var result = new Dictionary<string, string>
        {
            ["schema_version"] = "1",
            ["operation"] = preview ? "preview" : "describe",
            ["route"] = route,
            ["pipeline"] = pipeline,
            ["supported_route"] = "openvr",
            ["supported_pipeline"] = "builtin",
            ["runtime_verified"] = "false",
            ["shadow_cap_default_meters"] = "0",
            ["shadow_cap_apply"] = reason == null ? "startup" : "unavailable"
        };
        if (reason != null) result["reason"] = reason;
        else
        {
            result["setting"] = "Rendering.EyeShadowDistanceMeters";
            result["shadow_cap_type"] = nameof(ProfileValueType.Meters);
            result["shadow_cap_range"] = "0 or 1..10000";
            result["scope"] = "global_during_scene_eye_draw_including_nested_cameras";
            result["restore"] = "after_each_draw_if_owned";
            result["quality_warning"] = "Distant shadows may disappear. A shorter range does not guarantee faster rendering.";
            if (preview)
            {
                float cap = Distance(options, "cap-meters");
                if (cap != 0 && !EyeShadowCap.Valid(cap))
                    throw new ArgumentException("--cap-meters must be zero or between 1 and 10000.");
                string scale = ProfileModel.Validate("Tracking.UnitsPerMeter", options.Required("units-per-meter"));
                float units = float.Parse(scale, CultureInfo.InvariantCulture);
                float before = Distance(options, "current-distance-units");
                if (!float.IsFinite(cap * units))
                    throw new ArgumentException("Scaled shadow cap exceeds the range of a Unity distance.");
                float during = EyeShadowCap.DuringDraw(cap, units, before);
                result["cap_meters"] = cap.ToString("R", CultureInfo.InvariantCulture);
                result["units_per_meter"] = scale;
                result["before_units"] = before.ToString("R", CultureInfo.InvariantCulture);
                result["during_draw_units"] = during.ToString("R", CultureInfo.InvariantCulture);
                result["effect"] = cap == 0 ? "disabled" : during < before ? "shorten" : "unchanged";
            }
        }
        FlatYaml.Print(result);
        return 0;
    }
}
