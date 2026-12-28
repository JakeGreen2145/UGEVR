using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct OpenXrGazeSample
    {
        internal ulong Generation, Number;
        internal long DisplayTime, SampleTime;
        internal float X, Y, Z;
        internal uint Valid;

        internal bool Matches(ulong generation, ulong number, long displayTime)
        {
            return Valid == 1 && Generation == generation && Number == number && DisplayTime == displayTime &&
                SampleTime > 0 && SampleTime <= displayTime && displayTime - SampleTime <= 50000000L;
        }
    }

    // One filter per eye. Keep the deadband separate from the last-upload
    // threshold so several small movements can still cross a tile boundary.
    internal struct EyeGazeFoveation
    {
        internal float X, Y;
        internal bool Tracking;
        bool initialized;

        static bool Finite(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }
        static float Clamp(double v) { return (float)Math.Max(0, Math.Min(1, v)); }

        internal static bool Project(OpenXrGazeSample sample, EyeFrustum eye, Orientation eyeToHead,
            out float u, out float v)
        {
            u = v = 0.5f;
            if (!Finite(sample.X) || !Finite(sample.Y) || !Finite(sample.Z) || !(sample.Z < -0.0001f) ||
                !(eye.Near > 0 && eye.Left < eye.Right && eye.Bottom < eye.Top) ||
                !Finite(eye.Near) || !Finite(eye.Right - eye.Left) || !Finite(eye.Top - eye.Bottom)) return false;
            double norm = eyeToHead.X * eyeToHead.X + eyeToHead.Y * eyeToHead.Y +
                eyeToHead.Z * eyeToHead.Z + eyeToHead.W * eyeToHead.W;
            if (!Finite(norm) || norm < 1e-12) return false;
            // OpenXRStereo expresses the eye rotation in Unity's +Z-forward basis.
            // Undo the cant before intersecting the near plane. D3D row 0 is top.
            Position ray = eyeToHead.Inverse().Rotate(new Position(sample.X, sample.Y, -sample.Z));
            if (!(ray.Z > 0.0001)) return false;
            double x = (ray.X * eye.Near / ray.Z - eye.Left) / (eye.Right - eye.Left);
            double y = (eye.Top - ray.Y * eye.Near / ray.Z) / (eye.Top - eye.Bottom);
            if (!Finite(x) || !Finite(y)) return false;
            u = Clamp(x);
            v = Clamp(y);
            return true;
        }

        internal void Update(bool enabled, OpenXrGazeSample sample, ulong generation, ulong number,
            long displayTime, EyeFrustum eye, Orientation eyeToHead)
        {
            float u = 0.5f, v = 0.5f;
            bool active = enabled && sample.Matches(generation, number, displayTime) &&
                Project(sample, eye, eyeToHead, out u, out v);
            if (!initialized) { X = Y = 0.5f; initialized = true; }
            float dx = u - X, dy = v - Y;
            float distance2 = dx * dx + dy * dy;
            // Snap on acquisition and saccades. Ease small movements and loss,
            // then land exactly on the midpoint even inside the deadband.
            if ((active && (!Tracking || distance2 >= 0.08f * 0.08f)) ||
                (!active && distance2 <= 0.002f * 0.002f))
            {
                X = u;
                Y = v;
            }
            else if (!active || distance2 > 0.002f * 0.002f)
            {
                float alpha = active ? 0.55f : 0.4f;
                X += dx * alpha;
                Y += dy * alpha;
            }
            Tracking = active;
        }

        internal void Apply(ref D3D11VrsEye eye, float threshold)
        {
            eye.Version = 2;
            eye.GazeValid = Tracking ? 1u : 0u;
            eye.X = X;
            eye.Y = Y;
            eye.Z = threshold;
            eye.W = 0;
        }

        internal void Apply(ref D3D12VrsPrepareEyeInput eye, float threshold)
        {
            eye.AbiVersion = 2;
            eye.GazeValid = Tracking ? 1u : 0u;
            eye.GazeOriX = X;
            eye.GazeOriY = Y;
            eye.GazeOriZ = threshold;
            eye.GazeOriW = 0;
        }
    }
}
