using System;
using System.Globalization;
using System.Text;

namespace Ugevr
{
    public enum SrpFoveationAggressiveness
    {
        Off = 0,
        Conservative = 1,
        Balanced = 2,
        Aggressive = 3
    }

    public enum SrpFoveationTier
    {
        Disabled = 0,
        Subtle = 1,
        Balanced = 2,
        Aggressive = 3
    }

    public readonly struct SrpStereoFoveationPolicyConfig
    {
        public const string EnvEnableFoveationPolicy = "UGEVR_SRP_FOVEATION_POLICY";
        public const int DefaultEscalateHysteresisFrames = 20;
        public const int DefaultRelaxHysteresisFrames = 60;

        public readonly bool Enabled;
        public readonly SrpFoveationAggressiveness InitialAggressiveness;
        public readonly int EscalateHysteresisFrames;
        public readonly int RelaxHysteresisFrames;

        public SrpStereoFoveationPolicyConfig(
            bool enabled,
            SrpFoveationAggressiveness initialAggressiveness = SrpFoveationAggressiveness.Balanced,
            int escalateHysteresisFrames = DefaultEscalateHysteresisFrames,
            int relaxHysteresisFrames = DefaultRelaxHysteresisFrames)
        {
            Enabled = enabled;
            InitialAggressiveness = IsValidAggressiveness(initialAggressiveness)
                ? initialAggressiveness
                : SrpFoveationAggressiveness.Balanced;
            EscalateHysteresisFrames = escalateHysteresisFrames >= 1
                ? escalateHysteresisFrames
                : DefaultEscalateHysteresisFrames;
            RelaxHysteresisFrames = relaxHysteresisFrames >= 1
                ? relaxHysteresisFrames
                : DefaultRelaxHysteresisFrames;
        }

        public static SrpStereoFoveationPolicyConfig Disabled => new SrpStereoFoveationPolicyConfig(false);

        public static SrpStereoFoveationPolicyConfig Resolve(
            bool configEnabled = false,
            SrpFoveationAggressiveness initialAggressiveness = SrpFoveationAggressiveness.Balanced,
            int escalateHysteresisFrames = DefaultEscalateHysteresisFrames,
            int relaxHysteresisFrames = DefaultRelaxHysteresisFrames,
            Func<string, string> getEnv = null)
        {
            bool enabled = RuntimeSettings.Flag(EnvEnableFoveationPolicy, configEnabled, getEnv);
            return new SrpStereoFoveationPolicyConfig(
                enabled,
                initialAggressiveness,
                escalateHysteresisFrames,
                relaxHysteresisFrames);
        }

        internal static bool IsValidAggressiveness(SrpFoveationAggressiveness mode)
        {
            return mode == SrpFoveationAggressiveness.Off ||
                   mode == SrpFoveationAggressiveness.Conservative ||
                   mode == SrpFoveationAggressiveness.Balanced ||
                   mode == SrpFoveationAggressiveness.Aggressive;
        }
    }

    public readonly struct SrpStereoFoveationDecision
    {
        public readonly bool Enabled;
        public readonly SrpFoveationAggressiveness Aggressiveness;
        public readonly SrpFoveationTier Tier;
        public readonly SrpStereoHeadroomState LastHeadroom;
        public readonly float InnerRadiusNormalized;
        public readonly float MiddleRadiusNormalized;
        public readonly bool TierChanged;

        public SrpStereoFoveationDecision(
            bool enabled,
            SrpFoveationAggressiveness aggressiveness,
            SrpFoveationTier tier,
            SrpStereoHeadroomState lastHeadroom,
            float innerRadiusNormalized,
            float middleRadiusNormalized,
            bool tierChanged)
        {
            Enabled = enabled;
            Aggressiveness = aggressiveness;
            Tier = tier;
            LastHeadroom = lastHeadroom;
            InnerRadiusNormalized = innerRadiusNormalized;
            MiddleRadiusNormalized = middleRadiusNormalized;
            TierChanged = tierChanged;
        }
    }

    public readonly struct SrpStereoFoveationPolicyDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpFoveationAggressiveness Aggressiveness;
        public readonly SrpFoveationTier ActiveTier;
        public readonly SrpStereoHeadroomState LastHeadroom;
        public readonly long TotalEvaluations;
        public readonly long RejectedEvaluations;
        public readonly long Escalations;
        public readonly long Relaxations;
        public readonly long ModeChanges;

        public SrpStereoFoveationPolicyDiagnostics(
            bool enabled,
            SrpFoveationAggressiveness aggressiveness,
            SrpFoveationTier activeTier,
            SrpStereoHeadroomState lastHeadroom,
            long totalEvaluations,
            long rejectedEvaluations,
            long escalations,
            long relaxations,
            long modeChanges)
        {
            Enabled = enabled;
            Aggressiveness = aggressiveness;
            ActiveTier = activeTier;
            LastHeadroom = lastHeadroom;
            TotalEvaluations = totalEvaluations;
            RejectedEvaluations = rejectedEvaluations;
            Escalations = escalations;
            Relaxations = relaxations;
            ModeChanges = modeChanges;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(224);
            sb.Append("SRP_FOVEATION_POLICY enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" mode=").Append(Aggressiveness);
            sb.Append(" tier=").Append(ActiveTier);
            sb.Append(" headroom=").Append(LastHeadroom);
            sb.Append(" evals=").Append(TotalEvaluations.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rejected=").Append(RejectedEvaluations.ToString(CultureInfo.InvariantCulture));
            sb.Append(" escalations=").Append(Escalations.ToString(CultureInfo.InvariantCulture));
            sb.Append(" relaxations=").Append(Relaxations.ToString(CultureInfo.InvariantCulture));
            sb.Append(" modeChanges=").Append(ModeChanges.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc Pillar #2 -> Pillar #3 policy adapter translating
    // SrpStereoQualityRecommendation + user aggressiveness mode into a hysteresis-latched
    // VRS foveation tier (Disabled / Subtle / Balanced / Aggressive).
    public sealed class SrpStereoFoveationPolicyAdapter
    {
        readonly SrpStereoFoveationPolicyConfig config;

        SrpFoveationAggressiveness aggressiveness;
        SrpFoveationTier activeTier;
        SrpFoveationTier minTier;
        SrpFoveationTier maxTier;
        float cachedInnerRadius;
        float cachedMiddleRadius;
        SrpStereoHeadroomState lastHeadroom;
        HeadroomWindow window;
        long totalEvaluations;
        long rejectedEvaluations;
        long escalations;
        long relaxations;
        long modeChanges;

        public SrpStereoFoveationPolicyConfig Config => config;
        public bool Enabled => config.Enabled;
        public SrpFoveationAggressiveness Aggressiveness => aggressiveness;
        public SrpFoveationTier ActiveTier => config.Enabled ? activeTier : SrpFoveationTier.Disabled;

        public static SrpStereoFoveationPolicyAdapter CreateForUnity(SrpStereoFoveationPolicyConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpStereoFoveationPolicyAdapter(config);
        }

        public SrpStereoFoveationPolicyAdapter(SrpStereoFoveationPolicyConfig config)
        {
            this.config = config;
            Reset();
        }

        public bool SetAggressiveness(SrpFoveationAggressiveness mode)
        {
            if (!config.Enabled || !SrpStereoFoveationPolicyConfig.IsValidAggressiveness(mode))
                return false;

            if (aggressiveness == mode)
                return true;

            ApplyMode(mode);
            ++modeChanges;
            return true;
        }

        public void Reset()
        {
            ApplyMode(config.InitialAggressiveness);
            lastHeadroom = config.Enabled ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Disabled;
            totalEvaluations = 0;
            rejectedEvaluations = 0;
            escalations = 0;
            relaxations = 0;
            modeChanges = 0;
        }

        public SrpStereoFoveationDecision GetCurrentDecision() => Decision(false);

        SrpStereoFoveationDecision Decision(bool changed) => new SrpStereoFoveationDecision(
            config.Enabled, aggressiveness, activeTier, lastHeadroom, cachedInnerRadius, cachedMiddleRadius, changed);

        // Evaluates a quality recommendation and updates the hysteresis-latched VRS foveation tier.
        // Returns false (zero tier mutation) when disabled or when recommendation is disabled/invalid.
        public bool Evaluate(
            SrpStereoQualityRecommendation recommendation,
            out SrpStereoFoveationDecision decision)
        {
            return Evaluate(ref recommendation, out decision);
        }

        // Zero-copy ref overload for steady-state hot paths.
        public bool Evaluate(
            ref SrpStereoQualityRecommendation recommendation,
            out SrpStereoFoveationDecision decision)
        {
            if (!config.Enabled)
            {
                decision = GetCurrentDecision();
                return false;
            }

            if (!recommendation.Enabled || !IsValidActiveHeadroom(recommendation.Headroom))
            {
                ++rejectedEvaluations;
                window = default;
                decision = GetCurrentDecision();
                return false;
            }

            ++totalEvaluations;
            lastHeadroom = recommendation.Headroom;
            var previous = activeTier;
            if (aggressiveness != SrpFoveationAggressiveness.Off &&
                window.Ready(lastHeadroom, config.EscalateHysteresisFrames, config.RelaxHysteresisFrames))
            {
                if (lastHeadroom == SrpStereoHeadroomState.OverBudget && activeTier < maxTier)
                {
                    SetActiveTier(activeTier + 1);
                    ++escalations;
                }
                else if (lastHeadroom == SrpStereoHeadroomState.Optimal && activeTier > minTier)
                {
                    SetActiveTier(activeTier - 1);
                    ++relaxations;
                }
            }
            decision = Decision(previous != activeTier);
            return true;
        }

        void ApplyMode(SrpFoveationAggressiveness mode)
        {
            aggressiveness = mode;
            window = default;
            minTier = mode == SrpFoveationAggressiveness.Aggressive ? SrpFoveationTier.Subtle : SrpFoveationTier.Disabled;
            switch (mode)
            {
                case SrpFoveationAggressiveness.Off: maxTier = SrpFoveationTier.Disabled; break;
                case SrpFoveationAggressiveness.Conservative: maxTier = SrpFoveationTier.Subtle; break;
                case SrpFoveationAggressiveness.Aggressive: maxTier = SrpFoveationTier.Aggressive; break;
                default: maxTier = SrpFoveationTier.Balanced; break;
            }
            // Start one step below the ceiling when foveation is enabled.
            SetActiveTier(config.Enabled && maxTier != SrpFoveationTier.Disabled ? maxTier - 1 : SrpFoveationTier.Disabled);
        }

        void SetActiveTier(SrpFoveationTier tier)
        {
            activeTier = tier;
            GetRadiiForTier(tier, out cachedInnerRadius, out cachedMiddleRadius);
        }

        public SrpStereoFoveationPolicyDiagnostics ReadDiagnostics()
        {
            return new SrpStereoFoveationPolicyDiagnostics(
                config.Enabled,
                aggressiveness,
                ActiveTier,
                lastHeadroom,
                totalEvaluations,
                rejectedEvaluations,
                escalations,
                relaxations,
                modeChanges);
        }

        static bool IsValidActiveHeadroom(SrpStereoHeadroomState headroom)
        {
            return (uint)((int)headroom - (int)SrpStereoHeadroomState.Optimal) <=
                   (uint)((int)SrpStereoHeadroomState.OverBudget - (int)SrpStereoHeadroomState.Optimal);
        }

        static void GetRadiiForTier(SrpFoveationTier tier, out float inner, out float middle)
        {
            switch (tier)
            {
                case SrpFoveationTier.Subtle:
                    inner = 0.65f;
                    middle = 0.85f;
                    return;
                case SrpFoveationTier.Balanced:
                    inner = 0.50f;
                    middle = 0.75f;
                    return;
                case SrpFoveationTier.Aggressive:
                    inner = 0.38f;
                    middle = 0.65f;
                    return;
                default:
                    inner = 1.0f;
                    middle = 1.0f;
                    return;
            }
        }
    }
}
