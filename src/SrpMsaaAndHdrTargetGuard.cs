using System;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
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
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableMsaaGuard), configEnabled);
            return new SrpMsaaAndHdrTargetGuardConfig(enabled);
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

        delegate void PipelineSettingsReader(object asset, out int msaaSampleCount, out int hdrFlagOrColorBuffer);

        struct PipelineTypeBinding
        {
            public Type AssetType;
            public RenderPipelineKind Kind;
            public PipelineSettingsReader ReadSettings;
            public ulong RecognizedHdrColorBufferMask;
            public int[] RecognizedHdrColorBufferValues;
            public bool UsesColorBufferFormat;
        }

        struct ResolvedMember
        {
            public MethodInfo GetMethod;
            public FieldInfo Field;
            public Type MemberType;
            public bool IsNested;
            public bool Found => GetMethod != null || Field != null;
        }

        static readonly Func<object> DefaultPipelineAssetProvider =
            UnityPipelineAccess.GetPipeline ?? (() => null);
        static readonly Func<RenderTexture, int> GetAntiAliasingDelegate =
            BindRenderTextureIntGetter("antiAliasing", 1);
        static readonly int[] HdrFormatCodes = BuildHdrFormatCodes();
        static readonly ulong HdrFormatMask = BuildHdrFormatMask(HdrFormatCodes);
        static readonly bool HasHighHdrFormatCodes = CheckHighHdrFormatCodes(HdrFormatCodes);

        readonly SrpMsaaAndHdrTargetGuardConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly PipelineTypeBinding[] typeCache = new PipelineTypeBinding[TypeCacheCapacity];
        int typeCacheCount;
        int lastHitSlot = -1;
        int nextEvictSlot;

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
        long typeCacheMisses;

        public SrpMsaaAndHdrTargetGuardConfig Config => config;
        public bool Enabled => config.Enabled;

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
            typeCacheMisses = 0;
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
                typeCacheMisses);
        }

        // Validates Left/Right stereo RenderTextures against the active SRP RenderPipelineAsset.
        // Never calls GetNativeTexturePtr(), never retains Unity object references, and allocates 0 B
        // in steady state once the pipeline asset's Type is cached.
        public SrpMsaaAndHdrCheckResult CheckTargets(RenderTexture leftEye, RenderTexture rightEye)
        {
            if (!config.Enabled)
            {
                return new SrpMsaaAndHdrCheckResult(
                    SrpMsaaHdrStatus.Disabled,
                    SrpMsaaHdrMismatchFlags.None,
                    RenderPipelineKind.BuiltIn,
                    0, false, 0, 0, false, false, 0, 0, 0, 0);
            }

            object pipelineAsset = null;
            try { pipelineAsset = getActivePipelineAsset(); }
            catch { pipelineAsset = null; }

            return CheckTargets(leftEye, rightEye, pipelineAsset);
        }

        public SrpMsaaAndHdrCheckResult CheckTargets(
            RenderTexture leftEye,
            RenderTexture rightEye,
            object pipelineAsset)
        {
            if (!config.Enabled)
            {
                return new SrpMsaaAndHdrCheckResult(
                    SrpMsaaHdrStatus.Disabled,
                    SrpMsaaHdrMismatchFlags.None,
                    RenderPipelineKind.BuiltIn,
                    0, false, 0, 0, false, false, 0, 0, 0, 0);
            }

            ++totalChecks;

            if (leftEye == null || rightEye == null || !leftEye.IsCreated() || !rightEye.IsCreated())
            {
                return RecordResult(
                    SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.NullOrUncreatedTarget,
                    RenderPipelineKind.BuiltIn,
                    0, false, 0, 0, false, false, 0, 0, 0, 0);
            }

            int lw = leftEye.width;
            int lh = leftEye.height;
            int rw = rightEye.width;
            int rh = rightEye.height;
            int laa = GetAntiAliasingDelegate(leftEye);
            int raa = GetAntiAliasingDelegate(rightEye);
            int lfmt = (int)leftEye.format;
            int rfmt = (int)rightEye.format;
            bool lhdr = IsHdrFormatCode(lfmt);
            bool rhdr = rfmt == lfmt ? lhdr : IsHdrFormatCode(rfmt);

            if (pipelineAsset == null)
            {
                return RecordResult(
                    SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable,
                    RenderPipelineKind.BuiltIn,
                    0, false, laa, raa, lhdr, rhdr, lw, lh, rw, rh);
            }

            int slot = ResolveTypeBindingSlot(pipelineAsset.GetType());
            ref PipelineTypeBinding binding = ref typeCache[slot];

            if (binding.ReadSettings == null)
            {
                return RecordResult(
                    SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable,
                    binding.Kind,
                    0, false, laa, raa, lhdr, rhdr, lw, lh, rw, rh);
            }

            int pipeMsaa;
            bool pipeHdr;
            try
            {
                int rawHdr;
                binding.ReadSettings(pipelineAsset, out pipeMsaa, out rawHdr);
                if (!binding.UsesColorBufferFormat)
                {
                    pipeHdr = rawHdr != 0;
                }
                else
                {
                    if (!IsRecognizedHdrColorBuffer(ref binding, rawHdr))
                    {
                        return RecordResult(
                            SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                            SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable,
                            binding.Kind,
                            0, false, laa, raa, lhdr, rhdr, lw, lh, rw, rh);
                    }
                    pipeHdr = true;
                }
            }
            catch
            {
                return RecordResult(
                    SrpMsaaHdrStatus.UnsupportedOrUnavailable,
                    SrpMsaaHdrMismatchFlags.PipelineAssetUnavailable,
                    binding.Kind,
                    0, false, laa, raa, lhdr, rhdr, lw, lh, rw, rh);
            }

            if (pipeMsaa < 1)
                pipeMsaa = 1;

            SrpMsaaHdrMismatchFlags flags = SrpMsaaHdrMismatchFlags.None;

            if (lw <= 0 || lh <= 0 || rw <= 0 || rh <= 0 || lw != rw || lh != rh)
                flags |= SrpMsaaHdrMismatchFlags.DimensionAsymmetry;

            if (laa < 1 || raa < 1 || laa != raa)
                flags |= SrpMsaaHdrMismatchFlags.MsaaAsymmetry;

            if (lfmt != rfmt || lhdr != rhdr)
                flags |= SrpMsaaHdrMismatchFlags.FormatAsymmetry;

            if (laa != pipeMsaa || raa != pipeMsaa)
                flags |= SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch;

            if (pipeHdr != lhdr || pipeHdr != rhdr)
                flags |= SrpMsaaHdrMismatchFlags.HdrFormatMismatch;

            SrpMsaaHdrStatus status;
            if ((flags & (SrpMsaaHdrMismatchFlags.DimensionAsymmetry |
                          SrpMsaaHdrMismatchFlags.MsaaAsymmetry |
                          SrpMsaaHdrMismatchFlags.FormatAsymmetry)) != 0)
            {
                status = SrpMsaaHdrStatus.EyePairAsymmetry;
            }
            else if ((flags & SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch) != 0)
            {
                status = SrpMsaaHdrStatus.MsaaSampleCountMismatch;
            }
            else if ((flags & SrpMsaaHdrMismatchFlags.HdrFormatMismatch) != 0)
            {
                status = SrpMsaaHdrStatus.HdrFormatMismatch;
            }
            else
            {
                status = SrpMsaaHdrStatus.Ok;
            }

            return RecordResult(
                status, flags, binding.Kind, pipeMsaa, pipeHdr,
                laa, raa, lhdr, rhdr, lw, lh, rw, rh);
        }

        SrpMsaaAndHdrCheckResult RecordResult(
            SrpMsaaHdrStatus status,
            SrpMsaaHdrMismatchFlags flags,
            RenderPipelineKind kind,
            int pipeMsaa,
            bool pipeHdr,
            int laa,
            int raa,
            bool lhdr,
            bool rhdr,
            int lw,
            int lh,
            int rw,
            int rh)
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
                laa, raa, lhdr, rhdr, lw, lh, rw, rh);
        }

        int ResolveTypeBindingSlot(Type assetType)
        {
            if (lastHitSlot >= 0 && lastHitSlot < typeCacheCount &&
                ReferenceEquals(typeCache[lastHitSlot].AssetType, assetType))
                return lastHitSlot;

            for (int i = 0; i < typeCacheCount; ++i)
            {
                if (ReferenceEquals(typeCache[i].AssetType, assetType))
                {
                    lastHitSlot = i;
                    return i;
                }
            }

            ++typeCacheMisses;
            int slot;
            if (typeCacheCount < TypeCacheCapacity)
            {
                slot = typeCacheCount++;
            }
            else
            {
                slot = nextEvictSlot;
                nextEvictSlot = (nextEvictSlot + 1) % TypeCacheCapacity;
            }

            typeCache[slot] = BuildTypeBinding(assetType);
            lastHitSlot = slot;
            return slot;
        }

        static PipelineTypeBinding BuildTypeBinding(Type assetType)
        {
            var asmName = assetType.Assembly != null ? assetType.Assembly.GetName().Name : null;
            var kind = SrpPipelineClassifier.ClassifyTypeName(assetType.FullName, asmName);

            ResolvedMember msaaMember = ResolveIntOrEnumMember(assetType, "msaaSampleCount", false);
            ResolvedMember hdrMember = ResolveBoolMember(assetType, "supportsHDR", false);
            bool usesColorBufferFormat = false;
            ulong recognizedColorBufMask = 0UL;
            int[] recognizedColorBufValues = null;

            MethodInfo outerGet = null;
            FieldInfo outerField = null;
            Type settingsType = null;

            // HDRP stores MSAA/HDR configuration under currentPlatformRenderPipelineSettings
            if (!msaaMember.Found || !hdrMember.Found)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                var settingsProp = assetType.GetProperty("currentPlatformRenderPipelineSettings", flags);
                var settingsField = settingsProp == null ? assetType.GetField("currentPlatformRenderPipelineSettings", flags) : null;
                if (settingsProp != null && settingsProp.CanRead)
                {
                    var gm = settingsProp.GetGetMethod(false);
                    if (gm != null && !gm.IsStatic)
                    {
                        outerGet = gm;
                        settingsType = settingsProp.PropertyType;
                    }
                }
                else if (settingsField != null)
                {
                    outerField = settingsField;
                    settingsType = settingsField.FieldType;
                }

                if (settingsType != null)
                {
                    if (!msaaMember.Found)
                        msaaMember = ResolveIntOrEnumMember(settingsType, "msaaSampleCount", true);
                    if (!hdrMember.Found)
                        hdrMember = ResolveBoolMember(settingsType, "supportsHDR", true);
                    if (!hdrMember.Found)
                    {
                        ResolvedMember colorBufMember = ResolveIntOrEnumMember(settingsType, "colorBufferFormat", true);
                        if (colorBufMember.Found && colorBufMember.MemberType != null && colorBufMember.MemberType.IsEnum)
                        {
                            if (TryBuildRecognizedHdrColorBufferSet(colorBufMember.MemberType, out recognizedColorBufMask, out recognizedColorBufValues))
                            {
                                hdrMember = colorBufMember;
                                usesColorBufferFormat = true;
                            }
                        }
                    }
                }
            }

            PipelineSettingsReader reader = null;
            if (!assetType.IsValueType && msaaMember.Found && hdrMember.Found)
            {
                reader = CompileCombinedSettingsReader(
                    assetType,
                    outerGet,
                    outerField,
                    settingsType,
                    ref msaaMember,
                    ref hdrMember);
            }

            return new PipelineTypeBinding
            {
                AssetType = assetType,
                Kind = kind,
                ReadSettings = reader,
                RecognizedHdrColorBufferMask = recognizedColorBufMask,
                RecognizedHdrColorBufferValues = recognizedColorBufValues,
                UsesColorBufferFormat = usesColorBufferFormat
            };
        }

        static bool IsRecognizedHdrColorBuffer(ref PipelineTypeBinding binding, int value)
        {
            if ((uint)value < 64u)
                return (binding.RecognizedHdrColorBufferMask & (1UL << value)) != 0UL;
            var arr = binding.RecognizedHdrColorBufferValues;
            if (arr == null) return false;
            for (int i = 0; i < arr.Length; ++i)
            {
                if (arr[i] == value)
                    return true;
            }
            return false;
        }

        static bool TryBuildRecognizedHdrColorBufferSet(
            Type enumType,
            out ulong mask,
            out int[] highValues)
        {
            mask = 0UL;
            highValues = null;
            var names = new[]
            {
                "R11G11B10",
                "R16G16B16A16",
                "R11G11B10Float",
                "R16G16B16A16Float"
            };
            int foundCount = 0;
            int highCount = 0;
            int[] scratchHigh = null;
            for (int i = 0; i < names.Length; ++i)
            {
                try
                {
                    if (!Enum.IsDefined(enumType, names[i]))
                        continue;
                    int val = Convert.ToInt32(Enum.Parse(enumType, names[i]));
                    ++foundCount;
                    if ((uint)val < 64u)
                    {
                        mask |= (1UL << val);
                    }
                    else
                    {
                        if (scratchHigh == null) scratchHigh = new int[names.Length];
                        scratchHigh[highCount++] = val;
                    }
                }
                catch { }
            }
            if (highCount > 0)
            {
                highValues = new int[highCount];
                for (int i = 0; i < highCount; ++i)
                    highValues[i] = scratchHigh[i];
            }
            return foundCount > 0;
        }

        static ResolvedMember ResolveIntOrEnumMember(Type type, string name, bool isNested)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.CanRead)
                {
                    var pt = prop.PropertyType;
                    if (pt == typeof(int) || pt.IsEnum)
                    {
                        var gm = prop.GetGetMethod(false);
                        if (gm != null && !gm.IsStatic)
                        {
                            return new ResolvedMember
                            {
                                GetMethod = gm,
                                MemberType = pt,
                                IsNested = isNested
                            };
                        }
                    }
                }
                var field = type.GetField(name, flags);
                if (field != null && (field.FieldType == typeof(int) || field.FieldType.IsEnum))
                {
                    return new ResolvedMember
                    {
                        Field = field,
                        MemberType = field.FieldType,
                        IsNested = isNested
                    };
                }
            }
            catch { }
            return default(ResolvedMember);
        }

        static ResolvedMember ResolveBoolMember(Type type, string name, bool isNested)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.PropertyType == typeof(bool) && prop.CanRead)
                {
                    var gm = prop.GetGetMethod(false);
                    if (gm != null && !gm.IsStatic)
                    {
                        return new ResolvedMember
                        {
                            GetMethod = gm,
                            MemberType = typeof(bool),
                            IsNested = isNested
                        };
                    }
                }
                var field = type.GetField(name, flags);
                if (field != null && field.FieldType == typeof(bool))
                {
                    return new ResolvedMember
                    {
                        Field = field,
                        MemberType = typeof(bool),
                        IsNested = isNested
                    };
                }
            }
            catch { }
            return default(ResolvedMember);
        }

        static PipelineSettingsReader CompileCombinedSettingsReader(
            Type assetType,
            MethodInfo outerGet,
            FieldInfo outerField,
            Type innerType,
            ref ResolvedMember msaaMember,
            ref ResolvedMember hdrMember)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_MsaaGuard_ReadSettings_" + assetType.Name,
                    typeof(void),
                    new[] { typeof(object), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() },
                    assetType,
                    true);
                var il = dm.GetILGenerator();

                var assetLocal = il.DeclareLocal(assetType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, assetType);
                il.Emit(OpCodes.Stloc, assetLocal);

                LocalBuilder settingsLocal = null;
                bool useFieldAddrDirectly = false;
                if (msaaMember.IsNested || hdrMember.IsNested)
                {
                    if (outerGet != null)
                    {
                        settingsLocal = il.DeclareLocal(innerType);
                        il.Emit(OpCodes.Ldloc, assetLocal);
                        il.Emit(OpCodes.Callvirt, outerGet);
                        il.Emit(OpCodes.Stloc, settingsLocal);
                    }
                    else if (innerType.IsValueType &&
                             !(msaaMember.IsNested && msaaMember.GetMethod != null) &&
                             !(hdrMember.IsNested && hdrMember.GetMethod != null))
                    {
                        // Safe zero-copy address shortcut only when every nested read is a direct field load
                        // (no nested property getter can mutate the asset's live struct field).
                        useFieldAddrDirectly = true;
                    }
                    else
                    {
                        settingsLocal = il.DeclareLocal(innerType);
                        il.Emit(OpCodes.Ldloc, assetLocal);
                        il.Emit(OpCodes.Ldfld, outerField);
                        il.Emit(OpCodes.Stloc, settingsLocal);
                    }
                }

                // Write msaaSampleCount to out int arg1
                il.Emit(OpCodes.Ldarg_1);
                if (msaaMember.IsNested)
                {
                    if (useFieldAddrDirectly)
                    {
                        il.Emit(OpCodes.Ldloc, assetLocal);
                        il.Emit(OpCodes.Ldflda, outerField);
                    }
                    else
                    {
                        il.Emit(innerType.IsValueType ? OpCodes.Ldloca : OpCodes.Ldloc, settingsLocal);
                    }
                    EmitReadMember(il, innerType, ref msaaMember);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, assetLocal);
                    EmitReadMember(il, assetType, ref msaaMember);
                }
                il.Emit(OpCodes.Stind_I4);

                // Write hdrFlagOrColorBuffer to out int arg2
                il.Emit(OpCodes.Ldarg_2);
                if (hdrMember.IsNested)
                {
                    if (useFieldAddrDirectly)
                    {
                        il.Emit(OpCodes.Ldloc, assetLocal);
                        il.Emit(OpCodes.Ldflda, outerField);
                    }
                    else
                    {
                        il.Emit(innerType.IsValueType ? OpCodes.Ldloca : OpCodes.Ldloc, settingsLocal);
                    }
                    EmitReadMember(il, innerType, ref hdrMember);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, assetLocal);
                    EmitReadMember(il, assetType, ref hdrMember);
                }
                il.Emit(OpCodes.Stind_I4);

                il.Emit(OpCodes.Ret);
                return (PipelineSettingsReader)dm.CreateDelegate(typeof(PipelineSettingsReader));
            }
            catch
            {
                return null;
            }
        }

        static void EmitReadMember(ILGenerator il, Type containerType, ref ResolvedMember member)
        {
            if (member.GetMethod != null)
                il.Emit(containerType.IsValueType ? OpCodes.Call : OpCodes.Callvirt, member.GetMethod);
            else
                il.Emit(OpCodes.Ldfld, member.Field);
            if (member.MemberType.IsEnum)
                il.Emit(OpCodes.Conv_I4);
        }

        static bool IsHdrFormatCode(int formatCode)
        {
            if ((uint)formatCode < 64u)
                return (HdrFormatMask & (1UL << formatCode)) != 0UL;
            if (!HasHighHdrFormatCodes)
                return false;
            for (int i = 0; i < HdrFormatCodes.Length; ++i)
            {
                if (HdrFormatCodes[i] == formatCode)
                    return true;
            }
            return false;
        }

        static ulong BuildHdrFormatMask(int[] codes)
        {
            ulong mask = 0UL;
            for (int i = 0; i < codes.Length; ++i)
            {
                int c = codes[i];
                if ((uint)c < 64u)
                    mask |= (1UL << c);
            }
            return mask;
        }

        static bool CheckHighHdrFormatCodes(int[] codes)
        {
            for (int i = 0; i < codes.Length; ++i)
            {
                if ((uint)codes[i] >= 64u)
                    return true;
            }
            return false;
        }

        static int[] BuildHdrFormatCodes()
        {
            var names = new[]
            {
                "ARGBHalf",
                "ARGBFloat",
                "DefaultHDR",
                "RGB111110Float",
                "RGHalf",
                "RGFloat",
                "RGBAUShort"
            };
            var found = new int[names.Length];
            int count = 0;
            var enumType = typeof(RenderTextureFormat);
            for (int i = 0; i < names.Length; ++i)
            {
                try
                {
                    if (Enum.IsDefined(enumType, names[i]))
                        found[count++] = Convert.ToInt32(Enum.Parse(enumType, names[i]));
                }
                catch { }
            }
            var result = new int[count];
            for (int i = 0; i < count; ++i)
                result[i] = found[i];
            return result;
        }

        static Func<RenderTexture, int> BindRenderTextureIntGetter(string memberName, int fallbackValue)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                var prop = typeof(RenderTexture).GetProperty(memberName, flags);
                if (prop != null && prop.PropertyType == typeof(int) && prop.CanRead)
                {
                    var getter = prop.GetGetMethod(false);
                    if (getter != null && !getter.IsStatic)
                        return (Func<RenderTexture, int>)Delegate.CreateDelegate(typeof(Func<RenderTexture, int>), getter);
                }
                var field = typeof(RenderTexture).GetField(memberName, flags);
                if (field != null && field.FieldType == typeof(int))
                {
                    var dm = new DynamicMethod(
                        "Ugevr_MsaaGuard_Rt_" + memberName,
                        typeof(int),
                        new[] { typeof(RenderTexture) },
                        typeof(SrpMsaaAndHdrTargetGuard),
                        true);
                    var il = dm.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, field);
                    il.Emit(OpCodes.Ret);
                    return (Func<RenderTexture, int>)dm.CreateDelegate(typeof(Func<RenderTexture, int>));
                }
            }
            catch { }
            return _ => fallbackValue;
        }
    }
}
