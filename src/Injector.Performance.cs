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
    bool performancePaused, resumePerformance, renderingPair, releaseEyesPending;
    partial void ResetOpenVrEyeTextureBounds();
    partial void ResolvePresetUpscaler(ref DynamicResolutionUpscaler upscaler);
    partial void PopulateSubRectAdmissionContext(bool nativeCasAvailable, ref SubRectAdmissionContext context);
    partial void TryCreateD3D12SpatialUpscaler(bool openXr, Action<string> log, ref ISpatialUpscaler upscaler);

    void BindDynamicControls()
    {
        dynamicSetting = Config.Bind("Rendering", "DynamicResolution",
            UnifiedPerformancePreset.AutoSettingToken,
            "Adapt eye render dimensions to completed stereo pairs (Auto, true, false). Auto inherits from PerformancePreset (enabled on Steam Frame ARM64 and off on desktop); explicit false opts out. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.");
        dynamicUpscalerSetting = Config.Bind("Rendering", "DynamicResolutionUpscaler", DynamicResolutionUpscaler.Auto,
            "Dynamic resolution upscaler: Auto (zero-copy SubRect when Built-in parity holds without VRS, or D3D11/D3D12 CAS with Bilinear fallback), Bilinear, Cas, or SubRect (zero-copy viewport scaling). UGEVR_DYNRES_UPSCALER overrides this.");
        dynamicSharpnessSetting = Config.Bind("Rendering", "DynamicResolutionSharpness", DynamicResolutionUpscalerConfig.DefaultSharpness,
            "Contrast-adaptive sharpening strength for dynamic resolution CAS upscaling (0.0 to 1.0, default 0.6).");
        configuredDynamicRaw = dynamicSetting.Value;
    }

    void InitializePerformancePresets()
    {
        if (performancePresets != null) return;
        if (performancePaused) { resumePerformance = true; return; }
        configuredUpscaler = dynamicUpscalerSetting.Value;
        configuredSharpness = DynamicResolutionUpscalerConfig.ClampSharpness(dynamicSharpnessSetting.Value);
        var options = resolved.Performance(configuredDynamicRaw);
        if (!options.Dynamic.Enabled) resolved.ReportSpatialUpscaler(false, false, null);
        if (!options.Enabled) return;
        readPerformanceRefresh = options.TargetHz == 0 && !openXRRequested;
        performanceRefreshHz = 0;
        if (options.Dynamic.Enabled)
        {
            float sharpness = resolved.ResolveSharpness(configuredSharpness);
            var presetUpscaler = DynamicResolutionUpscaler.Auto;
            ResolvePresetUpscaler(ref presetUpscaler);
            var effectiveConfiguredUpscaler = configuredUpscaler == DynamicResolutionUpscaler.Auto &&
                presetUpscaler != DynamicResolutionUpscaler.Auto
                ? presetUpscaler
                : configuredUpscaler;
            var requestedUpscaler = DynamicResolutionUpscalerConfig.ResolveMode(effectiveConfiguredUpscaler);
            bool predicted = openXRRequested;
#if UGEVR_MONO_D3D12
            if (mono12 != null)
            {
                predicted = true;
            }
#endif
            ISpatialUpscaler nativeUpscaler = requestedUpscaler == DynamicResolutionUpscaler.Bilinear
                ? null
                : TryCreateSpatialUpscaler();
            var admission = BuildSubRectAdmissionContext(nativeUpscaler != null && nativeUpscaler.IsAvailable);
            if (predicted)
            {
                dynamicEyes = new DynamicEyeTargets(options.Dynamic, 16, AllocateOpenXrTargets, DestroyPrivateTargets,
                    requestedUpscaler, sharpness, nativeUpscaler, admission);
            }
            else
            {
                // Two ARGB32 eyes with depth, plus any color-only diagnostic copies.
                int bytes = 16 + (overlaySettings.CaptureBeforeUi ? 8 : 0) +
                    (overlaySettings.CaptureUncroppedUi ? 8 : 0) + (captureOpaqueLeft ? 4 : 0);
                dynamicEyes = new DynamicEyeTargets(options.Dynamic, bytes, AllocateTargets, DestroyPrivateTargets,
                    requestedUpscaler, sharpness, nativeUpscaler, admission);
            }
            ReportSpatialUpscaler();
            Logger.LogInfo("VR_DYNRES_UPSCALER requested=" + dynamicEyes.RequestedUpscaler +
                " effective=" + dynamicEyes.EffectiveUpscaler +
                " sharpness=" + dynamicEyes.Sharpness.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                " reason=" + dynamicEyes.UpscalerReason);
        }
        performancePresets = new VrPerformancePresetHost(options, UnityPipelineAccess.GetPipeline,
            message => Logger.LogInfo(message), explicitEyeTargets: true, eyeScale: dynamicEyes);
        if (srpCoordinator != null) srpCoordinator.PerformancePresets = performancePresets;
    }

    // Extensible API-agnostic CAS upscaler factory:
    // - D3D11 binds D3D11NativeSpatialUpscaler (D3D11SpatialUpscalerBridge native exports).
    // - D3D12 invokes the partial TryCreateD3D12SpatialUpscaler hook ready for D3D12SpatialUpscalerBridge.TryCreate().
    ISpatialUpscaler TryCreateSpatialUpscaler()
    {
        var deviceType = UnityEngine.SystemInfo.graphicsDeviceType;
        if (deviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
        {
            return D3D11NativeSpatialUpscaler.TryCreate(openXRRequested, LogUpscalerWarning);
        }
        if (deviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D12)
        {
            ISpatialUpscaler d3d12Upscaler = null;
            TryCreateD3D12SpatialUpscaler(openXRRequested, LogUpscalerWarning, ref d3d12Upscaler);
            return d3d12Upscaler;
        }
        return null;
    }

    void LogUpscalerWarning(string message)
    {
        Logger.LogWarning(message);
    }

    SubRectAdmissionContext BuildSubRectAdmissionContext(bool nativeCasAvailable)
    {
        var deviceType = UnityEngine.SystemInfo.graphicsDeviceType;
        var context = new SubRectAdmissionContext
        {
            IsOpenVr = !openXRRequested && (resolved == null || resolved.Route.Name == SessionRoute.OpenVr),
            IsD3D11 = deviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11,
            IsD3D12 = deviceType == UnityEngine.Rendering.GraphicsDeviceType.Direct3D12,
            NativeCasAvailable = nativeCasAvailable,
            HasScreenSpacePostFx = true,
            MsaaParityVerified = false,
            ViewportParityVerified = false,
            VrsActive = false
        };
        PopulateSubRectAdmissionContext(nativeCasAvailable, ref context);
        return context;
    }

    void ReportSpatialUpscaler()
    {
        bool requested = dynamicEyes.RequestedUpscaler != DynamicResolutionUpscaler.Bilinear;
        bool active = dynamicEyes.EffectiveUpscaler != DynamicResolutionUpscaler.Bilinear;
        resolved.ReportSpatialUpscaler(requested, active,
            active ? dynamicEyes.EffectiveUpscaler.ToString() : dynamicEyes.UpscalerReason);
    }

    void RefreshDynamicAdmission()
    {
        if (dynamicEyes == null) return;
        var admission = BuildSubRectAdmissionContext(dynamicEyes.HasNativeUpscaler);
        string previousReason = dynamicEyes.UpscalerReason;
        bool changed = dynamicEyes.UpdateAdmission(admission);
        if (changed || previousReason != dynamicEyes.UpscalerReason) ReportSpatialUpscaler();
        if (changed)
        {
            if (!dynamicEyes.IsSubRectMode) ResetOpenVrEyeTextureBounds();
            Logger.LogInfo("VR_DYNRES_UPSCALER transition requested=" + dynamicEyes.RequestedUpscaler +
                " effective=" + dynamicEyes.EffectiveUpscaler +
                " reason=" + dynamicEyes.UpscalerReason);
        }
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
            configuredDynamicRaw = dynamicSetting.Value;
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
            RefreshDynamicAdmission();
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
            RefreshDynamicAdmission();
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
        resolved.ReportSpatialUpscaler(dynamicEyes != null &&
            dynamicEyes.RequestedUpscaler != DynamicResolutionUpscaler.Bilinear, false, "target_unavailable");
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
