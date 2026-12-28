using System;

namespace Ugevr
{
    // Scale follows delivered pair cadence when available. Foveation must only
    // receive active-work samples, once per pair, through the separate controller.
    internal sealed class SrpFrameQuality : IDisposable
    {
        internal readonly SrpStereoQualityPresetController Controller;
        internal readonly SrpStereoFoveationPolicyAdapter Foveation;
        internal VrPerformancePresetHost Cadence;

        internal SrpFrameQuality(SrpCoordinatorConfig config, SrpStereoQualityPresetController qualityPresetController,
            SrpStereoFoveationPolicyAdapter foveationPolicyAdapter)
        {
            if (config.EnableQualityPresetController)
                Controller = qualityPresetController ??
                    SrpStereoQualityPresetController.CreateForUnity(new SrpStereoQualityPresetConfig(true));
            if (config.EnableFoveationPolicyAdapter)
                Foveation = foveationPolicyAdapter ??
                    SrpStereoFoveationPolicyAdapter.CreateForUnity(new SrpStereoFoveationPolicyConfig(true));
        }

        internal SrpStereoQualityRecommendation Current(bool active)
        {
            if (active)
            {
                if (Cadence != null && !Cadence.Stopped)
                {
                    var recommendation = Cadence.Recommendation;
                    if (recommendation.Enabled) return recommendation;
                }
                if (Controller != null) return Controller.GetRecommendation();
            }
            return new SrpStereoQualityRecommendation(false, SrpStereoQualityPreset.Balanced,
                SrpStereoHeadroomState.Disabled, 1f, SrpPostFxSafetyMask.None, 1, 0f, 0f);
        }

        internal bool Record(bool active, float frameTimeMs, out SrpStereoQualityRecommendation recommendation)
        {
            recommendation = default;
            if (!active || Controller == null) return false;
            bool accepted = Controller.RecordFrameTimeMs(frameTimeMs);
            recommendation = Controller.GetRecommendation();
            if (accepted) Foveation?.Evaluate(ref recommendation, out _);
            return accepted;
        }

        public void Dispose()
        {
            try { Controller?.Reset(); } catch { }
            try { Cadence?.Dispose(); } catch { }
            try { Foveation?.Reset(); } catch { }
        }
    }
}
