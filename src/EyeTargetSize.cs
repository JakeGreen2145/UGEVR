using System;
using System.Globalization;

namespace Ugevr
{
    // Pixel dimensions only. The projection and world-unit scale belong to the camera.
    public sealed class EyeTargetSize
    {
        public const string EnvironmentKey = "UGEVR_RENDER_SCALE";
        public readonly uint RecommendedWidth, RecommendedHeight;
        public readonly int Width, Height;
        public readonly string Scale;

        public static string ValidateScale(string value)
        {
            if (value == "auto") return value;
            decimal scale;
            if (String.IsNullOrEmpty(value) || value.Length > 16 ||
                !Decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out scale) ||
                scale < 0.25m || scale > 2m)
                throw new ArgumentException("Render scale must be auto or a decimal from 0.25 through 2.");
            return scale.ToString("0.###############", CultureInfo.InvariantCulture);
        }

        public EyeTargetSize(uint width, uint height, string scale, int maximum)
        {
            if (width == 0 || height == 0) throw new ArgumentException("Runtime recommended a zero-sized target.");
            RecommendedWidth = width;
            RecommendedHeight = height;
            Scale = ValidateScale(scale);
            if (Scale == "auto")
            {
                // Preserve the original prototype's cap and truncation for existing installs.
                float factor = Math.Min(1f, 1400f / Math.Max(width, height));
                Width = Math.Max(1, (int)(width * factor));
                Height = Math.Max(1, (int)(height * factor));
            }
            else
            {
                decimal factor = Decimal.Parse(Scale, CultureInfo.InvariantCulture);
                Width = Dimension(width, factor, maximum);
                Height = Dimension(height, factor, maximum);
            }
            if (Width > maximum || Height > maximum)
                throw new ArgumentException("Eye target exceeds the device texture limit.");
        }

        static int Dimension(uint recommended, decimal scale, int maximum)
        {
            decimal value = Decimal.Round(recommended * scale, 0, MidpointRounding.AwayFromZero);
            if (value < 1 || value > maximum)
                throw new ArgumentException("Scaled eye dimension outside device limits. Select a different render scale.");
            return (int)value;
        }
    }
}
