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
