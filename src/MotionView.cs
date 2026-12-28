using System;

namespace Ugevr
{
    // Keep virtual yaw and accepted roomscale movement outside the game's camera
    // transform. A turn pivots around the composed head, including camera offsets.
    internal sealed class MotionView
    {
        internal Orientation Yaw = Orientation.Identity;
        Position pivot, room;
        internal static readonly RigidPose Center = new RigidPose(default(Position), Orientation.Identity);

        internal void Recenter()
        {
            Yaw = Orientation.Identity;
            pivot = room = default(Position);
        }

        internal void Correct(Orientation body, Position worldCorrection)
        {
            room = body.Inverse().Rotate(worldCorrection);
        }

        internal RigidPose Anchor(RigidPose camera)
        {
            return new RigidPose(camera.Position + TrackingMath.Upright(camera.Rotation).Rotate(pivot + room),
                Yaw * camera.Rotation);
        }

        internal RigidPose Turn(RigidPose camera, RigidPose head, TrackingOrigin origin,
            double scale, bool tilt, float degrees)
        {
            var before = Anchor(camera);
            if (degrees == 0) return before;
            var position = TrackingMath.ComposeEye(before, head, Center, origin, scale, tilt).Position;
            var delta = Orientation.Yaw(degrees * Math.PI / 180);
            Yaw = delta * Yaw;
            room = delta.Rotate(room);
            var after = TrackingMath.ComposeEye(Anchor(camera), head, Center, origin, scale, tilt).Position;
            pivot += TrackingMath.Upright(camera.Rotation).Inverse().Rotate(position - after);
            return Anchor(camera);
        }
    }
}
