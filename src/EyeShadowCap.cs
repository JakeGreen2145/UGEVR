namespace Ugevr
{
    // The camera scope and desktop preview must round at the same point.
    internal static class EyeShadowCap
    {
        internal static bool Valid(float meters) => meters >= 1 && meters <= 10000;

        internal static float DuringDraw(float meters, double unitsPerMeter, float original)
        {
            float limit = (float)(meters * unitsPerMeter);
            return limit > 0 && limit < original && original < float.PositiveInfinity ? limit : original;
        }
    }
}
