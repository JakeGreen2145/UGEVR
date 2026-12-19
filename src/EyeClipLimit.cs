using System;
using System.Globalization;

namespace Ugevr
{
    // Shared by the controller and the Mono startup path.
    internal static class EyeClipLimit
    {
        internal const string EnvironmentKey = "UGEVR_EYE_NEAR_CLIP_LIMIT_METERS";
        internal const string FarOption = "-ugevrEyeFarClipMeters";

        internal static float ParseFar(string value)
        {
            decimal meters;
            if (value.Length > 12 || !decimal.TryParse(value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out meters) || meters < 1 || meters > 10000)
                throw new ArgumentException("Use " + FarOption + "=N once, with a decimal distance from 1 to 10000 meters.");
            return (float)meters;
        }

        internal static string Validate(string value)
        {
            decimal meters;
            if (String.IsNullOrEmpty(value) || value.Length > 11 ||
                !Decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out meters) ||
                (meters != 0 && (meters < .01m || meters > 1m)) ||
                meters.ToString("0.#########", CultureInfo.InvariantCulture) != value)
                throw new FormatException("Rendering.EyeNearClipLimitMeters expects 0 or a canonical decimal from 0.01 to 1.");
            return value;
        }

        internal static void CheckPreset(bool gamePreset, string requested)
        {
            if (gamePreset && requested.Length != 0 && requested != "0")
                throw new ArgumentException("Game presets preserve the game near plane. Reset Rendering.EyeNearClipLimitMeters or use 0.");
        }

        internal static float Select(bool controllerSession, bool gamePreset, float plugin, out string report)
        {
            var requested = controllerSession ? Environment.GetEnvironmentVariable(EnvironmentKey) : null;
            if (requested != null)
            {
                CheckPreset(gamePreset, requested);
                report = Validate(requested);
                return Single.Parse(report, CultureInfo.InvariantCulture);
            }
            float value = gamePreset ? 0 : plugin;
            if (value != 0 && !(value >= .01f && value <= 1f))
                throw new ArgumentException("EyeNearClipLimitMeters must be zero or between 0.01 and 1.");
            report = value.ToString("0.#########", CultureInfo.InvariantCulture);
            return value;
        }
    }
}
