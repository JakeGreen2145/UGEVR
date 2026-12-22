using System;
using System.Globalization;
using System.Text;

namespace Ugevr
{
    public enum SrpStereoQualityPreset
    {
        Conservative = 0,
        Balanced = 1,
        Performance = 2
    }

    public enum SrpStereoHeadroomState
    {
        Disabled = 0,
        Optimal = 1,
        Pressured = 2,
        OverBudget = 3
    }

    public readonly struct SrpStereoQualityPresetConfig
    {
        public const string EnvEnableQualityPreset = "UGEVR_SRP_QUALITY_PRESET";
        public const float DefaultTargetRefreshHz = 90f;
        public const float DefaultMinRenderScale = 0.50f;
        public const float DefaultMaxRenderScale = 1.25f;
        public const float DefaultScaleStep = 0.05f;
        public const float DefaultEmaAlpha = 0.15f;
        public const int DefaultStepDownHysteresisFrames = 30;
        public const int DefaultStepUpHysteresisFrames = 90;
        public const float DefaultOverBudgetThresholdRatio = 0.92f;
        public const float DefaultOptimalThresholdRatio = 0.72f;

        public readonly bool Enabled;
        public readonly SrpStereoQualityPreset InitialPreset;
        public readonly float TargetRefreshHz;
        public readonly float MinRenderScale;
        public readonly float MaxRenderScale;
        public readonly float ScaleStep;
        public readonly float EmaAlpha;
        public readonly int StepDownHysteresisFrames;
        public readonly int StepUpHysteresisFrames;
        public readonly float OverBudgetThresholdRatio;
        public readonly float OptimalThresholdRatio;

        public SrpStereoQualityPresetConfig(
            bool enabled,
            SrpStereoQualityPreset initialPreset = SrpStereoQualityPreset.Balanced,
            float targetRefreshHz = DefaultTargetRefreshHz,
            float minRenderScale = DefaultMinRenderScale,
            float maxRenderScale = DefaultMaxRenderScale,
            float scaleStep = DefaultScaleStep,
            float emaAlpha = DefaultEmaAlpha,
            int stepDownHysteresisFrames = DefaultStepDownHysteresisFrames,
            int stepUpHysteresisFrames = DefaultStepUpHysteresisFrames,
            float overBudgetThresholdRatio = DefaultOverBudgetThresholdRatio,
            float optimalThresholdRatio = DefaultOptimalThresholdRatio)
        {
            Enabled = enabled;
            InitialPreset = IsValidPreset(initialPreset) ? initialPreset : SrpStereoQualityPreset.Balanced;
            TargetRefreshHz = IsFiniteInRange(targetRefreshHz, 45f, 240f)
                ? targetRefreshHz
                : DefaultTargetRefreshHz;

            bool validScaleBounds =
                IsFiniteInRange(minRenderScale, 0.25f, 2.0f) &&
                IsFiniteInRange(maxRenderScale, 0.25f, 2.0f) &&
                minRenderScale <= maxRenderScale;
            MinRenderScale = validScaleBounds ? minRenderScale : DefaultMinRenderScale;
            MaxRenderScale = validScaleBounds ? maxRenderScale : DefaultMaxRenderScale;

            ScaleStep = IsFiniteInRange(scaleStep, 0.01f, 0.50f) ? scaleStep : DefaultScaleStep;
            EmaAlpha = IsFiniteInRange(emaAlpha, 0.01f, 1.0f) ? emaAlpha : DefaultEmaAlpha;
            StepDownHysteresisFrames = stepDownHysteresisFrames >= 1 ? stepDownHysteresisFrames : DefaultStepDownHysteresisFrames;
            StepUpHysteresisFrames = stepUpHysteresisFrames >= 1 ? stepUpHysteresisFrames : DefaultStepUpHysteresisFrames;

            bool validRatios =
                IsFiniteInRange(optimalThresholdRatio, 0.10f, 0.95f) &&
                IsFiniteInRange(overBudgetThresholdRatio, 0.20f, 1.50f) &&
                optimalThresholdRatio < overBudgetThresholdRatio;
            OptimalThresholdRatio = validRatios ? optimalThresholdRatio : DefaultOptimalThresholdRatio;
            OverBudgetThresholdRatio = validRatios ? overBudgetThresholdRatio : DefaultOverBudgetThresholdRatio;
        }

        public static SrpStereoQualityPresetConfig Disabled => new SrpStereoQualityPresetConfig(false);

        public static SrpStereoQualityPresetConfig Resolve(
            bool configEnabled = false,
            SrpStereoQualityPreset initialPreset = SrpStereoQualityPreset.Balanced,
            float targetRefreshHz = DefaultTargetRefreshHz,
            float minRenderScale = DefaultMinRenderScale,
            float maxRenderScale = DefaultMaxRenderScale,
            float scaleStep = DefaultScaleStep,
            float emaAlpha = DefaultEmaAlpha,
            int stepDownHysteresisFrames = DefaultStepDownHysteresisFrames,
            int stepUpHysteresisFrames = DefaultStepUpHysteresisFrames,
            float overBudgetThresholdRatio = DefaultOverBudgetThresholdRatio,
            float optimalThresholdRatio = DefaultOptimalThresholdRatio,
            Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableQualityPreset), configEnabled);
            return new SrpStereoQualityPresetConfig(
                enabled,
                initialPreset,
                targetRefreshHz,
                minRenderScale,
                maxRenderScale,
                scaleStep,
                emaAlpha,
                stepDownHysteresisFrames,
                stepUpHysteresisFrames,
                overBudgetThresholdRatio,
                optimalThresholdRatio);
        }

        internal static bool IsValidPreset(SrpStereoQualityPreset preset)
        {
            return preset == SrpStereoQualityPreset.Conservative ||
                   preset == SrpStereoQualityPreset.Balanced ||
                   preset == SrpStereoQualityPreset.Performance;
        }

        static bool IsFiniteInRange(float value, float min, float max)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value >= min && value <= max;
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
        }
    }

    public readonly struct SrpStereoQualityRecommendation
    {
        public readonly bool Enabled;
        public readonly SrpStereoQualityPreset Preset;
        public readonly SrpStereoHeadroomState Headroom;
        public readonly float RenderScale;
        public readonly SrpPostFxSafetyMask PostFxMask;
        public readonly int MaxMsaaSamples;
        public readonly float TargetFrameBudgetMs;
        public readonly float EmaFrameTimeMs;

        public SrpStereoQualityRecommendation(
            bool enabled,
            SrpStereoQualityPreset preset,
            SrpStereoHeadroomState headroom,
            float renderScale,
            SrpPostFxSafetyMask postFxMask,
            int maxMsaaSamples,
            float targetFrameBudgetMs,
            float emaFrameTimeMs)
        {
            Enabled = enabled;
            Preset = preset;
            Headroom = headroom;
            RenderScale = renderScale;
            PostFxMask = postFxMask;
            MaxMsaaSamples = maxMsaaSamples;
            TargetFrameBudgetMs = targetFrameBudgetMs;
            EmaFrameTimeMs = emaFrameTimeMs;
        }
    }

    public readonly struct SrpStereoQualityPresetDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpStereoQualityPreset ActivePreset;
        public readonly SrpStereoHeadroomState LastHeadroom;
        public readonly float TargetRefreshHz;
        public readonly float CurrentRenderScale;
        public readonly float EmaFrameTimeMs;
        public readonly long ValidSamples;
        public readonly long RejectedSamples;
        public readonly long StepDownCount;
        public readonly long StepUpCount;
        public readonly long PresetChanges;

        public SrpStereoQualityPresetDiagnostics(
            bool enabled,
            SrpStereoQualityPreset activePreset,
            SrpStereoHeadroomState lastHeadroom,
            float targetRefreshHz,
            float currentRenderScale,
            float emaFrameTimeMs,
            long validSamples,
            long rejectedSamples,
            long stepDownCount,
            long stepUpCount,
            long presetChanges)
        {
            Enabled = enabled;
            ActivePreset = activePreset;
            LastHeadroom = lastHeadroom;
            TargetRefreshHz = targetRefreshHz;
            CurrentRenderScale = currentRenderScale;
            EmaFrameTimeMs = emaFrameTimeMs;
            ValidSamples = validSamples;
            RejectedSamples = rejectedSamples;
            StepDownCount = stepDownCount;
            StepUpCount = stepUpCount;
            PresetChanges = presetChanges;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(256);
            sb.Append("SRP_QUALITY_PRESET enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" preset=").Append(ActivePreset);
            sb.Append(" headroom=").Append(LastHeadroom);
            sb.Append(" hz=").Append(TargetRefreshHz.ToString("0.#", CultureInfo.InvariantCulture));
            sb.Append(" scale=").Append(CurrentRenderScale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(" emaMs=").Append(EmaFrameTimeMs.ToString("0.##", CultureInfo.InvariantCulture));
            sb.Append(" samples=").Append(ValidSamples.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rejected=").Append(RejectedSamples.ToString(CultureInfo.InvariantCulture));
            sb.Append(" stepDown=").Append(StepDownCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" stepUp=").Append(StepUpCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" presetChanges=").Append(PresetChanges.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc stereo quality preset controller mapping user preset, target HMD
    // refresh rate, and live stereo frame-time EMA into bounded POD recommendations with
    // step-down / step-up hysteresis to prevent frame-to-frame oscillation.
    public sealed class SrpStereoQualityPresetController
    {
        const float ScaleEpsilon = 1e-4f;

        readonly SrpStereoQualityPresetConfig config;
        readonly float targetFrameBudgetMs;

        SrpStereoQualityPreset activePreset;
        SrpStereoHeadroomState headroom;
        float currentRenderScale;
        float emaFrameTimeMs;
        bool msaaReduced;
        int overBudgetStreak;
        int optimalStreak;
        long validSamples;
        long rejectedSamples;
        long stepDownCount;
        long stepUpCount;
        long presetChanges;

        public SrpStereoQualityPresetConfig Config => config;
        public bool Enabled => config.Enabled;
        public SrpStereoQualityPreset ActivePreset => activePreset;
        public float TargetFrameBudgetMs => targetFrameBudgetMs;

        public static SrpStereoQualityPresetController CreateForUnity(SrpStereoQualityPresetConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpStereoQualityPresetController(config);
        }

        public SrpStereoQualityPresetController(SrpStereoQualityPresetConfig config)
        {
            this.config = config;
            targetFrameBudgetMs = 1000f / config.TargetRefreshHz;
            activePreset = config.InitialPreset;
            headroom = config.Enabled ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Disabled;
            currentRenderScale = ClampToEffectiveBounds(GetPresetBaseScale(activePreset), activePreset);
        }

        public bool SetPreset(SrpStereoQualityPreset preset)
        {
            if (!config.Enabled || !SrpStereoQualityPresetConfig.IsValidPreset(preset))
                return false;

            if (activePreset == preset)
                return true;

            activePreset = preset;
            currentRenderScale = ClampToEffectiveBounds(GetPresetBaseScale(preset), preset);
            msaaReduced = false;
            overBudgetStreak = 0;
            optimalStreak = 0;
            ++presetChanges;
            return true;
        }

        public void Reset()
        {
            activePreset = config.InitialPreset;
            headroom = config.Enabled ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Disabled;
            currentRenderScale = ClampToEffectiveBounds(GetPresetBaseScale(activePreset), activePreset);
            emaFrameTimeMs = 0f;
            msaaReduced = false;
            overBudgetStreak = 0;
            optimalStreak = 0;
            validSamples = 0;
            rejectedSamples = 0;
            stepDownCount = 0;
            stepUpCount = 0;
            presetChanges = 0;
        }

        // Records a live stereo frame time in milliseconds, updates EMA & hysteresis counters,
        // and steps RenderScale down/up smoothly within bounded limits.
        // Returns false (leaving EMA & recommendation untouched) when disabled or input is NaN/Inf/<=0.
        public bool RecordFrameTimeMs(float frameTimeMs)
        {
            if (!config.Enabled)
                return false;

            if (float.IsNaN(frameTimeMs) || float.IsInfinity(frameTimeMs) || frameTimeMs <= 0f)
            {
                ++rejectedSamples;
                return false;
            }

            if (validSamples == 0)
                emaFrameTimeMs = frameTimeMs;
            else
                emaFrameTimeMs = emaFrameTimeMs + config.EmaAlpha * (frameTimeMs - emaFrameTimeMs);
            ++validSamples;

            float ratio = emaFrameTimeMs / targetFrameBudgetMs;
            if (ratio >= config.OverBudgetThresholdRatio)
            {
                headroom = SrpStereoHeadroomState.OverBudget;
                ++overBudgetStreak;
                optimalStreak = 0;

                if (overBudgetStreak >= config.StepDownHysteresisFrames)
                {
                    overBudgetStreak = 0;
                    float minScale = GetEffectiveMinScale(activePreset);
                    float nextScale = currentRenderScale - config.ScaleStep;
                    if (nextScale < minScale) nextScale = minScale;
                    if (nextScale < currentRenderScale - ScaleEpsilon)
                    {
                        currentRenderScale = nextScale;
                        ++stepDownCount;
                    }
                    else if (!msaaReduced && GetPresetMaxMsaa(activePreset) > 2)
                    {
                        msaaReduced = true;
                        ++stepDownCount;
                    }
                }
            }
            else if (ratio <= config.OptimalThresholdRatio)
            {
                headroom = SrpStereoHeadroomState.Optimal;
                ++optimalStreak;
                overBudgetStreak = 0;

                if (optimalStreak >= config.StepUpHysteresisFrames)
                {
                    optimalStreak = 0;
                    if (msaaReduced)
                    {
                        msaaReduced = false;
                        ++stepUpCount;
                    }
                    else
                    {
                        float maxScale = GetEffectiveMaxScale(activePreset);
                        float nextScale = currentRenderScale + config.ScaleStep;
                        if (nextScale > maxScale) nextScale = maxScale;
                        if (nextScale > currentRenderScale + ScaleEpsilon)
                        {
                            currentRenderScale = nextScale;
                            ++stepUpCount;
                        }
                    }
                }
            }
            else
            {
                headroom = SrpStereoHeadroomState.Pressured;
                overBudgetStreak = 0;
                optimalStreak = 0;
            }

            return true;
        }

        public SrpStereoQualityRecommendation GetRecommendation()
        {
            if (!config.Enabled)
            {
                return new SrpStereoQualityRecommendation(
                    false,
                    activePreset,
                    SrpStereoHeadroomState.Disabled,
                    1.0f,
                    SrpPostFxSafetyMask.None,
                    1,
                    targetFrameBudgetMs,
                    0f);
            }

            int presetMaxMsaa = GetPresetMaxMsaa(activePreset);
            int maxMsaa = (msaaReduced && presetMaxMsaa > 2) ? 2 : presetMaxMsaa;

            return new SrpStereoQualityRecommendation(
                true,
                activePreset,
                headroom,
                currentRenderScale,
                GetPresetPostFxMask(activePreset),
                maxMsaa,
                targetFrameBudgetMs,
                emaFrameTimeMs);
        }

        public SrpStereoQualityPresetDiagnostics ReadDiagnostics()
        {
            return new SrpStereoQualityPresetDiagnostics(
                config.Enabled,
                activePreset,
                headroom,
                config.TargetRefreshHz,
                currentRenderScale,
                emaFrameTimeMs,
                validSamples,
                rejectedSamples,
                stepDownCount,
                stepUpCount,
                presetChanges);
        }

        float GetEffectiveMinScale(SrpStereoQualityPreset preset)
        {
            float presetMin = GetPresetMinScale(preset);
            float effective = presetMin > config.MinRenderScale ? presetMin : config.MinRenderScale;
            if (effective > config.MaxRenderScale) effective = config.MaxRenderScale;
            return effective;
        }

        float GetEffectiveMaxScale(SrpStereoQualityPreset preset)
        {
            float presetMax = GetPresetMaxScale(preset);
            float effective = presetMax < config.MaxRenderScale ? presetMax : config.MaxRenderScale;
            if (effective < config.MinRenderScale) effective = config.MinRenderScale;
            return effective;
        }

        float ClampToEffectiveBounds(float scale, SrpStereoQualityPreset preset)
        {
            float minScale = GetEffectiveMinScale(preset);
            float maxScale = GetEffectiveMaxScale(preset);
            if (minScale > maxScale) minScale = maxScale;
            if (scale < minScale) return minScale;
            if (scale > maxScale) return maxScale;
            return scale;
        }

        static float GetPresetBaseScale(SrpStereoQualityPreset preset)
        {
            switch (preset)
            {
                case SrpStereoQualityPreset.Conservative: return 1.0f;
                case SrpStereoQualityPreset.Performance: return 0.85f;
                default: return 1.0f;
            }
        }

        static float GetPresetMinScale(SrpStereoQualityPreset preset)
        {
            switch (preset)
            {
                case SrpStereoQualityPreset.Conservative: return 0.75f;
                case SrpStereoQualityPreset.Performance: return 0.50f;
                default: return 0.65f;
            }
        }

        static float GetPresetMaxScale(SrpStereoQualityPreset preset)
        {
            switch (preset)
            {
                case SrpStereoQualityPreset.Conservative: return 1.25f;
                case SrpStereoQualityPreset.Performance: return 1.00f;
                default: return 1.15f;
            }
        }

        static int GetPresetMaxMsaa(SrpStereoQualityPreset preset)
        {
            switch (preset)
            {
                case SrpStereoQualityPreset.Performance: return 2;
                default: return 4;
            }
        }

        static SrpPostFxSafetyMask GetPresetPostFxMask(SrpStereoQualityPreset preset)
        {
            switch (preset)
            {
                case SrpStereoQualityPreset.Performance:
                    return SrpPostFxSafetyMask.DefaultVrComfort | SrpPostFxSafetyMask.FilmGrain | SrpPostFxSafetyMask.Bloom;
                default:
                    return SrpPostFxSafetyMask.DefaultVrComfort;
            }
        }
    }
}
