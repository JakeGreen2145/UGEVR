using Ugevr;
using System.Globalization;

namespace UGEVR.Controller;

// Static route capabilities only. The player verifies the actual runtime,
// camera and resource lease. This command never opens a loader or a session.
internal static class DepthControls
{
    internal static int Describe(Options options)
    {
        options.Allow("route", "near-meters", "far-meters", "direction", "depth-scale");
        bool adjust = options.Has("depth-scale");
        bool preview = adjust || options.Has("near-meters") || options.Has("far-meters") || options.Has("direction");
        string route = options.Has("route") || preview ? options.Required("route") : SessionRoute.OpenXr;
        string reason = SessionRoute.DepthRefusal(route);
        var result = new Dictionary<string, string>
        {
            ["schema_version"] = "1",
            ["route"] = route,
            ["supported_route"] = SessionRoute.OpenXr,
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
        result["requires"] = "Mono D3D11, -ugevrOpenXR loader, XR_KHR_composition_layer_depth and D24. URP and HDRP also require verified depth resolves.";
        result["near_meters_type"] = result["far_meters_type"] = nameof(ProfileValueType.Meters);
        result["plane_order"] = "0 < near_meters < far_meters";
        result["direction_type"] = "Enum";
        result["direction_choices"] = "forward,reversed";
        result["mismatch"] = "stop_and_drain";
        if (preview)
        {
            // Validate exactly the arguments the player will receive, preserving decimal spelling.
            var near = options.Required("near-meters");
            var far = options.Required("far-meters");
            var direction = options.Required("direction");
            string scaleText = adjust ? options.Required("depth-scale") : "1";
            string check = $"-ugevrDepthCheck={near},{far},{direction}";
            string scale = "-ugevrDepthScale=" + scaleText;
            var settings = new DepthSettings([SessionRoute.DepthOption, check, scale]);
            result["near_meters"] = near;
            result["far_meters"] = far;
            result["direction"] = direction;
            result["depth_argument"] = SessionRoute.DepthOption;
            result["check_argument"] = check;
            result["depth_scale"] = scaleText;
            result["submitted_near_meters"] = settings.SubmittedNear.ToString("R", CultureInfo.InvariantCulture);
            result["submitted_far_meters"] = settings.SubmittedFar.ToString("R", CultureInfo.InvariantCulture);
            if (adjust) result["scale_argument"] = scale;
        }
        FlatYaml.Print(result);
        return 0;
    }
}
