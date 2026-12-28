using System;

namespace Ugevr
{
    internal static class AgentHand
    {
        internal static bool TryPose(ActionPose sample, out RigidPose pose)
        {
            pose = default(RigidPose);
            if (!Finite(sample.X) || !Finite(sample.Y) || !Finite(sample.Z)) return false;
            try
            {
                pose = new RigidPose(new Position(sample.X, sample.Y, -sample.Z),
                    new Orientation(-sample.Qx, -sample.Qy, sample.Qz, sample.Qw));
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
    }
}
