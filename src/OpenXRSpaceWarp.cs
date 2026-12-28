using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct WarpSample
    {
        internal float Qx, Qy, Qz, Qw, X, Y, Z;
        internal uint Continuity;
    }

    internal sealed class OpenXRSpaceWarp
    {
        RigidPose previous;
        long selection;
        int frame;
        Position center;
        Orientation rotation;
        double units;
        CameraOffset offset;

        internal static bool Enabled(bool configured, string value)
        {
            if (String.IsNullOrEmpty(value)) return configured;
            return value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        // Evaluate the same transform as the rendered eyes at LOCAL identity.
        // This retains the calibrated pivot and removes all physical HMD motion.
        internal WarpSample Sample(RigidPose anchor, TrackingOrigin origin, double scale,
            bool tilt, long camera, int unityFrame, bool playing)
        {
            if (!playing || camera <= 0)
            {
                selection = 0;
                return default(WarpSample);
            }
            var identity = new RigidPose(new Position(), Orientation.Identity);
            var current = TrackingMath.ComposeEye(anchor, identity, identity, origin, scale, tilt);
            var result = new WarpSample { Continuity = 1, Qw = 1 };
            if (selection == camera && unityFrame == frame + 1 && units == scale &&
                offset == origin.Offset && center.X == origin.Center.X && center.Y == origin.Center.Y &&
                center.Z == origin.Center.Z && rotation.X == origin.Rotation.X && rotation.Y == origin.Rotation.Y &&
                rotation.Z == origin.Rotation.Z && rotation.W == origin.Rotation.W)
            {
                // inverse(previous) * current, in metres, then reflect Z.
                var inverse = previous.Rotation.Inverse();
                var q = inverse * current.Rotation;
                var t = inverse.Rotate((current.Position - previous.Position) * (1 / scale));
                double sign = q.W < 0 ? -1 : 1;
                result = new WarpSample {
                    Continuity = 2,
                    Qx = (float)(-q.X * sign), Qy = (float)(-q.Y * sign),
                    Qz = (float)(q.Z * sign), Qw = (float)(q.W * sign),
                    X = (float)t.X, Y = (float)t.Y, Z = (float)-t.Z
                };
            }
            previous = current;
            selection = camera;
            frame = unityFrame;
            offset = origin.Offset;
            center = origin.Center;
            rotation = origin.Rotation;
            units = scale;
            return result;
        }
    }
}
