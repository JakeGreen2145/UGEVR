using UGEVR.Controller;

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

foreach (var setting in ProfileModel.Settings.Values)
{
    var tier = ProfileHotReload.ClassifyProfileSetting(setting.Name);
    var expected = setting.Name == "Rendering.RenderScale" ? HotReloadTier.VrReinit :
        setting.Name.StartsWith("Rendering.Overlay") || setting.Name is "Motion.Movement" or "Motion.Turn" or
            "Motion.SnapDegrees" or "Motion.SmoothDegreesPerSecond" ? HotReloadTier.ComponentReload :
        setting.Apply == ApplyRequirement.Live ? HotReloadTier.Instant : HotReloadTier.GameRestart;
    Require(tier == expected, setting.Name);
}
Require(ProfileModel.Settings["Rendering.RenderScale"].Apply == ApplyRequirement.Restart, "Offline metadata must not claim an unverified runtime capability.");
Require(ProfileModel.Settings["Rendering.PortalMode"].DefaultValue == "false", "Portal Mode is opt-in.");
var graphics = ProfileModel.Parse("[Rendering]\nDynamicResolution=True\nVrQualityPreset=Balanced\n" +
    "[FoveatedRendering]\nMode=Performance\nEyeTracked=False\n[Motion]\nAim=auto\n");
Require(graphics.Values["FoveatedRendering.Mode"] == "performance" &&
    graphics.Values["Rendering.VrQualityPreset"] == "balanced" &&
    ProfileModel.Parse(ProfileModel.Serialize(graphics)).Values.SequenceEqual(graphics.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal)),
    "Graphics overrides and automatic aim round-trip.");
foreach (var (key, value) in new[] { ("Rendering.DynamicResolution", "maybe"), ("Rendering.VrQualityPreset", "fast"),
    ("FoveatedRendering.Mode", "quality"), ("FoveatedRendering.EyeTracked", "yes"), ("Motion.Aim", "either") })
{
    try { ProfileModel.Validate(key, value); throw new InvalidOperationException("Accepted invalid " + key); }
    catch (FormatException) { }
}
var portal = ProfileModel.Parse("[Rendering]\nPortalMode=True\nPortalWidthMeters=2.400\nPortalHeightMeters=1.35\nPortalDistanceMeters=3\nPortalLockMode=recenter-on-command\n");
Require(portal.Values["Rendering.PortalMode"] == "true" && portal.Values["Rendering.PortalWidthMeters"] == "2.4" &&
    ProfileModel.Parse(ProfileModel.Serialize(portal)).Values.SequenceEqual(portal.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal)),
    "Portal settings round-trip as normalized profile values.");
Require(ProfileHotReload.ClassifySet(portal.Values.Keys, []).SequenceEqual([HotReloadTier.GameRestart]),
    "Changing Portal Mode or its geometry requires a game restart.");
foreach (var (setting, value) in new[] { ("PortalMode", "yes"), ("PortalWidthMeters", "NaN"),
    ("PortalHeightMeters", "0"), ("PortalDistanceMeters", "Infinity"), ("PortalLockMode", "head-locked") })
{
    try
    {
        ProfileModel.Validate("Rendering." + setting, value);
        throw new InvalidOperationException("Invalid portal setting was accepted.");
    }
    catch (FormatException) { }
}

foreach (var component in new[] { AdaptationChange.Overlay, AdaptationChange.Hud, AdaptationChange.InputAdapter, AdaptationChange.TrackedAttachment, AdaptationChange.LuaScript })
    Require(ProfileHotReload.ClassifyAdaptation(component) == HotReloadTier.ComponentReload, component.ToString());
foreach (var vrChange in new[] { AdaptationChange.Swapchain, AdaptationChange.XrSession })
    Require(ProfileHotReload.ClassifyAdaptation(vrChange) == HotReloadTier.VrReinit, vrChange.ToString());
Require(ProfileHotReload.ClassifyAdaptation(AdaptationChange.EngineBootstrap) == HotReloadTier.GameRestart, "Engine bootstrap");

var mixed = ProfileHotReload.ClassifySet(
    ["Rendering.RenderScale", "Tracking.CameraSlot", "Tracking.CameraPreset1", "Tracking.UnitsPerMeter"],
    [AdaptationChange.XrSession, AdaptationChange.Hud, AdaptationChange.EngineBootstrap]);
Require(mixed.SequenceEqual([HotReloadTier.Instant, HotReloadTier.ComponentReload, HotReloadTier.VrReinit, HotReloadTier.GameRestart]),
    "Mixed changes preserve every tier once in lifecycle order.");
Require(ProfileHotReload.ClassifySet([], []).Length == 0, "Empty changes have no tier.");
try
{
    ProfileHotReload.ClassifySet(["Tracking.CameraSlot", "Tracking.CameraSlot99"], []);
    throw new InvalidOperationException("An unknown setting must refuse the entire classification.");
}
catch (ArgumentException error) when (error.ParamName == "setting") { }
try
{
    ProfileHotReload.ClassifyAdaptation((AdaptationChange)99);
    throw new InvalidOperationException("Unknown adaptation category was accepted.");
}
catch (ArgumentOutOfRangeException) { }

Console.WriteLine("PASS hot reload tiers, mixed changes, unknown changes, and V1 apply metadata");
PlanChecks.Run();
ExecutorChecks.Run();
