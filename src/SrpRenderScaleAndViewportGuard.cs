using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using static Ugevr.SrpGuardBindings;
using Status = Ugevr.SrpRenderScaleStatus;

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
            bool validBounds = SrpRenderScale.Valid(minRenderScale) && SrpRenderScale.Valid(maxRenderScale) &&
                maxRenderScale >= minRenderScale;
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

        struct ScaleSettings
        {
            public float Primary, Secondary;
            public bool Enabled;
        }

        struct PipelineTypeBinding
        {
            public RenderPipelineKind Kind;
            public bool DynamicRange;
            public SrpSettingsReader<ScaleSettings>.Read ReadScale;
        }

        readonly SrpRenderScaleGuardConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly SrpBindingCache<PipelineTypeBinding> typeCache =
            new SrpBindingCache<PipelineTypeBinding>(TypeCacheCapacity, BuildBinding);

        readonly SrpGuardStats<Status, SrpRenderScaleFlags> stats =
            new SrpGuardStats<Status, SrpRenderScaleFlags>(Status.UnsupportedOrUnavailable, s => (int)s);
        RenderPipelineKind lastPipelineKind;
        float lastRenderScale;

        public SrpRenderScaleGuardConfig Config => config;
        public bool Enabled => config.Enabled;
        internal long FailedChecks => stats.Total - stats[Status.Ok];
        internal long TotalChecks => stats.Total;

        public static SrpRenderScaleAndViewportGuard CreateForUnity(SrpRenderScaleGuardConfig config)
        {
            if (!config.Enabled) return null;
            return new SrpRenderScaleAndViewportGuard(config);
        }

        public SrpRenderScaleAndViewportGuard(
            SrpRenderScaleGuardConfig config,
            Func<object> getActivePipelineAsset = null)
        {
            this.config = config;
            this.getActivePipelineAsset = getActivePipelineAsset ?? UnityPipelineAccess.GetPipeline;
            ResetStats();
        }

        public void ResetStats()
        {
            stats.Reset(Enabled ? Status.Ok : Status.Disabled);
            lastPipelineKind = default;
            lastRenderScale = 1f;
            typeCache.Misses = 0;
        }

        public SrpRenderScaleDiagnostics ReadDiagnostics()
        {
            return new SrpRenderScaleDiagnostics(Enabled, stats.LastStatus, stats.LastFlags,
                lastPipelineKind, lastRenderScale, stats.Total,
                stats[Status.Ok], stats[Status.RenderScaleOutOfRange],
                stats[Status.EyeDimensionMismatch], stats[Status.ViewportMismatch],
                stats[Status.InvalidCameraOrDimensions], stats[Status.UnsupportedOrUnavailable],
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

        internal SrpRenderScaleCheckResult Validate(Viewport left, Viewport right)
        {
            if (!Enabled)
                return new SrpRenderScaleCheckResult(Status.Disabled, default, default, 1f, false,
                    0, 0, 0, 0, default, default);

            var flags = CheckViewports(left, right);
            flags |= CheckScale(out var kind, out var scale, out var dynamicResolution);
            var status = Classify(flags);
            stats.Record(status, flags);
            lastPipelineKind = kind;
            lastRenderScale = scale;
            return new SrpRenderScaleCheckResult(status, flags, kind, scale, dynamicResolution,
                left.Width, left.Height, right.Width, right.Height, left.Rect, right.Rect);
        }

        SrpRenderScaleFlags CheckViewports(in Viewport left, in Viewport right)
        {
            if (!left.Present || !right.Present) return SrpRenderScaleFlags.NullOrDestroyedCamera;

            var flags = SrpRenderScaleFlags.None;
            if (left.Width <= 0 || left.Height <= 0 || right.Width <= 0 || right.Height <= 0)
                flags |= SrpRenderScaleFlags.InvalidEyeDimensions;
            else if (left.Width != right.Width || left.Height != right.Height)
                flags |= SrpRenderScaleFlags.EyeDimensionMismatch;

            if (!IsValidNormalizedRect(left.Rect) || !IsValidNormalizedRect(right.Rect))
                return flags | SrpRenderScaleFlags.InvalidViewportRect;
            if (!RectsMatch(left.Rect, right.Rect))
                flags |= SrpRenderScaleFlags.AsymmetricViewportRect;
            if (config.RequireFullFrameViewport && (!IsFullFrameRect(left.Rect) || !IsFullFrameRect(right.Rect)))
                flags |= SrpRenderScaleFlags.NonFullFrameViewport;
            return flags;
        }

        SrpRenderScaleFlags CheckScale(out RenderPipelineKind kind, out float scale, out bool dynamicResolution)
        {
            kind = RenderPipelineKind.BuiltIn;
            scale = 1f;
            dynamicResolution = false;
            if (!UnityPipelineAccess.TryRead(getActivePipelineAsset, out var asset))
                return SrpRenderScaleFlags.PipelinePropertiesMissing;
            if (asset == null) return CheckBounds(1f, 1f);

            ref var binding = ref typeCache.Get(asset.GetType());
            kind = binding.Kind;
            var settings = new ScaleSettings { Primary = 1f, Secondary = 1f, Enabled = false };
            try
            {
                if (binding.ReadScale == null || !binding.ReadScale(asset, ref settings))
                    return SrpRenderScaleFlags.PipelinePropertiesMissing;
            }
            catch { return SrpRenderScaleFlags.PipelinePropertiesMissing; }

            if (!binding.DynamicRange)
            {
                scale = settings.Primary;
                return SrpRenderScale.Valid(scale) ? CheckBounds(scale, scale) : SrpRenderScaleFlags.InvalidRenderScale;
            }

            if (!settings.Enabled) return CheckBounds(1f, 1f);
            dynamicResolution = true;
            scale = settings.Primary * 0.01f;
            bool valid = SrpRenderScale.Valid(settings.Primary) && SrpRenderScale.Valid(settings.Secondary) &&
                settings.Primary <= settings.Secondary;
            return SrpRenderScaleFlags.HdrpDynamicResolutionEnabled |
                (valid ? CheckBounds(scale, settings.Secondary * 0.01f) : SrpRenderScaleFlags.InvalidRenderScale);
        }

        SrpRenderScaleFlags CheckBounds(float min, float max) =>
            min < config.MinRenderScale || max > config.MaxRenderScale
                ? SrpRenderScaleFlags.RenderScaleOutOfBounds : SrpRenderScaleFlags.None;

        static Status Classify(SrpRenderScaleFlags flags)
        {
            const SrpRenderScaleFlags camera = SrpRenderScaleFlags.NullOrDestroyedCamera | SrpRenderScaleFlags.InvalidEyeDimensions;
            const SrpRenderScaleFlags viewport = SrpRenderScaleFlags.InvalidViewportRect |
                SrpRenderScaleFlags.AsymmetricViewportRect | SrpRenderScaleFlags.NonFullFrameViewport;
            const SrpRenderScaleFlags scale = SrpRenderScaleFlags.InvalidRenderScale | SrpRenderScaleFlags.RenderScaleOutOfBounds;

            if ((flags & SrpRenderScaleFlags.PipelinePropertiesMissing) != 0) return Status.UnsupportedOrUnavailable;
            if ((flags & camera) != 0) return Status.InvalidCameraOrDimensions;
            if ((flags & SrpRenderScaleFlags.EyeDimensionMismatch) != 0) return Status.EyeDimensionMismatch;
            if ((flags & viewport) != 0) return Status.ViewportMismatch;
            if ((flags & scale) != 0) return Status.RenderScaleOutOfRange;
            return Status.Ok;
        }

        static bool IsValidNormalizedRect(in Rect r)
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

        static bool IsFullFrameRect(in Rect r)
        {
            return Math.Abs(r.x) <= ViewportEpsilon &&
                   Math.Abs(r.y) <= ViewportEpsilon &&
                   Math.Abs(r.width - 1f) <= ViewportEpsilon &&
                   Math.Abs(r.height - 1f) <= ViewportEpsilon;
        }

        static bool RectsMatch(in Rect a, in Rect b)
        {
            return Math.Abs(a.x - b.x) <= ViewportEpsilon &&
                   Math.Abs(a.y - b.y) <= ViewportEpsilon &&
                   Math.Abs(a.width - b.width) <= ViewportEpsilon &&
                   Math.Abs(a.height - b.height) <= ViewportEpsilon;
        }

        static PipelineTypeBinding BuildBinding(Type assetType)
        {
            var binding = new PipelineTypeBinding { Kind = SrpPipelineClassifier.ClassifyType(assetType) };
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
                binding.DynamicRange = true;
                return true;
            }
            catch { return false; }
        }
    }
}
