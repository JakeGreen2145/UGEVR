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
            bool enabled = RuntimeSettings.Flag(EnvEnableVrsPolicyBridge, configEnabled, getEnv);
            return new SrpVrsPolicyBridgeConfig(enabled);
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
        public readonly bool EyeTrackingActive;

        public SrpVrsPolicyBridgeDiagnostics(
            bool enabled,
            SrpVrsTierApplyMode applyMode,
            bool hasAppliedTier,
            SrpFoveationTier appliedTier,
            long appliedTransitions,
            long skippedUnchanged,
            long applyFailures,
            long sinkUnavailableCount,
            long rejectedDecisions,
            bool eyeTrackingActive = false)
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
            EyeTrackingActive = eyeTrackingActive;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(256);
            sb.Append("SRP_VRS_POLICY_BRIDGE enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" applyMode=").Append(ApplyMode);
            sb.Append(" eyeTrackingActive=").Append(EyeTrackingActive ? "true" : "false");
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

    internal interface IEyeTrackedVrsSink : ISrpVrsTierSink
    {
        bool EyeTrackingActive { get; }
    }

    // Preserve the public adapter for callers that construct it directly.
    public sealed class D3D12VrsHostTierSink : IEyeTrackedVrsSink
    {
        public D3D12FoveatedVrsRuntimeHost VrsHost { get; }
        public uint ActivePreset => VrsHost?.ActivePolicyPreset ?? 0u;
        public SrpVrsTierApplyMode ApplyMode => SrpVrsTierApplyMode.PresetOnly;
        public bool IsAvailable => VrsHost?.Active == true;
        bool IEyeTrackedVrsSink.EyeTrackingActive => VrsHost?.EyeTrackingActive == true;

        public D3D12VrsHostTierSink(D3D12FoveatedVrsRuntimeHost vrsHost) => VrsHost = vrsHost;

        public bool TryApplyTier(SrpFoveationTier tier, float innerRadius, float middleRadius)
            => VrsHost?.TryApplyPolicyTier((uint)tier) == true;
    }

    public sealed class SrpVrsFoveationPolicyBridge
    {
        readonly SrpVrsPolicyBridgeConfig config;
        readonly ISrpVrsTierSink sink;
        SrpVrsTierApplyMode appliedMode;
        float appliedInner, appliedMiddle;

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
        // Sampling follows each stereo prediction, independently of tier changes.
        public bool EyeTrackingActive => sink is IEyeTrackedVrsSink tracked && tracked.EyeTrackingActive;
        public SrpFoveationTier AppliedTier => hasAppliedTier ? appliedTier : SrpFoveationTier.Disabled;

        public static SrpVrsFoveationPolicyBridge CreateForUnity(
            SrpVrsPolicyBridgeConfig config,
            D3D12FoveatedVrsRuntimeHost vrsHost)
        {
            return CreateForSink(config, vrsHost);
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

        // Cache only what the sink successfully applied. Native preset-only
        // hosts derive their radii from the tier and ignore radius changes.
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

            var mode = sink.ApplyMode;
            if (hasAppliedTier && appliedTier == decision.Tier && appliedMode == mode &&
                (mode == SrpVrsTierApplyMode.PresetOnly ||
                 (appliedInner == decision.InnerRadiusNormalized && appliedMiddle == decision.MiddleRadiusNormalized)))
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
            appliedMode = mode;
            appliedInner = decision.InnerRadiusNormalized;
            appliedMiddle = decision.MiddleRadiusNormalized;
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
                rejectedDecisions,
                EyeTrackingActive);
        }

        static bool IsValidDecision(ref SrpStereoFoveationDecision decision)
        {
            if (!decision.Enabled)
                return false;

            if ((uint)decision.Tier > (uint)SrpFoveationTier.Aggressive)
                return false;

            // Ordered range checks reject NaN, +/-Infinity, out-of-range, and inverted radii.
            float inner = decision.InnerRadiusNormalized;
            float middle = decision.MiddleRadiusNormalized;
            if (!(inner >= 0f && inner <= 1f) ||
                !(middle >= inner && middle <= 1f))
                return false;

            return true;
        }
    }
}
