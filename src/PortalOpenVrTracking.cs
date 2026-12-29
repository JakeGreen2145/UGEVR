using System;
using Valve.VR;

namespace Ugevr
{
    // The compositor can return a valid but stale pose as the dashboard closes.
    // Keep the world anchor while waiting for a coherent sequence of fresh waits.
    internal sealed class PortalOpenVrTracking
    {
        RigidPose previous, basis, candidateBasis;
        bool sampled, haveBasis;
        int coherent;
        internal bool Suspended { get; private set; }

        internal void Reset()
        {
            sampled = haveBasis = Suspended = false;
            coherent = 0;
        }

        internal void Pause()
        {
            Suspended = true;
            coherent = 0;
        }

        internal static bool FocusLost(int status, int left, int right)
        {
            const int focus = (int)EVRCompositorError.DoNotHaveFocus;
            return status == focus && (left == focus || right == focus) &&
                (left == 0 || left == focus) && (right == 0 || right == focus);
        }

        internal static bool Valid(HmdMatrix34_t m)
        {
            // A zero-filled matrix otherwise decodes as a valid 180-degree rotation.
            double determinant = m.m0 * (m.m5 * m.m10 - m.m6 * m.m9) -
                m.m1 * (m.m4 * m.m10 - m.m6 * m.m8) + m.m2 * (m.m4 * m.m9 - m.m5 * m.m8);
            return Math.Abs(determinant - 1) < .002 &&
                Math.Abs(m.m3) < float.PositiveInfinity && Math.Abs(m.m7) < float.PositiveInfinity &&
                Math.Abs(m.m11) < float.PositiveInfinity;
        }

        static bool Close(RigidPose a, RigidPose b, double meters, double minimumDot)
        {
            var d = a.Position - b.Position;
            var p = a.Rotation;
            var q = b.Rotation;
            return d.X*d.X + d.Y*d.Y + d.Z*d.Z <= meters*meters &&
                Math.Abs(p.X*q.X + p.Y*q.Y + p.Z*q.Z + p.W*q.W) >= minimumDot;
        }

        internal bool Accept(PortalModeHost portal, RigidPose head, HmdMatrix34_t rawToStanding)
        {
            bool validBasis = Valid(rawToStanding);
            var next = validBasis ? StereoOptics.Pose(rawToStanding) : basis;
            bool changed = haveBasis && validBasis && !Close(basis, next, .02, .99996);
            // Catch headset-local interruptions even when the PC dashboard flag
            // never changes. Ordinary walking and head turns need no filtering.
            if (!Suspended && (changed || (sampled && !Close(previous, head, .5, .8)))) Pause();
            if (Suspended)
            {
                if (coherent == 0 || !Close(previous, head, .20, .94) ||
                    (haveBasis && !Close(candidateBasis, next, .02, .99996)))
                    coherent = 0;
                previous = head;
                candidateBasis = next;
                if (++coherent < 3) return false;
                Suspended = false;
            }
            if (changed) portal.ChangeStandingSpace(basis, next);
            if (validBasis && (!haveBasis || changed))
            {
                basis = next;
                haveBasis = true;
            }
            previous = head;
            sampled = true;
            return true;
        }
    }
}
