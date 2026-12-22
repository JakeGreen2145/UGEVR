namespace UGEVR.Controller;

public static class FirewatchQuickSettingsTarget
{
    // Desktop preflight mirrors the validated preset identity. Launch still checks the actual file.
    public static (string Preset, string SteamAppId)? Match(string executable, string build, string gameId)
    {
        var preset = Ugevr.GamePreset.Parse(Ugevr.GamePreset.ObservedFirewatch);
        if (gameId != "steam:" + preset.SteamId ||
            !string.Equals(Path.GetFileName(executable), preset.Executable, StringComparison.OrdinalIgnoreCase) ||
            build != preset.Sha256)
            return null;

        return (preset.Name, preset.SteamId);
    }
}
