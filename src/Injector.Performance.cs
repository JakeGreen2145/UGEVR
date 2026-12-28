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
    bool configuredDynamic, performancePaused, resumePerformance, renderingPair, releaseEyesPending;

    void InitializePerformancePresets()
    {
        if (performancePresets != null) return;
        if (performancePaused) { resumePerformance = true; return; }
        bool frameStandalone = resolved != null && resolved.FrameArm64;
        dynamicSetting = Config.Bind("Rendering", "DynamicResolution", frameStandalone,
            "Adapt eye render dimensions to completed stereo pairs. Enabled by default on Steam Frame standalone to hold 72 Hz across heavy scenes. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.");
        configuredDynamic = dynamicSetting.Value;
        var options = resolved.Performance(
            configuredDynamic,
            Config.Bind("Rendering", "DynamicResolutionMinScale", .7f,
                "Lower eye scale limit (0.5 to 1, capped at the maximum).").Value,
            Config.Bind("Rendering", "DynamicResolutionMaxScale", 1f,
                "Upper eye scale limit (0.5 to 1.5). Values above 1 allow supersampling.").Value,
            Config.Bind("Rendering", "VrQualityPreset", VrQualityPreset.Off,
                "Reversible Built-in quality caps or SRP scale preset. UGEVR_SRP_QUALITY_PRESET=1 defaults to Balanced, 0 disables presets.").Value,
            Config.Bind("Rendering", "TargetFrameRateHz", 0f,
                "Stereo frame budget in Hz (45 to 240). Zero uses runtime refresh, falling back to 90 Hz.").Value);
        if (!options.Enabled) return;
        readPerformanceRefresh = options.TargetHz == 0 && !openXRRequested;
        performanceRefreshHz = 0;
        if (options.Dynamic.Enabled && openXRRequested)
            dynamicEyes = new DynamicEyeTargets(options.Dynamic, 16, AllocateOpenXrTargets, DestroyPrivateTargets);
        else if (options.Dynamic.Enabled)
        {
            // Two ARGB32 eyes with depth, plus any color-only diagnostic copies.
            int bytes = 16 + (overlaySettings.CaptureBeforeUi ? 8 : 0) +
                (overlaySettings.CaptureUncroppedUi ? 8 : 0) + (captureOpaqueLeft ? 4 : 0);
            dynamicEyes = new DynamicEyeTargets(options.Dynamic, bytes, AllocateTargets, DestroyPrivateTargets);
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
        if (resumePerformance || (dynamicSetting != null && dynamicSetting.Value != configuredDynamic))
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
