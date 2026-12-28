using System;
using Ugevr;
using Valve.VR;

public partial class Injector
{
    VrPerformancePresetHost performancePresets;
    float performanceRefreshHz;
    bool readPerformanceRefresh;
    DynamicEyeTargets dynamicEyes;
    BepInEx.Configuration.ConfigEntry<bool> dynamicSetting;
    BepInEx.Configuration.ConfigEntry<DynamicResolutionUpscaler> dynamicUpscalerSetting;
    BepInEx.Configuration.ConfigEntry<float> dynamicSharpnessSetting;
    DynamicResolutionUpscaler configuredUpscaler;
    float configuredSharpness;
    bool configuredDynamic, performancePaused, resumePerformance, renderingPair, releaseEyesPending;
    partial void ResetOpenVrEyeTextureBounds();

    partial void ApplyUnifiedPerformancePreset(ref bool dynamicRes, ref float minScale, ref VrQualityPreset qualityPreset);

    void InitializePerformancePresets()
    {
        if (performancePresets != null) return;
        if (performancePaused) { resumePerformance = true; return; }
        dynamicSetting = Config.Bind("Rendering", "DynamicResolution", false,
            "Adapt eye render dimensions to completed stereo pairs. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.");
        dynamicUpscalerSetting = Config.Bind("Rendering", "DynamicResolutionUpscaler", DynamicResolutionUpscaler.Auto,
            "Dynamic resolution upscaler: Auto (D3D11 CAS with Bilinear fallback), Bilinear, Cas, or SubRect (zero-copy viewport scaling). UGEVR_DYNRES_UPSCALER overrides this.");
        dynamicSharpnessSetting = Config.Bind("Rendering", "DynamicResolutionSharpness", DynamicResolutionUpscalerConfig.DefaultSharpness,
            "Contrast-adaptive sharpening strength for dynamic resolution CAS upscaling (0.0 to 1.0, default 0.6).");
        configuredDynamic = dynamicSetting.Value;
        configuredUpscaler = dynamicUpscalerSetting.Value;
        configuredSharpness = DynamicResolutionUpscalerConfig.ClampSharpness(dynamicSharpnessSetting.Value);
        bool effectiveDynamic = configuredDynamic;
        float minScale = Config.Bind("Rendering", "DynamicResolutionMinScale", .7f,
            "Lower eye scale limit (0.5 to 1, capped at the maximum).").Value;
        float maxScale = Config.Bind("Rendering", "DynamicResolutionMaxScale", 1f,
            "Upper eye scale limit (0.5 to 1.5). Values above 1 allow supersampling.").Value;
        VrQualityPreset quality = Config.Bind("Rendering", "VrQualityPreset", VrQualityPreset.Off,
            "Reversible Built-in quality caps or SRP scale preset. UGEVR_SRP_QUALITY_PRESET=1 defaults to Balanced, 0 disables presets.").Value;
        float targetHz = Config.Bind("Rendering", "TargetFrameRateHz", 0f,
            "Stereo frame budget in Hz (45 to 240). Zero uses runtime refresh, falling back to 90 Hz.").Value;
        ApplyUnifiedPerformancePreset(ref effectiveDynamic, ref minScale, ref quality);
        var options = VrPerformanceConfig.Resolve(effectiveDynamic, minScale, maxScale, quality, targetHz);
        if (!options.Enabled) return;
        readPerformanceRefresh = options.TargetHz == 0 && !openXRRequested;
        performanceRefreshHz = 0;
        if (options.Dynamic.Enabled)
        {
            var requestedUpscaler = DynamicResolutionUpscalerConfig.ResolveMode(configuredUpscaler);
            ISpatialUpscaler nativeUpscaler = requestedUpscaler == DynamicResolutionUpscaler.Bilinear
                ? null
                : D3D11NativeSpatialUpscaler.TryCreate(openXRRequested, message => Logger.LogWarning(message));
#if UGEVR_V5_MONO
            bool allowSubRect = false;
#else
            bool allowSubRect = true;
#endif
            if (openXRRequested)
            {
                dynamicEyes = new DynamicEyeTargets(options.Dynamic, 16, AllocateOpenXrTargets, DestroyPrivateTargets,
                    requestedUpscaler, configuredSharpness, nativeUpscaler, allowSubRect);
            }
            else
            {
                // Two ARGB32 eyes with depth, plus any color-only diagnostic copies.
                int bytes = 16 + (overlaySettings.CaptureBeforeUi ? 8 : 0) +
                    (overlaySettings.CaptureUncroppedUi ? 8 : 0) + (captureOpaqueLeft ? 4 : 0);
                dynamicEyes = new DynamicEyeTargets(options.Dynamic, bytes, AllocateTargets, DestroyPrivateTargets,
                    requestedUpscaler, configuredSharpness, nativeUpscaler, allowSubRect);
            }
            Logger.LogInfo("VR_DYNRES_UPSCALER requested=" + dynamicEyes.RequestedUpscaler +
                " effective=" + dynamicEyes.EffectiveUpscaler +
                " sharpness=" + dynamicEyes.Sharpness.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        }
        performancePresets = new VrPerformancePresetHost(options, UnityPipelineAccess.GetPipeline,
            message => Logger.LogInfo(message), explicitEyeTargets: true, eyeScale: dynamicEyes);
        if (srpCoordinator != null) srpCoordinator.PerformancePresets = performancePresets;
    }

    static EyeTargetSet AllocateOpenXrTargets(EyeTargetSize size)
    {
        var set = new EyeTargetSet();
        try
        {
            IntPtr unused;
            for (int i = 0; i < 2; ++i)
                set.Eyes[i] = OpenXREyeTarget.Create(size.Width, size.Height, out unused);
            return set;
        }
        catch
        {
            DestroyPrivateTargets(set);
            throw;
        }
    }

    void RefreshPerformancePresets()
    {
        if (performancePaused) return;
        bool settingsChanged = (dynamicSetting != null && dynamicSetting.Value != configuredDynamic) ||
            (dynamicUpscalerSetting != null && dynamicUpscalerSetting.Value != configuredUpscaler) ||
            (dynamicSharpnessSetting != null &&
                DynamicResolutionUpscalerConfig.ClampSharpness(dynamicSharpnessSetting.Value) != configuredSharpness);
        if (resumePerformance || settingsChanged)
        {
            resumePerformance = false;
            DisposePerformancePresets();
            // Auto-Hz needs two display timestamps from the new controller.
            if (openXRRequested) frameTimeTracker.ResetVrPairClock();
            InitializePerformancePresets();
        }
        if (dynamicEyes != null && performancePresets.Stopped) ReleaseDynamicEyes();
    }

    void SelectPerformanceTargets()
    {
        RefreshPerformancePresets();
        if (performancePaused || dynamicEyes == null) return;
        try
        {
            // Session readiness validates the submission dimensions against the
            // launch RenderScale. Keep EyeTarget bound to that native pair.
            dynamicEyes.BeginPair(targets.Size, UnityEngine.SystemInfo.maxTextureSize);
        }
        catch (Exception error) { DisableDynamicEyes(error.Message); }
    }

    EyeTargetSet SelectOpenXrTargets(int width, int height)
    {
        if (performancePaused || dynamicEyes == null) return null;
        renderingPair = true;
        try
        {
            var set = dynamicEyes.BeginPair(width, height, UnityEngine.SystemInfo.maxTextureSize);
            if (set == null) return null;
            var size = dynamicEyes.Size;
            if (OpenXREyeTarget.Matches(set.Eyes[0], size.Width, size.Height, false) &&
                OpenXREyeTarget.Matches(set.Eyes[1], size.Width, size.Height, false)) return set;
            DisableDynamicEyes("lost render target");
            return null;
        }
        catch (Exception error) { DisableDynamicEyes(error.Message); return null; }
    }

    EyeTargetSize SelectOpenXrSubRect()
    {
        return !performancePaused && dynamicEyes != null && dynamicEyes.IsSubRectActive ? dynamicEyes.Size : null;
    }

    void FinishPerformancePair()
    {
        renderingPair = false;
        if (releaseEyesPending) ReleaseDynamicEyes();
    }

    void PausePerformance(bool paused)
    {
        performancePaused = paused;
        if (paused && dynamicEyes != null)
        {
            resumePerformance = true;
            DisposePerformancePresets();
        }
        if (resumePerformance) frameTimeTracker.ResetVrPairClock();
    }

    void DisableDynamicEyes(string reason)
    {
        Logger.LogWarning("VR_PERFORMANCE falling back to base eye targets: " + reason);
        DisposePerformancePresets();
    }

    void ReleaseDynamicEyes()
    {
        // A camera callback can synchronously disable the injector mid-pair.
        if (renderingPair) { releaseEyesPending = true; return; }
        releaseEyesPending = false;
        ResetOpenVrEyeTextureBounds();
        if (dynamicEyes != null) dynamicEyes.Dispose();
        dynamicEyes = null;
    }

    // OpenVR initializes after config binding. Query the HMD once on first submission.
    void RecordPerformancePair(float elapsedMs, long displayTime)
    {
        if (readPerformanceRefresh && system != null)
        {
            readPerformanceRefresh = false;
            try
            {
                var error = ETrackedPropertyError.TrackedProp_Success;
                float hz = system.GetFloatTrackedDeviceProperty(OpenVR.k_unTrackedDeviceIndex_Hmd,
                    ETrackedDeviceProperty.Prop_DisplayFrequency_Float, ref error);
                if (error == ETrackedPropertyError.TrackedProp_Success) performanceRefreshHz = hz;
            }
            catch (Exception) { } // Fall back to 90 Hz.
        }
        performancePresets.CompletedPair(elapsedMs, performanceRefreshHz, displayTime);
    }

    void DisposePerformancePresets()
    {
        if (performancePresets == null) return;
        performancePresets.Dispose();
        if (dynamicEyes != null) ReleaseDynamicEyes();
        if (performancePresets.Dirty)
        {
            Logger.LogWarning("VR_PERFORMANCE restore pending. Retaining original settings for retry.");
            return;
        }
        if (srpCoordinator != null) srpCoordinator.PerformancePresets = null;
        performancePresets = null;
    }
}
