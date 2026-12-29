using System;
using UnityEngine;

namespace Ugevr
{
    internal static class PortalModeProjection
    {
        // Reject a crossing before dividing by the signed eye-to-window distance.
        const double MinimumPlaneDistance = .01;

        internal struct Eye
        {
            internal RigidPose Pose;
            internal Matrix4x4 Projection;
            internal EyeFrustum Frustum;
        }

        internal static bool TryCreate(RigidPose window, double widthMeters, double heightMeters, Position eye,
            double nearClip, double farClip, out Eye result)
        {
            result = default(Eye);
            var rotation = window.Rotation;
            double norm = rotation.X * rotation.X + rotation.Y * rotation.Y +
                rotation.Z * rotation.Z + rotation.W * rotation.W;
            if (!Finite(norm) || norm < 1e-24 || !Finite(widthMeters) || !Finite(heightMeters) ||
                widthMeters <= 0 || heightMeters <= 0 || !Finite(nearClip) || !Finite(farClip) ||
                nearClip <= 0 || farClip <= nearClip ||
                !Finite(eye.X) || !Finite(eye.Y) || !Finite(eye.Z)) return false;

            // Project corner-to-eye vectors onto the window's right/up/forward basis.
            // The eye camera shares this basis. Unity view space reflects its Z axis.
            var offset = rotation.Inverse().Rotate(window.Position - eye);
            if (!Finite(offset.Z) || offset.Z <= MinimumPlaneDistance) return false;
            double scale = nearClip / offset.Z;
            double left = (offset.X - widthMeters * .5) * scale;
            double right = (offset.X + widthMeters * .5) * scale;
            double bottom = (offset.Y - heightMeters * .5) * scale;
            double top = (offset.Y + heightMeters * .5) * scale;
            if (!(left < right && bottom < top)) return false;

            double clipRatio = nearClip / (farClip - nearClip);
            var projection = new Matrix4x4();
            projection[0, 0] = (float)(2 * (nearClip / (right - left)));
            projection[1, 1] = (float)(2 * (nearClip / (top - bottom)));
            projection[0, 2] = (float)(left / (right - left) + right / (right - left));
            projection[1, 2] = (float)(bottom / (top - bottom) + top / (top - bottom));
            projection[2, 2] = (float)(-1 - 2 * clipRatio);
            projection[2, 3] = (float)(-2 * (nearClip + nearClip * clipRatio));
            projection[3, 2] = -1;
            if (!(projection[0, 0] > 0 && projection[1, 1] > 0 && projection[2, 3] < 0)) return false;
            for (int i = 0; i < 16; ++i)
                if (!Finite(projection[i])) return false;

            result.Pose = new RigidPose(eye, rotation);
            result.Projection = projection;
            result.Frustum = new EyeFrustum(left, right, bottom, top, nearClip, farClip);
            return true;
        }

        static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
    }
}
