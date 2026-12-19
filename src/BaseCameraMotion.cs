using System;

namespace Ugevr
{
    // One sample per stereo pair, before adding calibration or live tracking.
    internal sealed class BaseCameraMotion
    {
        readonly int x, y, z, yaw;
        long selection;
        ulong generation;
        double lastTime, heading;
        Position position;

        internal BaseCameraMotion(int x, int y, int z, int yaw)
        {
            this.x = Validate(x);
            this.y = Validate(y);
            this.z = Validate(z);
            this.yaw = Validate(yaw);
        }

        static int Validate(int value)
        {
            if (value < -1 || value > 10000)
                throw new ArgumentOutOfRangeException("value", "Base camera half-life must be -1 to 10000 ms.");
            return value;
        }

        internal void Reset() { selection = 0; }

        static double Blend(double previous, double target, int milliseconds, double elapsed)
        {
            if (milliseconds == 0) return target;
            if (milliseconds == -1) return previous;
            return target + (previous - target) * Math.Pow(0.5, elapsed * 1000 / milliseconds);
        }

        internal RigidPose Sample(RigidPose source, long camera, ulong activation, double now)
        {
            if (camera <= 0 || double.IsNaN(now) || double.IsInfinity(now))
                throw new ArgumentException("Expected a selected camera and finite timestamp.");
            var p = source.Position;
            var upright = TrackingMath.Upright(source.Rotation);
            double target = 2 * Math.Atan2(upright.Y, upright.W);
            double elapsed = now - lastTime;
            lastTime = now;
            if (selection != camera || generation != activation || elapsed < 0)
            {
                selection = camera;
                generation = activation;
                position = p;
                heading = target;
                return source;
            }

            position = new Position(Blend(position.X, p.X, x, elapsed),
                                    Blend(position.Y, p.Y, y, elapsed),
                                    Blend(position.Z, p.Z, z, elapsed));
            if (yaw == 0) return new RigidPose(position, source.Rotation);
            // Follow the shortest arc across +/- pi and keep the current game tilt.
            double delta = Math.IEEERemainder(target - heading, 2 * Math.PI);
            heading = Math.IEEERemainder(Blend(heading, heading + delta, yaw, elapsed), 2 * Math.PI);
            return new RigidPose(position, Orientation.Yaw(heading) * upright.Inverse() * source.Rotation);
        }
    }
}
