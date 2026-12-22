using System;
using System.Globalization;
using System.Text;

namespace Ugevr
{
    public readonly struct SrpVrsPolicyBridgeConfig
    {
        public const string EnvEnableVrsPolicyBridge = "UGEVR_SRP_VRS_POLICY_BRIDGE";

        public readonly bool Enabled;

        public SrpVrsPolicyBridgeConfig(bool enabled)
        {
            Enabled = enabled;
        }

        public static SrpVrsPolicyBridgeConfig Disabled => new SrpVrsPolicyBridgeConfig(false);

        public static SrpVrsPolicyBridgeConfig Resolve(
            bool configEnabled = false,
            Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableVrsPolicyBridge), configEnabled);
            return new SrpVrsPolicyBridgeConfig(enabled);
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

    public enum SrpVrsTierApplyMode
    {
        PresetOnly = 0,
        PresetAndRadii = 1
    }

    public readonly struct SrpVrsPolicyBridgeDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpVrsTierApplyMode ApplyMode;
        public readonly bool HasAppliedTier;
        public readonly SrpFoveationTier AppliedTier;
        public readonly long AppliedTransitions;
        public readonly long SkippedUnchanged;
        public readonly long ApplyFailures;
        public readonly long SinkUnavailableCount;
        public readonly long RejectedDecisions;

        public SrpVrsPolicyBridgeDiagnostics(
            bool enabled,
            SrpVrsTierApplyMode applyMode,
            bool hasAppliedTier,
            SrpFoveationTier appliedTier,
            long appliedTransitions,
            long skippedUnchanged,
            long applyFailures,
            long sinkUnavailableCount,
            long rejectedDecisions)
        {
            Enabled = enabled;
            ApplyMode = applyMode;
            HasAppliedTier = hasAppliedTier;
            AppliedTier = appliedTier;
            AppliedTransitions = appliedTransitions;
            SkippedUnchanged = skippedUnchanged;
            ApplyFailures = applyFailures;
            SinkUnavailableCount = sinkUnavailableCount;
            RejectedDecisions = rejectedDecisions;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(256);
            sb.Append("SRP_VRS_POLICY_BRIDGE enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" applyMode=").Append(ApplyMode);
            sb.Append(" hasApplied=").Append(HasAppliedTier ? "true" : "false");
            sb.Append(" tier=").Append(AppliedTier);
            sb.Append(" applied=").Append(AppliedTransitions.ToString(CultureInfo.InvariantCulture));
            sb.Append(" skipped=").Append(SkippedUnchanged.ToString(CultureInfo.InvariantCulture));
            sb.Append(" failures=").Append(ApplyFailures.ToString(CultureInfo.InvariantCulture));
            sb.Append(" unavailable=").Append(SinkUnavailableCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" rejected=").Append(RejectedDecisions.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Zero-alloc steady-state sink contract receiving VRS foveation tier transitions.
    public interface ISrpVrsTierSink
    {
        bool IsAvailable { get; }
        SrpVrsTierApplyMode ApplyMode { get; }
        bool TryApplyTier(SrpFoveationTier tier, float innerRadiusNormalized, float middleRadiusNormalized);
    }

    // Production ISrpVrsTierSink adapter wrapping D3D12FoveatedVrsRuntimeHost.
    // Explicit preset-only contract (ApplyMode == PresetOnly): native UgevrD3D12FoveatedVrs
    // ABI v1 selects shading-rate radii internally from D3D12VrsInitConfig.Preset, so this sink
    // forwards SrpFoveationTier (Disabled=0, Subtle=1, Balanced=2, Aggressive=3) via
    // TryApplyPolicyTier() and does not store or claim custom policy radii.
    public sealed class D3D12VrsHostTierSink : ISrpVrsTierSink
    {
        readonly D3D12FoveatedVrsRuntimeHost vrsHost;

        public D3D12FoveatedVrsRuntimeHost VrsHost => vrsHost;
        public uint ActivePreset => vrsHost != null ? vrsHost.ActivePolicyPreset : 0u;
        public SrpVrsTierApplyMode ApplyMode => SrpVrsTierApplyMode.PresetOnly;

        public bool IsAvailable =>
            vrsHost != null && vrsHost.Active && !vrsHost.Draining && !vrsHost.Stopped;

        public D3D12VrsHostTierSink(D3D12FoveatedVrsRuntimeHost vrsHost)
        {
            this.vrsHost = vrsHost;
        }

        public bool TryApplyTier(SrpFoveationTier tier, float innerRadius, float middleRadius)
        {
            if (!IsAvailable)
                return false;

            return vrsHost.TryApplyPolicyTier((uint)tier);
        }
    }

    // Opt-in, zero-alloc Pillar #2 -> Pillar #3 bridge connecting SrpStereoFoveationDecision
    // to D3D12FoveatedVrsRuntimeHost (or an injectable ISrpVrsTierSink).
    // Applies tier transitions ONLY when the tier actually changes, fails closed without
    // latching failed tiers (so the next frame retries cleanly), and resets applied-tier
    // tracking on Reset() or sink disconnect.
    public sealed class SrpVrsFoveationPolicyBridge
    {
        readonly SrpVrsPolicyBridgeConfig config;
        readonly ISrpVrsTierSink sink;

        bool hasAppliedTier;
        SrpFoveationTier appliedTier;
        long appliedTransitions;
        long skippedUnchanged;
        long applyFailures;
        long sinkUnavailableCount;
        long rejectedDecisions;

        public SrpVrsPolicyBridgeConfig Config => config;
        public bool Enabled => config.Enabled;
        public bool HasAppliedTier => hasAppliedTier;
        public SrpFoveationTier AppliedTier => hasAppliedTier ? appliedTier : SrpFoveationTier.Disabled;

        public static SrpVrsFoveationPolicyBridge CreateForUnity(
            SrpVrsPolicyBridgeConfig config,
            D3D12FoveatedVrsRuntimeHost vrsHost)
        {
            if (!config.Enabled || vrsHost == null)
                return null;
            return new SrpVrsFoveationPolicyBridge(config, new D3D12VrsHostTierSink(vrsHost));
        }

        public static SrpVrsFoveationPolicyBridge CreateForSink(
            SrpVrsPolicyBridgeConfig config,
            ISrpVrsTierSink sink)
        {
            if (!config.Enabled || sink == null)
                return null;
            return new SrpVrsFoveationPolicyBridge(config, sink);
        }

        public SrpVrsFoveationPolicyBridge(
            SrpVrsPolicyBridgeConfig config,
            ISrpVrsTierSink sink)
        {
            this.config = config;
            this.sink = sink;
        }

        public void Reset()
        {
            hasAppliedTier = false;
            appliedTier = SrpFoveationTier.Disabled;
            appliedTransitions = 0;
            skippedUnchanged = 0;
            applyFailures = 0;
            sinkUnavailableCount = 0;
            rejectedDecisions = 0;
        }

        // Applies a foveation policy decision to the VRS sink only when the tier changes.
        // Returns true if the target tier is active (newly applied or already applied);
        // returns false fail-closed when disabled, decision is invalid, or sink fails/disconnects.
        public bool ApplyDecision(ref SrpStereoFoveationDecision decision)
        {
            if (!config.Enabled)
                return false;

            if (!IsValidDecision(ref decision))
            {
                ++rejectedDecisions;
                return false;
            }

            if (sink == null || !sink.IsAvailable)
            {
                hasAppliedTier = false;
                appliedTier = SrpFoveationTier.Disabled;
                ++sinkUnavailableCount;
                return false;
            }

            if (hasAppliedTier && appliedTier == decision.Tier)
            {
                ++skippedUnchanged;
                return true;
            }

            bool applied;
            try
            {
                applied = sink.TryApplyTier(
                    decision.Tier,
                    decision.InnerRadiusNormalized,
                    decision.MiddleRadiusNormalized);
            }
            catch
            {
                applied = false;
            }

            if (!applied)
            {
                ++applyFailures;
                return false;
            }

            hasAppliedTier = true;
            appliedTier = decision.Tier;
            ++appliedTransitions;
            return true;
        }

        public SrpVrsPolicyBridgeDiagnostics ReadDiagnostics()
        {
            return new SrpVrsPolicyBridgeDiagnostics(
                config.Enabled,
                sink != null ? sink.ApplyMode : SrpVrsTierApplyMode.PresetOnly,
                hasAppliedTier,
                AppliedTier,
                appliedTransitions,
                skippedUnchanged,
                applyFailures,
                sinkUnavailableCount,
                rejectedDecisions);
        }

        static bool IsValidDecision(ref SrpStereoFoveationDecision decision)
        {
            if (!decision.Enabled)
                return false;

            if (decision.Tier != SrpFoveationTier.Disabled &&
                decision.Tier != SrpFoveationTier.Subtle &&
                decision.Tier != SrpFoveationTier.Balanced &&
                decision.Tier != SrpFoveationTier.Aggressive)
                return false;

            if (float.IsNaN(decision.InnerRadiusNormalized) || float.IsInfinity(decision.InnerRadiusNormalized) ||
                float.IsNaN(decision.MiddleRadiusNormalized) || float.IsInfinity(decision.MiddleRadiusNormalized))
                return false;

            if (decision.InnerRadiusNormalized < 0f || decision.InnerRadiusNormalized > 1f ||
                decision.MiddleRadiusNormalized < 0f || decision.MiddleRadiusNormalized > 1f ||
                decision.InnerRadiusNormalized > decision.MiddleRadiusNormalized)
                return false;

            return true;
        }
    }
}
