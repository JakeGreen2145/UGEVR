using System;
using Ugevr;
using UnityEngine;

namespace UnityEngine
{
    public static class QualitySettings
    {
        public static float shadowDistance;
    }
}

static class EyeShadowChecks
{
    public static void Run(Action<bool,string> check)
    {
        foreach (float invalid in new[] { -1, 0, .9f, 10001, float.NaN, float.PositiveInfinity })
        {
            bool rejected = false;
            try { new EyeShadowDistance(invalid); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            check(rejected, "Reject invalid shadow distance");
        }
        var scope = new EyeShadowDistance(20);
        check(EyeShadowCap.DuringDraw(0, .875, 80) == 80, "Zero preview leaves the game distance alone");
        foreach (float original in new[] { 0f, 20f, float.PositiveInfinity, float.NaN })
        {
            QualitySettings.shadowDistance = original;
            check(scope.Begin(1) == null && QualitySettings.shadowDistance.Equals(original),
                "Equal, zero or invalid distance remains game-owned");
        }
        QualitySettings.shadowDistance = 10;
        check(scope.Begin(1) == null && QualitySettings.shadowDistance == 10, "Never increase shadow range");
        QualitySettings.shadowDistance = 80;
        try
        {
            using (scope.Begin(.875))
            {
                check(QualitySettings.shadowDistance == 17.5f, "Scale eye shadows to world units");
                bool rejected = false;
                try { scope.Begin(1); }
                catch (InvalidOperationException) { rejected = true; }
                check(rejected, "Nested scope may not overwrite original distance");
                throw new ApplicationException();
            }
        }
        catch (ApplicationException) { }
        check(QualitySettings.shadowDistance == 80, "Restore after render failure");
        using (scope.Begin(1.25))
            check(QualitySettings.shadowDistance == 25, "Recompute after scale change");
        check(QualitySettings.shadowDistance == 80, "Restore before next eye");
        using (scope.Begin(1)) QualitySettings.shadowDistance = 50;
        check(scope.Overridden && scope.Begin(1) == null && QualitySettings.shadowDistance == 50,
              "Preserve game changes and relinquish future writes");
    }
}
