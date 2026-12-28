using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using static Ugevr.SrpGuardBindings;

namespace Ugevr
{
    public enum SrpRenderScaleStatus
    {
        Disabled = 0,
        Ok = 1,
        RenderScaleOutOfRange = 2,
        EyeDimensionMismatch = 3,
        ViewportMismatch = 4,
        InvalidCameraOrDimensions = 5,
        UnsupportedOrUnavailable = 6
    }

    [Flags]
    public enum SrpRenderScaleFlags
    {
        None = 0,
        NullOrDestroyedCamera = 1 << 0,
        InvalidEyeDimensions = 1 << 1,
        EyeDimensionMismatch = 1 << 2,
        InvalidViewportRect = 1 << 3,
        AsymmetricViewportRect = 1 << 4,
        NonFullFrameViewport = 1 << 5,
        InvalidRenderScale = 1 << 6,
        RenderScaleOutOfBounds = 1 << 7,
        PipelinePropertiesMissing = 1 << 8,
        HdrpDynamicResolutionEnabled = 1 << 9
    }

    public readonly struct SrpRenderScaleGuardConfig
    {
        public const string EnvEnableRenderScaleGuard = "UGEVR_SRP_RENDER_SCALE_GUARD";
        public const float DefaultMinRenderScale = 0.25f;
        public const float DefaultMaxRenderScale = 2.0f;

        public readonly bool Enabled;
        public readonly float MinRenderScale;
        public readonly float MaxRenderScale;
        public readonly bool RequireFullFrameViewport;

        public SrpRenderScaleGuardConfig(
            bool enabled,
            float minRenderScale = DefaultMinRenderScale,
            float maxRenderScale = DefaultMaxRenderScale,
            bool requireFullFrameViewport = true)
        {
            Enabled = enabled;
            bool validBounds =
                !float.IsNaN(minRenderScale) && !float.IsInfinity(minRenderScale) &&
                !float.IsNaN(maxRenderScale) && !float.IsInfinity(maxRenderScale) &&
                minRenderScale > 0f && maxRenderScale >= minRenderScale;
            MinRenderScale = validBounds ? minRenderScale : DefaultMinRenderScale;
            MaxRenderScale = validBounds ? maxRenderScale : DefaultMaxRenderScale;
            RequireFullFrameViewport = requireFullFrameViewport;
        }

        public static SrpRenderScaleGuardConfig Disabled => new SrpRenderScaleGuardConfig(false);

        public static SrpRenderScaleGuardConfig Resolve(
            bool configEnabled = false,
            float minRenderScale = DefaultMinRenderScale,
            float maxRenderScale = DefaultMaxRenderScale,
            bool requireFullFrameViewport = true,
            Func<string, string> getEnv = null)
        {
            bool enabled = RuntimeSettings.Flag(EnvEnableRenderScaleGuard, configEnabled, getEnv);
            return new SrpRenderScaleGuardConfig(
                enabled,
                minRenderScale,
                maxRenderScale,
                requireFullFrameViewport);
        }
    }

    public readonly struct SrpRenderScaleCheckResult
    {
        public readonly SrpRenderScaleStatus Status;
        public readonly SrpRenderScaleFlags Flags;
        public readonly RenderPipelineKind PipelineKind;
        public readonly float RenderScale;
        public readonly bool HdrpDynamicResolutionEnabled;
        public readonly int LeftWidth;
        public readonly int LeftHeight;
        public readonly int RightWidth;
        public readonly int RightHeight;
        public readonly Rect LeftViewport;
        public readonly Rect RightViewport;

        public bool IsOk => Status == SrpRenderScaleStatus.Ok;

        public SrpRenderScaleCheckResult(
            SrpRenderScaleStatus status,
            SrpRenderScaleFlags flags,
            RenderPipelineKind pipelineKind,
            float renderScale,
            bool hdrpDynamicResolutionEnabled,
            int leftWidth,
            int leftHeight,
            int rightWidth,
            int rightHeight,
            Rect leftViewport,
            Rect rightViewport)
        {
            Status = status;
            Flags = flags;
            PipelineKind = pipelineKind;
            RenderScale = renderScale;
            HdrpDynamicResolutionEnabled = hdrpDynamicResolutionEnabled;
            LeftWidth = leftWidth;
            LeftHeight = leftHeight;
            RightWidth = rightWidth;
            RightHeight = rightHeight;
            LeftViewport = leftViewport;
            RightViewport = rightViewport;
        }
    }

    public readonly struct SrpRenderScaleDiagnostics
    {
        public readonly bool Enabled;
        public readonly SrpRenderScaleStatus LastStatus;
        public readonly SrpRenderScaleFlags LastFlags;
        public readonly RenderPipelineKind LastPipelineKind;
        public readonly float LastRenderScale;
        public readonly long TotalChecks;
        public readonly long OkCount;
        public readonly long RenderScaleOutOfRangeCount;
        public readonly long EyeDimensionMismatchCount;
        public readonly long ViewportMismatchCount;
        public readonly long InvalidCameraCount;
        public readonly long UnavailableCount;
        public readonly long TypeCacheMisses;

        public SrpRenderScaleDiagnostics(
            bool enabled,
            SrpRenderScaleStatus lastStatus,
            SrpRenderScaleFlags lastFlags,
            RenderPipelineKind lastPipelineKind,
            float lastRenderScale,
            long totalChecks,
            long okCount,
            long renderScaleOutOfRangeCount,
            long eyeDimensionMismatchCount,
            long viewportMismatchCount,
            long invalidCameraCount,
            long unavailableCount,
            long typeCacheMisses)
        {
            Enabled = enabled;
            LastStatus = lastStatus;
            LastFlags = lastFlags;
            LastPipelineKind = lastPipelineKind;
            LastRenderScale = lastRenderScale;
            TotalChecks = totalChecks;
            OkCount = okCount;
            RenderScaleOutOfRangeCount = renderScaleOutOfRangeCount;
            EyeDimensionMismatchCount = eyeDimensionMismatchCount;
            ViewportMismatchCount = viewportMismatchCount;
            InvalidCameraCount = invalidCameraCount;
            UnavailableCount = unavailableCount;
            TypeCacheMisses = typeCacheMisses;
        }

        public string FormatDiagnostic()
        {
            var sb = new StringBuilder(256);
            sb.Append("SRP_RENDER_SCALE_GUARD enabled=").Append(Enabled ? "true" : "false");
            sb.Append(" status=").Append(LastStatus);
            sb.Append(" flags=").Append(LastFlags);
            sb.Append(" pipeline=").Append(LastPipelineKind);
            sb.Append(" renderScale=").Append(LastRenderScale.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append(" checks=").Append(TotalChecks.ToString(CultureInfo.InvariantCulture));
            sb.Append(" ok=").Append(OkCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" scaleOutOfRange=").Append(RenderScaleOutOfRangeCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" dimMismatch=").Append(EyeDimensionMismatchCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" viewportMismatch=").Append(ViewportMismatchCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" invalidCam=").Append(InvalidCameraCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" unavailable=").Append(UnavailableCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" cacheMisses=").Append(TypeCacheMisses.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    // Opt-in, zero-alloc-steady-state guard validating URP renderScale / HDRP dynamic-scale
    // settings alongside Left/Right stereo Camera pixel dimensions and viewport rects.
    // Uses a single bounded CLR Type-keyed DynamicMethod reader (zero retained Unity object
    // references, zero per-frame reflection).
    public sealed class SrpRenderScaleAndViewportGuard
    {
        const int TypeCacheCapacity = 8;
        const float ViewportEpsilon = 1e-4f;

        enum PipelineScaleMode
        {
            Unsupported = 0,
            DirectRenderScale = 1,
            HdrpDynamicResolution = 2
        }

        struct ScaleSettings
        {
            public float Primary, Secondary;
            public bool Enabled;
        }

        struct PipelineTypeBinding
        {
            public RenderPipelineKind Kind;
            public PipelineScaleMode Mode;
            public SrpSettingsReader<ScaleSettings>.Read ReadScale;
        }

        static readonly Func<object> DefaultPipelineAssetProvider =
            UnityPipelineAccess.GetPipeline ?? (() => null);

        readonly SrpRenderScaleGuardConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly SrpBindingCache<PipelineTypeBinding> typeCache =
            new SrpBindingCache<PipelineTypeBinding>(TypeCacheCapacity, BuildBinding);

        SrpRenderScaleStatus lastStatus;
        SrpRenderScaleFlags lastFlags;
        RenderPipelineKind lastPipelineKind;
        float lastRenderScale;
        long totalChecks;
        long okCount;
        long renderScaleOutOfRangeCount;
        long eyeDimensionMismatchCount;
        long viewportMismatchCount;
        long invalidCameraCount;
        long unavailableCount;

        public SrpRenderScaleGuardConfig Config => config;
        public bool Enabled => config.Enabled;
        internal long FailedChecks => totalChecks - okCount;
        internal long TotalChecks => totalChecks;

        public static SrpRenderScaleAndViewportGuard CreateForUnity(SrpRenderScaleGuardConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpRenderScaleAndViewportGuard(config, DefaultPipelineAssetProvider);
        }

        public SrpRenderScaleAndViewportGuard(
            SrpRenderScaleGuardConfig config,
            Func<object> getActivePipelineAsset = null)
        {
            this.config = config;
            this.getActivePipelineAsset = getActivePipelineAsset ?? DefaultPipelineAssetProvider;
            lastStatus = config.Enabled ? SrpRenderScaleStatus.Ok : SrpRenderScaleStatus.Disabled;
            lastRenderScale = 1.0f;
        }

        public void ResetStats()
        {
            lastStatus = config.Enabled ? SrpRenderScaleStatus.Ok : SrpRenderScaleStatus.Disabled;
            lastFlags = SrpRenderScaleFlags.None;
            lastPipelineKind = RenderPipelineKind.BuiltIn;
            lastRenderScale = 1.0f;
            totalChecks = 0;
            okCount = 0;
            renderScaleOutOfRangeCount = 0;
            eyeDimensionMismatchCount = 0;
            viewportMismatchCount = 0;
            invalidCameraCount = 0;
            unavailableCount = 0;
            typeCache.Misses = 0;
        }

        public SrpRenderScaleDiagnostics ReadDiagnostics()
        {
            return new SrpRenderScaleDiagnostics(
                config.Enabled,
                lastStatus,
                lastFlags,
                lastPipelineKind,
                lastRenderScale,
                totalChecks,
                okCount,
                renderScaleOutOfRangeCount,
                eyeDimensionMismatchCount,
                viewportMismatchCount,
                invalidCameraCount,
                unavailableCount,
                typeCache.Misses);
        }

        // Sequential stereo often reuses one Camera for both targets. Keep
        // the values from each eye, never a reference to the borrowed camera.
        internal readonly struct Viewport
        {
            internal readonly int Width, Height;
            internal readonly Rect Rect;
            internal readonly bool Present;

            internal Viewport(Camera camera)
            {
                Width = camera.pixelWidth;
                Height = camera.pixelHeight;
                Rect = camera.rect;
                Present = true;
            }
        }

        public SrpRenderScaleCheckResult Validate(Camera leftEyeCamera, Camera rightEyeCamera)
        {
            if (!config.Enabled || leftEyeCamera == null || rightEyeCamera == null)
                return Validate(default(Viewport), default(Viewport));
            return Validate(new Viewport(leftEyeCamera), new Viewport(rightEyeCamera));
        }

        // The caller keeps one pending snapshot per pair, even if the guard is shared.
        internal bool ObserveEye(int index, Camera camera, ref Viewport left, out SrpRenderScaleCheckResult result)
        {
            result = default;
            if (!Enabled) return false;
            if (index == 0) left = new Viewport(camera);
            if (index != 1 || !left.Present) return false;
            var prior = left;
            left = default;
            result = Validate(prior, new Viewport(camera));
            return true;
        }

        internal SrpRenderScaleCheckResult Validate(Viewport left, Viewport right)
        {
            if (!config.Enabled)
            {
                return new SrpRenderScaleCheckResult(
                    SrpRenderScaleStatus.Disabled,
                    SrpRenderScaleFlags.None,
                    RenderPipelineKind.BuiltIn,
                    1.0f,
                    false,
                    0,
                    0,
                    0,
                    0,
                    default(Rect),
                    default(Rect));
            }

            ++totalChecks;

            SrpRenderScaleFlags flags = SrpRenderScaleFlags.None;
            int leftWidth = left.Width, leftHeight = left.Height;
            int rightWidth = right.Width, rightHeight = right.Height;
            Rect leftRect = left.Rect, rightRect = right.Rect;
            if (!left.Present || !right.Present)
            {
                flags |= SrpRenderScaleFlags.NullOrDestroyedCamera;
            }
            else
            {
                if (leftWidth <= 0 || leftHeight <= 0 || rightWidth <= 0 || rightHeight <= 0)
                    flags |= SrpRenderScaleFlags.InvalidEyeDimensions;
                else if (leftWidth != rightWidth || leftHeight != rightHeight)
                    flags |= SrpRenderScaleFlags.EyeDimensionMismatch;

                bool leftRectValid = IsValidNormalizedRect(ref leftRect);
                bool rightRectValid = IsValidNormalizedRect(ref rightRect);
                if (!leftRectValid || !rightRectValid)
                {
                    flags |= SrpRenderScaleFlags.InvalidViewportRect;
                }
                else
                {
                    if (!RectsMatch(ref leftRect, ref rightRect))
                        flags |= SrpRenderScaleFlags.AsymmetricViewportRect;
                    if (config.RequireFullFrameViewport && (!IsFullFrameRect(ref leftRect) || !IsFullFrameRect(ref rightRect)))
                        flags |= SrpRenderScaleFlags.NonFullFrameViewport;
                }
            }

            object asset = null;
            try
            {
                asset = getActivePipelineAsset();
            }
            catch
            {
                flags |= SrpRenderScaleFlags.PipelinePropertiesMissing;
            }

            RenderPipelineKind kind = RenderPipelineKind.BuiltIn;
            float effectiveRenderScale = 1.0f;
            bool hdrpDynResEnabled = false;

            if ((flags & SrpRenderScaleFlags.PipelinePropertiesMissing) == 0 && asset != null)
            {
                ref PipelineTypeBinding binding = ref typeCache.Get(asset.GetType());
                kind = binding.Kind;

                if (binding.Mode == PipelineScaleMode.Unsupported || binding.ReadScale == null)
                {
                    flags |= SrpRenderScaleFlags.PipelinePropertiesMissing;
                }
                else
                {
                    var settings = new ScaleSettings { Primary = 1f, Secondary = 1f, Enabled = false };
                    bool readOk;
                    try { readOk = binding.ReadScale(asset, ref settings); }
                    catch { readOk = false; }
                    float primaryScale = settings.Primary;

                    if (!readOk)
                    {
                        flags |= SrpRenderScaleFlags.PipelinePropertiesMissing;
                    }
                    else if (binding.Mode == PipelineScaleMode.DirectRenderScale)
                    {
                        effectiveRenderScale = primaryScale;
                        if (float.IsNaN(primaryScale) || float.IsInfinity(primaryScale) || primaryScale <= 0f)
                            flags |= SrpRenderScaleFlags.InvalidRenderScale;
                        else if (primaryScale < config.MinRenderScale || primaryScale > config.MaxRenderScale)
                            flags |= SrpRenderScaleFlags.RenderScaleOutOfBounds;
                    }
                    else if (binding.Mode == PipelineScaleMode.HdrpDynamicResolution)
                    {
                        hdrpDynResEnabled = settings.Enabled;
                        if (hdrpDynResEnabled)
                        {
                            flags |= SrpRenderScaleFlags.HdrpDynamicResolutionEnabled;
                            float minPct = primaryScale;
                            float maxPct = settings.Secondary;
                            if (float.IsNaN(minPct) || float.IsInfinity(minPct) ||
                                float.IsNaN(maxPct) || float.IsInfinity(maxPct) ||
                                minPct <= 0f || maxPct <= 0f || minPct > maxPct)
                            {
                                effectiveRenderScale = float.IsNaN(minPct) || float.IsInfinity(minPct)
                                    ? minPct
                                    : (minPct * 0.01f);
                                flags |= SrpRenderScaleFlags.InvalidRenderScale;
                            }
                            else
                            {
                                float minScale = minPct * 0.01f;
                                float maxScale = maxPct * 0.01f;
                                effectiveRenderScale = minScale;
                                if (minScale < config.MinRenderScale || minScale > config.MaxRenderScale ||
                                    maxScale < config.MinRenderScale || maxScale > config.MaxRenderScale)
                                {
                                    flags |= SrpRenderScaleFlags.RenderScaleOutOfBounds;
                                }
                            }
                        }
                        else
                        {
                            effectiveRenderScale = 1.0f;
                            if (effectiveRenderScale < config.MinRenderScale || effectiveRenderScale > config.MaxRenderScale)
                                flags |= SrpRenderScaleFlags.RenderScaleOutOfBounds;
                        }
                    }
                }
            }
            else if ((flags & SrpRenderScaleFlags.PipelinePropertiesMissing) == 0 && asset == null)
            {
                effectiveRenderScale = 1.0f;
                if (effectiveRenderScale < config.MinRenderScale || effectiveRenderScale > config.MaxRenderScale)
                    flags |= SrpRenderScaleFlags.RenderScaleOutOfBounds;
            }

            SrpRenderScaleStatus status;
            if ((flags & SrpRenderScaleFlags.PipelinePropertiesMissing) != 0)
            {
                status = SrpRenderScaleStatus.UnsupportedOrUnavailable;
                ++unavailableCount;
            }
            else if ((flags & (SrpRenderScaleFlags.NullOrDestroyedCamera | SrpRenderScaleFlags.InvalidEyeDimensions)) != 0)
            {
                status = SrpRenderScaleStatus.InvalidCameraOrDimensions;
                ++invalidCameraCount;
            }
            else if ((flags & SrpRenderScaleFlags.EyeDimensionMismatch) != 0)
            {
                status = SrpRenderScaleStatus.EyeDimensionMismatch;
                ++eyeDimensionMismatchCount;
            }
            else if ((flags & (SrpRenderScaleFlags.InvalidViewportRect |
                               SrpRenderScaleFlags.AsymmetricViewportRect |
                               SrpRenderScaleFlags.NonFullFrameViewport)) != 0)
            {
                status = SrpRenderScaleStatus.ViewportMismatch;
                ++viewportMismatchCount;
            }
            else if ((flags & (SrpRenderScaleFlags.InvalidRenderScale | SrpRenderScaleFlags.RenderScaleOutOfBounds)) != 0)
            {
                status = SrpRenderScaleStatus.RenderScaleOutOfRange;
                ++renderScaleOutOfRangeCount;
            }
            else
            {
                status = SrpRenderScaleStatus.Ok;
                ++okCount;
            }

            lastStatus = status;
            lastFlags = flags;
            lastPipelineKind = kind;
            lastRenderScale = effectiveRenderScale;

            return new SrpRenderScaleCheckResult(
                status,
                flags,
                kind,
                effectiveRenderScale,
                hdrpDynResEnabled,
                leftWidth,
                leftHeight,
                rightWidth,
                rightHeight,
                leftRect,
                rightRect);
        }

        static bool IsValidNormalizedRect(ref Rect r)
        {
            if (float.IsNaN(r.x) || float.IsInfinity(r.x) ||
                float.IsNaN(r.y) || float.IsInfinity(r.y) ||
                float.IsNaN(r.width) || float.IsInfinity(r.width) ||
                float.IsNaN(r.height) || float.IsInfinity(r.height))
                return false;

            if (r.width <= 0f || r.height <= 0f)
                return false;

            if (r.x < -ViewportEpsilon || r.y < -ViewportEpsilon ||
                r.x + r.width > 1f + ViewportEpsilon ||
                r.y + r.height > 1f + ViewportEpsilon)
                return false;

            return true;
        }

        static bool IsFullFrameRect(ref Rect r)
        {
            return Math.Abs(r.x) <= ViewportEpsilon &&
                   Math.Abs(r.y) <= ViewportEpsilon &&
                   Math.Abs(r.width - 1f) <= ViewportEpsilon &&
                   Math.Abs(r.height - 1f) <= ViewportEpsilon;
        }

        static bool RectsMatch(ref Rect a, ref Rect b)
        {
            return Math.Abs(a.x - b.x) <= ViewportEpsilon &&
                   Math.Abs(a.y - b.y) <= ViewportEpsilon &&
                   Math.Abs(a.width - b.width) <= ViewportEpsilon &&
                   Math.Abs(a.height - b.height) <= ViewportEpsilon;
        }

        static PipelineTypeBinding BuildBinding(Type assetType)
        {
            var binding = new PipelineTypeBinding { Kind = ClassifyPipelineKind(assetType) };
            // Prefer an explicit scale (asset before platform settings). For HDRP
            // fall back to the platform's dynamic range before the asset's range.
            var platform = ResolveMember(assetType, "currentPlatformRenderPipelineSettings");
            if (BindScale(ref binding, assetType, default) ||
                (platform.Found && (BindScale(ref binding, assetType, platform) ||
                                    BindRange(ref binding, assetType, platform))))
                return binding;
            BindRange(ref binding, assetType, default);
            return binding;
        }

        static bool BindScale(ref PipelineTypeBinding binding, Type type, ResolvedMember platform)
        {
            var scale = ResolveFloatMember(platform.MemberType ?? type, "renderScale", platform.Found);
            if (!scale.Found) return false;
            try
            {
                var reader = new SrpSettingsReader<ScaleSettings>(type, platform);
                reader.Copy(scale, nameof(ScaleSettings.Primary));
                binding.ReadScale = reader.Finish();
                binding.Mode = PipelineScaleMode.DirectRenderScale;
                return true;
            }
            catch { return false; }
        }

        static bool BindRange(ref PipelineTypeBinding binding, Type type, ResolvedMember platform)
        {
            var group = ResolveMember(platform.MemberType ?? type, "dynamicResolutionSettings");
            if (!group.Found) return false;
            var min = ResolveFloatMember(group.MemberType, "minPercentage", true);
            var max = ResolveFloatMember(group.MemberType, "maxPercentage", true);
            var enabled = ResolveBoolMember(group.MemberType, "enabled", true);
            if (!min.Found || !max.Found || !enabled.Found) return false;
            try
            {
                var reader = new SrpSettingsReader<ScaleSettings>(type, platform, group);
                reader.Copy(min, nameof(ScaleSettings.Primary));
                reader.Copy(max, nameof(ScaleSettings.Secondary));
                reader.Copy(enabled, nameof(ScaleSettings.Enabled));
                binding.ReadScale = reader.Finish();
                binding.Mode = PipelineScaleMode.HdrpDynamicResolution;
                return true;
            }
            catch { return false; }
        }

        static RenderPipelineKind ClassifyPipelineKind(Type assetType)
        {
            string fullName = assetType.FullName ?? assetType.Name ?? string.Empty;
            if (fullName.IndexOf("Universal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fullName.IndexOf("URP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fullName.IndexOf("Lightweight", StringComparison.OrdinalIgnoreCase) >= 0)
                return RenderPipelineKind.Universal;
            if (fullName.IndexOf("HighDefinition", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fullName.IndexOf("HDRP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fullName.IndexOf("HDRenderPipeline", StringComparison.OrdinalIgnoreCase) >= 0)
                return RenderPipelineKind.HighDefinition;
            return RenderPipelineKind.CustomSrp;
        }
    }
}
