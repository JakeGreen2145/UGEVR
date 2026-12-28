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
        "Rendering.VrQualityPreset" => ["auto", "off", "quality", "balanced", "performance"],
        "FoveatedRendering.Mode" => ["auto", "off", "conservative", "balanced", "performance"],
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
