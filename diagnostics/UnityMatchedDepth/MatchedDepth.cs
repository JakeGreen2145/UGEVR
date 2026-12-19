using System;

namespace Ugevr
{
    internal static class MatchedDepth
    {
        internal static double Meters(double deviceDepth, double near, double far, bool reversed, double unitsPerMeter)
        {
            if (!(deviceDepth >= 0 && deviceDepth <= 1))
                throw new ArgumentOutOfRangeException("deviceDepth");
            if (!(near > 0 && far > near && far < Double.PositiveInfinity))
                throw new ArgumentOutOfRangeException("near");
            if (!(unitsPerMeter > 0 && unitsPerMeter < Double.PositiveInfinity))
                throw new ArgumentOutOfRangeException("unitsPerMeter");

            // Perspective depth is affine in reciprocal axial distance.
            double nearWeight = reversed ? deviceDepth : 1 - deviceDepth;
            return 1 / (nearWeight / near + (1 - nearWeight) / far) / unitsPerMeter;
        }

        internal static void CheckFrame(ulong frame, ulong generation, ulong lastFrame, ulong lastGeneration)
        {
            if (generation == 0 || frame <= lastFrame || generation < lastGeneration)
                throw new InvalidOperationException("Stale color/depth capture identity");
        }
    }
}
