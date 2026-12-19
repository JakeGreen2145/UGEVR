using System;

namespace Ugevr
{
    // Coordinates are in the eye target, before any diagnostic PNG row flip.
    public sealed class PanelHitMap
    {
        readonly PanelPixels visible;
        readonly double left, bottom, width, height;

        public PanelHitMap(Position[] corners, int eyeWidth, int eyeHeight)
        {
            visible = new PanelPixels(corners, eyeWidth, eyeHeight);
            left = corners[0].X;
            bottom = corners[0].Y;
            width = corners[2].X - left;
            height = corners[2].Y - bottom;
            // PanelPixels tolerates small raster errors. Do not invert a skew
            // or a perspective projection as though it were a flat rectangle.
            if (Math.Abs(corners[0].X - corners[1].X) > .001 ||
                Math.Abs(corners[2].X - corners[3].X) > .001 ||
                Math.Abs(corners[0].Y - corners[3].Y) > .001 ||
                Math.Abs(corners[1].Y - corners[2].Y) > .001)
                throw new ArgumentException("Expected an axis-aligned capture.");
        }

        public bool TryMap(double x, double y, double originX, double originY,
            double viewportWidth, double viewportHeight, out float screenX, out float screenY)
        {
            screenX = screenY = 0;
            if (!(x >= visible.Left && x < visible.Left + visible.Width &&
                  y >= visible.Bottom && y < visible.Bottom + visible.Height &&
                  viewportWidth > 0 && viewportHeight > 0)) return false;
            double px = originX + (x - left) * viewportWidth / width;
            double py = originY + (y - bottom) * viewportHeight / height;
            if (!(Math.Abs(px) <= float.MaxValue && Math.Abs(py) <= float.MaxValue)) return false;
            screenX = (float)px;
            screenY = (float)py;
            return true;
        }
    }
}
