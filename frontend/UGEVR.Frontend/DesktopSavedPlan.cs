using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopSavedPlan
{
    internal static string LiveChanges(IReadOnlyDictionary<string, string> preview)
    {
        var changes = new List<string>();
        var restart = new List<string>();
        foreach (var key in preview.Keys)
        {
            if (!key.StartsWith("desired_", StringComparison.Ordinal)) continue;
            var field = key["desired_".Length..];
            var current = preview.GetValueOrDefault("current_" + field);
            if (current == null || preview.GetValueOrDefault(field + "_pending") != (preview[key] == current ? "false" : "true"))
                throw new IOException("The plan has inconsistent changes. Review again.");
        }
        foreach (var (key, pending) in preview)
        {
            if (!key.EndsWith("_pending", StringComparison.Ordinal) || pending == "false") continue;
            var field = key[..^"_pending".Length];
            if (pending == "true" && preview.GetValueOrDefault(field + "_apply") == "restart")
            {
                if (!ProfileModel.Settings.ContainsKey(Program.ProfileFieldLabel(field)) ||
                    !preview.ContainsKey("desired_" + field))
                    throw new IOException("Incomplete restart change. Review again.");
                restart.Add(Program.ProfileFieldLabel(field));
                continue;
            }
            var label = field switch
            {
                "Tracking_UnitsPerMeter" => "Game units per meter",
                "Tracking_RetainGamePitchAndRoll" => "Keep game pitch and roll",
                "Tracking_CameraSlot" => "Camera slot",
                _ when ProfileModel.Settings.ContainsKey(Program.ProfileFieldLabel(field)) &&
                    ProfileHotReload.ClassifyProfileSetting(Program.ProfileFieldLabel(field)) is
                        HotReloadTier.ComponentReload or HotReloadTier.VrReinit => Program.ProfileFieldLabel(field),
                _ => throw new IOException("The plan includes a change that cannot be applied live.")
            };
            if (pending != "true" || preview.GetValueOrDefault(field + "_apply") != "live" ||
                preview.GetValueOrDefault("current_" + field) is not { Length: > 0 } current ||
                preview.GetValueOrDefault("desired_" + field) is not { Length: > 0 } desired ||
                current.Any(char.IsControl) || desired.Any(char.IsControl))
                throw new IOException("Incomplete live change. Review again.");
            changes.Add($"{label}: {current} → {desired}");
        }
        if (changes.Count == 0) throw new IOException("The plan did not identify any live changes.");
        if (restart.Count > 0)
            changes.Add("Saved for next launch (excluded from live apply): " + string.Join(", ", restart));
        return string.Join(Environment.NewLine, changes);
    }
}
