using Ugevr;

namespace UGEVR.Controller;

public sealed record QuickSettingsTarget(string Preset, string SteamAppId, string Title, string Flag, string Receipt)
{
    public static QuickSettingsTarget Generic { get; } = new("", "", "Game", "quick-settings", "requested_quick_settings");
    public bool IsGeneric => Preset.Length == 0;

    public static QuickSettingsTarget? Offer(string executable, string build, string gameId, bool storedProfile) =>
        !ProfileStore.ValidHash(build) ? null : (storedProfile ? Match(executable, build, gameId) : null) ?? Generic;

    public static bool HasStoredProfile(long revision, string? shared) => revision > 0 || Guid.TryParseExact(shared, "D", out _);

    // Launch rechecks the actual executable before deploying or creating a session.
    public static QuickSettingsTarget? Match(string executable, string build, string gameId)
    {
        var preset = gameId switch
        {
            "steam:383870" => GamePreset.Parse(GamePreset.ObservedFirewatch),
            "steam:753640" => GamePreset.Parse(GamePreset.AnalogOuter),
            _ => null
        };
        if (preset == null || !string.Equals(Path.GetFileName(executable), preset.Executable, StringComparison.OrdinalIgnoreCase) ||
            build != preset.Sha256) return null;
        return preset.Firewatch
            ? new(preset.Name, preset.SteamId, "Firewatch", "firewatch-quick-settings", "requested_firewatch_quick_settings")
            : new(preset.Name, preset.SteamId, "Outer Wilds", "outer-wilds-quick-settings", "requested_outer_wilds_quick_settings");
    }

    public string[] Arguments() => IsGeneric ? ["--" + Flag, "true"] : ["--steam-app-id", SteamAppId, "--game-preset", Preset, "--" + Flag, "true"];

    internal static Dictionary<string, string> TrackingDefaults(GamePreset game) => new()
    {
        ["UnitsPerMeter"] = game.Units,
        ["RetainGamePitchAndRoll"] = "true",
        ["CameraSlot"] = "2",
        ["CameraPreset1"] = "0,50,0",
        ["CameraPreset2"] = "40,0,-80",
        ["CameraPreset3"] = "-30,25,50"
    };

    public IReadOnlyDictionary<string, ProfileValue> LaunchValues(ProfileResolution profile)
    {
        if (IsGeneric) return profile.Values;
        var game = GamePreset.Parse(Preset);
        var values = new Dictionary<string, ProfileValue>(profile.Values);
        foreach (var (field, value) in TrackingDefaults(game))
        {
            var key = "Tracking." + field;
            if (values[key].Source == "built_in") values[key] = new(value, game.Name);
        }
        if (values["Rendering.RenderScale"].Value == ProfileModel.PluginScale)
            values["Rendering.RenderScale"] = new(game.Scale, game.Name);
        return values;
    }
}
