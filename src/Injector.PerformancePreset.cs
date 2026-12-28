using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    VrPerformanceProfile configuredPerformancePreset = UnifiedPerformancePreset.DefaultProfile;
    FoveatedRenderingPreset configuredFoveatedRendering;
    bool configuredFoveatedAlphaAndPostFx;

    bool srpSettingsBound;
    bool configuredEnableSrpCoordinator;
    bool configuredEnableSrpStereoReuse;
    bool configuredSrpSharedStereoCulling;
    bool configuredSrpStereoShadowReuse;
    bool configuredSrpSingleContextStereo = true;
    bool configuredSrpNeutralizePostFx = true;

    bool dynamicPerformanceSettingsBound;
    bool configuredDynamicResolution;
    float configuredDynamicMinScale = UnifiedPerformancePreset.DefaultDynamicResolutionMinScale;
    VrQualityPreset configuredVrQualityPreset;

    bool frameHdrpModeBound;
    HdrpVrPerformanceMode configuredHdrpVrMode;
    HdrpVrPerformanceMode defaultHdrpVrMode;

    UnifiedPerformancePreset resolvedPerformancePreset;
    bool performancePresetResolved;
    bool performancePresetLogged;

    void BindPerformancePresetSettings()
    {
        configuredPerformancePreset = Config.Bind("Rendering", "PerformancePreset",
            UnifiedPerformancePreset.DefaultProfile,
            UnifiedPerformancePreset.Description).Value;
    }

    void BindSrpCoordinatorSettings()
    {
        if (srpSettingsBound) return;
        srpSettingsBound = true;
        configuredEnableSrpStereoReuse = Config.Bind("Rendering", "EnableSrpStereoReuse", false,
            "Opt into URP/HDRP culling and shadow reuse. UGEVR_SRP_STEREO_REUSE=0 disables both.").Value;
        configuredSrpSingleContextStereo = Config.Bind("Rendering", "SrpSingleContextStereo", true,
            "Render both URP/HDRP stereo eyes inside one ScriptableRenderContext when EnableSrpCoordinator and EnableSrpStereoReuse are enabled. Overridden by UGEVR_SRP_SINGLE_CONTEXT_STEREO=1/0.").Value;
        configuredEnableSrpCoordinator = Config.Bind("Rendering", "EnableSrpCoordinator", false,
            "Opt-in unified SRP stereo coordinator (dispatch chokepoint, Post-FX neutralization, shared culling, shadow reuse). Off by default.").Value;
        configuredSrpNeutralizePostFx = Config.Bind("Rendering", "SrpNeutralizePostFx", true,
            "Neutralize VR-breaking full-screen post-FX while EnableSrpCoordinator is active.").Value;
        configuredSrpSharedStereoCulling = Config.Bind("Rendering", "SrpSharedStereoCulling", false,
            "Requires a cull bridge. UGEVR_SRP_STEREO_REUSE=1 requests both reuse paths with the coordinator enabled.").Value;
        configuredSrpStereoShadowReuse = Config.Bind("Rendering", "SrpStereoShadowReuse", false,
            "Requires a shadow handoff and generation-only suppressor.").Value;
    }

    void BindDynamicPerformanceSettings()
    {
        if (dynamicPerformanceSettingsBound) return;
        dynamicPerformanceSettingsBound = true;
        configuredDynamicResolution = Config.Bind("Rendering", "DynamicResolution", false,
            "Adapt eye render dimensions to completed stereo pairs. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.").Value;
        configuredDynamicMinScale = Config.Bind("Rendering", "DynamicResolutionMinScale",
            UnifiedPerformancePreset.DefaultDynamicResolutionMinScale,
            "Lower eye scale limit (0.5 to 1, capped at the maximum).").Value;
        configuredVrQualityPreset = Config.Bind("Rendering", "VrQualityPreset", VrQualityPreset.Off,
            "Reversible Built-in quality caps or SRP scale preset. UGEVR_SRP_QUALITY_PRESET=1 defaults to Balanced, 0 disables presets.").Value;
    }

    HdrpVrPerformanceMode ResolveHdrpVrPerformanceMode(
        bool frameStandalone,
        bool frameHdrp,
        HdrpVrPerformanceMode configuredMode,
        HdrpVrPerformanceMode defaultMode)
    {
        frameHdrpModeBound = true;
        configuredHdrpVrMode = configuredMode;
        defaultHdrpVrMode = defaultMode;
        var input = BuildUnifiedPerformancePresetInput(
            isFrameArm64Override: frameStandalone,
            frameHdrpStereoRouteActive: false,
            forceUnity6Hdrp: frameHdrp);
        return UnifiedPerformancePreset.Resolve(input).HdrpVrPerformanceMode;
    }

    UnifiedPerformancePresetInput BuildUnifiedPerformancePresetInput(
        bool? isFrameArm64Override = null,
        bool? frameHdrpStereoRouteActive = null,
        bool forceUnity6Hdrp = false)
    {
        object pipelineAsset = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
        RenderPipelineKind pipelineKind = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
        bool isUnity6 = Application.unityVersion != null &&
            Application.unityVersion.StartsWith("6000.", StringComparison.Ordinal);
        if (forceUnity6Hdrp)
        {
            isUnity6 = true;
            pipelineKind = RenderPipelineKind.HighDefinition;
        }
        var deviceType = SystemInfo.graphicsDeviceType;
        bool isD3d11 = deviceType == GraphicsDeviceType.Direct3D11;
        bool isD3d12 = deviceType == GraphicsDeviceType.Direct3D12;
        bool isFrameArm64 = isFrameArm64Override ?? (openXRRequested
            ? UnifiedPerformancePreset.IsFrameArm64Session()
            : IsFrameStandaloneSession());
        bool frameRouteActive = frameHdrpStereoRouteActive ??
            ((hdrpSinglePass != null && hdrpSinglePass.Ready) ||
             (hdrpSharedCull != null && hdrpSharedCull.Ready));

        bool frameHdrpDefault = isFrameArm64 && isUnity6 && pipelineKind == RenderPipelineKind.HighDefinition;
        HdrpVrPerformanceMode hdrpDefault = frameHdrpModeBound
            ? defaultHdrpVrMode
            : (frameHdrpDefault ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off);
        HdrpVrPerformanceMode hdrpConfigured = frameHdrpModeBound ? configuredHdrpVrMode : hdrpDefault;

        return new UnifiedPerformancePresetInput
        {
            ConfiguredProfile = configuredPerformancePreset,
            Pipeline = pipelineKind,
            IsD3D11 = isD3d11,
            IsD3D12 = isD3d12,
            IsUnity6 = isUnity6,
            IsFrameArm64 = isFrameArm64,
            FrameHdrpStereoRouteActive = frameRouteActive,

            ConfiguredFoveatedRendering = configuredFoveatedRendering,
            ConfiguredFoveatedAlphaAndPostFx = configuredFoveatedAlphaAndPostFx,
            ConfiguredEnableSrpCoordinator = configuredEnableSrpCoordinator,
            ConfiguredEnableSrpStereoReuse = configuredEnableSrpStereoReuse,
            ConfiguredSrpSharedStereoCulling = configuredSrpSharedStereoCulling,
            ConfiguredSrpStereoShadowReuse = configuredSrpStereoShadowReuse,
            ConfiguredSrpSingleContextStereo = configuredSrpSingleContextStereo,
            ConfiguredSrpNeutralizePostFx = configuredSrpNeutralizePostFx,
            ConfiguredDynamicResolution = configuredDynamicResolution,
            ConfiguredDynamicResolutionMinScale = configuredDynamicMinScale,
            ConfiguredVrQualityPreset = configuredVrQualityPreset,
            ConfiguredHdrpVrPerformanceMode = hdrpConfigured,

            FoveatedRenderingOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredFoveatedRendering, FoveatedRenderingPreset.Off),
            FoveatedAlphaAndPostFxOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredFoveatedAlphaAndPostFx, false),
            EnableSrpCoordinatorOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredEnableSrpCoordinator, false),
            EnableSrpStereoReuseOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredEnableSrpStereoReuse, false),
            SrpSharedStereoCullingOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredSrpSharedStereoCulling, false),
            SrpStereoShadowReuseOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredSrpStereoShadowReuse, false),
            SrpSingleContextStereoOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredSrpSingleContextStereo, true),
            DynamicResolutionOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredDynamicResolution, false),
            DynamicResolutionMinScaleOverride = UnifiedPerformancePreset.ExplicitFloatOverride(
                configuredDynamicMinScale, UnifiedPerformancePreset.DefaultDynamicResolutionMinScale),
            VrQualityPresetOverride = UnifiedPerformancePreset.ExplicitOverride(
                configuredVrQualityPreset, VrQualityPreset.Off),
            HdrpVrPerformanceModeOverride = frameHdrpModeBound
                ? UnifiedPerformancePreset.ExplicitOverride(configuredHdrpVrMode, defaultHdrpVrMode)
                : null
        };
    }

    UnifiedPerformancePreset ResolveUnifiedPerformancePreset(bool emitLog)
    {
        BindSrpCoordinatorSettings();
        BindDynamicPerformanceSettings();
        resolvedPerformancePreset = UnifiedPerformancePreset.Resolve(BuildUnifiedPerformancePresetInput());
        performancePresetResolved = true;
        foveatedRendering = resolvedPerformancePreset.FoveatedRendering;
        foveatedAlphaAndPostFx = resolvedPerformancePreset.FoveatedAlphaAndPostFx;
        if (emitLog && !performancePresetLogged)
        {
            performancePresetLogged = true;
            if (resolvedPerformancePreset.InvalidEnvironmentPreset)
                Logger.LogWarning("PERFORMANCE_PRESET_INVALID_ENV key=" + UnifiedPerformancePreset.EnvironmentKey +
                    " fallback=Custom");
            Logger.LogInfo(resolvedPerformancePreset.FormatStartupLog());
        }
        return resolvedPerformancePreset;
    }

    partial void ApplyUnifiedPerformancePreset(ref bool dynamicRes, ref float minScale, ref VrQualityPreset qualityPreset)
    {
        dynamicPerformanceSettingsBound = true;
        configuredDynamicResolution = dynamicRes;
        configuredDynamicMinScale = minScale;
        configuredVrQualityPreset = qualityPreset;
        var resolved = ResolveUnifiedPerformancePreset(emitLog: !performancePresetResolved);
        dynamicRes = resolved.DynamicResolution;
        minScale = resolved.DynamicResolutionMinScale;
        qualityPreset = resolved.VrQualityPreset;
    }
}
