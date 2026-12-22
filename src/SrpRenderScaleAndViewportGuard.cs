using System;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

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
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableRenderScaleGuard), configEnabled);
            return new SrpRenderScaleGuardConfig(
                enabled,
                minRenderScale,
                maxRenderScale,
                requireFullFrameViewport);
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

        // Unified reader signature for both URP direct renderScale and HDRP dynamicResolutionSettings.
        // Returns 1 on successful read, 0 if an intermediate reference object was null.
        delegate int PipelineScaleReader(
            object pipelineAsset,
            out float primaryScale,
            out float secondaryScale,
            out int dynResEnabled);

        struct ResolvedMember
        {
            public bool Found;
            public MethodInfo GetMethod;
            public FieldInfo Field;
            public Type MemberType;
        }

        struct PipelineTypeBinding
        {
            public Type AssetType;
            public RenderPipelineKind Kind;
            public PipelineScaleMode Mode;
            public PipelineScaleReader ReadScale;
        }

        static readonly Func<object> DefaultPipelineAssetProvider =
            UnityPipelineAccess.GetPipeline ?? (() => null);

        readonly SrpRenderScaleGuardConfig config;
        readonly Func<object> getActivePipelineAsset;
        readonly PipelineTypeBinding[] typeCache = new PipelineTypeBinding[TypeCacheCapacity];
        int typeCacheCount;
        int lastHitSlot = -1;
        int nextEvictSlot;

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
        long typeCacheMisses;

        public SrpRenderScaleGuardConfig Config => config;
        public bool Enabled => config.Enabled;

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
            typeCacheMisses = 0;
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
                typeCacheMisses);
        }

        public SrpRenderScaleCheckResult Validate(Camera leftEyeCamera, Camera rightEyeCamera)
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
            int leftWidth = 0;
            int leftHeight = 0;
            int rightWidth = 0;
            int rightHeight = 0;
            Rect leftRect = default(Rect);
            Rect rightRect = default(Rect);

            bool camerasAlive = !ReferenceEquals(leftEyeCamera, null) && leftEyeCamera != null &&
                                !ReferenceEquals(rightEyeCamera, null) && rightEyeCamera != null;
            if (!camerasAlive)
            {
                flags |= SrpRenderScaleFlags.NullOrDestroyedCamera;
            }
            else
            {
                leftWidth = leftEyeCamera.pixelWidth;
                leftHeight = leftEyeCamera.pixelHeight;
                rightWidth = rightEyeCamera.pixelWidth;
                rightHeight = rightEyeCamera.pixelHeight;
                leftRect = leftEyeCamera.rect;
                rightRect = rightEyeCamera.rect;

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
                int slot = GetOrBindPipelineType(asset.GetType());
                ref PipelineTypeBinding binding = ref typeCache[slot];
                kind = binding.Kind;

                if (binding.Mode == PipelineScaleMode.Unsupported || binding.ReadScale == null)
                {
                    flags |= SrpRenderScaleFlags.PipelinePropertiesMissing;
                }
                else
                {
                    float primaryScale = 1.0f;
                    float secondaryScale = 1.0f;
                    int dynResRaw = 0;
                    int readOk = 0;
                    try
                    {
                        readOk = binding.ReadScale(asset, out primaryScale, out secondaryScale, out dynResRaw);
                    }
                    catch
                    {
                        readOk = 0;
                    }

                    if (readOk == 0)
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
                        hdrpDynResEnabled = dynResRaw != 0;
                        if (hdrpDynResEnabled)
                        {
                            flags |= SrpRenderScaleFlags.HdrpDynamicResolutionEnabled;
                            float minPct = primaryScale;
                            float maxPct = secondaryScale;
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

        int GetOrBindPipelineType(Type assetType)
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
            PipelineTypeBinding binding = BuildBinding(assetType);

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

            typeCache[slot] = binding;
            lastHitSlot = slot;
            return slot;
        }

        static PipelineTypeBinding BuildBinding(Type assetType)
        {
            RenderPipelineKind kind = ClassifyPipelineKind(assetType);

            // 1. Direct renderScale float member (URP UniversalRenderPipelineAsset.renderScale or compatible SRP asset).
            ResolvedMember directScale = ResolveFloatMember(assetType, "renderScale");
            if (directScale.Found)
            {
                PipelineScaleReader reader = CompileDirectRenderScaleReader(assetType, ref directScale);
                if (reader != null)
                {
                    return new PipelineTypeBinding
                    {
                        AssetType = assetType,
                        Kind = kind,
                        Mode = PipelineScaleMode.DirectRenderScale,
                        ReadScale = reader
                    };
                }
            }

            // 2. HDRP currentPlatformRenderPipelineSettings.dynamicResolutionSettings
            //    (enabled, minPercentage, maxPercentage) or direct dynamicResolutionSettings.
            ResolvedMember settingsContainer = ResolveMember(assetType, "currentPlatformRenderPipelineSettings");
            if (settingsContainer.Found && settingsContainer.MemberType != null)
            {
                ResolvedMember nestedRenderScale = ResolveFloatMember(settingsContainer.MemberType, "renderScale");
                if (nestedRenderScale.Found)
                {
                    PipelineScaleReader reader = CompileNestedDirectScaleReader(
                        assetType,
                        ref settingsContainer,
                        ref nestedRenderScale);
                    if (reader != null)
                    {
                        return new PipelineTypeBinding
                        {
                            AssetType = assetType,
                            Kind = kind,
                            Mode = PipelineScaleMode.DirectRenderScale,
                            ReadScale = reader
                        };
                    }
                }

                ResolvedMember dynResContainer = ResolveMember(settingsContainer.MemberType, "dynamicResolutionSettings");
                if (dynResContainer.Found && dynResContainer.MemberType != null)
                {
                    ResolvedMember enabledMember = ResolveBoolMember(dynResContainer.MemberType, "enabled");
                    ResolvedMember minPctMember = ResolveFloatMember(dynResContainer.MemberType, "minPercentage");
                    ResolvedMember maxPctMember = ResolveFloatMember(dynResContainer.MemberType, "maxPercentage");
                    if (enabledMember.Found && minPctMember.Found && maxPctMember.Found)
                    {
                        PipelineScaleReader reader = CompileHdrpDynamicResReader(
                            assetType,
                            ref settingsContainer,
                            ref dynResContainer,
                            ref enabledMember,
                            ref minPctMember,
                            ref maxPctMember);
                        if (reader != null)
                        {
                            return new PipelineTypeBinding
                            {
                                AssetType = assetType,
                                Kind = kind,
                                Mode = PipelineScaleMode.HdrpDynamicResolution,
                                ReadScale = reader
                            };
                        }
                    }
                }
            }

            // 3. Direct dynamicResolutionSettings on asset (flat HDRP-style asset).
            ResolvedMember directDynRes = ResolveMember(assetType, "dynamicResolutionSettings");
            if (directDynRes.Found && directDynRes.MemberType != null)
            {
                ResolvedMember enabledMember = ResolveBoolMember(directDynRes.MemberType, "enabled");
                ResolvedMember minPctMember = ResolveFloatMember(directDynRes.MemberType, "minPercentage");
                ResolvedMember maxPctMember = ResolveFloatMember(directDynRes.MemberType, "maxPercentage");
                if (enabledMember.Found && minPctMember.Found && maxPctMember.Found)
                {
                    ResolvedMember emptyOuter = default(ResolvedMember);
                    PipelineScaleReader reader = CompileHdrpDynamicResReader(
                        assetType,
                        ref emptyOuter,
                        ref directDynRes,
                        ref enabledMember,
                        ref minPctMember,
                        ref maxPctMember);
                    if (reader != null)
                    {
                        return new PipelineTypeBinding
                        {
                            AssetType = assetType,
                            Kind = kind,
                            Mode = PipelineScaleMode.HdrpDynamicResolution,
                            ReadScale = reader
                        };
                    }
                }
            }

            return new PipelineTypeBinding
            {
                AssetType = assetType,
                Kind = kind,
                Mode = PipelineScaleMode.Unsupported,
                ReadScale = null
            };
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

        static PipelineScaleReader CompileDirectRenderScaleReader(
            Type assetType,
            ref ResolvedMember scaleMember)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ScaleGuard_Direct_" + assetType.Name,
                    typeof(int),
                    new[]
                    {
                        typeof(object),
                        typeof(float).MakeByRefType(),
                        typeof(float).MakeByRefType(),
                        typeof(int).MakeByRefType()
                    },
                    assetType,
                    true);

                var il = dm.GetILGenerator();
                var assetLocal = il.DeclareLocal(assetType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, assetType);
                il.Emit(OpCodes.Stloc, assetLocal);

                // arg1: out float primaryScale
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, assetLocal);
                EmitReadFromInstance(il, assetType, ref scaleMember);
                il.Emit(OpCodes.Stind_R4);

                // arg2: out float secondaryScale = 1.0f
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldc_R4, 1.0f);
                il.Emit(OpCodes.Stind_R4);

                // arg3: out int dynResEnabled = 0
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stind_I4);

                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                return (PipelineScaleReader)dm.CreateDelegate(typeof(PipelineScaleReader));
            }
            catch
            {
                return null;
            }
        }

        static PipelineScaleReader CompileNestedDirectScaleReader(
            Type assetType,
            ref ResolvedMember outerMember,
            ref ResolvedMember scaleMember)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ScaleGuard_NestedScale_" + assetType.Name,
                    typeof(int),
                    new[]
                    {
                        typeof(object),
                        typeof(float).MakeByRefType(),
                        typeof(float).MakeByRefType(),
                        typeof(int).MakeByRefType()
                    },
                    assetType,
                    true);

                var il = dm.GetILGenerator();
                Label failLabel = il.DefineLabel();

                var assetLocal = il.DeclareLocal(assetType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, assetType);
                il.Emit(OpCodes.Stloc, assetLocal);

                Type outerType = outerMember.MemberType;
                bool useOuterLdflda = outerType.IsValueType && outerMember.Field != null && scaleMember.GetMethod == null;
                LocalBuilder outerLocal = null;

                if (!useOuterLdflda)
                {
                    outerLocal = il.DeclareLocal(outerType);
                    il.Emit(OpCodes.Ldloc, assetLocal);
                    EmitReadFromInstance(il, assetType, ref outerMember);
                    il.Emit(OpCodes.Stloc, outerLocal);
                    if (!outerType.IsValueType)
                    {
                        il.Emit(OpCodes.Ldloc, outerLocal);
                        il.Emit(OpCodes.Brfalse, failLabel);
                    }
                }

                // arg1: out float primaryScale
                il.Emit(OpCodes.Ldarg_1);
                if (useOuterLdflda)
                {
                    il.Emit(OpCodes.Ldloc, assetLocal);
                    il.Emit(OpCodes.Ldflda, outerMember.Field);
                    il.Emit(OpCodes.Ldfld, scaleMember.Field);
                }
                else
                {
                    if (outerType.IsValueType)
                        il.Emit(OpCodes.Ldloca, outerLocal);
                    else
                        il.Emit(OpCodes.Ldloc, outerLocal);
                    EmitReadFromInstance(il, outerType, ref scaleMember);
                }
                il.Emit(OpCodes.Stind_R4);

                // arg2: out float secondaryScale = 1.0f
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldc_R4, 1.0f);
                il.Emit(OpCodes.Stind_R4);

                // arg3: out int dynResEnabled = 0
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stind_I4);

                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(failLabel);
                EmitFailReturn(il);
                return (PipelineScaleReader)dm.CreateDelegate(typeof(PipelineScaleReader));
            }
            catch
            {
                return null;
            }
        }

        static PipelineScaleReader CompileHdrpDynamicResReader(
            Type assetType,
            ref ResolvedMember outerSettings,
            ref ResolvedMember dynResMember,
            ref ResolvedMember enabledMember,
            ref ResolvedMember minPctMember,
            ref ResolvedMember maxPctMember)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ScaleGuard_HdrpDynRes_" + assetType.Name,
                    typeof(int),
                    new[]
                    {
                        typeof(object),
                        typeof(float).MakeByRefType(),
                        typeof(float).MakeByRefType(),
                        typeof(int).MakeByRefType()
                    },
                    assetType,
                    true);

                var il = dm.GetILGenerator();
                Label failLabel = il.DefineLabel();

                var assetLocal = il.DeclareLocal(assetType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, assetType);
                il.Emit(OpCodes.Stloc, assetLocal);

                bool anyLeafProperty =
                    enabledMember.GetMethod != null ||
                    minPctMember.GetMethod != null ||
                    maxPctMember.GetMethod != null;

                Type dynResType = dynResMember.MemberType;

                // Resolve intermediate settings container (optional) and dynRes container.
                // Rule: Ldflda is used strictly for direct fields with no nested property getter;
                // otherwise copy to a local variable first.
                bool useFullFieldAddressChain =
                    dynResType.IsValueType &&
                    !anyLeafProperty &&
                    dynResMember.Field != null &&
                    (!outerSettings.Found ||
                     (outerSettings.MemberType.IsValueType && outerSettings.Field != null));

                LocalBuilder dynResLocal = null;

                if (!useFullFieldAddressChain)
                {
                    dynResLocal = il.DeclareLocal(dynResType);
                    if (outerSettings.Found)
                    {
                        Type outerType = outerSettings.MemberType;
                        bool outerDirectLdflda =
                            outerType.IsValueType &&
                            outerSettings.Field != null &&
                            dynResMember.GetMethod == null;

                        if (outerDirectLdflda)
                        {
                            il.Emit(OpCodes.Ldloc, assetLocal);
                            il.Emit(OpCodes.Ldflda, outerSettings.Field);
                            il.Emit(OpCodes.Ldfld, dynResMember.Field);
                        }
                        else
                        {
                            var outerLocal = il.DeclareLocal(outerType);
                            il.Emit(OpCodes.Ldloc, assetLocal);
                            EmitReadFromInstance(il, assetType, ref outerSettings);
                            il.Emit(OpCodes.Stloc, outerLocal);
                            if (!outerType.IsValueType)
                            {
                                il.Emit(OpCodes.Ldloc, outerLocal);
                                il.Emit(OpCodes.Brfalse, failLabel);
                            }

                            if (outerType.IsValueType)
                                il.Emit(OpCodes.Ldloca, outerLocal);
                            else
                                il.Emit(OpCodes.Ldloc, outerLocal);
                            EmitReadFromInstance(il, outerType, ref dynResMember);
                        }
                    }
                    else
                    {
                        il.Emit(OpCodes.Ldloc, assetLocal);
                        EmitReadFromInstance(il, assetType, ref dynResMember);
                    }

                    il.Emit(OpCodes.Stloc, dynResLocal);
                    if (!dynResType.IsValueType)
                    {
                        il.Emit(OpCodes.Ldloc, dynResLocal);
                        il.Emit(OpCodes.Brfalse, failLabel);
                    }
                }

                // arg1: out float primaryScale = minPercentage
                il.Emit(OpCodes.Ldarg_1);
                EmitLoadHdrpLeaf(il, assetLocal, dynResLocal, useFullFieldAddressChain, ref outerSettings, ref dynResMember, dynResType, ref minPctMember);
                il.Emit(OpCodes.Stind_R4);

                // arg2: out float secondaryScale = maxPercentage
                il.Emit(OpCodes.Ldarg_2);
                EmitLoadHdrpLeaf(il, assetLocal, dynResLocal, useFullFieldAddressChain, ref outerSettings, ref dynResMember, dynResType, ref maxPctMember);
                il.Emit(OpCodes.Stind_R4);

                // arg3: out int dynResEnabled = enabled ? 1 : 0
                il.Emit(OpCodes.Ldarg_3);
                EmitLoadHdrpLeaf(il, assetLocal, dynResLocal, useFullFieldAddressChain, ref outerSettings, ref dynResMember, dynResType, ref enabledMember);
                il.Emit(OpCodes.Stind_I4);

                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(failLabel);
                EmitFailReturn(il);
                return (PipelineScaleReader)dm.CreateDelegate(typeof(PipelineScaleReader));
            }
            catch
            {
                return null;
            }
        }

        static void EmitLoadHdrpLeaf(
            ILGenerator il,
            LocalBuilder assetLocal,
            LocalBuilder dynResLocal,
            bool useFullFieldAddressChain,
            ref ResolvedMember outerSettings,
            ref ResolvedMember dynResMember,
            Type dynResType,
            ref ResolvedMember leafMember)
        {
            if (useFullFieldAddressChain)
            {
                il.Emit(OpCodes.Ldloc, assetLocal);
                if (outerSettings.Found)
                    il.Emit(OpCodes.Ldflda, outerSettings.Field);
                il.Emit(OpCodes.Ldflda, dynResMember.Field);
                il.Emit(OpCodes.Ldfld, leafMember.Field);
                return;
            }

            if (dynResType.IsValueType)
                il.Emit(OpCodes.Ldloca, dynResLocal);
            else
                il.Emit(OpCodes.Ldloc, dynResLocal);
            EmitReadFromInstance(il, dynResType, ref leafMember);
        }

        static void EmitReadFromInstance(ILGenerator il, Type containerType, ref ResolvedMember member)
        {
            if (member.GetMethod != null)
            {
                if (containerType.IsValueType)
                    il.Emit(OpCodes.Call, member.GetMethod);
                else
                    il.Emit(member.GetMethod.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, member.GetMethod);
            }
            else
            {
                il.Emit(OpCodes.Ldfld, member.Field);
            }
        }

        static void EmitFailReturn(ILGenerator il)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_R4, 0f);
            il.Emit(OpCodes.Stind_R4);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_R4, 0f);
            il.Emit(OpCodes.Stind_R4);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stind_I4);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
        }

        static ResolvedMember ResolveMember(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            try
            {
                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.CanRead)
                {
                    var gm = prop.GetGetMethod(false);
                    if (gm != null && !gm.IsStatic && gm.GetParameters().Length == 0)
                        return new ResolvedMember { Found = true, GetMethod = gm, MemberType = prop.PropertyType };
                }
                var field = type.GetField(name, flags);
                if (field != null && !field.IsStatic)
                    return new ResolvedMember { Found = true, Field = field, MemberType = field.FieldType };
            }
            catch { }
            return default(ResolvedMember);
        }

        static ResolvedMember ResolveFloatMember(Type type, string name)
        {
            ResolvedMember member = ResolveMember(type, name);
            return member.Found && member.MemberType == typeof(float) ? member : default(ResolvedMember);
        }

        static ResolvedMember ResolveBoolMember(Type type, string name)
        {
            ResolvedMember member = ResolveMember(type, name);
            return member.Found && member.MemberType == typeof(bool) ? member : default(ResolvedMember);
        }
    }
}
