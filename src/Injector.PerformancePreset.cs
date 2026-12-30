using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    bool subRectDiagnostics;

    // All restart-only performance preferences belong to the activation.
    // DynamicResolution and the upscaler controls remain live between pairs.
    UnifiedPerformancePresetInput BindPerformancePreset(SessionRoute route, RenderPipelineKind pipelineKind,
        bool isFrameArm64, bool gamePreset)
    {
        var deviceType = SystemInfo.graphicsDeviceType;
        bool stereoApi = route.Name != SessionRoute.V5 &&
            deviceType == GraphicsDeviceType.Direct3D11;
#if UGEVR_MONO_D3D12
        stereoApi |= deviceType == GraphicsDeviceType.Direct3D12;
#endif
        string modeRaw = RuntimeSettings.Read("UGEVR_FOVEATED_MODE") ?? Preference("FoveatedRendering", "Mode",
            "auto, Off, Conservative, Balanced or Performance. " + FoveatedRenderingConfig.Description);
        string configuredFoveatedAlphaAndPostFxRaw = Config.Bind("Rendering", "FoveatedAlphaAndPostFx",
            UnifiedPerformancePreset.AutoSettingToken,
            "Auto (inherit from PerformancePreset), true, or false. " +
            FoveatedRenderingConfig.ExtendedPassesDescription).Value;
        var configuredPerformancePreset = Config.Bind("Rendering", "PerformancePreset",
            UnifiedPerformancePreset.DefaultProfile,
            UnifiedPerformancePreset.Description).Value;
        var configuredEnableSrpStereoReuseRaw = Config.Bind("Rendering", "SrpStereoReuse",
            UnifiedPerformancePreset.AutoSettingToken,
            "URP/HDRP culling and shadow reuse (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides. UGEVR_SRP_STEREO_REUSE=0 disables both.").Value;
        var configuredSrpSingleContextStereoRaw = Config.Bind("Rendering", "SrpSingleContextStereo",
            UnifiedPerformancePreset.AutoSettingToken,
            "Render both URP/HDRP stereo eyes inside one ScriptableRenderContext (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides. Overridden by UGEVR_SRP_SINGLE_CONTEXT_STEREO=1/0.").Value;
        var configuredEnableSrpCoordinatorRaw = Config.Bind("Rendering", "SrpUnifiedCoordinator",
            UnifiedPerformancePreset.AutoSettingToken,
            "Unified SRP stereo coordinator (Auto, true, false). Auto inherits from PerformancePreset; explicit false opts out.").Value;
        var configuredSrpNeutralizePostFx = Config.Bind("Rendering", "SrpNeutralizePostFx", true,
            "Neutralize VR-breaking full-screen post-FX while SrpUnifiedCoordinator is active.").Value;
        var configuredSrpSharedStereoCullingRaw = Config.Bind("Rendering", "SrpSharedStereoCulling",
            UnifiedPerformancePreset.AutoSettingToken,
            "Shared SRP stereo culling (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides.").Value;
        var configuredSrpStereoShadowReuseRaw = Config.Bind("Rendering", "SrpStereoShadowReuse",
            UnifiedPerformancePreset.AutoSettingToken,
            "SRP stereo shadow reuse (Auto, true, false). Auto inherits from PerformancePreset; explicit true/false overrides.").Value;
        subRectDiagnostics = RuntimeSettings.OptIn("UGEVR_DYNRES_SUBRECT_VERIFIED");
        BindDynamicControls();
        var configuredDynamicMinScaleRaw = Config.Bind("Rendering", "DynamicResolutionMinScale",
            UnifiedPerformancePreset.AutoSettingToken,
            "Lower eye scale limit (Auto, or 0.5 to 1.0). Auto inherits from PerformancePreset.").Value;
        var configuredVrQualityPresetRaw = Config.Bind("Rendering", "VrQualityPreset",
            UnifiedPerformancePreset.AutoSettingToken,
            "Reversible Built-in quality caps or SRP scale preset (Auto, Off, Quality, Balanced, Performance). Auto inherits from PerformancePreset. UGEVR_SRP_QUALITY_PRESET overrides this.").Value;
        var configuredBuiltInShadowReuseRaw = Config.Bind("Rendering", "BuiltInShadowReuse",
            UnifiedPerformancePreset.AutoSettingToken,
            "Fail-closed Built-in pipeline directional shadow reuse across stereo eyes (Auto, true, false). Auto inherits from PerformancePreset; explicit false opts out. Overridden by UGEVR_BUILTIN_SHADOW_REUSE=1/0.").Value;
        string configuredHdrpModeRaw = Config.Bind("Rendering", "HdrpVrPerformanceMode",
            UnifiedPerformancePreset.AutoSettingToken,
            "Reversible Unity 2022.3+ / Unity 6 HDRP VR FrameSettings profile applied only during stereo eye rendering. Auto (inherit from PerformancePreset), Off, Balanced, Performance, PerformanceLite, UltraFast, Forward, or ForwardFast. Restart required.").Value;
        string Setting(string key, string help) => Preference("Rendering", key, "auto, true or false. " + help);
        var environment = new SrpEnvironment(Environment.GetEnvironmentVariable);
        srpSelection = new RuntimeAutoDetect.Srp(pipelineKind, gamePreset || !stereoApi,
            Setting("UseUniversalCameraPass", "Select the URP stereo route."),
            Setting("UseHighDefinitionCameraPass", "Select the HDRP stereo route."), environment);

        bool isUnity6 = Application.unityVersion != null &&
            HdrpStereoCapability.IsSupportedHdrpUnityVersion(Application.unityVersion);
        bool frameHdrpDefault = isFrameArm64 && isUnity6 && pipelineKind == RenderPipelineKind.HighDefinition;
        var input = UnifiedPerformancePreset.BuildFromConfigStrings(
            configuredProfile: configuredPerformancePreset,
            pipeline: pipelineKind,
            isD3d11: deviceType == GraphicsDeviceType.Direct3D11,
            isD3d12: deviceType == GraphicsDeviceType.Direct3D12,
            isUnity6: isUnity6,
            isFrameArm64: isFrameArm64,
            rawFoveatedRendering: modeRaw,
            rawFoveatedAlphaAndPostFx: configuredFoveatedAlphaAndPostFxRaw,
            rawEnableSrpCoordinator: configuredEnableSrpCoordinatorRaw,
            rawEnableSrpStereoReuse: configuredEnableSrpStereoReuseRaw,
            rawSrpSharedStereoCulling: configuredSrpSharedStereoCullingRaw,
            rawSrpStereoShadowReuse: configuredSrpStereoShadowReuseRaw,
            rawSrpSingleContextStereo: configuredSrpSingleContextStereoRaw,
            configuredSrpNeutralizePostFx: configuredSrpNeutralizePostFx,
            rawDynamicResolution: configuredDynamicRaw,
            rawDynamicResolutionMinScale: configuredDynamicMinScaleRaw,
            rawVrQualityPreset: RuntimeSettings.Read("UGEVR_VR_QUALITY_PRESET") ?? configuredVrQualityPresetRaw,
            rawHdrpVrPerformanceMode: configuredHdrpModeRaw,
            defaultHdrpMode: frameHdrpDefault ? HdrpVrPerformanceMode.PerformanceLite : HdrpVrPerformanceMode.Off,
            rawBuiltInShadowReuse: configuredBuiltInShadowReuseRaw);
        input.FoveatedPassScope = Config.Bind("FoveatedRendering", "PassScope",
            UnifiedPerformancePreset.AutoSettingToken,
            "Auto, OpaqueOnly, SafeExtended or FullExtended. Auto inherits FoveatedAlphaAndPostFx or PerformancePreset. UGEVR_VRS_PASS_SCOPE overrides this.").Value;
        input.SuppressAutoSrp = gamePreset;
        input.EnvironmentOverrides = environment;
#if UGEVR_UNITY51
        // Integer render tickets have no VRS callback channel.
        if (RuntimeAutoDetect.Auto(modeRaw)) input.FoveatedRenderingOverride = FoveatedRenderingPreset.Off;
#else
        if (gamePreset && RuntimeAutoDetect.Auto(modeRaw)) input.FoveatedRenderingOverride = FoveatedRenderingPreset.Off;
#endif
        input.DynamicResolutionMaxScale = Config.Bind("Rendering", "DynamicResolutionMaxScale", 1f,
            "Upper eye scale limit (0.5 to 1.5). Values above 1 allow supersampling.").Value;
        input.TargetFrameRateHz = Config.Bind("Rendering", "TargetFrameRateHz", 0f,
            "Stereo frame budget in Hz (45 to 240). Zero uses runtime refresh, falling back to 90 Hz.").Value;
        return input;
    }

    void LogPerformancePreset(bool frameHdrpOwned)
    {
        var preset = resolved.PerformancePreset;
        FoveatedRenderingConfig.SessionPassScope = preset.VrsPassScope;
        if (preset.InvalidEnvironmentPreset)
            Logger.LogWarning("PERFORMANCE_PRESET_INVALID_ENV key=" + UnifiedPerformancePreset.EnvironmentKey +
                " fallback=Custom");
        Logger.LogInfo(preset.FormatStartupLog(frameHdrpOwned));
    }

    partial void ResolvePresetUpscaler(ref DynamicResolutionUpscaler upscaler)
    {
        if (resolved != null) upscaler = resolved.DynamicResolutionUpscaler;
    }

    partial void PopulateSubRectAdmissionContext(bool nativeCasAvailable, ref SubRectAdmissionContext context)
    {
        object pipelineAsset = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
        Camera sceneCamera = cameras != null && cameras.Current != null ? cameras.Current : Camera.main;
        var currentTargets = targets != null ? targets.Current : null;
        var currentEyes = currentTargets != null ? currentTargets.Eyes : null;
        int targetAntiAliasing = 1;
        if (currentEyes != null)
        {
            if (currentEyes.Length > 0 && currentEyes[0] != null && currentEyes[0].antiAliasing > targetAntiAliasing)
                targetAntiAliasing = currentEyes[0].antiAliasing;
            if (currentEyes.Length > 1 && currentEyes[1] != null && currentEyes[1].antiAliasing > targetAntiAliasing)
                targetAntiAliasing = currentEyes[1].antiAliasing;
        }
        bool vrsActive = vrsCamera != null && vrsCamera.Host != null && vrsCamera.Host.IsAvailable;
        DynamicEyePostFxProbe.ApplySubRectParity(
            ref context,
            sceneCamera,
            pipelineAsset,
            targetAntiAliasing,
            QualitySettings.antiAliasing,
            vrsActive);
        // Fail closed in production until actual GPU-rendered sub-rect viewport bounds
        // are independently verified on the target Unity version and render path.
        if (!subRectDiagnostics)
            context.ViewportParityVerified = false;
    }
}
