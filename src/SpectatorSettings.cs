using System;

namespace Ugevr
{
    public enum SpectatorEye { Off, Left, Right }
    public enum SpectatorSource { Unspecified, Upright, UpsideDown }

    public static class SpectatorSettings
    {
        public const string EnvironmentKey = "UGEVR_SPECTATOR";
        public const string SuppressionEnvironmentKey = "UGEVR_SUPPRESS_REDUNDANT_DESKTOP_RENDER";

        public static string ValidateSuppression(string value)
        {
            bool enabled;
            if (!bool.TryParse(value, out enabled))
                throw new FormatException("Rendering.SuppressRedundantDesktopRender must be true or false.");
            return enabled ? "true" : "false";
        }

        public static string Validate(string mode)
        {
            SpectatorEye eye;
            SpectatorSource orientation;
            Decode(mode, out eye, out orientation);
            return mode;
        }

        public static void Decode(string mode, out SpectatorEye eye, out SpectatorSource orientation)
        {
            switch (mode)
            {
                case "off": eye = SpectatorEye.Off; orientation = SpectatorSource.Unspecified; return;
                case "left-upright": eye = SpectatorEye.Left; orientation = SpectatorSource.Upright; return;
                case "right-upright": eye = SpectatorEye.Right; orientation = SpectatorSource.Upright; return;
                case "left-flipped": eye = SpectatorEye.Left; orientation = SpectatorSource.UpsideDown; return;
                case "right-flipped": eye = SpectatorEye.Right; orientation = SpectatorSource.UpsideDown; return;
                default: throw new FormatException("Expected off, left-upright, right-upright, left-flipped or right-flipped.");
            }
        }
    }
}
