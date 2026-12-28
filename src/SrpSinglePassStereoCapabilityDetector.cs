using System;
using System.Globalization;
using System.Text;
using Status = Ugevr.SrpStereoRenderCapability;

namespace Ugevr
{
    public enum SrpXrLayoutStereoMode
    {
        FallbackSingleContext,
        MultiPassSharedCull,
        SinglePassInstanced
    }

    internal enum XrLayoutRequest { Auto, Spi, Multipass, Off, Invalid }

    internal readonly struct XrLayoutDecision
    {
        internal readonly SrpXrLayoutStereoMode Mode;
        internal readonly string Reason;

        internal XrLayoutDecision(SrpXrLayoutStereoMode mode, string reason)
        {
            Mode = mode;
            Reason = reason;
        }
    }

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
        public readonly bool Enabled;

        public SrpSinglePassStereoProbeConfig(bool enabled)
        {
            Enabled = enabled;
        }

        public static SrpSinglePassStereoProbeConfig Disabled => new SrpSinglePassStereoProbeConfig(false);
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
        public const string XrLayoutModeEnvironment = "UGEVR_SRP_XRLAYOUT_MODE";

        internal static XrLayoutRequest ReadRequest(Func<string, string> read = null)
        {
            string value = RuntimeSettings.Read(XrLayoutModeEnvironment, read);
            switch (value?.Trim().ToLowerInvariant())
            {
                case null:
                case "auto": return XrLayoutRequest.Auto;
                case "spi": return XrLayoutRequest.Spi;
                case "multipass": return XrLayoutRequest.Multipass;
                case "off": return XrLayoutRequest.Off;
                default: return XrLayoutRequest.Invalid;
            }
        }

        // A global keyword can be registered by XRSystem even in a stripped player.
        // Only promote a candidate after a private draw produced two distinct slices.
        internal static XrLayoutDecision DecideLayout(XrLayoutRequest request, RenderPipelineKind kind,
            string version, bool desktopX64, bool frameArm64, string graphicsApi, bool layoutBound,
            bool arrays, bool keywords, bool verifiedSlices)
        {
            const SrpXrLayoutStereoMode fallback = SrpXrLayoutStereoMode.FallbackSingleContext;
            const SrpXrLayoutStereoMode multi = SrpXrLayoutStereoMode.MultiPassSharedCull;
            if (request == XrLayoutRequest.Invalid) return new XrLayoutDecision(fallback, "invalid_override");
            if (request == XrLayoutRequest.Off) return new XrLayoutDecision(fallback, "disabled");
            if (kind != RenderPipelineKind.Universal && kind != RenderPipelineKind.HighDefinition)
                return new XrLayoutDecision(fallback, "unsupported_pipeline");
            if (version == null || (!version.StartsWith("2022.3.", StringComparison.Ordinal) &&
                !version.StartsWith("6000.", StringComparison.Ordinal)))
                return new XrLayoutDecision(fallback, "unsupported_version");
            bool d3d = graphicsApi == "Direct3D11" || graphicsApi == "Direct3D12";
            if (!(desktopX64 && d3d) && !(frameArm64 && (d3d || graphicsApi == "Vulkan")))
                return new XrLayoutDecision(fallback, "unsupported_platform");
            if (!layoutBound) return new XrLayoutDecision(fallback, "layout_unavailable");
            if (request == XrLayoutRequest.Multipass) return new XrLayoutDecision(multi, "multipass_selected");
            if (!arrays) return new XrLayoutDecision(multi, "array_target_unavailable");
            if (!keywords) return new XrLayoutDecision(multi, "shader_variants_unproven");
            return SliceDecision(verifiedSlices);
        }

        internal static XrLayoutDecision SliceDecision(bool verified) => verified
            ? new XrLayoutDecision(SrpXrLayoutStereoMode.SinglePassInstanced, "stereo_slices_verified")
            : new XrLayoutDecision(SrpXrLayoutStereoMode.MultiPassSharedCull, "stereo_slices_unverified");

        internal static bool CanProbeSlices(RenderPipelineKind kind, in HdrpStereoProbeInput shaders) =>
            (kind == RenderPipelineKind.Universal || (kind == RenderPipelineKind.HighDefinition && shaders.XrMaxViews >= 2)) &&
            shaders.KeywordApiAvailable && shaders.HasGlobalStereoInstancingKeyword && shaders.HasDefaultShader &&
            shaders.DefaultShaderSupportsStereoInstancing && shaders.InspectedSceneShaders > 0 &&
            shaders.StereoInstancingSceneShaders == shaders.InspectedSceneShaders;

        static bool Populated(UnityEngine.Color32[] pixels)
        {
            int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
            foreach (var pixel in pixels)
            {
                minR = Math.Min(minR, pixel.r); maxR = Math.Max(maxR, pixel.r);
                minG = Math.Min(minG, pixel.g); maxG = Math.Max(maxG, pixel.g);
                minB = Math.Min(minB, pixel.b); maxB = Math.Max(maxB, pixel.b);
            }
            return maxR - minR >= 4 || maxG - minG >= 4 || maxB - minB >= 4;
        }

        internal static bool DistinctSlices(UnityEngine.Color32[] left, UnityEngine.Color32[] right)
        {
            if (left == null || right == null || left.Length != right.Length ||
                !Populated(left) || !Populated(right)) return false;
            int different = 0;
            for (int i = 0; i < left.Length; ++i)
            {
                var a = left[i];
                var b = right[i];
                if ((Math.Abs(a.r - b.r) >= 4 || Math.Abs(a.g - b.g) >= 4 || Math.Abs(a.b - b.b) >= 4) &&
                    ++different >= 3) return true;
            }
            return false;
        }

        const int TypeCacheCapacity = 8;

        readonly SrpSinglePassStereoProbeConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly Func<bool> getEnvironmentSinglePassSupport;
        readonly SrpBindingCache<SrpTargetBinding> typeCache =
            new SrpBindingCache<SrpTargetBinding>(TypeCacheCapacity, SrpTargetBinding.Capabilities);

        readonly SrpGuardStats<Status, SrpStereoCapabilityFlags> stats =
            new SrpGuardStats<Status, SrpStereoCapabilityFlags>(Status.UnsupportedOrUnavailable, s => (int)s);
        RenderPipelineKind lastPipelineKind;

        public SrpSinglePassStereoProbeConfig Config => config;
        public bool Enabled => config.Enabled;

        public static SrpSinglePassStereoCapabilityDetector CreateForUnity(
            SrpSinglePassStereoProbeConfig config,
            Func<bool> getEnvironmentSinglePassSupport = null)
        {
            if (!config.Enabled) return null;
            return new SrpSinglePassStereoCapabilityDetector(config,
                getEnvironmentSinglePassSupport: getEnvironmentSinglePassSupport);
        }

        public SrpSinglePassStereoCapabilityDetector(
            SrpSinglePassStereoProbeConfig config,
            Func<object> getActivePipelineAsset = null,
            Func<bool> getEnvironmentSinglePassSupport = null)
        {
            this.config = config;
            this.getActivePipelineAsset = getActivePipelineAsset ?? UnityPipelineAccess.GetPipeline;
            this.getEnvironmentSinglePassSupport = getEnvironmentSinglePassSupport ?? DefaultEnvironmentSinglePassSupport;
        }

        public void ResetStats()
        {
            stats.Reset(Enabled ? Status.MultiPassRequired : Status.Disabled);
            lastPipelineKind = default;
            typeCache.Misses = 0;
        }

        public SrpSinglePassProbeDiagnostics ReadDiagnostics()
        {
            return new SrpSinglePassProbeDiagnostics(Enabled, stats.LastStatus, stats.LastFlags,
                lastPipelineKind, stats.Total,
                stats[Status.SinglePassInstancedCandidate], stats[Status.MultiPassRequired],
                stats[Status.UnsupportedOrUnavailable], typeCache.Misses);
        }

        public SrpSinglePassCapabilitySnapshot Probe() =>
            Probe(Enabled ? UnityPipelineAccess.Read(getActivePipelineAsset) : null);

        public SrpSinglePassCapabilitySnapshot Probe(object pipelineAsset)
        {
            if (!Enabled)
                return new SrpSinglePassCapabilitySnapshot(Status.Disabled, default, default, 0, false, 1f, 0, false);

            bool envSpi = false;
            try { envSpi = getEnvironmentSinglePassSupport(); }
            catch { envSpi = false; }

            // Built-in RP (no RenderPipelineAsset): multi-pass required in UGEVR stereo path.
            if (pipelineAsset == null)
            {
                var builtInFlags = SrpStereoCapabilityFlags.BuiltInPipeline;
                if (envSpi) builtInFlags |= SrpStereoCapabilityFlags.HasXrSinglePassSupport;
                return Record(
                    Status.MultiPassRequired,
                    builtInFlags,
                    RenderPipelineKind.BuiltIn,
                    1, false, 1.0f, 0, envSpi);
            }

            ref SrpTargetBinding binding = ref typeCache.Get(pipelineAsset.GetType());

            SrpStereoCapabilityFlags kindFlag = MapKindFlag(binding.Kind);

            if (!binding.TryRead(pipelineAsset, out var settings))
                return Record(
                    Status.UnsupportedOrUnavailable,
                    kindFlag | SrpStereoCapabilityFlags.PipelinePropertiesMissing,
                    binding.Kind,
                    0, false, 1.0f, 0, false);

            int msaa = settings.Msaa, shadowCascades = settings.Cascades;
            float renderScale = settings.Scale;
            if (msaa < 1 || !SrpRenderScale.Valid(renderScale) ||
                !binding.TryGetHdr(settings.Hdr, out bool supportsHdr))
                return Record(
                    Status.UnsupportedOrUnavailable,
                    kindFlag | SrpStereoCapabilityFlags.UnrecognizedPipelineValue,
                    binding.Kind,
                    msaa, false, renderScale, shadowCascades, false);

            SrpStereoCapabilityFlags flags = kindFlag;
            if (supportsHdr) flags |= SrpStereoCapabilityFlags.HasHdrEnabled;
            if (msaa > 1) flags |= SrpStereoCapabilityFlags.HasMsaaEnabled;
            bool nonUnitScale = !SrpRenderScale.IsUnit(renderScale);
            if (nonUnitScale) flags |= SrpStereoCapabilityFlags.HasNonUnitRenderScale;
            if (shadowCascades > 1) flags |= SrpStereoCapabilityFlags.HasShadowCascades;

            // xrSupportRaw: -1 = property absent (defer to env), 0 = explicitly disabled on asset, 1 = explicitly enabled
            bool assetAllowsXrSpi = settings.Xr != 0;
            bool spiSupported = envSpi && assetAllowsXrSpi;
            if (spiSupported) flags |= SrpStereoCapabilityFlags.HasXrSinglePassSupport;

            bool supported = binding.Kind == RenderPipelineKind.Universal || binding.Kind == RenderPipelineKind.HighDefinition;
            var capability = supported && spiSupported && !nonUnitScale
                ? Status.SinglePassInstancedCandidate : Status.MultiPassRequired;
            return Record(capability, flags, binding.Kind, msaa, supportsHdr, renderScale, shadowCascades, spiSupported);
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
            stats.Record(capability, flags);
            lastPipelineKind = kind;
            return new SrpSinglePassCapabilitySnapshot(
                capability, flags, kind, msaa, hdr, renderScale, shadowCascades, supportsXrSpi);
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
