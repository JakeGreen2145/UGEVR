using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    VrPerformanceProfile configuredPerformancePreset = UnifiedPerformancePreset.DefaultProfile;
    string configuredFoveatedRenderingRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredFoveatedAlphaAndPostFxRaw = UnifiedPerformancePreset.AutoSettingToken;

    bool srpSettingsBound;
    string configuredEnableSrpCoordinatorRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredEnableSrpStereoReuseRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredSrpSharedStereoCullingRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredSrpStereoShadowReuseRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredSrpSingleContextStereoRaw = UnifiedPerformancePreset.AutoSettingToken;
    bool configuredSrpNeutralizePostFx = true;

    bool dynamicPerformanceSettingsBound;
    string configuredDynamicResolutionRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredDynamicMinScaleRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredVrQualityPresetRaw = UnifiedPerformancePreset.AutoSettingToken;
    string configuredBuiltInShadowReuseRaw = UnifiedPerformancePreset.AutoSettingToken;

    bool frameHdrpModeBound;
    string configuredHdrpVrModeRaw = UnifiedPerformancePreset.AutoSettingToken;
    HdrpVrPerformanceMode defaultHdrpVrMode;

    UnifiedPerformancePreset resolvedPerformancePreset;
    bool performancePresetResolved;
    bool performancePresetLogged;

    internal bool ResolvedBuiltInShadowReuse => performancePresetResolved && resolvedPerformancePreset.BuiltInShadowReuse;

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
        configuredEnableSrpStereoReuseRaw = Config.Bind("Rendering", "SrpStereoReuse",
            UnifiedPerformancePreset.AutoSettingToken,
            "URP/HDRP culling and shadow reuse (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides. UGEVR_SRP_STEREO_REUSE=0 disables both.").Value;
        configuredSrpSingleContextStereoRaw = Config.Bind("Rendering", "SrpSingleContextStereo",
            UnifiedPerformancePreset.AutoSettingToken,
            "Render both URP/HDRP stereo eyes inside one ScriptableRenderContext (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides. Overridden by UGEVR_SRP_SINGLE_CONTEXT_STEREO=1/0.").Value;
        configuredEnableSrpCoordinatorRaw = Config.Bind("Rendering", "SrpUnifiedCoordinator",
            UnifiedPerformancePreset.AutoSettingToken,
            "Unified SRP stereo coordinator (Auto, true, false). Auto inherits from PerformancePreset; explicit false opts out.").Value;
        configuredSrpNeutralizePostFx = Config.Bind("Rendering", "SrpNeutralizePostFx", true,
            "Neutralize VR-breaking full-screen post-FX while SrpUnifiedCoordinator is active.").Value;
        configuredSrpSharedStereoCullingRaw = Config.Bind("Rendering", "SrpSharedStereoCulling",
            UnifiedPerformancePreset.AutoSettingToken,
            "Shared SRP stereo culling (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides.").Value;
        configuredSrpStereoShadowReuseRaw = Config.Bind("Rendering", "SrpStereoShadowReuse",
            UnifiedPerformancePreset.AutoSettingToken,
            "SRP stereo shadow reuse (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides.").Value;
    }

    void BindDynamicPerformanceSettings()
    {
        if (dynamicPerformanceSettingsBound) return;
        dynamicPerformanceSettingsBound = true;
        configuredDynamicResolutionRaw = Config.Bind("Rendering", "DynamicResolution",
            UnifiedPerformancePreset.AutoSettingToken,
            "Adapt eye render dimensions to completed stereo pairs (Auto, true, false). Auto inherits from PerformancePreset; explicit false opts out. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.").Value;
        configuredDynamicMinScaleRaw = Config.Bind("Rendering", "DynamicResolutionMinScale",
            UnifiedPerformancePreset.AutoSettingToken,
            "Lower eye scale limit (Auto, or 0.5 to 1.0). Auto inherits from PerformancePreset.").Value;
        configuredVrQualityPresetRaw = Config.Bind("Rendering", "VrQualityPreset",
            UnifiedPerformancePreset.AutoSettingToken,
            "Reversible Built-in quality caps or SRP scale preset (Auto, Off, Quality, Balanced, Performance). Auto inherits from PerformancePreset. UGEVR_SRP_QUALITY_PRESET overrides this.").Value;
        configuredBuiltInShadowReuseRaw = Config.Bind("Rendering", "BuiltInShadowReuse",
            UnifiedPerformancePreset.AutoSettingToken,
            "Fail-closed Built-in pipeline directional shadow reuse across stereo eyes (Auto, true, false). Auto inherits from PerformancePreset; explicit false opts out. Overridden by UGEVR_BUILTIN_SHADOW_REUSE=1/0.").Value;
    }

    HdrpVrPerformanceMode ResolveHdrpVrPerformanceMode(
        bool frameStandalone,
        bool frameHdrp,
        string configuredModeRaw,
        HdrpVrPerformanceMode defaultMode)
    {
        frameHdrpModeBound = true;
        configuredHdrpVrModeRaw = configuredModeRaw;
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
        bool isFrameArm64 = isFrameArm64Override ?? (resolved != null
            ? resolved.FrameArm64
            : UnifiedPerformancePreset.IsFrameArm64Session());
        bool frameRouteActive = frameHdrpStereoRouteActive ??
            (hdrpRenderer != null && hdrpRenderer.Ready);

        bool frameHdrpDefault = isFrameArm64 && isUnity6 && pipelineKind == RenderPipelineKind.HighDefinition;
        HdrpVrPerformanceMode hdrpDefault = frameHdrpModeBound
            ? defaultHdrpVrMode
            : (frameHdrpDefault ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off);

        return UnifiedPerformancePreset.BuildFromConfigStrings(
            configuredProfile: configuredPerformancePreset,
            pipeline: pipelineKind,
            isD3d11: isD3d11,
            isD3d12: isD3d12,
            isUnity6: isUnity6,
            isFrameArm64: isFrameArm64,
            frameHdrpStereoRouteActive: frameRouteActive,
            rawFoveatedRendering: configuredFoveatedRenderingRaw,
            rawFoveatedAlphaAndPostFx: configuredFoveatedAlphaAndPostFxRaw,
            rawEnableSrpCoordinator: configuredEnableSrpCoordinatorRaw,
            rawEnableSrpStereoReuse: configuredEnableSrpStereoReuseRaw,
            rawSrpSharedStereoCulling: configuredSrpSharedStereoCullingRaw,
            rawSrpStereoShadowReuse: configuredSrpStereoShadowReuseRaw,
            rawSrpSingleContextStereo: configuredSrpSingleContextStereoRaw,
            configuredSrpNeutralizePostFx: configuredSrpNeutralizePostFx,
            rawDynamicResolution: configuredDynamicResolutionRaw,
            rawDynamicResolutionMinScale: configuredDynamicMinScaleRaw,
            rawVrQualityPreset: RuntimeSettings.Read("UGEVR_VR_QUALITY_PRESET") ?? configuredVrQualityPresetRaw,
            rawHdrpVrPerformanceMode: frameHdrpModeBound ? configuredHdrpVrModeRaw : UnifiedPerformancePreset.AutoSettingToken,
            defaultHdrpMode: hdrpDefault,
            rawBuiltInShadowReuse: configuredBuiltInShadowReuseRaw);
    }

    bool suppressAutoSrp;

    UnifiedPerformancePreset ResolveUnifiedPerformancePreset(bool emitLog)
    {
        bool? unused;
        return ResolveUnifiedPerformancePreset(emitLog, out unused);
    }

    UnifiedPerformancePreset ResolveUnifiedPerformancePreset(bool emitLog, out bool? extendedVrsOverride)
    {
        BindSrpCoordinatorSettings();
        BindDynamicPerformanceSettings();
        var input = BuildUnifiedPerformancePresetInput();
        input.SuppressAutoSrp = suppressAutoSrp;
        input.EnvironmentOverrides = srpSelection.Environment;
        extendedVrsOverride = input.FoveatedAlphaAndPostFxOverride;
        resolvedPerformancePreset = UnifiedPerformancePreset.Resolve(input);
        FoveatedRenderingConfig.SessionPassScope = resolvedPerformancePreset.VrsPassScope;
        performancePresetResolved = true;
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

    partial void ApplyUnifiedPerformancePreset(string rawDynamicRes, string rawMinScale, string rawQualityPreset,
        ref bool dynamicRes, ref float minScale, ref VrQualityPreset qualityPreset, ref bool builtInShadowReuse)
    {
        dynamicPerformanceSettingsBound = true;
        configuredDynamicResolutionRaw = rawDynamicRes;
        configuredDynamicMinScaleRaw = rawMinScale;
        configuredVrQualityPresetRaw = rawQualityPreset;
        var resolved = ResolveUnifiedPerformancePreset(emitLog: !performancePresetResolved);
        dynamicRes = resolved.DynamicResolution;
        minScale = resolved.DynamicResolutionMinScale;
        qualityPreset = resolved.VrQualityPreset;
        builtInShadowReuse = resolved.BuiltInShadowReuse;
    }

    partial void PopulateSubRectAdmissionContext(bool nativeCasAvailable, ref SubRectAdmissionContext context)
    {
        object pipelineAsset = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
        Camera sceneCamera = Camera.main;
        context.HasScreenSpacePostFx = DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(sceneCamera, pipelineAsset);
        bool msaaVerified = false;
        bool viewportVerified = false;
        if (context.IsOpenVr && context.IsD3D11 && sceneCamera != null)
        {
            var currentTargets = targets != null ? targets.Current : null;
            var currentEyes = currentTargets != null ? currentTargets.Eyes : null;
            bool targetMsaaOk = currentEyes == null || currentEyes[0] == null || currentEyes[0].antiAliasing <= 1;
            msaaVerified = targetMsaaOk && (!sceneCamera.allowMSAA || QualitySettings.antiAliasing <= 1);
            bool fullRect = UnityValue.Same(sceneCamera.rect, new Rect(0f, 0f, 1f, 1f));
            bool noOverlayCapture = !overlaySettings.CaptureBeforeUi && !overlaySettings.CaptureUncroppedUi && !captureOpaqueLeft;
            bool notStacked = viewport == null || !viewport.Stacked;
            viewportVerified = fullRect && noOverlayCapture && notStacked;
        }
        context.MsaaParityVerified = msaaVerified;
        context.ViewportParityVerified = viewportVerified;
    }
}
