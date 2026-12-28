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

    // One window per policy. A change of direction or a pressured sample
    // breaks the streak. Each step consumes a full window, even at a limit.
    internal struct HeadroomWindow
    {
        SrpStereoHeadroomState previous;
        int count;

        internal bool Ready(SrpStereoHeadroomState state, int overBudgetFrames, int optimalFrames)
        {
            if (state != previous)
            {
                previous = state;
                count = 0;
            }
            if (state != SrpStereoHeadroomState.OverBudget && state != SrpStereoHeadroomState.Optimal)
                return false;
            if (++count < (state == SrpStereoHeadroomState.OverBudget ? overBudgetFrames : optimalFrames))
                return false;
            count = 0;
            return true;
        }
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
            bool enabled = RuntimeSettings.Flag(EnvEnableQualityPreset, configEnabled, getEnv);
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
        readonly float overBudgetThresholdMs;
        readonly float optimalThresholdMs;

        SrpStereoQualityPreset activePreset;
        SrpStereoHeadroomState headroom;
        float currentRenderScale;
        float effectiveMinScale;
        float effectiveMaxScale;
        int presetMaxMsaa;
        SrpPostFxSafetyMask presetPostFxMask;
        float emaFrameTimeMs;
        bool msaaReduced;
        HeadroomWindow window;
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
            overBudgetThresholdMs = targetFrameBudgetMs * config.OverBudgetThresholdRatio;
            optimalThresholdMs = targetFrameBudgetMs * config.OptimalThresholdRatio;
            Reset();
        }

        public bool SetPreset(SrpStereoQualityPreset preset)
        {
            if (!config.Enabled || !SrpStereoQualityPresetConfig.IsValidPreset(preset))
                return false;

            if (activePreset == preset)
                return true;

            ApplyPreset(preset);
            ++presetChanges;
            return true;
        }

        public void Reset()
        {
            ApplyPreset(config.InitialPreset);
            headroom = config.Enabled ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Disabled;
            emaFrameTimeMs = 0f;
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

            if (!(frameTimeMs > 0f) || float.IsInfinity(frameTimeMs))
            {
                ++rejectedSamples;
                return false;
            }

            if (validSamples == 0)
                emaFrameTimeMs = frameTimeMs;
            else
                emaFrameTimeMs = emaFrameTimeMs + config.EmaAlpha * (frameTimeMs - emaFrameTimeMs);
            ++validSamples;

            headroom = emaFrameTimeMs >= overBudgetThresholdMs ? SrpStereoHeadroomState.OverBudget :
                emaFrameTimeMs <= optimalThresholdMs ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Pressured;
            if (window.Ready(headroom, config.StepDownHysteresisFrames, config.StepUpHysteresisFrames))
            {
                if (headroom == SrpStereoHeadroomState.OverBudget) StepDown();
                else StepUp();
            }
            return true;
        }

        // Reduce scale before sacrificing MSAA. Recover in reverse order.
        void StepDown()
        {
            float next = Math.Max(effectiveMinScale, currentRenderScale - config.ScaleStep);
            if (next < currentRenderScale - ScaleEpsilon) currentRenderScale = next;
            else if (!msaaReduced && presetMaxMsaa > 2) msaaReduced = true;
            else return;
            ++stepDownCount;
        }

        void StepUp()
        {
            if (msaaReduced) msaaReduced = false;
            else
            {
                float next = Math.Min(effectiveMaxScale, currentRenderScale + config.ScaleStep);
                if (next <= currentRenderScale + ScaleEpsilon) return;
                currentRenderScale = next;
            }
            ++stepUpCount;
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

            int maxMsaa = (msaaReduced && presetMaxMsaa > 2) ? 2 : presetMaxMsaa;

            return new SrpStereoQualityRecommendation(
                true,
                activePreset,
                headroom,
                currentRenderScale,
                presetPostFxMask,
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

        float ClampScale(float value) => Math.Max(config.MinRenderScale, Math.Min(config.MaxRenderScale, value));

        void ApplyPreset(SrpStereoQualityPreset preset)
        {
            activePreset = preset;
            window = default;
            msaaReduced = false;
            bool performance = preset == SrpStereoQualityPreset.Performance;
            bool conservative = preset == SrpStereoQualityPreset.Conservative;
            effectiveMinScale = ClampScale(performance ? .50f : conservative ? .75f : .65f);
            effectiveMaxScale = ClampScale(performance ? 1f : conservative ? 1.25f : 1.15f);
            currentRenderScale = ClampScale(performance ? .85f : 1f);
            presetMaxMsaa = performance ? 2 : 4;
            presetPostFxMask = SrpPostFxSafetyMask.DefaultVrComfort;
            if (performance) presetPostFxMask |= SrpPostFxSafetyMask.FilmGrain | SrpPostFxSafetyMask.Bloom;
        }
    }
}
