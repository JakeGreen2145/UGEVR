using System;
using Xr = Ugevr.OpenXRD3D11Handoff;

namespace Ugevr
{
    // One value snapshot. The handoff locates views in tracking space, not head space.
    internal struct OpenXRStereo
    {
        internal readonly Xr.Frame Id;
        internal readonly uint Width, Height;
        internal readonly RigidPose Head;
        internal readonly Eye Left, Right;

        internal struct Eye
        {
            internal readonly RigidPose EyeToHead;
            readonly double left, right, down, up;

            internal Eye(Xr.Eye view, RigidPose pose, Position headPosition, Orientation headInverse)
            {
                EyeToHead = new RigidPose(headInverse.Rotate(pose.Position - headPosition),
                    headInverse * pose.Rotation);
                left = Tangent(view.AngleLeft);
                right = Tangent(view.AngleRight);
                down = Tangent(view.AngleDown);
                up = Tangent(view.AngleUp);
                if (left >= right || down >= up)
                    throw new ArgumentException("Unordered OpenXR field of view.");
            }

            static double Tangent(float angle)
            {
                if (!(Math.Abs(angle) < Math.PI / 2))
                    throw new ArgumentException("Expected a finite forward-facing OpenXR field of view.");
                return Math.Tan(angle);
            }

            internal EyeFrustum Frustum(double near, double far)
            {
                // Raw tangent slots three and four are the -Y and +Y edges respectively.
                return EyeProjection.FromOpenVrRaw(left, right, down, up, near, far);
            }
        }

        static RigidPose Pose(Xr.Eye eye)
        {
            if (Single.IsNaN(eye.X) || Single.IsInfinity(eye.X) ||
                Single.IsNaN(eye.Y) || Single.IsInfinity(eye.Y) ||
                Single.IsNaN(eye.Z) || Single.IsInfinity(eye.Z))
                throw new ArgumentException("Nonfinite OpenXR eye position.");
            // Reflect Z on both sides of the rotation. RigidPose normalizes the quaternion.
            return new RigidPose(new Position(eye.X, eye.Y, -eye.Z),
                new Orientation(-eye.Qx, -eye.Qy, eye.Qz, eye.Qw));
        }

        internal OpenXRStereo(Xr.Prediction prediction)
        {
            Id = prediction.Id;
            Width = prediction.Width;
            Height = prediction.Height;
            RigidPose left = Pose(prediction.Left), right = Pose(prediction.Right);
            Orientation a = left.Rotation, b = right.Rotation;
            // Choose the same quaternion hemisphere before taking the shortest-arc midpoint.
            double sign = a.X*b.X + a.Y*b.Y + a.Z*b.Z + a.W*b.W < 0 ? -1 : 1;
            Head = new RigidPose((left.Position + right.Position) * .5,
                new Orientation(a.X + sign*b.X, a.Y + sign*b.Y, a.Z + sign*b.Z, a.W + sign*b.W));
            Orientation headInverse = Head.Rotation.Inverse();
            Left = new Eye(prediction.Left, left, Head.Position, headInverse);
            Right = new Eye(prediction.Right, right, Head.Position, headInverse);
        }

        internal Eye this[int index]
        {
            get
            {
                if (index == 0) return Left;
                if (index == 1) return Right;
                throw new ArgumentOutOfRangeException("index");
            }
        }

        internal RigidPose ComposeEye(int index, RigidPose anchor, TrackingOrigin origin,
            double unitsPerMeter, bool retainGameTilt)
        {
            return TrackingMath.ComposeEye(anchor, Head, this[index].EyeToHead,
                origin, unitsPerMeter, retainGameTilt);
        }
    }
}
