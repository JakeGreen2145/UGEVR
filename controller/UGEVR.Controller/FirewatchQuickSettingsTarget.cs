namespace UGEVR.Controller;

// Preserve the original Firewatch-only preflight for existing callers.
public static class FirewatchQuickSettingsTarget
{
    public static (string Preset, string SteamAppId)? Match(string executable, string build, string gameId)
    {
        var target = QuickSettingsTarget.Match(executable, build, gameId);
        return target is { SteamAppId: "383870" } ? (target.Preset, target.SteamAppId) : null;
    }
}
