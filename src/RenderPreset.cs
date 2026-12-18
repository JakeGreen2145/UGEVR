using System;

namespace Ugevr
{
    // Versioned, explicit launch choices. Never select by executable name.
    internal static class RenderPreset
    {
        public const string EnvironmentKey = "UGEVR_RENDER_PRESET";
        public const string Copy = "slice-copy-tilt-v1";
        public const string CopyEyeFov = "slice-copy-tilt-fov-v1";
        public const string Flush = "slice-flush-tilt-v1";

        public static string Validate(string value)
        {
            if (value != Copy && value != CopyEyeFov && value != Flush)
                throw new ArgumentException("Expected render preset " + Copy + ", " + CopyEyeFov + " or " + Flush + ".");
            return value;
        }
    }
}
