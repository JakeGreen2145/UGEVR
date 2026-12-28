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

        // Always derive from the configured base, including its auto cap and
        // original rounding. The session's render_scale remains the launch value.
        internal EyeTargetSize(EyeTargetSize basis, float factor, float minScale, float maxScale, int maximum)
        {
            RecommendedWidth = basis.RecommendedWidth;
            RecommendedHeight = basis.RecommendedHeight;
            Scale = basis.Scale;
            factor = Math.Min(factor, (float)maximum / Math.Max(basis.Width, basis.Height));
            Width = Even(basis.Width, factor, minScale, maxScale, maximum);
            Height = Even(basis.Height, factor, minScale, maxScale, maximum);
        }

        static int Even(int pixels, float factor, float minScale, float maxScale, int maximum)
        {
            // Round endpoints inward when the interval contains an even size.
            // A fixed fractional scale can only be approximated to the nearest pair.
            int low = Math.Max(1, (int)Math.Ceiling(pixels * minScale * .5));
            int high = Math.Min(maximum / 2, (int)Math.Floor(pixels * maxScale * .5));
            int nearest = (int)Math.Round(pixels * factor * .5);
            if (low <= high) return 2 * Math.Max(low, Math.Min(high, nearest));
            return Math.Min(maximum, 2 * Math.Max(1, Math.Min(maximum / 2, nearest)));
        }

        internal void SubRectFactors(EyeTargetSize basis, out float uScale, out float vScale)
        {
            if (basis == null || basis.Width <= 0 || basis.Height <= 0 ||
                Width <= 0 || Height <= 0 || (Width >= basis.Width && Height >= basis.Height))
            {
                uScale = 1f;
                vScale = 1f;
                return;
            }
            uScale = Math.Min(1f, (float)Width / basis.Width);
            vScale = Math.Min(1f, (float)Height / basis.Height);
        }
    }
}
