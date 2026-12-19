using System.Globalization;

namespace UGEVR.Controller;

// Static route capabilities only. The player verifies the actual runtime,
// camera and resource lease. This command never opens a loader or a session.
internal static class DepthControls
{
    internal const string Standalone = "standalone-openxr-d3d11";
    enum Direction { Forward, Reversed }

    // Preserve the decimal spelling for Mono. Reformatting a float with "R"
    // can introduce exponents that the startup grammar does not accept.
    readonly record struct Plane(float Meters, string Text)
    {
        internal static Plane Parse(string text, string name)
        {
            if (text.Any(c => !char.IsAsciiDigit(c) && c != '.') ||
                !float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
                !float.IsFinite(value) || value <= 0)
                throw new ArgumentException($"--{name} requires a finite positive decimal distance in meters.");
            return new(value, text);
        }
    }

    internal static int Describe(Options options)
    {
        options.Allow("route", "near-meters", "far-meters", "direction", "depth-scale");
        bool adjust = options.Has("depth-scale");
        bool preview = adjust || options.Has("near-meters") || options.Has("far-meters") || options.Has("direction");
        string route = options.Has("route") || preview ? options.Required("route") : Standalone;
        string reason = route switch
        {
            Standalone => "",
            "openvr" => "The OpenVR near clip limit does not configure depth submission. The D24 check is unavailable.",
            "openxr-v5" => "The D3D12 V5 route does not accept the D24 depth check.",
            "hosted-il2cpp" => "Hosted IL2CPP does not expose the D24 depth check.",
            _ => throw new ArgumentException("Unknown depth route. Run depth-controls to see the supported route.")
        };
        var result = new Dictionary<string, string>
        {
            ["schema_version"] = "1",
            ["route"] = route,
            ["supported_route"] = Standalone,
            ["runtime_verified"] = "false",
            ["operation"] = preview ? "preview" : "describe"
        };
        if (reason.Length != 0)
        {
            if (preview) throw new ArgumentException(reason);
            result["depth_check_apply"] = "unavailable";
            result["depth_scale_apply"] = "unavailable";
            result["reason"] = reason;
            FlatYaml.Print(result);
            return 0;
        }

        result["depth_check_apply"] = "startup";
        result["depth_check_default"] = "off";
        result["depth_scale_apply"] = "startup";
        result["depth_scale_default"] = "1";
        result["depth_scale_range"] = "0.5..2";
        result["depth_scale_effect"] = "Multiply submitted depth distances only. Requires the source clip check.";
        result["verification_phase"] = "before_each_eye_pair";
        result["requires"] = "Built-in Mono D3D11, -ugevrOpenXR loader, XR_KHR_composition_layer_depth and D24";
        result["near_meters_type"] = result["far_meters_type"] = nameof(ProfileValueType.Meters);
        result["plane_order"] = "0 < near_meters < far_meters";
        result["direction_type"] = "Enum";
        result["direction_choices"] = "forward,reversed";
        result["mismatch"] = "stop_and_drain";
        if (preview)
        {
            var near = Plane.Parse(options.Required("near-meters"), "near-meters");
            var far = Plane.Parse(options.Required("far-meters"), "far-meters");
            if (near.Meters >= far.Meters)
                throw new ArgumentException("Near must be less than far at single precision, including for reversed Z.");
            var direction = options.Required("direction") switch
            {
                "forward" => Direction.Forward,
                "reversed" => Direction.Reversed,
                _ => throw new ArgumentException("--direction must be forward or reversed.")
            };
            result["near_meters"] = near.Text;
            result["far_meters"] = far.Text;
            result["direction"] = direction.ToString().ToLowerInvariant();
            result["depth_argument"] = "-ugevrDepth";
            result["check_argument"] = $"-ugevrDepthCheck={near.Text},{far.Text},{result["direction"]}";
            string scaleText = adjust ? options.Required("depth-scale") : "1";
            if (scaleText.Any(c => !char.IsAsciiDigit(c) && c != '.') ||
                !float.TryParse(scaleText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float scale) ||
                !(scale >= .5f && scale <= 2))
                throw new ArgumentException("--depth-scale requires a decimal multiplier from 0.5 through 2.");
            float submittedNear = near.Meters * scale, submittedFar = far.Meters * scale;
            if (!(submittedNear > 0 && submittedNear < submittedFar && float.IsFinite(submittedFar)))
                throw new ArgumentException("Invalid scaled OpenXR depth range.");
            result["depth_scale"] = scaleText;
            result["submitted_near_meters"] = submittedNear.ToString("R", CultureInfo.InvariantCulture);
            result["submitted_far_meters"] = submittedFar.ToString("R", CultureInfo.InvariantCulture);
            if (adjust) result["scale_argument"] = "-ugevrDepthScale=" + scaleText;
        }
        FlatYaml.Print(result);
        return 0;
    }
}
