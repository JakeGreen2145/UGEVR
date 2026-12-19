using System;
using System.Globalization;

namespace Ugevr
{
    // One startup value prevents partial handoff between the controller and injector.
    public static class CameraMotionSettings
    {
        public const string EnvironmentKey = "UGEVR_BASE_MOTION_MS";
        public const string Default = "0,0,0,0";
        public static readonly string[] Axes = { "X", "Y", "Z", "Yaw" };

        public static string Validate(string value)
        {
            int ms;
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out ms) ||
                ms < -1 || ms > 10000 || ms.ToString(CultureInfo.InvariantCulture) != value)
                throw new FormatException("Base camera half-life expects -1, 0 or a whole number of milliseconds from 1 to 10000.");
            return value;
        }

        public static int[] Parse(string value)
        {
            string[] parts = value.Split(',');
            if (parts.Length != 4) throw new FormatException("Expected X, Y, Z and yaw camera half-lives.");
            return Array.ConvertAll(parts, delegate(string part) {
                return int.Parse(Validate(part), CultureInfo.InvariantCulture);
            });
        }
    }
}
