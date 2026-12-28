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

    internal static int Describe(Options options)
    {
        string[] inputs = ["camera-near-units", "camera-far-units", "units-per-meter", "near-limit-meters", "far-limit-meters"];
        string[] adapters = ["camera-stack", "capture-overlay-canvases", "desktop-jitter", "outer-wilds-taa"];
        options.Allow(["route", "pipeline", "game-preset", "render-preset", ..adapters, ..inputs]);
        bool preview = inputs.Any(options.Has);
        string? conflict = null;
        foreach (string adapter in adapters)
            if (options.Boolean(adapter, false)) conflict ??= $"The far limit is unavailable with --{adapter} true.";
        bool available = SceneEyeControls.Describe(options, preview, "The combined eye clip preview", "clip_limits_apply", out var result,
            "The combined clip preview requires a launch without game or render presets.", conflict, clipLimits: true);
        if (available)
        {
            result["near_setting"] = "Rendering.EyeNearClipLimitMeters";
            result["near_default"] = ProfileModel.PluginDefault;
            result["near_range_meters"] = "0 or 0.01..1";
            result["far_default"] = "off";
            result["far_range_meters"] = "off or 1..10000";
            result["limit_type"] = nameof(ProfileValueType.Meters);
            bool predicted = result["route"] == SessionRoute.OpenXr;
            result["requires"] = predicted
                ? "Standalone OpenXR D3D11 with a single camera. URP and HDRP require one CameraViewport and the matching SRP camera pass."
                : "Single scene camera without presets or " + string.Join(", ", adapters);
            result["quality_warning"] = "Lowering near may reduce depth precision. Lowering far may hide geometry and effects.";
            if (preview) Preview(options, result, predicted);
        }
        FlatYaml.Print(result);
        return 0;
    }

    static void Preview(Options options, Dictionary<string, string> result, bool predicted)
    {
        float originalNear = CameraPlane(options, "camera-near-units");
        float originalFar = CameraPlane(options, "camera-far-units");
        if (originalNear >= originalFar) throw new ArgumentException("The original camera requires 0 < near < far.");
        string scale = ProfileModel.Validate("Tracking.UnitsPerMeter", options.Required("units-per-meter"));
        float units = float.Parse(scale, Invariant);
        string nearText = EyeClipLimit.Validate(options.Required("near-limit-meters"));
        string farText = options.Required("far-limit-meters");
        var clips = new EyeClipLimits(float.Parse(nearText, Invariant), farText == "off" ? 0 : EyeClipLimit.ParseFar(farText));
        if (!clips.TryResolve(originalNear, originalFar, units, out float near, out float far))
            throw new ArgumentException("Effective clip planes must be representable and ordered after scaling and rounding.");
        if (predicted || farText != "off")
        {
            // Estimate the same finite perspective depth rows checked on the actual Unity matrix.
            float z = -(far + near) / (far - near);
            float offset = -2 * far * near / (far - near);
            if (!EyeClipLimits.FiniteDepth(z, offset))
                throw new ArgumentException("The scaled range loses the finite far plane at single precision.");
        }
        if (farText != "off") result["player_argument"] = EyeClipLimit.FarOption + "=" + farText;
        result["units_per_meter"] = scale;
        result["camera_near_units"] = originalNear.ToString("R", Invariant);
        result["camera_far_units"] = originalFar.ToString("R", Invariant);
        result["near_limit_meters"] = nearText;
        result["far_limit_meters"] = farText;
        result["effective_near_units"] = near.ToString("R", Invariant);
        result["effective_far_units"] = far.ToString("R", Invariant);
    }
}
