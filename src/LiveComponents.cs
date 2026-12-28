using System;
using System.Globalization;

namespace Ugevr
{
    // Wire names are an allowlist. A live edit cannot enable a capture or input adapter.
    internal static class LiveComponents
    {
        internal static readonly string[] Overlay = {
            "Rendering_OverlayPlaneDistanceMeters", "Rendering_OverlayPanelWidthMeters", "Rendering_OverlayFollow"
        };
        internal static readonly string[] Input = {
            "Motion_Movement", "Motion_Turn", "Motion_SnapDegrees", "Motion_SmoothDegreesPerSecond"
        };

        internal static string Validate(string field, string value)
        {
            if (Array.IndexOf(Input, field) >= 0)
                return MotionSettings.Validate(field.Substring(7), value);
            if (field == "Rendering_OverlayFollow")
            {
                if (value == "fixed" || value == "head") return value;
            }
            else if (field == "Rendering_OverlayPlaneDistanceMeters" || field == "Rendering_OverlayPanelWidthMeters")
            {
                float meters;
                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out meters)
                    && meters >= .25f && meters <= 5) return meters.ToString("R", CultureInfo.InvariantCulture);
            }
            throw new FormatException("Invalid live component setting: " + field);
        }
    }
}
