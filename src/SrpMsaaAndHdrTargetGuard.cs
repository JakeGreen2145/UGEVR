using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    public enum SrpMsaaHdrStatus
    {
        Disabled = 0,
        Ok = 1,
        MsaaSampleCountMismatch = 2,
        HdrFormatMismatch = 3,
        EyePairAsymmetry = 4,
        UnsupportedOrUnavailable = 5
    }

    [Flags]
    public enum SrpMsaaHdrMismatchFlags
    {
        None = 0,
        NullOrUncreatedTarget = 1 << 0,
        PipelineAssetUnavailable = 1 << 1,
        DimensionAsymmetry = 1 << 2,
        MsaaAsymmetry = 1 << 3,
        FormatAsymmetry = 1 << 4,
        MsaaSampleCountMismatch = 1 << 5,
        HdrFormatMismatch = 1 << 6
    }

    public readonly struct SrpMsaaAndHdrTargetGuardConfig
    {
        public const string EnvEnableMsaaGuard = "UGEVR_SRP_MSAA_GUARD";

        public readonly bool Enabled;

        public SrpMsaaAndHdrTargetGuardConfig(bool enabled)
        {
            Enabled = enabled;
        }

        public static SrpMsaaAndHdrTargetGuardConfig Disabled => new SrpMsaaAndHdrTargetGuardConfig(false);

        public static SrpMsaaAndHdrTargetGuardConfig Resolve(
            bool configEnabled = false,
            Func<string, string> getEnv = null)
        {
            bool enabled = RuntimeSettings.Flag(EnvEnableMsaaGuard, configEnabled, getEnv);
            return new SrpMsaaAndHdrTargetGuardConfig(enabled);
        }
    }

    public readonly struct SrpMsaaAndHdrCheckResult
    {
        public readonly SrpMsaaHdrStatus Status;
        public readonly SrpMsaaHdrMismatchFlags Flags;
        public readonly RenderPipelineKind PipelineKind;
        public readonly int PipelineMsaaSamples;
        public readonly bool PipelineHdrEnabled;
        public readonly int LeftMsaaSamples;
        public readonly int RightMsaaSamples;
        public readonly bool LeftIsHdr;
        public readonly bool RightIsHdr;
        public readonly int LeftWidth;
        public readonly int LeftHeight;
        public readonly int RightWidth;
        public readonly int RightHeight;

        public bool IsOk => Status == SrpMsaaHdrStatus.Ok;

        public SrpMsaaAndHdrCheckResult(
            SrpMsaaHdrStatus status,
            SrpMsaaHdrMismatchFlags flags,
            RenderPipelineKind pipelineKind,
            int pipelineMsaaSamples,
            bool pipelineHdrEnabled,
            int leftMsaaSamples,
            int rightMsaaSamples,
            bool leftIsHdr,
            bool rightIsHdr,
            int leftWidth,
            int leftHeight,
            int rightWidth,
            int rightHeight)
        {
            Status = status;
            Flags = flags;
            PipelineKind = pipelineKind;
            PipelineMsaaSamples = pipelineMsaaSamples;
            PipelineHdrEnabled = pipelineHdrEnabled;
            LeftMsaaSamples = leftMsaaSamples;
            RightMsaaSamples = rightMsaaSamples;
            LeftIsHdr = leftIsHdr;
            RightIsHdr = rightIsHdr;
            LeftWidth = leftWidth;
            LeftHeight = leftHeight;
            RightWidth = rightWidth;
            RightHeight = rightHeight;
        }
    }

    public readonly struct SrpMsaaAndHdrDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpMsaaHdrStatus LastStatus;
        public readonly SrpMsaaHdrMismatchFlags LastFlags;
        public readonly RenderPipelineKind LastPipelineKind;
        public readonly int LastPipelineMsaaSamples;
        public readonly bool LastPipelineHdrEnabled;
        public readonly long TotalChecks;
        public readonly long OkCount;
        public readonly long MsaaMismatchCount;
        public readonly long HdrMismatchCount;
        public readonly long EyePairAsymmetryCount;
        public readonly long UnavailableCount;
        public readonly long TypeCacheMisses;

        public SrpMsaaAndHdrDiagnostics(
            bool enabled,
            SrpMsaaHdrStatus lastStatus,
            SrpMsaaHdrMismatchFlags lastFlags,
            RenderPipelineKind lastPipelineKind,
            int lastPipelineMsaaSamples,
            bool lastPipelineHdrEnabled,
            long totalChecks,
            long okCount,
            long msaaMismatchCount,
            long hdrMismatchCount,
            long eyePairAsymmetryCount,
            long unavailableCount,
            long typeCacheMisses)
        {
            Enabled = enabled;
            LastStatus = lastStatus;
            LastFlags = lastFlags;
            LastPipelineKind = lastPipelineKind;
            LastPipelineMsaaSamples = lastPipelineMsaaSamples;
            LastPipelineHdrEnabled = lastPipelineHdrEnabled;
            TotalChecks = totalChecks;
            OkCount = okCount;
            MsaaMismatchCount = msaaMismatchCount;
            HdrMismatchCount = hdrMismatchCount;
            EyePairAsymmetryCount = eyePairAsymmetryCount;
            UnavailableCount = unavailableCount;
            TypeCacheMisses = typeCacheMisses;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(224);
            sb.Append("SRP_MSAA_HDR_GUARD enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" status=").Append(LastStatus);
            sb.Append(" flags=").Append(LastFlags);
            sb.Append(" pipeline=").Append(LastPipelineKind);
            sb.Append(" pipeMsaa=").Append(LastPipelineMsaaSamples.ToString(CultureInfo.InvariantCulture));
            sb.Append(" pipeHdr=").Append(LastPipelineHdrEnabled ? "true" : "false");
            sb.Append(" checks=").Append(TotalChecks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" ok=").Append(OkCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" msaaMismatches=").Append(MsaaMismatchCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" hdrMismatches=").Append(HdrMismatchCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" asymmetries=").Append(EyePairAsymmetryCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" unavailable=").Append(UnavailableCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cacheMisses=").Append(TypeCacheMisses.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc-steady-state guard validating the active URP/HDRP RenderPipelineAsset's
    // MSAA sample count and HDR setting against stereo Left/Right RenderTexture targets.
    // Uses a bounded CLR Type -> compiled DynamicMethod accessor cache (zero retained Unity
    // object references, zero per-frame reflection, zero GetNativeTexturePtr() calls).
    public sealed class SrpMsaaAndHdrTargetGuard
    {
        const int TypeCacheCapacity = 8;

        static readonly Func<object> DefaultPipelineAssetProvider =
            UnityPipelineAccess.GetPipeline ?? (() => null);

        readonly SrpMsaaAndHdrTargetGuardConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly SrpBindingCache<SrpTargetBinding> typeCache =
            new SrpBindingCache<SrpTargetBinding>(TypeCacheCapacity, SrpTargetBinding.Targets);

        SrpMsaaHdrStatus lastStatus;
        SrpMsaaHdrMismatchFlags lastFlags;
        RenderPipelineKind lastPipelineKind;
        int lastPipelineMsaaSamples;
        bool lastPipelineHdrEnabled;

        long totalChecks;
        long okCount;
        long msaaMismatchCount;
        long hdrMismatchCount;
        long eyePairAsymmetryCount;
        long unavailableCount;

        public SrpMsaaAndHdrTargetGuardConfig Config => config;
        public bool Enabled => config.Enabled;
        internal long FailedChecks => totalChecks - okCount;

        public static SrpMsaaAndHdrTargetGuard CreateForUnity(SrpMsaaAndHdrTargetGuardConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpMsaaAndHdrTargetGuard(config, DefaultPipelineAssetProvider);
        }

        public SrpMsaaAndHdrTargetGuard(
            SrpMsaaAndHdrTargetGuardConfig config,
            Func<object> getActivePipelineAsset = null)
        {
            this.config = config;
            this.getActivePipelineAsset = getActivePipelineAsset ?? DefaultPipelineAssetProvider;
        }

        public void ResetStats()
        {
            lastStatus = config.Enabled ? SrpMsaaHdrStatus.Ok : SrpMsaaHdrStatus.Disabled;
            lastFlags = SrpMsaaHdrMismatchFlags.None;
            lastPipelineKind = RenderPipelineKind.BuiltIn;
            lastPipelineMsaaSamples = 0;
            lastPipelineHdrEnabled = false;
            totalChecks = 0;
            okCount = 0;
            msaaMismatchCount = 0;
            hdrMismatchCount = 0;
            eyePairAsymmetryCount = 0;
            unavailableCount = 0;
            typeCache.Misses = 0;
        }

        public SrpMsaaAndHdrDiagnostics ReadDiagnostics()
        {
            return new SrpMsaaAndHdrDiagnostics(
                config.Enabled,
                config.Enabled ? lastStatus : SrpMsaaHdrStatus.Disabled,
                lastFlags,
                lastPipelineKind,
                lastPipelineMsaaSamples,
                lastPipelineHdrEnabled,
                totalChecks,
                okCount,
                msaaMismatchCount,
                hdrMismatchCount,
                eyePairAsymmetryCount,
                unavailableCount,
                typeCache.Misses);
        }

        // Validates Left/Right stereo RenderTextures against the active SRP RenderPipelineAsset.
        // Never calls GetNativeTexturePtr(), never retains Unity object references, and allocates 0 B
        // in steady state once the pipeline asset's Type is cached.
        public SrpMsaaAndHdrCheckResult CheckTargets(RenderTexture leftEye, RenderTexture rightEye) =>
            Enabled ? CheckTargets(leftEye, rightEye, ReadPipeline()) : default;

        object ReadPipeline()
        {
            try { return getActivePipelineAsset(); }
            catch { return null; }
        }

        public SrpMsaaAndHdrCheckResult CheckTargets(RenderTexture leftEye, RenderTexture rightEye, object pipelineAsset) =>
            Enabled ? CheckTargets(SrpEyeTargetParityValidator.Describe(leftEye),
                SrpEyeTargetParityValidator.Describe(rightEye), pipelineAsset) : default;

        internal SrpMsaaAndHdrCheckResult CheckTargets(in SrpEyeTargetParityResult pair) =>
            Enabled ? CheckTargets(pair.Left, pair.Right, ReadPipeline()) : default;

        SrpMsaaAndHdrCheckResult CheckTargets(
            in SrpEyeTargetDescriptor left, in SrpEyeTargetDescriptor right, object pipelineAsset)
        {
            ++totalChecks;
            if (!left.IsCreated || !right.IsCreated)
                return RecordResult(SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.NullOrUncreatedTarget, RenderPipelineKind.BuiltIn,
                    0, false, default, default);

            if (pipelineAsset == null)
                return RecordResult(SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable, RenderPipelineKind.BuiltIn,
                    0, false, left, right);

            ref SrpTargetBinding binding = ref typeCache.Get(pipelineAsset.GetType());

            if (!binding.TryRead(pipelineAsset, out var settings) || !binding.TryGetHdr(settings.Hdr, out bool pipeHdr))
                return RecordResult(
                    SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable,
                    binding.Kind,
                    0, false, left, right);

            int pipeMsaa = Math.Max(1, settings.Msaa);

            SrpMsaaHdrMismatchFlags flags = SrpMsaaHdrMismatchFlags.None;

            if (!left.ValidDimensions || !left.SameSize(right))
                flags |= SrpMsaaHdrMismatchFlags.DimensionAsymmetry;

            if (!left.SameSamples(right))
                flags |= SrpMsaaHdrMismatchFlags.MsaaAsymmetry;

            if (left.FormatCode != right.FormatCode || left.IsHdrFormat != right.IsHdrFormat)
                flags |= SrpMsaaHdrMismatchFlags.FormatAsymmetry;

            if (left.AntiAliasing != pipeMsaa || right.AntiAliasing != pipeMsaa)
                flags |= SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch;

            if (pipeHdr != left.IsHdrFormat || pipeHdr != right.IsHdrFormat)
                flags |= SrpMsaaHdrMismatchFlags.HdrFormatMismatch;

            const SrpMsaaHdrMismatchFlags asymmetric = SrpMsaaHdrMismatchFlags.DimensionAsymmetry |
                SrpMsaaHdrMismatchFlags.MsaaAsymmetry | SrpMsaaHdrMismatchFlags.FormatAsymmetry;
            var status = (flags & asymmetric) != 0 ? SrpMsaaHdrStatus.EyePairAsymmetry :
                (flags & SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch) != 0 ? SrpMsaaHdrStatus.MsaaSampleCountMismatch :
                (flags & SrpMsaaHdrMismatchFlags.HdrFormatMismatch) != 0 ? SrpMsaaHdrStatus.HdrFormatMismatch :
                SrpMsaaHdrStatus.Ok;
            return RecordResult(status, flags, binding.Kind, pipeMsaa, pipeHdr, left, right);
        }

        SrpMsaaAndHdrCheckResult RecordResult(
            SrpMsaaHdrStatus status,
            SrpMsaaHdrMismatchFlags flags,
            RenderPipelineKind kind,
            int pipeMsaa,
            bool pipeHdr,
            in SrpEyeTargetDescriptor left,
            in SrpEyeTargetDescriptor right)
        {
            lastStatus = status;
            lastFlags = flags;
            lastPipelineKind = kind;
            lastPipelineMsaaSamples = pipeMsaa;
            lastPipelineHdrEnabled = pipeHdr;

            switch (status)
            {
                case SrpMsaaHdrStatus.Ok:
                    ++okCount;
                    break;
                case SrpMsaaHdrStatus.MsaaSampleCountMismatch:
                    ++msaaMismatchCount;
                    break;
                case SrpMsaaHdrStatus.HdrFormatMismatch:
                    ++hdrMismatchCount;
                    break;
                case SrpMsaaHdrStatus.EyePairAsymmetry:
                    ++eyePairAsymmetryCount;
                    break;
                case SrpMsaaHdrStatus.UnsupportedOrUnavailable:
                    ++unavailableCount;
                    break;
            }

            return new SrpMsaaAndHdrCheckResult(
                status, flags, kind, pipeMsaa, pipeHdr,
                left.AntiAliasing, right.AntiAliasing, left.IsHdrFormat, right.IsHdrFormat,
                left.Width, left.Height, right.Width, right.Height);
        }
    }
}
