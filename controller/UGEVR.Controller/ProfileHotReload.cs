namespace UGEVR.Controller;

public enum HotReloadTier { Instant, ComponentReload, VrReinit, GameRestart }

public enum AdaptationChange { Overlay, Hud, InputAdapter, Swapchain, XrSession, EngineBootstrap, TrackedAttachment, LuaScript }

/// <summary>Describes planned lifecycle scope. Runtime support and permission to apply are separate.</summary>
public static class ProfileHotReload
{
    public static HotReloadTier ClassifyProfileSetting(string setting) => setting switch
    {
        "Tracking.UnitsPerMeter" or "Tracking.CameraSlot" or "Tracking.RetainGamePitchAndRoll"
            => HotReloadTier.Instant,
        "Rendering.OverlayPlaneDistanceMeters" or "Rendering.OverlayPanelWidthMeters" or "Rendering.OverlayFollow" or
        "Motion.Movement" or "Motion.Turn" or "Motion.SnapDegrees" or "Motion.SmoothDegreesPerSecond"
            => HotReloadTier.ComponentReload,
        "Rendering.RenderScale" => HotReloadTier.VrReinit,
        "Rendering.PerformancePreset" or
        "Rendering.DynamicResolution" or "Rendering.DynamicResolutionUpscaler" or
        "Rendering.DynamicResolutionMinScale" or "Rendering.DynamicResolutionSharpness" or
        "Rendering.VrQualityPreset" or
        "Rendering.OpenXrSpaceWarp" or "Rendering.BuiltInShadowReuse" or "Rendering.HiddenAreaMesh" or
        "FoveatedRendering.Mode" or "FoveatedRendering.EyeTracked" or "FoveatedRendering.PassScope" or
        "Rendering.Runtime" or "Rendering.PortalMode" or "Rendering.PortalWidthMeters" or "Rendering.PortalHeightMeters" or
        "Rendering.PortalDistanceMeters" or "Rendering.PortalLockMode" => HotReloadTier.GameRestart,
        "Rendering.EyeNearClipLimitMeters" or "Rendering.Spectator" or "Rendering.SuppressRedundantDesktopRender" or "Rendering.PoseCompletionWaitMs" or
        "Tracking.BaseXHalfLifeMs" or "Tracking.BaseYHalfLifeMs" or "Tracking.BaseZHalfLifeMs" or
        "Tracking.BaseYawHalfLifeMs" or "Tracking.CameraPreset1" or "Tracking.CameraPreset2" or "Tracking.CameraPreset3" or
        "Motion.Aim" or "Motion.AimTarget" or "Motion.MoveSpeed" or
        "Motion.AutoHeldAttachment" or "Motion.VisibleSurfaceSnapping" or
        "Motion.HandBumpInteraction" or "Motion.HandBumpHaptics" or "Motion.HandBumpAction" or
        "Motion.Haptics" or "Motion.Roomscale" or "Motion.BlockingLayers"
            => HotReloadTier.GameRestart,
        _ => throw new ArgumentException("Unclassified profile setting.", nameof(setting))
    };

    public static HotReloadTier ClassifyAdaptation(AdaptationChange change) => change switch
    {
        AdaptationChange.Overlay or AdaptationChange.Hud or AdaptationChange.InputAdapter or
        AdaptationChange.TrackedAttachment or AdaptationChange.LuaScript => HotReloadTier.ComponentReload,
        AdaptationChange.Swapchain or AdaptationChange.XrSession => HotReloadTier.VrReinit,
        AdaptationChange.EngineBootstrap => HotReloadTier.GameRestart,
        _ => throw new ArgumentOutOfRangeException(nameof(change))
    };

    public static HotReloadTier[] ClassifySet(IEnumerable<string> profileSettings, IEnumerable<AdaptationChange> adaptationChanges) =>
        profileSettings.Select(ClassifyProfileSetting).Concat(adaptationChanges.Select(ClassifyAdaptation))
            .Distinct().Order().ToArray();
}
