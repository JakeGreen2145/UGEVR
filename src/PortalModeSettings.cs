using System;
using System.Globalization;

namespace Ugevr
{
    internal static class PortalModeSettings
    {
        internal const string Mode = "PortalMode", Width = "PortalWidthMeters", Height = "PortalHeightMeters",
            Distance = "PortalDistanceMeters", Lock = "PortalLockMode";
        internal const string WorldLocked = "world-locked", RecenterOnCommand = "recenter-on-command";
        internal const float DefaultWidth = 1.8f, DefaultHeight = 1.0125f, DefaultDistance = 2f;

        internal static string EnvironmentKey(string key)
        {
            switch (key)
            {
                case Mode: return "UGEVR_PORTAL_MODE";
                case Width: return "UGEVR_PORTAL_WIDTH_METERS";
                case Height: return "UGEVR_PORTAL_HEIGHT_METERS";
                case Distance: return "UGEVR_PORTAL_DISTANCE_METERS";
                case Lock: return "UGEVR_PORTAL_LOCK_MODE";
                default: throw new ArgumentException("Unknown Portal Mode setting.", "key");
            }
        }

        internal static string ValidateMeters(string value)
        {
            float meters;
            if (!Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out meters) ||
                !(meters >= .05f && meters <= 100f))
                throw new FormatException("Portal dimensions and distance must be between 0.05 and 100 meters.");
            return meters.ToString("R", CultureInfo.InvariantCulture);
        }

        internal static string ValidateLock(string value)
        {
            if (value != WorldLocked && value != RecenterOnCommand)
                throw new FormatException("PortalLockMode must be world-locked or recenter-on-command.");
            return value;
        }
    }
}
