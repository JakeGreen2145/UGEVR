using System;
using System.Globalization;

namespace Ugevr
{
    public static class PoseCompletionBudget
    {
        public const string EnvironmentKey = "UGEVR_POSE_COMPLETION_WAIT_MS";

        public static string Validate(string value)
        {
            int ms;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ms) ||
                ms < 0 || ms > 15 || ms.ToString(CultureInfo.InvariantCulture) != value)
                throw new FormatException("Rendering.PoseCompletionWaitMs expects an integer from 0 to 15.");
            return value;
        }
    }
}
