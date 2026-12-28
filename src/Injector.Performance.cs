using System;
using Ugevr;
using Valve.VR;

public partial class Injector
{
    VrPerformancePresetHost performancePresets;
    float performanceRefreshHz;
    bool readPerformanceRefresh;
    DynamicEyeTargets dynamicEyes;
    BepInEx.Configuration.ConfigEntry<string> dynamicSetting;
    BepInEx.Configuration.ConfigEntry<DynamicResolutionUpscaler> dynamicUpscalerSetting;
    BepInEx.Configuration.ConfigEntry<float> dynamicSharpnessSetting;
    DynamicResolutionUpscaler configuredUpscaler;
    float configuredSharpness;
    string configuredDynamicRaw;
    bool resolvedBuiltInShadowReuse;
    internal bool PerformancePresetBuiltInShadowReuse => resolvedBuiltInShadowReuse;
    bool performancePaused, resumePerformance, renderingPair, releaseEyesPending;
    partial void ResetOpenVrEyeTextureBounds();

    partial void ApplyUnifiedPerformancePreset(string rawDynamicRes, string rawMinScale, string rawQualityPreset,
        ref bool dynamicRes, ref float minScale, ref VrQualityPreset qualityPreset, ref bool builtInShadowReuse);

    const string AutoPerformanceToken = "Auto";

    static bool ParseDynamicBoolSetting(string raw)
    {
        if (String.IsNullOrEmpty(raw)) return false;
        string trimmed = raw.Trim();
        return String.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
            String.Equals(trimmed, "on", StringComparison.OrdinalIgnoreCase) ||
            String.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase) ||
            trimmed == "1";
    }

    static float ParseDynamicMinScaleSetting(string raw)
    {
        if (!String.IsNullOrEmpty(raw))
        {
            float parsed;
            if (Single.TryParse(raw.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out parsed) &&
                !Single.IsNaN(parsed) && !Single.IsInfinity(parsed))
                return parsed;
        }
        return .7f;
    }

    static VrQualityPreset ParseVrQualityPresetSetting(string raw)
    {
        if (!String.IsNullOrEmpty(raw))
        {
            string trimmed = raw.Trim();
            if (!String.Equals(trimmed, AutoPerformanceToken, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    object parsed = Enum.Parse(typeof(VrQualityPreset), trimmed, true);
                    if (parsed is VrQualityPreset) return (VrQualityPreset)parsed;
                }
                catch (ArgumentException) { }
            }
        }
        return VrQualityPreset.Off;
    }

    void InitializePerformancePresets()
    {
        if (performancePresets != null) return;
        if (performancePaused) { resumePerformance = true; return; }
        dynamicSetting = Config.Bind("Rendering", "DynamicResolution", AutoPerformanceToken,
            "Adapt eye render dimensions to completed stereo pairs (Auto, true, false). Auto inherits from PerformancePreset; explicit false opts out. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.");
        dynamicUpscalerSetting = Config.Bind("Rendering", "DynamicResolutionUpscaler", DynamicResolutionUpscaler.Auto,
            "Dynamic resolution upscaler: Auto (D3D11 CAS with Bilinear fallback), Bilinear, Cas, or SubRect (zero-copy viewport scaling). UGEVR_DYNRES_UPSCALER overrides this.");
        dynamicSharpnessSetting = Config.Bind("Rendering", "DynamicResolutionSharpness", DynamicResolutionUpscalerConfig.DefaultSharpness,
            "Contrast-adaptive sharpening strength for dynamic resolution CAS upscaling (0.0 to 1.0, default 0.6).");
        configuredDynamicRaw = dynamicSetting.Value;
        configuredUpscaler = dynamicUpscalerSetting.Value;
        configuredSharpness = DynamicResolutionUpscalerConfig.ClampSharpness(dynamicSharpnessSetting.Value);
        string rawMinScale = Config.Bind("Rendering", "DynamicResolutionMinScale", AutoPerformanceToken,
            "Lower eye scale limit (Auto, or 0.5 to 1.0). Auto inherits from PerformancePreset.").Value;
        float maxScale = Config.Bind("Rendering", "DynamicResolutionMaxScale", 1f,
            "Upper eye scale limit (0.5 to 1.5). Values above 1 allow supersampling.").Value;
        string rawQuality = Config.Bind("Rendering", "VrQualityPreset", AutoPerformanceToken,
            "Reversible Built-in quality caps or SRP scale preset (Auto, Off, Quality, Balanced, Performance). Auto inherits from PerformancePreset. UGEVR_SRP_QUALITY_PRESET overrides this.").Value;
        float targetHz = Config.Bind("Rendering", "TargetFrameRateHz", 0f,
            "Stereo frame budget in Hz (45 to 240). Zero uses runtime refresh, falling back to 90 Hz.").Value;
        bool effectiveDynamic = ParseDynamicBoolSetting(configuredDynamicRaw);
        float minScale = ParseDynamicMinScaleSetting(rawMinScale);
        VrQualityPreset quality = ParseVrQualityPresetSetting(rawQuality);
        bool builtInShadowReuse = false;
        ApplyUnifiedPerformancePreset(configuredDynamicRaw, rawMinScale, rawQuality,
            ref effectiveDynamic, ref minScale, ref quality, ref builtInShadowReuse);
        resolvedBuiltInShadowReuse = builtInShadowReuse;
        var options = resolved.Performance(effectiveDynamic, minScale, maxScale, quality, targetHz);
        if (!options.Enabled) return;
        readPerformanceRefresh = options.TargetHz == 0 && !openXRRequested;
        performanceRefreshHz = 0;
        if (options.Dynamic.Enabled)
        {
            var requestedUpscaler = DynamicResolutionUpscalerConfig.ResolveMode(configuredUpscaler);
            ISpatialUpscaler nativeUpscaler = requestedUpscaler == DynamicResolutionUpscaler.Bilinear
                ? null
                : D3D11NativeSpatialUpscaler.TryCreate(openXRRequested, message => Logger.LogWarning(message));
            var admission = BuildSubRectAdmissionContext(nativeUpscaler != null && nativeUpscaler.IsAvailable);
            if (openXRRequested)
            {
                dynamicEyes = new DynamicEyeTargets(options.Dynamic, 16, AllocateOpenXrTargets, DestroyPrivateTargets,
                    requestedUpscaler, configuredSharpness, nativeUpscaler, admission);
            }
            else
            {
                // Two ARGB32 eyes with depth, plus any color-only diagnostic copies.
                int bytes = 16 + (overlaySettings.CaptureBeforeUi ? 8 : 0) +
                    (overlaySettings.CaptureUncroppedUi ? 8 : 0) + (captureOpaqueLeft ? 4 : 0);
                dynamicEyes = new DynamicEyeTargets(options.Dynamic, bytes, AllocateTargets, DestroyPrivateTargets,
                    requestedUpscaler, configuredSharpness, nativeUpscaler, admission);
            }
            Logger.LogInfo("VR_DYNRES_UPSCALER requested=" + dynamicEyes.RequestedUpscaler +
                " effective=" + dynamicEyes.EffectiveUpscaler +
                " sharpness=" + dynamicEyes.Sharpness.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                " reason=" + dynamicEyes.UpscalerReason);
        }
        performancePresets = new VrPerformancePresetHost(options, UnityPipelineAccess.GetPipeline,
            message => Logger.LogInfo(message), explicitEyeTargets: true, eyeScale: dynamicEyes);
        if (srpCoordinator != null) srpCoordinator.PerformancePresets = performancePresets;
    }

    SubRectAdmissionContext BuildSubRectAdmissionContext(bool nativeCasAvailable)
    {
        bool isOpenVr = !openXRRequested && (resolved == null || resolved.Route.Name == SessionRoute.OpenVr);
        bool isD3d11 = UnityEngine.SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11;
        object pipelineAsset = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
        UnityEngine.Camera sceneCamera = UnityEngine.Camera.main;
        bool hasPostFx = DynamicResolutionUpscalerConfig.ProbeCameraHasScreenSpacePostFx(sceneCamera, pipelineAsset);
        bool msaaVerified = false;
        bool viewportVerified = false;
        if (isOpenVr && isD3d11 && sceneCamera != null)
        {
            bool targetMsaaOk = targets?.Current?.Eyes?[0] == null || targets.Current.Eyes[0].antiAliasing <= 1;
            msaaVerified = targetMsaaOk && (!sceneCamera.allowMSAA || UnityEngine.QualitySettings.antiAliasing <= 1);
            bool fullRect = UnityValue.Same(sceneCamera.rect, new UnityEngine.Rect(0f, 0f, 1f, 1f));
            bool noOverlayCapture = !overlaySettings.CaptureBeforeUi && !overlaySettings.CaptureUncroppedUi && !captureOpaqueLeft;
            bool notStacked = viewport == null || !viewport.Stacked;
            viewportVerified = fullRect && noOverlayCapture && notStacked;
        }
        return new SubRectAdmissionContext
        {
            IsOpenVr = isOpenVr,
            IsD3D11 = isD3d11,
            NativeCasAvailable = nativeCasAvailable,
            HasScreenSpacePostFx = hasPostFx,
            MsaaParityVerified = msaaVerified,
            ViewportParityVerified = viewportVerified
        };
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
        bool settingsChanged = (dynamicSetting != null && !String.Equals(dynamicSetting.Value, configuredDynamicRaw, StringComparison.Ordinal)) ||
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
        resolved.Record(SessionFeature.DynamicResolution, true, false, "target_unavailable");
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
