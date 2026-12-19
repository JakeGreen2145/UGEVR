using System;

namespace Ugevr
{
    // A vertical arc in panel-local tracking meters. The front midpoint is
    // the pose origin; the cylinder axis is one radius toward local -Z.
    public sealed class CylindricalPanelHitMap
    {
        readonly Position center;
        readonly Orientation toLocal;
        readonly double radius, halfArc, height;

        public CylindricalPanelHitMap(RigidPose frontCenter, double radius, double arcRadians, double height)
        {
            if (!Finite(frontCenter.Position) || !(radius > 0 && radius <= double.MaxValue) ||
                !(arcRadians > 0 && arcRadians <= Math.PI) || !(height > 0 && height <= double.MaxValue))
                throw new ArgumentException("Expected a finite vertical cylindrical panel of at most 180 degrees.");
            center = frontCenter.Position;
            toLocal = frontCenter.Rotation.Inverse();
            this.radius = radius;
            halfArc = arcRadians * .5;
            this.height = height;
            if (halfArc == 0 || height * .5 == 0) throw new ArgumentException("Degenerate cylindrical panel.");
        }

        static bool Finite(Position value)
        {
            return Math.Abs(value.X) <= double.MaxValue && Math.Abs(value.Y) <= double.MaxValue &&
                Math.Abs(value.Z) <= double.MaxValue;
        }

        public bool TryMap(RigidPose ray, double originX, double originY,
            double viewportWidth, double viewportHeight, out float screenX, out float screenY)
        {
            screenX = screenY = 0;
            if (!Finite(ray.Position) || !(viewportWidth > 0 && viewportHeight > 0)) return false;
            Position direction;
            try { direction = toLocal.Rotate(ray.Rotation.Rotate(new Position(0, 0, 1))); }
            catch (ArgumentException) { return false; }
            var origin = toLocal.Rotate(ray.Position - center);
            // Solve in radius units. This route only accepts rays originating
            // inside the cylinder and takes the single forward exit.
            double x = origin.X / radius, z = origin.Z / radius + 1;
            double c = x*x + z*z - 1;
            double a = direction.X*direction.X + direction.Z*direction.Z;
            if (!(c < 0 && a > 1e-12)) return false;
            double b = x*direction.X + z*direction.Z;
            double root = Math.Sqrt(b*b - a*c);
            double distance = b > 0 ? -c/(root+b) : (root-b)/a;
            double angle = Math.Atan2(x + distance*direction.X, z + distance*direction.Z);
            double y = origin.Y + distance*direction.Y*radius;
            if (!(angle >= -halfArc && angle < halfArc && y >= -height*.5 && y < height*.5))
                return false;
            double px = originX + (.5 + angle/(2*halfArc))*viewportWidth;
            double py = originY + (.5 + y/height)*viewportHeight;
            if (!(Math.Abs(px) <= float.MaxValue && Math.Abs(py) <= float.MaxValue)) return false;
            screenX = (float)px;
            screenY = (float)py;
            return true;
        }
    }
}
