using System;
using System.Globalization;

namespace Ugevr
{
    public enum VrPerformanceProfile
    {
        Custom = 0,
        Auto = 1,
        Quality = 2,
        Balanced = 3,
        Performance = 4
    }

    public struct UnifiedPerformancePresetInput
    {
        public VrPerformanceProfile ConfiguredProfile;
        public RenderPipelineKind Pipeline;
        public bool IsD3D11;
        public bool IsD3D12;
        public bool IsUnity6;
        public bool IsFrameArm64;
        public bool FrameHdrpStereoRouteActive;

        // Baseline configured values (used directly when resolved profile is Custom).
        public FoveatedRenderingPreset ConfiguredFoveatedRendering;
        public bool ConfiguredFoveatedAlphaAndPostFx;
        internal SrpEnvironment? EnvironmentOverrides;
        internal bool SuppressAutoSrp;
        public bool ConfiguredEnableSrpCoordinator;
        public bool ConfiguredEnableSrpStereoReuse;
        public bool ConfiguredSrpSharedStereoCulling;
        public bool ConfiguredSrpStereoShadowReuse;
        public bool ConfiguredSrpSingleContextStereo;
        public bool ConfiguredSrpNeutralizePostFx;
        public bool ConfiguredBuiltInShadowReuse;
        public bool ConfiguredDynamicResolution;
        public float ConfiguredDynamicResolutionMinScale;
        public VrQualityPreset ConfiguredVrQualityPreset;
        public HdrpVrPerformanceMode ConfiguredHdrpVrPerformanceMode;

        // Explicit per-feature user config overrides (take precedence over unified preset tiers,
        // while explicit environment variable overrides still take highest precedence).
        public FoveatedRenderingPreset? FoveatedRenderingOverride;
        public bool? FoveatedAlphaAndPostFxOverride;
        public bool? EnableSrpCoordinatorOverride;
        public bool? EnableSrpStereoReuseOverride;
        public bool? SrpSharedStereoCullingOverride;
        public bool? SrpStereoShadowReuseOverride;
        public bool? SrpSingleContextStereoOverride;
        public bool? BuiltInShadowReuseOverride;
        public bool? DynamicResolutionOverride;
        public float? DynamicResolutionMinScaleOverride;
        public VrQualityPreset? VrQualityPresetOverride;
        public HdrpVrPerformanceMode? HdrpVrPerformanceModeOverride;

        public static UnifiedPerformancePresetInput Default(
            VrPerformanceProfile configuredProfile = UnifiedPerformancePreset.DefaultProfile,
            RenderPipelineKind pipeline = RenderPipelineKind.BuiltIn,
            bool isD3d11 = true,
            bool isD3d12 = false,
            bool isUnity6 = false,
            bool isFrameArm64 = false,
            bool frameHdrpStereoRouteActive = false)
        {
            bool frameHdrp = isFrameArm64 && isUnity6 && pipeline == RenderPipelineKind.HighDefinition;
            return new UnifiedPerformancePresetInput
            {
                ConfiguredProfile = configuredProfile,
                Pipeline = pipeline,
                IsD3D11 = isD3d11,
                IsD3D12 = isD3d12,
                IsUnity6 = isUnity6,
                IsFrameArm64 = isFrameArm64,
                FrameHdrpStereoRouteActive = frameHdrpStereoRouteActive,
                ConfiguredFoveatedRendering = FoveatedRenderingPreset.Off,
                ConfiguredFoveatedAlphaAndPostFx = false,
                ConfiguredEnableSrpCoordinator = false,
                ConfiguredEnableSrpStereoReuse = false,
                ConfiguredSrpSharedStereoCulling = false,
                ConfiguredSrpStereoShadowReuse = false,
                ConfiguredSrpSingleContextStereo = true,
                ConfiguredSrpNeutralizePostFx = true,
                ConfiguredBuiltInShadowReuse = false,
                ConfiguredDynamicResolution = false,
                ConfiguredDynamicResolutionMinScale = UnifiedPerformancePreset.DefaultDynamicResolutionMinScale,
                ConfiguredVrQualityPreset = VrQualityPreset.Off,
                ConfiguredHdrpVrPerformanceMode = frameHdrp ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off
            };
        }
    }

    public readonly struct UnifiedPerformancePreset
    {
        public const string AutoSettingToken = "Auto";
        public const string EnvironmentKey = "UGEVR_PERFORMANCE_PRESET";
        public const string DynResEnabledEnvironmentKey = "UGEVR_DYNRES_ENABLED";
        public const string DynResMinScaleEnvironmentKey = "UGEVR_DYNRES_MIN_SCALE";
        public const string HdrpModeEnvironmentKey = "UGEVR_HDRP_VR_PERFORMANCE_MODE";
        public const string FrameStandaloneEnvironmentKey = "UGEVR_FRAME_STANDALONE";
        public const string LinuxHostArchEnvironmentKey = "UGEVR_LINUX_HOST_ARCH";

        public const VrPerformanceProfile DefaultProfile = VrPerformanceProfile.Auto;
        public const float DefaultDynamicResolutionMinScale = 0.70f;
        public const float AutoDynamicResolutionMinScale = 0.85f;
        public const float BalancedDynamicResolutionMinScale = 0.80f;
        public const float AbsoluteMinDynamicResolutionScale = 0.50f;
        public const float AbsoluteMaxDynamicResolutionScale = 1.00f;

        public const string Description =
            "Unified VR performance preset coordinating tiered VRS foveation, SRP stereo reuse, Built-in shadow reuse, " +
            "CAS dynamic resolution, quality caps, and Unity 6 HDRP VR mode without colliding with Steam Frame standalone defaults. " +
            "Custom (manual per-key control), Auto (safe hardware-aware defaults), Quality, Balanced, or Performance. " +
            "Explicit per-feature config edits and UGEVR_* environment variables always take precedence. " +
            "Overridden by UGEVR_PERFORMANCE_PRESET (invalid values fail closed to Custom). Restart required.";

        public readonly VrPerformanceProfile Profile;
        public readonly bool InvalidEnvironmentPreset;
        public readonly FoveatedRenderingPreset FoveatedRendering;
        public readonly FoveatedVrsPassScope VrsPassScope;
        public readonly bool FoveatedAlphaAndPostFx;
        public readonly SrpCoordinatorConfig Srp;
        public bool EnableSrpCoordinator => Srp.Enabled;
        public bool EnableSrpStereoReuse => Srp.SharedStereoCulling || Srp.StereoShadowReuse;
        public bool SrpSharedStereoCulling => Srp.SharedStereoCulling;
        public bool SrpStereoShadowReuse => Srp.StereoShadowReuse;
        public bool SrpSingleContextStereo => Srp.SingleContextStereo;
        public bool SrpNeutralizePostFx => Srp.NeutralizePostFx;
        public readonly bool BuiltInShadowReuse;
        public readonly bool DynamicResolution;
        public readonly float DynamicResolutionMinScale;
        public readonly DynamicResolutionUpscaler DynamicResolutionUpscaler;
        public readonly VrQualityPreset VrQualityPreset;
        public readonly HdrpVrPerformanceMode HdrpVrPerformanceMode;
        public readonly bool IsFrameArm64;
        public readonly bool FrameHdrpStereoRouteActive;

        UnifiedPerformancePreset(
            VrPerformanceProfile profile,
            bool invalidEnvironmentPreset,
            FoveatedRenderingPreset foveatedRendering,
            FoveatedVrsPassScope vrsPassScope,
            bool foveatedAlphaAndPostFx,
            SrpCoordinatorConfig srp,
            bool builtInShadowReuse,
            bool dynamicResolution,
            float dynamicResolutionMinScale,
            DynamicResolutionUpscaler dynamicResolutionUpscaler,
            VrQualityPreset vrQualityPreset,
            HdrpVrPerformanceMode hdrpVrPerformanceMode,
            bool isFrameArm64,
            bool frameHdrpStereoRouteActive)
        {
            Profile = profile;
            InvalidEnvironmentPreset = invalidEnvironmentPreset;
            FoveatedRendering = foveatedRendering;
            VrsPassScope = vrsPassScope;
            FoveatedAlphaAndPostFx = foveatedAlphaAndPostFx;
            Srp = srp;
            BuiltInShadowReuse = builtInShadowReuse;
            DynamicResolution = dynamicResolution;
            DynamicResolutionMinScale = dynamicResolutionMinScale;
            DynamicResolutionUpscaler = dynamicResolutionUpscaler;
            VrQualityPreset = vrQualityPreset;
            HdrpVrPerformanceMode = hdrpVrPerformanceMode;
            IsFrameArm64 = isFrameArm64;
            FrameHdrpStereoRouteActive = frameHdrpStereoRouteActive;
        }

        public static bool IsFrameArm64Session(Func<string, string> getEnv = null)
        {
            return RuntimeSettings.Read(FrameStandaloneEnvironmentKey, getEnv) == "1" &&
                string.Equals(RuntimeSettings.Read(LinuxHostArchEnvironmentKey, getEnv), "arm64", StringComparison.OrdinalIgnoreCase);
        }

        public static bool TryParseProfile(string raw, out VrPerformanceProfile profile)
        {
            profile = VrPerformanceProfile.Custom;
            if (string.IsNullOrEmpty(raw)) return false;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0) return false;
            if (string.Equals(trimmed, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                profile = VrPerformanceProfile.Custom;
                return true;
            }
            if (string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                profile = VrPerformanceProfile.Auto;
                return true;
            }
            if (string.Equals(trimmed, "Quality", StringComparison.OrdinalIgnoreCase))
            {
                profile = VrPerformanceProfile.Quality;
                return true;
            }
            if (string.Equals(trimmed, "Balanced", StringComparison.OrdinalIgnoreCase))
            {
                profile = VrPerformanceProfile.Balanced;
                return true;
            }
            if (string.Equals(trimmed, "Performance", StringComparison.OrdinalIgnoreCase))
            {
                profile = VrPerformanceProfile.Performance;
                return true;
            }
            return false;
        }

        public static bool TryParseHdrpMode(string raw, out HdrpVrPerformanceMode mode)
        {
            mode = HdrpVrPerformanceMode.Off;
            if (string.IsNullOrEmpty(raw)) return false;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0) return false;
            if (string.Equals(trimmed, "Off", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.Off; return true; }
            if (string.Equals(trimmed, "Balanced", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.Balanced; return true; }
            if (string.Equals(trimmed, "Performance", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.Performance; return true; }
            if (string.Equals(trimmed, "PerformanceLite", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.PerformanceLite; return true; }
            if (string.Equals(trimmed, "UltraFast", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.UltraFast; return true; }
            if (string.Equals(trimmed, "Forward", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.Forward; return true; }
            if (string.Equals(trimmed, "ForwardFast", StringComparison.OrdinalIgnoreCase)) { mode = HdrpVrPerformanceMode.ForwardFast; return true; }
            return false;
        }

        public static bool? ParseTriStateBool(string raw, bool legacyDefault, out bool configuredValue)
        {
            configuredValue = legacyDefault;
            if (string.IsNullOrEmpty(raw)) return null;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, AutoSettingToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Inherit", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "1")
            {
                configuredValue = true;
                return true;
            }
            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "0")
            {
                configuredValue = false;
                return false;
            }
            // Fail closed on unrecognized explicit config values rather than silently enabling via preset.
            configuredValue = false;
            return false;
        }

        public static FoveatedRenderingPreset? ParseFoveatedRenderingSetting(string raw, out FoveatedRenderingPreset configuredValue)
        {
            configuredValue = FoveatedRenderingPreset.Off;
            if (string.IsNullOrEmpty(raw)) return null;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, AutoSettingToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Inherit", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (string.Equals(trimmed, "Off", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
            {
                configuredValue = FoveatedRenderingPreset.Off;
                return FoveatedRenderingPreset.Off;
            }
            if (string.Equals(trimmed, "Conservative", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
            {
                configuredValue = FoveatedRenderingPreset.Conservative;
                return FoveatedRenderingPreset.Conservative;
            }
            if (string.Equals(trimmed, "Balanced", StringComparison.OrdinalIgnoreCase) || trimmed == "2")
            {
                configuredValue = FoveatedRenderingPreset.Balanced;
                return FoveatedRenderingPreset.Balanced;
            }
            if (string.Equals(trimmed, "Performance", StringComparison.OrdinalIgnoreCase) || trimmed == "3")
            {
                configuredValue = FoveatedRenderingPreset.Performance;
                return FoveatedRenderingPreset.Performance;
            }
            configuredValue = FoveatedRenderingPreset.Off;
            return FoveatedRenderingPreset.Off;
        }

        public static VrQualityPreset? ParseVrQualitySetting(string raw, out VrQualityPreset configuredValue)
        {
            configuredValue = VrQualityPreset.Off;
            if (string.IsNullOrEmpty(raw)) return null;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, AutoSettingToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Inherit", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (string.Equals(trimmed, "Off", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
            {
                configuredValue = VrQualityPreset.Off;
                return VrQualityPreset.Off;
            }
            if (string.Equals(trimmed, "Quality", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
            {
                configuredValue = VrQualityPreset.Quality;
                return VrQualityPreset.Quality;
            }
            if (string.Equals(trimmed, "Balanced", StringComparison.OrdinalIgnoreCase) || trimmed == "2")
            {
                configuredValue = VrQualityPreset.Balanced;
                return VrQualityPreset.Balanced;
            }
            if (string.Equals(trimmed, "Performance", StringComparison.OrdinalIgnoreCase) || trimmed == "3")
            {
                configuredValue = VrQualityPreset.Performance;
                return VrQualityPreset.Performance;
            }
            configuredValue = VrQualityPreset.Off;
            return VrQualityPreset.Off;
        }

        public static HdrpVrPerformanceMode? ParseHdrpModeSetting(
            string raw,
            HdrpVrPerformanceMode defaultMode,
            out HdrpVrPerformanceMode configuredValue)
        {
            configuredValue = defaultMode;
            if (string.IsNullOrEmpty(raw)) return null;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, AutoSettingToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Inherit", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            HdrpVrPerformanceMode parsed;
            if (TryParseHdrpMode(trimmed, out parsed))
            {
                configuredValue = parsed;
                return parsed;
            }
            configuredValue = HdrpVrPerformanceMode.Off;
            return HdrpVrPerformanceMode.Off;
        }

        public static float? ParseDynamicMinScaleSetting(string raw, out float configuredValue)
        {
            configuredValue = DefaultDynamicResolutionMinScale;
            if (string.IsNullOrEmpty(raw)) return null;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0 ||
                string.Equals(trimmed, AutoSettingToken, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Inherit", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            float parsed;
            if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !float.IsNaN(parsed) && !float.IsInfinity(parsed))
            {
                float clamped = ClampMinScale(parsed);
                configuredValue = clamped;
                return clamped;
            }
            return null;
        }

        public static UnifiedPerformancePresetInput BuildFromConfigStrings(
            VrPerformanceProfile configuredProfile,
            RenderPipelineKind pipeline,
            bool isD3d11,
            bool isD3d12,
            bool isUnity6,
            bool isFrameArm64,
            bool frameHdrpStereoRouteActive,
            string rawFoveatedRendering,
            string rawFoveatedAlphaAndPostFx,
            string rawEnableSrpCoordinator,
            string rawEnableSrpStereoReuse,
            string rawSrpSharedStereoCulling,
            string rawSrpStereoShadowReuse,
            string rawSrpSingleContextStereo,
            bool configuredSrpNeutralizePostFx,
            string rawDynamicResolution,
            string rawDynamicResolutionMinScale,
            string rawVrQualityPreset,
            string rawHdrpVrPerformanceMode,
            HdrpVrPerformanceMode defaultHdrpMode,
            string rawBuiltInShadowReuse = AutoSettingToken)
        {
            FoveatedRenderingPreset cfgFfr;
            var ovFfr = ParseFoveatedRenderingSetting(rawFoveatedRendering, out cfgFfr);
            bool cfgFfrExt;
            var ovFfrExt = ParseTriStateBool(rawFoveatedAlphaAndPostFx, false, out cfgFfrExt);
            bool cfgSrpCoord;
            var ovSrpCoord = ParseTriStateBool(rawEnableSrpCoordinator, false, out cfgSrpCoord);
            bool cfgSrpReuse;
            var ovSrpReuse = ParseTriStateBool(rawEnableSrpStereoReuse, false, out cfgSrpReuse);
            bool cfgSrpCull;
            var ovSrpCull = ParseTriStateBool(rawSrpSharedStereoCulling, false, out cfgSrpCull);
            bool cfgSrpShadow;
            var ovSrpShadow = ParseTriStateBool(rawSrpStereoShadowReuse, false, out cfgSrpShadow);
            bool cfgSrpSc;
            var ovSrpSc = ParseTriStateBool(rawSrpSingleContextStereo, true, out cfgSrpSc);
            bool cfgBuiltInShadowReuse;
            var ovBuiltInShadowReuse = ParseTriStateBool(rawBuiltInShadowReuse, false, out cfgBuiltInShadowReuse);
            bool cfgDynRes;
            var ovDynRes = ParseTriStateBool(rawDynamicResolution, false, out cfgDynRes);
            float cfgMinScale;
            var ovMinScale = ParseDynamicMinScaleSetting(rawDynamicResolutionMinScale, out cfgMinScale);
            VrQualityPreset cfgVrQuality;
            var ovVrQuality = ParseVrQualitySetting(rawVrQualityPreset, out cfgVrQuality);
            HdrpVrPerformanceMode cfgHdrpMode;
            var ovHdrpMode = ParseHdrpModeSetting(rawHdrpVrPerformanceMode, defaultHdrpMode, out cfgHdrpMode);

            return new UnifiedPerformancePresetInput
            {
                ConfiguredProfile = configuredProfile,
                Pipeline = pipeline,
                IsD3D11 = isD3d11,
                IsD3D12 = isD3d12,
                IsUnity6 = isUnity6,
                IsFrameArm64 = isFrameArm64,
                FrameHdrpStereoRouteActive = frameHdrpStereoRouteActive,
                ConfiguredFoveatedRendering = cfgFfr,
                ConfiguredFoveatedAlphaAndPostFx = cfgFfrExt,
                ConfiguredEnableSrpCoordinator = cfgSrpCoord,
                ConfiguredEnableSrpStereoReuse = cfgSrpReuse,
                ConfiguredSrpSharedStereoCulling = cfgSrpCull,
                ConfiguredSrpStereoShadowReuse = cfgSrpShadow,
                ConfiguredSrpSingleContextStereo = cfgSrpSc,
                ConfiguredSrpNeutralizePostFx = configuredSrpNeutralizePostFx,
                ConfiguredBuiltInShadowReuse = cfgBuiltInShadowReuse,
                ConfiguredDynamicResolution = cfgDynRes,
                ConfiguredDynamicResolutionMinScale = cfgMinScale,
                ConfiguredVrQualityPreset = cfgVrQuality,
                ConfiguredHdrpVrPerformanceMode = cfgHdrpMode,
                FoveatedRenderingOverride = ovFfr,
                FoveatedAlphaAndPostFxOverride = ovFfrExt,
                EnableSrpCoordinatorOverride = ovSrpCoord,
                EnableSrpStereoReuseOverride = ovSrpReuse,
                SrpSharedStereoCullingOverride = ovSrpCull,
                SrpStereoShadowReuseOverride = ovSrpShadow,
                SrpSingleContextStereoOverride = ovSrpSc,
                BuiltInShadowReuseOverride = ovBuiltInShadowReuse,
                DynamicResolutionOverride = ovDynRes,
                DynamicResolutionMinScaleOverride = ovMinScale,
                VrQualityPresetOverride = ovVrQuality,
                HdrpVrPerformanceModeOverride = ovHdrpMode
            };
        }

        public static T? ExplicitOverride<T>(T value, T schemaDefault) where T : struct
        {
            return System.Collections.Generic.EqualityComparer<T>.Default.Equals(value, schemaDefault)
                ? (T?)null
                : value;
        }

        public static float? ExplicitFloatOverride(float value, float schemaDefault, float tolerance = 1e-5f)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return null;
            return Math.Abs(value - schemaDefault) > tolerance ? (float?)value : null;
        }

        public static UnifiedPerformancePreset Resolve(
            UnifiedPerformancePresetInput input,
            Func<string, string> getEnv = null)
        {
            // 1. Resolve active profile (UGEVR_PERFORMANCE_PRESET wins; invalid values fail closed to Custom).
            VrPerformanceProfile profile;
            bool invalidEnvPreset = false;
            string rawPreset = RuntimeSettings.Read(EnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(rawPreset) && TrimIfNeeded(rawPreset).Length > 0)
            {
                if (!TryParseProfile(rawPreset, out profile))
                {
                    profile = VrPerformanceProfile.Custom;
                    invalidEnvPreset = true;
                }
            }
            else if (input.ConfiguredProfile >= VrPerformanceProfile.Custom &&
                     input.ConfiguredProfile <= VrPerformanceProfile.Performance)
            {
                profile = input.ConfiguredProfile;
            }
            else
            {
                profile = VrPerformanceProfile.Custom;
            }

            bool isFrameArm64 = input.IsFrameArm64 || IsFrameArm64Session(getEnv);
            bool isSupportedSrp = input.Pipeline == RenderPipelineKind.Universal ||
                                  input.Pipeline == RenderPipelineKind.HighDefinition;
            bool isUnity6Hdrp = input.IsUnity6 && input.Pipeline == RenderPipelineKind.HighDefinition;
            bool isFrameHdrp = isFrameArm64 && isUnity6Hdrp;
            bool frameHdrpRouteActive = input.FrameHdrpStereoRouteActive;

            // 2. Compute coordinated tier defaults (or Custom baseline), then apply explicit user config overrides,
            //    then apply explicit environment variable overrides (highest precedence).

            // --- Foveated Rendering (VRS) ---
            FoveatedRenderingPreset baseFfr;
            FoveatedVrsPassScope baseVrsPassScope;
            switch (profile)
            {
                case VrPerformanceProfile.Auto:
                    baseFfr = (input.IsD3D11 && !isFrameArm64)
                        ? FoveatedRenderingPreset.Balanced
                        : FoveatedRenderingPreset.Off;
                    baseVrsPassScope = FoveatedVrsPassScope.SafeExtended;
                    break;
                case VrPerformanceProfile.Quality:
                    baseFfr = FoveatedRenderingPreset.Conservative;
                    baseVrsPassScope = FoveatedVrsPassScope.OpaqueOnly;
                    break;
                case VrPerformanceProfile.Balanced:
                    baseFfr = FoveatedRenderingPreset.Balanced;
                    baseVrsPassScope = FoveatedVrsPassScope.SafeExtended;
                    break;
                case VrPerformanceProfile.Performance:
                    baseFfr = FoveatedRenderingPreset.Performance;
                    baseVrsPassScope = FoveatedVrsPassScope.FullExtended;
                    break;
                default:
                    baseFfr = input.ConfiguredFoveatedRendering;
                    baseVrsPassScope = input.ConfiguredFoveatedAlphaAndPostFx
                        ? FoveatedVrsPassScope.FullExtended
                        : FoveatedVrsPassScope.OpaqueOnly;
                    break;
            }

            if (input.FoveatedRenderingOverride.HasValue)
                baseFfr = input.FoveatedRenderingOverride.Value;

            FoveatedRenderingPreset resolvedFfr = FoveatedRenderingConfig.Resolve(baseFfr, input.IsD3D12, getEnv);
            FoveatedVrsPassScope resolvedVrsPassScope = FoveatedRenderingConfig.ResolvePassScope(
                baseVrsPassScope, resolvedFfr, input.FoveatedAlphaAndPostFxOverride, getEnv);
            bool resolvedFfrExtended = resolvedVrsPassScope == FoveatedVrsPassScope.FullExtended;

            // --- SRP Coordinator + Stereo Reuse + Single-Context Stereo ---
            // Never double-patch Harmony hooks when Steam Frame's HdrpSinglePassStereo or HdrpSharedStereoCull is active.
            var srp = SrpCoordinatorConfig.Disabled;
            if (!frameHdrpRouteActive)
            {
                bool presetEnablesSrp = !input.SuppressAutoSrp && profile != VrPerformanceProfile.Custom && isSupportedSrp;
                bool baseSrpCoordinator = presetEnablesSrp ? true : input.ConfiguredEnableSrpCoordinator;
                bool baseSrpReuse = presetEnablesSrp ? true : input.ConfiguredEnableSrpStereoReuse;
                bool baseSrpSharedCulling = presetEnablesSrp ? true : (baseSrpReuse || input.ConfiguredSrpSharedStereoCulling);
                bool baseSrpShadowReuse = presetEnablesSrp ? true : (baseSrpReuse || input.ConfiguredSrpStereoShadowReuse);
                bool baseSrpSingleContext = presetEnablesSrp ? true : input.ConfiguredSrpSingleContextStereo;

                if (input.EnableSrpCoordinatorOverride.HasValue)
                    baseSrpCoordinator = input.EnableSrpCoordinatorOverride.Value;
                if (input.EnableSrpStereoReuseOverride.HasValue)
                {
                    baseSrpReuse = input.EnableSrpStereoReuseOverride.Value;
                    baseSrpSharedCulling = baseSrpReuse || input.ConfiguredSrpSharedStereoCulling;
                    baseSrpShadowReuse = baseSrpReuse || input.ConfiguredSrpStereoShadowReuse;
                }
                if (input.SrpSharedStereoCullingOverride.HasValue)
                    baseSrpSharedCulling = input.SrpSharedStereoCullingOverride.Value;
                if (input.SrpStereoShadowReuseOverride.HasValue)
                    baseSrpShadowReuse = input.SrpStereoShadowReuseOverride.Value;
                if (input.SrpSingleContextStereoOverride.HasValue)
                    baseSrpSingleContext = input.SrpSingleContextStereoOverride.Value;

                srp = new SrpCoordinatorConfig(
                    baseSrpCoordinator,
                    input.ConfiguredSrpNeutralizePostFx,
                    baseSrpSharedCulling,
                    baseSrpShadowReuse,
                    singleContextStereo: baseSrpSingleContext,
                    environment: input.EnvironmentOverrides ?? new SrpEnvironment(getEnv ?? Environment.GetEnvironmentVariable));
            }

            // --- Built-in Directional Shadow Reuse ---
            bool isBuiltIn = input.Pipeline == RenderPipelineKind.BuiltIn;
            bool baseBuiltInShadowReuse = profile == VrPerformanceProfile.Custom
                ? input.ConfiguredBuiltInShadowReuse
                : isBuiltIn;
            if (input.BuiltInShadowReuseOverride.HasValue)
                baseBuiltInShadowReuse = input.BuiltInShadowReuseOverride.Value;
            bool resolvedBuiltInShadowReuse = BuiltInShadowReuseConfig.Resolve(baseBuiltInShadowReuse, getEnv).Enabled;

            // --- Dynamic Resolution & VR Quality Preset ---
            bool baseDynamicRes;
            float baseMinScale;
            DynamicResolutionUpscaler resolvedUpscaler;
            VrQualityPreset baseVrQuality;
            switch (profile)
            {
                case VrPerformanceProfile.Auto:
                    // Desktop: high-floor (0.85x) budget-triggered CAS safety net (0 GPU copy/CAS
                    // cost when under budget). Steam Frame ARM64: preserves 72 Hz 0.70x floor.
                    baseDynamicRes = true;
                    baseMinScale = isFrameArm64 ? DefaultDynamicResolutionMinScale : AutoDynamicResolutionMinScale;
                    resolvedUpscaler = !isFrameArm64 ? DynamicResolutionUpscaler.Cas : DynamicResolutionUpscaler.Auto;
                    baseVrQuality = VrQualityPreset.Off;
                    break;
                case VrPerformanceProfile.Quality:
                    baseDynamicRes = false;
                    baseMinScale = DefaultDynamicResolutionMinScale;
                    resolvedUpscaler = DynamicResolutionUpscaler.Auto;
                    baseVrQuality = VrQualityPreset.Off;
                    break;
                case VrPerformanceProfile.Balanced:
                    baseDynamicRes = true;
                    baseMinScale = BalancedDynamicResolutionMinScale;
                    resolvedUpscaler = DynamicResolutionUpscaler.Cas;
                    baseVrQuality = VrQualityPreset.Balanced;
                    break;
                case VrPerformanceProfile.Performance:
                    baseDynamicRes = true;
                    baseMinScale = DefaultDynamicResolutionMinScale;
                    resolvedUpscaler = DynamicResolutionUpscaler.Cas;
                    baseVrQuality = VrQualityPreset.Performance;
                    break;
                default:
                    baseDynamicRes = input.ConfiguredDynamicResolution;
                    baseMinScale = ClampMinScale(input.ConfiguredDynamicResolutionMinScale);
                    resolvedUpscaler = DynamicResolutionUpscaler.Auto;
                    baseVrQuality = ValidVrQuality(input.ConfiguredVrQualityPreset);
                    break;
            }

            if (input.DynamicResolutionOverride.HasValue)
                baseDynamicRes = input.DynamicResolutionOverride.Value;
            if (input.DynamicResolutionMinScaleOverride.HasValue)
                baseMinScale = ClampMinScale(input.DynamicResolutionMinScaleOverride.Value);
            if (input.VrQualityPresetOverride.HasValue)
                baseVrQuality = ValidVrQuality(input.VrQualityPresetOverride.Value);

            // Environment overrides for DynamicResolution:
            // Canonical UGEVR_SRP_DYNAMIC_RESOLUTION wins; optional UGEVR_DYNRES_ENABLED acts as fail-closed fallback.
            string rawSrpDynRes = RuntimeSettings.Read(SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, getEnv);
            bool? parsedSrpDynRes = RuntimeSettings.ParseFlag(rawSrpDynRes);
            bool resolvedDynamicRes;
            if (parsedSrpDynRes.HasValue)
            {
                resolvedDynamicRes = parsedSrpDynRes.Value;
            }
            else if (!string.IsNullOrEmpty(rawSrpDynRes) && TrimIfNeeded(rawSrpDynRes).Length > 0)
            {
                // Malformed nonempty UGEVR_SRP_DYNAMIC_RESOLUTION fails closed to false
                // rather than inheriting Auto=true.
                resolvedDynamicRes = false;
            }
            else
            {
                string rawDynResAlias = RuntimeSettings.Read(DynResEnabledEnvironmentKey, getEnv);
                if (!string.IsNullOrEmpty(rawDynResAlias) && TrimIfNeeded(rawDynResAlias).Length > 0)
                    resolvedDynamicRes = RuntimeSettings.ParseFlag(rawDynResAlias) == true;
                else
                    resolvedDynamicRes = baseDynamicRes;
            }

            float resolvedMinScale = ClampMinScale(baseMinScale);
            string rawMinScale = RuntimeSettings.Read(DynResMinScaleEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(rawMinScale))
            {
                string trimmedMin = TrimIfNeeded(rawMinScale);
                float parsedMin;
                if (trimmedMin.Length > 0 &&
                    float.TryParse(trimmedMin, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedMin) &&
                    !float.IsNaN(parsedMin) && !float.IsInfinity(parsedMin) &&
                    parsedMin >= AbsoluteMinDynamicResolutionScale &&
                    parsedMin <= AbsoluteMaxDynamicResolutionScale)
                {
                    resolvedMinScale = parsedMin;
                }
            }

            // Environment override for VrQualityPreset via UGEVR_SRP_QUALITY_PRESET.
            var perfResolved = VrPerformanceConfig.Resolve(
                dynamicResolution: resolvedDynamicRes,
                minScale: resolvedMinScale,
                maxScale: 1f,
                preset: baseVrQuality,
                targetHz: 0f,
                getEnv: getEnv);
            VrQualityPreset resolvedVrQuality = perfResolved.Preset;

            // --- Unity 6 HDRP VR Performance Mode ---
            // Respects Steam Frame ARM64 PerformanceLite default when isFrameHdrp == true.
            // On desktop Unity 6 HDRP when not explicitly overridden: Quality -> Off, Balanced -> Balanced, Performance -> Performance.
            HdrpVrPerformanceMode baseHdrpMode;
            if (isFrameHdrp)
            {
                baseHdrpMode = profile == VrPerformanceProfile.Custom
                    ? ValidHdrpMode(input.ConfiguredHdrpVrPerformanceMode)
                    : HdrpVrPerformanceMode.PerformanceLite;
            }
            else if (isUnity6Hdrp)
            {
                switch (profile)
                {
                    case VrPerformanceProfile.Balanced:
                        baseHdrpMode = HdrpVrPerformanceMode.Balanced;
                        break;
                    case VrPerformanceProfile.Performance:
                        baseHdrpMode = HdrpVrPerformanceMode.Performance;
                        break;
                    case VrPerformanceProfile.Auto:
                    case VrPerformanceProfile.Quality:
                        baseHdrpMode = HdrpVrPerformanceMode.Off;
                        break;
                    default:
                        baseHdrpMode = ValidHdrpMode(input.ConfiguredHdrpVrPerformanceMode);
                        break;
                }
            }
            else
            {
                baseHdrpMode = profile == VrPerformanceProfile.Custom
                    ? ValidHdrpMode(input.ConfiguredHdrpVrPerformanceMode)
                    : HdrpVrPerformanceMode.Off;
            }

            if (input.HdrpVrPerformanceModeOverride.HasValue)
                baseHdrpMode = ValidHdrpMode(input.HdrpVrPerformanceModeOverride.Value);

            HdrpVrPerformanceMode resolvedHdrpMode = baseHdrpMode;
            string rawHdrpMode = RuntimeSettings.Read(HdrpModeEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(rawHdrpMode) && TrimIfNeeded(rawHdrpMode).Length > 0)
            {
                HdrpVrPerformanceMode envHdrpMode;
                resolvedHdrpMode = TryParseHdrpMode(rawHdrpMode, out envHdrpMode)
                    ? envHdrpMode
                    : HdrpVrPerformanceMode.Off;
            }

            return new UnifiedPerformancePreset(
                profile,
                invalidEnvPreset,
                resolvedFfr,
                resolvedVrsPassScope,
                resolvedFfrExtended,
                srp,
                resolvedBuiltInShadowReuse,
                resolvedDynamicRes,
                resolvedMinScale,
                resolvedUpscaler,
                resolvedVrQuality,
                resolvedHdrpMode,
                isFrameArm64,
                frameHdrpRouteActive);
        }

        public string FormatStartupLog()
        {
            return "PERFORMANCE_PRESET profile=" + Profile +
                " ffr=" + FoveatedRendering +
                " ffrScope=" + VrsPassScope +
                " ffrExtended=" + (FoveatedAlphaAndPostFx ? "true" : "false") +
                " srpReuse=" + (EnableSrpStereoReuse ? "true" : "false") +
                " singleContext=" + (SrpSingleContextStereo ? "true" : "false") +
                " builtInShadowReuse=" + (BuiltInShadowReuse ? "true" : "false") +
                " dynRes=" + (DynamicResolution ? "true" : "false") +
                " dynResMin=" + DynamicResolutionMinScale.ToString("0.##", CultureInfo.InvariantCulture) +
                " hdrpMode=" + HdrpVrPerformanceMode +
                " frameArm64=" + (IsFrameArm64 ? "true" : "false");
        }

        static float ClampMinScale(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                return DefaultDynamicResolutionMinScale;
            if (value < AbsoluteMinDynamicResolutionScale) return AbsoluteMinDynamicResolutionScale;
            if (value > AbsoluteMaxDynamicResolutionScale) return AbsoluteMaxDynamicResolutionScale;
            return value;
        }

        static VrQualityPreset ValidVrQuality(VrQualityPreset preset)
        {
            return preset >= VrQualityPreset.Off && preset <= VrQualityPreset.Performance
                ? preset
                : VrQualityPreset.Off;
        }

        static HdrpVrPerformanceMode ValidHdrpMode(HdrpVrPerformanceMode mode)
        {
            return mode >= HdrpVrPerformanceMode.Off && mode <= HdrpVrPerformanceMode.ForwardFast
                ? mode
                : HdrpVrPerformanceMode.Off;
        }

        static string TrimIfNeeded(string value)
        {
            if (value.Length == 0) return value;
            if (!char.IsWhiteSpace(value[0]) && !char.IsWhiteSpace(value[value.Length - 1]))
                return value;
            return value.Trim();
        }
    }
}
