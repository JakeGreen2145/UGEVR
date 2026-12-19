using System.Globalization;
using Ugevr;

namespace UGEVR.Controller;

internal static class EyeClipControls
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    static float CameraPlane(Options options, string key)
    {
        if (!float.TryParse(options.Required(key), NumberStyles.AllowDecimalPoint, Invariant, out float plane)
            || !float.IsFinite(plane) || plane <= 0)
            throw new ArgumentException($"--{key} requires a finite positive distance in camera units.");
        return plane;
    }

    static float Capped(float original, float meters, double unitsPerMeter)
    {
        // Match the Mono scopes' double multiplication and final single-precision write.
        float limit = (float)(meters * unitsPerMeter);
        if (!float.IsFinite(limit) || limit <= 0)
            throw new ArgumentException("The tracking scale cannot represent this clip limit in camera units.");
        return Math.Min(original, limit);
    }

    internal static int Describe(Options options)
    {
        string[] inputs = ["camera-near-units", "camera-far-units", "units-per-meter", "near-limit-meters", "far-limit-meters"];
        string[] adapters = ["camera-stack", "capture-overlay-canvases", "desktop-jitter", "outer-wilds-taa"];
        options.Allow(["route", "pipeline", "game-preset", "render-preset", ..adapters, ..inputs]);
        bool preview = inputs.Any(options.Has);
        var (route, pipeline, reason) = SceneEyeRoute.Read(options, preview, "The combined eye clip preview");
        if (options.Has("game-preset") && options.Has("render-preset"))
            throw new ArgumentException("Declare one game or render preset.");
        if (options.Has("game-preset")) GamePreset.Parse(options.Required("game-preset"));
        if (options.Has("render-preset")) RenderPreset.Validate(options.Required("render-preset"));
        if (options.Has("game-preset") || options.Has("render-preset"))
            reason ??= "The combined clip preview requires a launch without game or render presets.";
        foreach (string adapter in adapters)
            if (options.Boolean(adapter, false)) reason ??= $"The far limit is unavailable with --{adapter} true.";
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
            ["clip_limits_apply"] = reason == null ? "startup" : "unavailable"
        };
        if (reason != null) result["reason"] = reason;
        else
        {
            result["near_setting"] = "Rendering.EyeNearClipLimitMeters";
            result["near_default"] = ProfileModel.PluginDefault;
            result["near_range_meters"] = "0 or 0.01..1";
            result["far_default"] = "off";
            result["far_range_meters"] = "off or 1..10000";
            result["limit_type"] = nameof(ProfileValueType.Meters);
            result["requires"] = "Single scene camera without presets or " + string.Join(", ", adapters);
            result["quality_warning"] = "Lowering near may reduce depth precision. Lowering far may hide geometry and effects.";
            if (preview) Preview(options, result);
        }
        FlatYaml.Print(result);
        return 0;
    }

    static void Preview(Options options, Dictionary<string, string> result)
    {
        float originalNear = CameraPlane(options, "camera-near-units");
        float originalFar = CameraPlane(options, "camera-far-units");
        if (originalNear >= originalFar) throw new ArgumentException("The original camera requires 0 < near < far.");
        string scale = ProfileModel.Validate("Tracking.UnitsPerMeter", options.Required("units-per-meter"));
        float units = float.Parse(scale, Invariant);
        string nearText = EyeClipLimit.Validate(options.Required("near-limit-meters"));
        string farText = options.Required("far-limit-meters");
        float near = nearText == "0" ? originalNear : Capped(originalNear, float.Parse(nearText, Invariant), units);
        float far = farText == "off" ? originalFar : Capped(originalFar, EyeClipLimit.ParseFar(farText), units);
        if (near >= far) throw new ArgumentException("Effective near must be smaller than far after scaling and rounding.");
        if (farText != "off")
        {
            // Estimate the same finite perspective depth rows checked on the actual Unity matrix.
            float z = -(far + near) / (far - near);
            float offset = -2 * far * near / (far - near);
            if (!float.IsFinite(z) || !float.IsFinite(offset) || !(z < -1 && offset < 0))
                throw new ArgumentException("The scaled range loses the finite far plane at single precision.");
            result["player_argument"] = EyeClipLimit.FarOption + "=" + farText;
        }
        result["units_per_meter"] = scale;
        result["camera_near_units"] = originalNear.ToString("R", Invariant);
        result["camera_far_units"] = originalFar.ToString("R", Invariant);
        result["near_limit_meters"] = nearText;
        result["far_limit_meters"] = farText;
        result["effective_near_units"] = near.ToString("R", Invariant);
        result["effective_far_units"] = far.ToString("R", Invariant);
    }
}
