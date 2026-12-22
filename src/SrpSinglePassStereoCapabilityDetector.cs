using System;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    public enum SrpStereoRenderCapability
    {
        Disabled = 0,
        MultiPassRequired = 1,
        SinglePassInstancedCandidate = 2,
        UnsupportedOrUnavailable = 3
    }

    [Flags]
    public enum SrpStereoCapabilityFlags
    {
        None = 0,
        BuiltInPipeline = 1 << 0,
        UniversalPipeline = 1 << 1,
        HighDefinitionPipeline = 1 << 2,
        CustomSrpPipeline = 1 << 3,
        HasHdrEnabled = 1 << 4,
        HasMsaaEnabled = 1 << 5,
        HasNonUnitRenderScale = 1 << 6,
        HasShadowCascades = 1 << 7,
        HasXrSinglePassSupport = 1 << 8,
        PipelinePropertiesMissing = 1 << 9,
        UnrecognizedPipelineValue = 1 << 10
    }

    public readonly struct SrpSinglePassStereoProbeConfig
    {
        public const string EnvEnableSpiProbe = "UGEVR_SRP_SPI_PROBE";

        public readonly bool Enabled;

        public SrpSinglePassStereoProbeConfig(bool enabled)
        {
            Enabled = enabled;
        }

        public static SrpSinglePassStereoProbeConfig Disabled => new SrpSinglePassStereoProbeConfig(false);

        public static SrpSinglePassStereoProbeConfig Resolve(
            bool configEnabled = false,
            Func<string, string> getEnv = null)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableSpiProbe), configEnabled);
            return new SrpSinglePassStereoProbeConfig(enabled);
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

    public readonly struct SrpSinglePassCapabilitySnapshot
    {
        public readonly SrpStereoRenderCapability Capability;
        public readonly SrpStereoCapabilityFlags Flags;
        public readonly RenderPipelineKind PipelineKind;
        public readonly int MsaaSampleCount;
        public readonly bool SupportsHdr;
        public readonly float RenderScale;
        public readonly int ShadowCascadeCount;
        public readonly bool SupportsXrSinglePass;

        public bool IsSinglePassCandidate => Capability == SrpStereoRenderCapability.SinglePassInstancedCandidate;

        public SrpSinglePassCapabilitySnapshot(
            SrpStereoRenderCapability capability,
            SrpStereoCapabilityFlags flags,
            RenderPipelineKind pipelineKind,
            int msaaSampleCount,
            bool supportsHdr,
            float renderScale,
            int shadowCascadeCount,
            bool supportsXrSinglePass)
        {
            Capability = capability;
            Flags = flags;
            PipelineKind = pipelineKind;
            MsaaSampleCount = msaaSampleCount;
            SupportsHdr = supportsHdr;
            RenderScale = renderScale;
            ShadowCascadeCount = shadowCascadeCount;
            SupportsXrSinglePass = supportsXrSinglePass;
        }
    }

    public readonly struct SrpSinglePassProbeDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpStereoRenderCapability LastCapability;
        public readonly SrpStereoCapabilityFlags LastFlags;
        public readonly RenderPipelineKind LastPipelineKind;
        public readonly long TotalProbes;
        public readonly long SinglePassCandidateCount;
        public readonly long MultiPassRequiredCount;
        public readonly long UnavailableCount;
        public readonly long TypeCacheMisses;

        public SrpSinglePassProbeDiagnostics(
            bool enabled,
            SrpStereoRenderCapability lastCapability,
            SrpStereoCapabilityFlags lastFlags,
            RenderPipelineKind lastPipelineKind,
            long totalProbes,
            long singlePassCandidateCount,
            long multiPassRequiredCount,
            long unavailableCount,
            long typeCacheMisses)
        {
            Enabled = enabled;
            LastCapability = lastCapability;
            LastFlags = lastFlags;
            LastPipelineKind = lastPipelineKind;
            TotalProbes = totalProbes;
            SinglePassCandidateCount = singlePassCandidateCount;
            MultiPassRequiredCount = multiPassRequiredCount;
            UnavailableCount = unavailableCount;
            TypeCacheMisses = typeCacheMisses;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(224);
            sb.Append("SRP_SPI_CAPABILITY enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" capability=").Append(LastCapability);
            sb.Append(" flags=").Append(LastFlags);
            sb.Append(" pipeline=").Append(LastPipelineKind);
            sb.Append(" probes=").Append(TotalProbes.ToString(CultureInfo.InvariantCulture));
            sb.Append(" spiCandidates=").Append(SinglePassCandidateCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" multiPass=").Append(MultiPassRequiredCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" unavailable=").Append(UnavailableCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cacheMisses=").Append(TypeCacheMisses.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc-steady-state capability detector probing the active URP/HDRP pipeline
    // asset and stereo rendering environment via a single combined CLR Type-keyed DynamicMethod
    // reader (zero retained Unity object references, zero per-frame reflection).
    public sealed class SrpSinglePassStereoCapabilityDetector
    {
        const int TypeCacheCapacity = 8;
        const float RenderScaleEpsilon = 0.001f;

        delegate void PipelineCapabilityReader(
            object pipelineAsset,
            out int msaaSampleCount,
            out int hdrRawValue,
            out float renderScale,
            out int shadowCascadeCount,
            out int xrSupportRaw);

        struct ResolvedMember
        {
            public bool Found;
            public bool Nested;
            public MethodInfo GetMethod;
            public FieldInfo Field;
            public Type MemberType;
        }

        struct PipelineTypeBinding
        {
            public Type AssetType;
            public RenderPipelineKind Kind;
            public PipelineCapabilityReader ReadCapabilities;
            public ulong RecognizedHdrColorBufferMask;
            public int[] RecognizedHdrColorBufferValues;
            public bool UsesColorBufferFormat;
        }

        static readonly Func<object> DefaultPipelineAssetProvider =
            UnityPipelineAccess.GetPipeline ?? (() => null);

        readonly SrpSinglePassStereoProbeConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly Func<bool> getEnvironmentSinglePassSupport;
        readonly PipelineTypeBinding[] typeCache = new PipelineTypeBinding[TypeCacheCapacity];
        int typeCacheCount;
        int lastHitSlot = -1;
        int nextEvictSlot;

        SrpStereoRenderCapability lastCapability;
        SrpStereoCapabilityFlags lastFlags;
        RenderPipelineKind lastPipelineKind;
        long totalProbes;
        long singlePassCandidateCount;
        long multiPassRequiredCount;
        long unavailableCount;
        long typeCacheMisses;

        public SrpSinglePassStereoProbeConfig Config => config;
        public bool Enabled => config.Enabled;

        public static SrpSinglePassStereoCapabilityDetector CreateForUnity(
            SrpSinglePassStereoProbeConfig config,
            Func<bool> getEnvironmentSinglePassSupport = null)
        {
            if (!config.Enabled) return null;
            return new SrpSinglePassStereoCapabilityDetector(
                config,
                DefaultPipelineAssetProvider,
                getEnvironmentSinglePassSupport ?? DefaultEnvironmentSinglePassSupport);
        }

        public SrpSinglePassStereoCapabilityDetector(
            SrpSinglePassStereoProbeConfig config,
            Func<object> getActivePipelineAsset = null,
            Func<bool> getEnvironmentSinglePassSupport = null)
        {
            this.config = config;
            this.getActivePipelineAsset = getActivePipelineAsset ?? DefaultPipelineAssetProvider;
            this.getEnvironmentSinglePassSupport = getEnvironmentSinglePassSupport ?? DefaultEnvironmentSinglePassSupport;
        }

        public void ResetStats()
        {
            lastCapability = config.Enabled ? SrpStereoRenderCapability.MultiPassRequired : SrpStereoRenderCapability.Disabled;
            lastFlags = SrpStereoCapabilityFlags.None;
            lastPipelineKind = RenderPipelineKind.BuiltIn;
            totalProbes = 0;
            singlePassCandidateCount = 0;
            multiPassRequiredCount = 0;
            unavailableCount = 0;
            typeCacheMisses = 0;
        }

        public SrpSinglePassProbeDiagnostics ReadDiagnostics()
        {
            return new SrpSinglePassProbeDiagnostics(
                config.Enabled,
                config.Enabled ? lastCapability : SrpStereoRenderCapability.Disabled,
                lastFlags,
                lastPipelineKind,
                totalProbes,
                singlePassCandidateCount,
                multiPassRequiredCount,
                unavailableCount,
                typeCacheMisses);
        }

        public SrpSinglePassCapabilitySnapshot Probe()
        {
            if (!config.Enabled)
            {
                return new SrpSinglePassCapabilitySnapshot(
                    SrpStereoRenderCapability.Disabled,
                    SrpStereoCapabilityFlags.None,
                    RenderPipelineKind.BuiltIn,
                    0, false, 1.0f, 0, false);
            }

            object asset = null;
            try { asset = getActivePipelineAsset(); }
            catch { asset = null; }

            return Probe(asset);
        }

        public SrpSinglePassCapabilitySnapshot Probe(object pipelineAsset)
        {
            if (!config.Enabled)
            {
                return new SrpSinglePassCapabilitySnapshot(
                    SrpStereoRenderCapability.Disabled,
                    SrpStereoCapabilityFlags.None,
                    RenderPipelineKind.BuiltIn,
                    0, false, 1.0f, 0, false);
            }

            ++totalProbes;

            bool envSpi = false;
            try { envSpi = getEnvironmentSinglePassSupport(); }
            catch { envSpi = false; }

            // Built-in RP (no RenderPipelineAsset): multi-pass required in UGEVR stereo path.
            if (pipelineAsset == null)
            {
                var builtInFlags = SrpStereoCapabilityFlags.BuiltInPipeline;
                if (envSpi) builtInFlags |= SrpStereoCapabilityFlags.HasXrSinglePassSupport;
                return Record(
                    SrpStereoRenderCapability.MultiPassRequired,
                    builtInFlags,
                    RenderPipelineKind.BuiltIn,
                    1, false, 1.0f, 0, envSpi);
            }

            int slot = ResolveTypeBindingSlot(pipelineAsset.GetType());
            ref PipelineTypeBinding binding = ref typeCache[slot];

            SrpStereoCapabilityFlags kindFlag = MapKindFlag(binding.Kind);

            if (binding.ReadCapabilities == null)
            {
                return Record(
                    SrpStereoRenderCapability.UnsupportedOrUnavailable,
                    kindFlag | SrpStereoCapabilityFlags.PipelinePropertiesMissing,
                    binding.Kind,
                    0, false, 1.0f, 0, false);
            }

            int msaa;
            int hdrRaw;
            float renderScale;
            int shadowCascades;
            int xrSupportRaw;
            try
            {
                binding.ReadCapabilities(
                    pipelineAsset,
                    out msaa,
                    out hdrRaw,
                    out renderScale,
                    out shadowCascades,
                    out xrSupportRaw);
            }
            catch
            {
                return Record(
                    SrpStereoRenderCapability.UnsupportedOrUnavailable,
                    kindFlag | SrpStereoCapabilityFlags.PipelinePropertiesMissing,
                    binding.Kind,
                    0, false, 1.0f, 0, false);
            }

            if (msaa < 1 || float.IsNaN(renderScale) || float.IsInfinity(renderScale) || renderScale <= 0.0f)
            {
                return Record(
                    SrpStereoRenderCapability.UnsupportedOrUnavailable,
                    kindFlag | SrpStereoCapabilityFlags.UnrecognizedPipelineValue,
                    binding.Kind,
                    msaa, false, renderScale, shadowCascades, false);
            }

            bool supportsHdr;
            if (binding.UsesColorBufferFormat)
            {
                if (!IsRecognizedHdrColorBuffer(ref binding, hdrRaw))
                {
                    return Record(
                        SrpStereoRenderCapability.UnsupportedOrUnavailable,
                        kindFlag | SrpStereoCapabilityFlags.UnrecognizedPipelineValue,
                        binding.Kind,
                        msaa, false, renderScale, shadowCascades, false);
                }
                supportsHdr = true;
            }
            else
            {
                supportsHdr = hdrRaw != 0;
            }

            SrpStereoCapabilityFlags flags = kindFlag;
            if (supportsHdr) flags |= SrpStereoCapabilityFlags.HasHdrEnabled;
            if (msaa > 1) flags |= SrpStereoCapabilityFlags.HasMsaaEnabled;
            bool nonUnitScale = Math.Abs(renderScale - 1.0f) > RenderScaleEpsilon;
            if (nonUnitScale) flags |= SrpStereoCapabilityFlags.HasNonUnitRenderScale;
            if (shadowCascades > 1) flags |= SrpStereoCapabilityFlags.HasShadowCascades;

            // xrSupportRaw: -1 = property absent (defer to env), 0 = explicitly disabled on asset, 1 = explicitly enabled
            bool assetAllowsXrSpi = xrSupportRaw != 0;
            bool spiSupported = envSpi && assetAllowsXrSpi;
            if (spiSupported) flags |= SrpStereoCapabilityFlags.HasXrSinglePassSupport;

            SrpStereoRenderCapability capability;
            if ((binding.Kind == RenderPipelineKind.Universal || binding.Kind == RenderPipelineKind.HighDefinition) &&
                spiSupported && !nonUnitScale)
            {
                capability = SrpStereoRenderCapability.SinglePassInstancedCandidate;
            }
            else
            {
                capability = SrpStereoRenderCapability.MultiPassRequired;
            }

            return Record(
                capability,
                flags,
                binding.Kind,
                msaa,
                supportsHdr,
                renderScale,
                shadowCascades,
                spiSupported);
        }

        SrpSinglePassCapabilitySnapshot Record(
            SrpStereoRenderCapability capability,
            SrpStereoCapabilityFlags flags,
            RenderPipelineKind kind,
            int msaa,
            bool hdr,
            float renderScale,
            int shadowCascades,
            bool supportsXrSpi)
        {
            lastCapability = capability;
            lastFlags = flags;
            lastPipelineKind = kind;
            switch (capability)
            {
                case SrpStereoRenderCapability.SinglePassInstancedCandidate:
                    ++singlePassCandidateCount;
                    break;
                case SrpStereoRenderCapability.MultiPassRequired:
                    ++multiPassRequiredCount;
                    break;
                case SrpStereoRenderCapability.UnsupportedOrUnavailable:
                    ++unavailableCount;
                    break;
            }

            return new SrpSinglePassCapabilitySnapshot(
                capability, flags, kind, msaa, hdr, renderScale, shadowCascades, supportsXrSpi);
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
            ResolvedMember scaleMember = ResolveFloatMember(assetType, "renderScale", false);
            ResolvedMember cascadeMember = ResolveIntOrEnumMember(assetType, "shadowCascadeCount", false);
            ResolvedMember xrMember = ResolveBoolMember(assetType, "supportsSinglePassInstanced", false);
            if (!xrMember.Found)
                xrMember = ResolveBoolMember(assetType, "supportXR", false);

            bool usesColorBufferFormat = false;
            ulong recognizedColorBufMask = 0UL;
            int[] recognizedColorBufValues = null;

            MethodInfo outerGet = null;
            FieldInfo outerField = null;
            Type settingsType = null;

            if (!msaaMember.Found || !hdrMember.Found || !xrMember.Found || !cascadeMember.Found)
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
                    if (!cascadeMember.Found)
                        cascadeMember = ResolveIntOrEnumMember(settingsType, "shadowCascadeCount", true);
                    if (!xrMember.Found)
                        xrMember = ResolveBoolMember(settingsType, "supportXR", true);
                    if (!xrMember.Found)
                        xrMember = ResolveBoolMember(settingsType, "supportsXR", true);
                }
            }

            PipelineCapabilityReader reader = null;
            if (!assetType.IsValueType && msaaMember.Found && hdrMember.Found)
            {
                reader = CompileCombinedReader(
                    assetType,
                    outerGet,
                    outerField,
                    settingsType,
                    ref msaaMember,
                    ref hdrMember,
                    ref scaleMember,
                    ref cascadeMember,
                    ref xrMember);
            }

            return new PipelineTypeBinding
            {
                AssetType = assetType,
                Kind = kind,
                ReadCapabilities = reader,
                RecognizedHdrColorBufferMask = recognizedColorBufMask,
                RecognizedHdrColorBufferValues = recognizedColorBufValues,
                UsesColorBufferFormat = usesColorBufferFormat
            };
        }

        // Compiles ONE DynamicMethod reading all discovered pipeline properties in a single pass.
        // Fetches currentPlatformRenderPipelineSettings at most once per call; uses Ldflda strictly
        // when all nested reads are direct fields, and copies to a local whenever any nested member
        // is a property getter so a mutating struct property getter never mutates the asset field.
        static PipelineCapabilityReader CompileCombinedReader(
            Type assetType,
            MethodInfo outerGet,
            FieldInfo outerField,
            Type settingsType,
            ref ResolvedMember msaaMember,
            ref ResolvedMember hdrMember,
            ref ResolvedMember scaleMember,
            ref ResolvedMember cascadeMember,
            ref ResolvedMember xrMember)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_SpiProbe_Read_" + assetType.Name,
                    typeof(void),
                    new[]
                    {
                        typeof(object),
                        typeof(int).MakeByRefType(),
                        typeof(int).MakeByRefType(),
                        typeof(float).MakeByRefType(),
                        typeof(int).MakeByRefType(),
                        typeof(int).MakeByRefType()
                    },
                    assetType,
                    true);

                var il = dm.GetILGenerator();
                var assetLocal = il.DeclareLocal(assetType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, assetType);
                il.Emit(OpCodes.Stloc, assetLocal);

                bool anyNested = msaaMember.Nested || hdrMember.Nested ||
                                 (scaleMember.Found && scaleMember.Nested) ||
                                 (cascadeMember.Found && cascadeMember.Nested) ||
                                 (xrMember.Found && xrMember.Nested);

                bool anyNestedProperty = (msaaMember.Nested && msaaMember.GetMethod != null) ||
                                         (hdrMember.Nested && hdrMember.GetMethod != null) ||
                                         (scaleMember.Found && scaleMember.Nested && scaleMember.GetMethod != null) ||
                                         (cascadeMember.Found && cascadeMember.Nested && cascadeMember.GetMethod != null) ||
                                         (xrMember.Found && xrMember.Nested && xrMember.GetMethod != null);

                LocalBuilder settingsLocal = null;
                bool useDirectFieldAddress = false;

                if (anyNested && settingsType != null)
                {
                    if (outerGet != null)
                    {
                        settingsLocal = il.DeclareLocal(settingsType);
                        il.Emit(OpCodes.Ldloc, assetLocal);
                        il.Emit(outerGet.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, outerGet);
                        il.Emit(OpCodes.Stloc, settingsLocal);
                    }
                    else if (outerField != null)
                    {
                        if (settingsType.IsValueType && !anyNestedProperty)
                        {
                            // Direct field reads only: safe to use Ldflda without copying struct
                            useDirectFieldAddress = true;
                        }
                        else
                        {
                            // Reference type OR struct with at least one property getter: copy to local!
                            settingsLocal = il.DeclareLocal(settingsType);
                            il.Emit(OpCodes.Ldloc, assetLocal);
                            il.Emit(OpCodes.Ldfld, outerField);
                            il.Emit(OpCodes.Stloc, settingsLocal);
                        }
                    }
                }

                // arg1: out int msaaSampleCount
                il.Emit(OpCodes.Ldarg_1);
                EmitLoadMember(il, assetLocal, settingsLocal, outerField, settingsType, useDirectFieldAddress, ref msaaMember, true);
                il.Emit(OpCodes.Stind_I4);

                // arg2: out int hdrRawValue (bool 0/1 or enum int)
                il.Emit(OpCodes.Ldarg_2);
                EmitLoadMember(il, assetLocal, settingsLocal, outerField, settingsType, useDirectFieldAddress, ref hdrMember, true);
                il.Emit(OpCodes.Stind_I4);

                // arg3: out float renderScale (default 1.0f)
                il.Emit(OpCodes.Ldarg_3);
                if (scaleMember.Found)
                    EmitLoadMember(il, assetLocal, settingsLocal, outerField, settingsType, useDirectFieldAddress, ref scaleMember, false);
                else
                    il.Emit(OpCodes.Ldc_R4, 1.0f);
                il.Emit(OpCodes.Stind_R4);

                // arg4: out int shadowCascadeCount (default 1)
                il.Emit(OpCodes.Ldarg_S, (byte)4);
                if (cascadeMember.Found)
                    EmitLoadMember(il, assetLocal, settingsLocal, outerField, settingsType, useDirectFieldAddress, ref cascadeMember, true);
                else
                    il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stind_I4);

                // arg5: out int xrSupportRaw (-1 if absent, 0/1 if bool present)
                il.Emit(OpCodes.Ldarg_S, (byte)5);
                if (xrMember.Found)
                    EmitLoadMember(il, assetLocal, settingsLocal, outerField, settingsType, useDirectFieldAddress, ref xrMember, true);
                else
                    il.Emit(OpCodes.Ldc_I4_M1);
                il.Emit(OpCodes.Stind_I4);

                il.Emit(OpCodes.Ret);
                return (PipelineCapabilityReader)dm.CreateDelegate(typeof(PipelineCapabilityReader));
            }
            catch
            {
                return null;
            }
        }

        static void EmitLoadMember(
            ILGenerator il,
            LocalBuilder assetLocal,
            LocalBuilder settingsLocal,
            FieldInfo outerField,
            Type settingsType,
            bool useDirectFieldAddress,
            ref ResolvedMember member,
            bool convertToInt32)
        {
            if (member.Nested)
            {
                if (useDirectFieldAddress)
                {
                    il.Emit(OpCodes.Ldloc, assetLocal);
                    il.Emit(OpCodes.Ldflda, outerField);
                }
                else if (settingsType.IsValueType)
                {
                    il.Emit(OpCodes.Ldloca, settingsLocal);
                }
                else
                {
                    il.Emit(OpCodes.Ldloc, settingsLocal);
                }

                if (member.GetMethod != null)
                    il.Emit(settingsType.IsValueType ? OpCodes.Call : (member.GetMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call), member.GetMethod);
                else
                    il.Emit(OpCodes.Ldfld, member.Field);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, assetLocal);
                if (member.GetMethod != null)
                    il.Emit(member.GetMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, member.GetMethod);
                else
                    il.Emit(OpCodes.Ldfld, member.Field);
            }

            if (convertToInt32 && member.MemberType != null && member.MemberType.IsEnum)
                il.Emit(OpCodes.Conv_I4);
        }

        static ResolvedMember ResolveIntOrEnumMember(Type type, string name, bool nested)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.CanRead && (prop.PropertyType == typeof(int) || prop.PropertyType.IsEnum))
                {
                    var gm = prop.GetGetMethod(false);
                    if (gm != null && !gm.IsStatic)
                        return new ResolvedMember { Found = true, Nested = nested, GetMethod = gm, MemberType = prop.PropertyType };
                }
                var field = type.GetField(name, flags);
                if (field != null && (field.FieldType == typeof(int) || field.FieldType.IsEnum))
                    return new ResolvedMember { Found = true, Nested = nested, Field = field, MemberType = field.FieldType };
            }
            catch { }
            return default(ResolvedMember);
        }

        static ResolvedMember ResolveBoolMember(Type type, string name, bool nested)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.CanRead && prop.PropertyType == typeof(bool))
                {
                    var gm = prop.GetGetMethod(false);
                    if (gm != null && !gm.IsStatic)
                        return new ResolvedMember { Found = true, Nested = nested, GetMethod = gm, MemberType = prop.PropertyType };
                }
                var field = type.GetField(name, flags);
                if (field != null && field.FieldType == typeof(bool))
                    return new ResolvedMember { Found = true, Nested = nested, Field = field, MemberType = field.FieldType };
            }
            catch { }
            return default(ResolvedMember);
        }

        static ResolvedMember ResolveFloatMember(Type type, string name, bool nested)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.CanRead && prop.PropertyType == typeof(float))
                {
                    var gm = prop.GetGetMethod(false);
                    if (gm != null && !gm.IsStatic)
                        return new ResolvedMember { Found = true, Nested = nested, GetMethod = gm, MemberType = prop.PropertyType };
                }
                var field = type.GetField(name, flags);
                if (field != null && field.FieldType == typeof(float))
                    return new ResolvedMember { Found = true, Nested = nested, Field = field, MemberType = field.FieldType };
            }
            catch { }
            return default(ResolvedMember);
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

        static SrpStereoCapabilityFlags MapKindFlag(RenderPipelineKind kind)
        {
            switch (kind)
            {
                case RenderPipelineKind.BuiltIn: return SrpStereoCapabilityFlags.BuiltInPipeline;
                case RenderPipelineKind.Universal: return SrpStereoCapabilityFlags.UniversalPipeline;
                case RenderPipelineKind.HighDefinition: return SrpStereoCapabilityFlags.HighDefinitionPipeline;
                default: return SrpStereoCapabilityFlags.CustomSrpPipeline;
            }
        }

        static bool DefaultEnvironmentSinglePassSupport()
        {
            // Conservative default in Unity without an active XR SPI render-pass hook.
            return false;
        }
    }
}
