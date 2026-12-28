using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public static partial class QualitySettings
    {
        public static int shadowCascades;
        public static int antiAliasing;
        public static bool softParticles;
        static bool probes;
        internal static bool ThrowAfterProbesWrite;
        public static bool realtimeReflectionProbes
        {
            get => probes;
            set
            {
                probes = value;
                if (!ThrowAfterProbesWrite) return;
                ThrowAfterProbesWrite = false;
                throw new InvalidOperationException("Simulated QualitySettings mutation failure");
            }
        }
        public static ShadowQuality shadows;
        public static float shadowDistance;
    }
}

static class EyeShadowChecks
{
    static void DrawCascade() { }
    static void DrawOther() { }
    static Action RecordAtlas(bool other)
    {
        DrawCascade();
        return other ? new Action(DrawOther) : new Action(DrawCascade);
    }

    public static void Run(Action<bool,string> check)
    {
        var graph = ((Func<bool, Action>)RecordAtlas).Method;
        var cascade = ((Action)DrawCascade).Method;
        check(HdrpMethodBodyScanner.ContainsCallTo(graph, cascade) &&
            !HdrpMethodBodyScanner.ContainsCallTo(graph, ((Action)DrawOther).Method),
            "HDRP distinguishes a direct draw from a deferred callback");
        check(HdrpMethodBodyScanner.FindUniqueLdftnTarget(graph, m => m == cascade) == cascade &&
            HdrpMethodBodyScanner.FindUniqueLdftnTarget(graph, m => true) == null,
            "HDRP requires one unambiguous atlas callback");
        var position = new Vector3(1, 2, 3);
        var matrix = new Matrix4x4();
        matrix[2, 3] = 2;
        HdrpShadowBufferAdapter.ShiftShadowDataCore(new Vector3(0, 1, 0), new Vector3(1, 0, 0),
            new Vector3(0, 0, 1), ref position, ref matrix, new Vector3(3, 1, 2));
        check(position.x == 0 && position.y == -1 && position.z == 1 &&
            matrix[2, 0] == 6 && matrix[2, 1] == 2 && matrix[2, 2] == 4 && matrix[2, 3] == 2,
            "HDRP retained shadow data shifts both light and camera coordinates");

        foreach (float invalid in new[] { -1, 0, .9f, 10001, float.NaN, float.PositiveInfinity })
        {
            bool rejected = false;
            try { new EyeShadowDistance(invalid); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            check(rejected, "Reject invalid shadow distance");
        }
        var pipeline = GraphicsSettings.currentRenderPipeline;
        try
        {
            var right = new EyeShadowDistance(0, 15);
            QualitySettings.shadowDistance = 80;
            GraphicsSettings.currentRenderPipeline = new object();
            check(right.Begin(1, 1) == null, "Right-only cap skips SRP");
            GraphicsSettings.currentRenderPipeline = null;
            check(right.Begin(1, 0) == null, "Right-only cap skips left eye");
            try
            {
                using (right.Begin(2, 1))
                {
                    check(QualitySettings.shadowDistance == 30, "Built-in right cap scales to world units");
                    throw new ApplicationException();
                }
            }
            catch (ApplicationException) { }
            check(QualitySettings.shadowDistance == 80, "Right cap restores on render failure");
            var combined = new EyeShadowDistance(20, 15);
            using (combined.Begin(1, 0))
                check(QualitySettings.shadowDistance == 20, "Left keeps symmetric cap");
            using (combined.Begin(1, 1))
            {
                check(QualitySettings.shadowDistance == 15, "Right uses tighter cap");
                QualitySettings.shadowDistance = 63;
            }
            check(combined.Overridden && combined.Begin(1, 0) == null && combined.Begin(1, 1) == null &&
                QualitySettings.shadowDistance == 63, "Foreign edit relinquishes both caps");
            using (new EyeShadowDistance(10, 15).Begin(1, 1))
                check(QualitySettings.shadowDistance == 10, "Right cap never expands symmetric cap");
        }
        finally { GraphicsSettings.currentRenderPipeline = pipeline; }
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
