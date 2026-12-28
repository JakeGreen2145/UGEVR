using System;
using Ugevr;
using Valve.VR;

public partial class Injector
{
    VrPerformancePresetHost performancePresets;
    float performanceRefreshHz;
    bool readPerformanceRefresh;

    void InitializePerformancePresets()
    {
        if (performancePresets != null) return;
        var options = VrPerformanceConfig.Resolve(
            Config.Bind("Rendering", "DynamicResolution", false,
                "Adapt supported SRP renderScale to completed stereo pairs. UGEVR_SRP_DYNAMIC_RESOLUTION overrides this.").Value,
            Config.Bind("Rendering", "DynamicResolutionMinScale", .7f,
                "Lower SRP scale limit (0.5 to 1, capped at the maximum).").Value,
            Config.Bind("Rendering", "DynamicResolutionMaxScale", 1f,
                "Upper SRP scale limit (0.5 to 1.5). Values above 1 allow supersampling.").Value,
            Config.Bind("Rendering", "VrQualityPreset", VrQualityPreset.Off,
                "Reversible Built-in quality caps or SRP scale preset. UGEVR_SRP_QUALITY_PRESET=1 defaults to Balanced, 0 disables presets.").Value,
            Config.Bind("Rendering", "TargetFrameRateHz", 0f,
                "Stereo frame budget in Hz (45 to 240). Zero uses runtime refresh, falling back to 90 Hz.").Value);
        if (!options.Enabled) return;
        readPerformanceRefresh = options.TargetHz == 0 && !openXRRequested;
        performanceRefreshHz = 0;
        performancePresets = new VrPerformancePresetHost(options, UnityPipelineAccess.GetPipeline,
            message => Logger.LogInfo(message), explicitEyeTargets: true);
        if (srpCoordinator != null) srpCoordinator.PerformancePresets = performancePresets;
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
        if (performancePresets.Dirty)
        {
            Logger.LogWarning("VR_PERFORMANCE restore pending. Retaining original settings for retry.");
            return;
        }
        performancePresets = null;
    }
}
