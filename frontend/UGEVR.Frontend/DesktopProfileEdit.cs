using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopProfileEdit
{
    internal static string Category(string key) =>
        key.StartsWith("Motion.") ? "Motion && Interaction" :
        key.StartsWith("Tracking.") || key.StartsWith("Rendering.Overlay") ? "HUD && Tracking" :
        "Runtime && Graphics";

    internal static string[] Choices(ProfileSetting setting) => setting.Name switch
    {
        "Rendering.Runtime" => ["auto", "openxr", "openvr"],
        "Rendering.PerformancePreset" => ["auto", "quality", "balanced", "performance", "custom"],
        "Rendering.DynamicResolutionUpscaler" => ["auto", "cas", "bilinear"],
        "Rendering.VrQualityPreset" => ["auto", "off", "quality", "balanced", "performance"],
        "FoveatedRendering.Mode" => ["auto", "off", "conservative", "balanced", "performance"],
        "FoveatedRendering.PassScope" => ["auto", "opaque", "safe", "full"],
        "Rendering.Spectator" => ["plugin", "off", "left-upright", "right-upright", "left-flipped", "right-flipped"],
        "Rendering.PortalLockMode" => ["world-locked", "recenter-on-command"],
        "Rendering.OverlayFollow" => ["plugin", "fixed", "head"],
        "Motion.Aim" => ["plugin", "auto", "off", "right", "left", "two-right", "two-left"],
        "Motion.Movement" => ["plugin", "off", "body", "head", "left", "right"],
        "Motion.Turn" => ["plugin", "off", "snap", "smooth"],
        "Motion.HandBumpAction" => ["plugin", "off", "bump", "trigger", "grip"],
        "Motion.Haptics" or "Motion.Roomscale" or "Motion.AutoHeldAttachment" or "Motion.VisibleSurfaceSnapping"
            or "Motion.HandBumpInteraction" or "Motion.HandBumpHaptics" => ["plugin", "true", "false"],
        "Tracking.CameraSlot" => ["0", "1", "2", "3"],
        _ when setting.Type == ProfileValueType.Boolean => setting.DefaultValue is "plugin" or "auto"
            ? [setting.DefaultValue, "true", "false"] : ["true", "false"],
        _ => []
    };

    internal static string Hint(ProfileSetting setting) => setting.Name switch
    {
        "Motion.Aim" => "6DOF aim. Auto lets the plugin or adapter choose.",
        "Motion.AimTarget" => "Enter adapter or a relative path below the camera.",
        "Motion.MoveSpeed" => "0–6 meters per second",
        "Motion.SnapDegrees" => "5–90 degrees",
        "Motion.SmoothDegreesPerSecond" => "15–360 degrees per second",
        "Motion.AutoHeldAttachment" => "Discover held objects automatically.",
        "Rendering.PerformancePreset" => "Unified VR performance preset. Auto picks hardware-aware defaults; custom uses manual per-feature settings.",
        "Rendering.DynamicResolution" => "Dynamically scale eye resolution to maintain frame rate.",
        "Rendering.DynamicResolutionUpscaler" => "Upscaler used with dynamic resolution (auto, CAS sharpening, or bilinear).",
        "Rendering.DynamicResolutionMinScale" => "Minimum dynamic resolution scale (auto or 0.5–1)",
        "Rendering.DynamicResolutionSharpness" => "CAS sharpening strength for dynamic resolution (0–1)",
        "Rendering.VrQualityPreset" => "VR quality tier for shadow, LOD, and post-processing caps.",
        "Rendering.OpenXrSpaceWarp" => "OpenXR Application SpaceWarp motion-vector reprojection. Auto engages under sustained GPU load.",
        "Rendering.BuiltInShadowReuse" => "Reuse Built-in pipeline directional shadows across stereo eyes.",
        "Rendering.HiddenAreaMesh" => "Mask pixels hidden outside the headset lens area to reduce GPU shading work.",
        "FoveatedRendering.Mode" => "Variable-rate shading foveation tier. Auto selects safe hardware defaults.",
        "FoveatedRendering.EyeTracked" => "Use gaze tracking for foveated rendering when eye tracking is available.",
        "FoveatedRendering.PassScope" => "Render passes covered by foveated VRS (auto, opaque only, safe extended, or full).",
        "Rendering.RenderScale" => "Eye resolution multiplier (0.25–2)",
        "Tracking.UnitsPerMeter" => "World scale in game units per meter",
        _ when setting.Type == ProfileValueType.Millimeters => "Camera offset in millimeters (X,Y,Z)",
        _ => System.Text.RegularExpressions.Regex.Replace(setting.Name.Split('.')[1], "(?<=[a-z])(?=[A-Z0-9])", " ")
    };

    internal static string Label(ProfileSetting setting) =>
        (ProfileHotReload.ClassifyProfileSetting(setting.Name) switch
        {
            HotReloadTier.Instant => "Live (applies immediately)",
            HotReloadTier.ComponentReload or HotReloadTier.VrReinit => "Live if supported / restart",
            _ => "Requires game restart"
        }) + " · " + setting.Name;

    internal static string SaveEffect(ProfileSetting setting) =>
        ProfileHotReload.ClassifyProfileSetting(setting.Name) is HotReloadTier.ComponentReload or HotReloadTier.VrReinit
            ? "Review the saved plan to check live support. Otherwise restart the game."
            : setting.Apply == ApplyRequirement.Live
            ? "Saving sends no injector command. Review and apply separately to change a running session."
            : "Requires game restart. The saved value is for the next launch.";

    internal static string Saved(ProfileSetting setting, string value) =>
        $"Saved {setting.Name} = {value}. " + SaveEffect(setting);
}
