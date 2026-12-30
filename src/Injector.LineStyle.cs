using UnityEngine;

namespace Ugevr
{
    internal static class LineStyle
    {
        internal static void Width(LineRenderer line, float width)
        {
#if UGEVR_UNITY54
            line.SetWidth(width, width);
#else
            line.startWidth = line.endWidth = width;
#endif
        }

        internal static void Color(LineRenderer line, Color color)
        {
#if UGEVR_UNITY54
            line.SetColors(color, color);
#else
            line.startColor = line.endColor = color;
#endif
        }
    }
}
