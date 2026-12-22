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
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableFoveationPolicy), configEnabled);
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
        SrpStereoHeadroomState lastHeadroom;
        int overBudgetStreak;
        int optimalStreak;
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
            aggressiveness = config.InitialAggressiveness;
            activeTier = config.Enabled ? GetBaseTier(aggressiveness) : SrpFoveationTier.Disabled;
            lastHeadroom = config.Enabled ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Disabled;
        }

        public bool SetAggressiveness(SrpFoveationAggressiveness mode)
        {
            if (!config.Enabled || !SrpStereoFoveationPolicyConfig.IsValidAggressiveness(mode))
                return false;

            if (aggressiveness == mode)
                return true;

            aggressiveness = mode;
            activeTier = GetBaseTier(mode);
            overBudgetStreak = 0;
            optimalStreak = 0;
            ++modeChanges;
            return true;
        }

        public void Reset()
        {
            aggressiveness = config.InitialAggressiveness;
            activeTier = config.Enabled ? GetBaseTier(aggressiveness) : SrpFoveationTier.Disabled;
            lastHeadroom = config.Enabled ? SrpStereoHeadroomState.Optimal : SrpStereoHeadroomState.Disabled;
            overBudgetStreak = 0;
            optimalStreak = 0;
            totalEvaluations = 0;
            rejectedEvaluations = 0;
            escalations = 0;
            relaxations = 0;
            modeChanges = 0;
        }

        public SrpStereoFoveationDecision GetCurrentDecision()
        {
            if (!config.Enabled)
            {
                return new SrpStereoFoveationDecision(
                    false,
                    aggressiveness,
                    SrpFoveationTier.Disabled,
                    SrpStereoHeadroomState.Disabled,
                    1.0f,
                    1.0f,
                    false);
            }

            float inner;
            float middle;
            GetRadiiForTier(activeTier, out inner, out middle);
            return new SrpStereoFoveationDecision(
                true,
                aggressiveness,
                activeTier,
                lastHeadroom,
                inner,
                middle,
                false);
        }

        // Evaluates a quality recommendation and updates the hysteresis-latched VRS foveation tier.
        // Returns false (zero tier mutation) when disabled or when recommendation is disabled/invalid.
        public bool Evaluate(
            SrpStereoQualityRecommendation recommendation,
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
                overBudgetStreak = 0;
                optimalStreak = 0;
                decision = GetCurrentDecision();
                return false;
            }

            ++totalEvaluations;
            lastHeadroom = recommendation.Headroom;
            bool changed = false;

            if (aggressiveness == SrpFoveationAggressiveness.Off)
            {
                activeTier = SrpFoveationTier.Disabled;
                overBudgetStreak = 0;
                optimalStreak = 0;
            }
            else if (recommendation.Headroom == SrpStereoHeadroomState.OverBudget)
            {
                ++overBudgetStreak;
                optimalStreak = 0;
                if (overBudgetStreak >= config.EscalateHysteresisFrames)
                {
                    overBudgetStreak = 0;
                    SrpFoveationTier maxTier = GetMaxTier(aggressiveness);
                    if (activeTier < maxTier)
                    {
                        activeTier = (SrpFoveationTier)((int)activeTier + 1);
                        ++escalations;
                        changed = true;
                    }
                }
            }
            else if (recommendation.Headroom == SrpStereoHeadroomState.Optimal)
            {
                ++optimalStreak;
                overBudgetStreak = 0;
                if (optimalStreak >= config.RelaxHysteresisFrames)
                {
                    optimalStreak = 0;
                    SrpFoveationTier minTier = GetMinTier(aggressiveness);
                    if (activeTier > minTier)
                    {
                        activeTier = (SrpFoveationTier)((int)activeTier - 1);
                        ++relaxations;
                        changed = true;
                    }
                }
            }
            else
            {
                // Pressured deadband: clear streaks so OverBudget <-> Pressured crossings never oscillate.
                overBudgetStreak = 0;
                optimalStreak = 0;
            }

            float inner;
            float middle;
            GetRadiiForTier(activeTier, out inner, out middle);
            decision = new SrpStereoFoveationDecision(
                true,
                aggressiveness,
                activeTier,
                lastHeadroom,
                inner,
                middle,
                changed);
            return true;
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
            return headroom == SrpStereoHeadroomState.Optimal ||
                   headroom == SrpStereoHeadroomState.Pressured ||
                   headroom == SrpStereoHeadroomState.OverBudget;
        }

        static SrpFoveationTier GetBaseTier(SrpFoveationAggressiveness mode)
        {
            switch (mode)
            {
                case SrpFoveationAggressiveness.Off: return SrpFoveationTier.Disabled;
                case SrpFoveationAggressiveness.Conservative: return SrpFoveationTier.Disabled;
                case SrpFoveationAggressiveness.Aggressive: return SrpFoveationTier.Balanced;
                default: return SrpFoveationTier.Subtle;
            }
        }

        static SrpFoveationTier GetMinTier(SrpFoveationAggressiveness mode)
        {
            switch (mode)
            {
                case SrpFoveationAggressiveness.Aggressive: return SrpFoveationTier.Subtle;
                default: return SrpFoveationTier.Disabled;
            }
        }

        static SrpFoveationTier GetMaxTier(SrpFoveationAggressiveness mode)
        {
            switch (mode)
            {
                case SrpFoveationAggressiveness.Off: return SrpFoveationTier.Disabled;
                case SrpFoveationAggressiveness.Conservative: return SrpFoveationTier.Subtle;
                case SrpFoveationAggressiveness.Aggressive: return SrpFoveationTier.Aggressive;
                default: return SrpFoveationTier.Balanced;
            }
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
