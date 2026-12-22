using System.Globalization;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopTrackingEvidence
{
    internal static string? Read(LibraryGame game, IReadOnlyDictionary<string, string>? view,
        string setting, ProfileResolution saved, DateTime now)
    {
        if (view == null || !saved.Values.TryGetValue(setting, out var value)) return null;
        string? Get(string key) => view.GetValueOrDefault(key);
        bool Number(string key, out long value) =>
            long.TryParse(Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out value);

        if (!string.Equals(game.Executable, Get("executable"), StringComparison.OrdinalIgnoreCase) ||
            game.GameId != Get("profile_game_id") || Get("owned_process") != "true" ||
            Get("process_identity") != "matched" || Get("state") != "active" ||
            Get("runtime_ready") != "true" || Get("injector_status") != "fresh" ||
            !Guid.TryParseExact(Get("run_id"), "D", out var run) || run == Guid.Empty ||
            Get("tracking_command_run_id") != Get("run_id") ||
            !Number("last_command_revision", out long revision) || revision <= 0 ||
            !Number("tracking_command_revision", out long command) || revision != command ||
            !Number("acknowledged_revision", out long ack) || ack > revision ||
            !Number("injector_sample_utc_ticks", out long sample) || sample <= 0 ||
            now.Ticks - sample > TimeSpan.FromSeconds(10).Ticks || sample > now.Ticks ||
            !Number("tracking_command_write_utc_ticks", out long written) || written <= 0 || written > now.Ticks)
            return null;

        string expected = value.Value;
        string? requested, observed;
        switch (setting)
        {
            case "Tracking.UnitsPerMeter":
                requested = Get("tracking_command_units");
                observed = Get("live_Tracking_UnitsPerMeter");
                break;
            case "Tracking.RetainGamePitchAndRoll":
                requested = Get("tracking_command_tilt");
                observed = Get("live_Tracking_RetainGamePitchAndRoll");
                break;
            case "Tracking.CameraSlot":
                if (expected == "0") expected = "0:0,0,0";
                else if (saved.Values.TryGetValue("Tracking.CameraPreset" + expected, out var position))
                    expected += ":" + position.Value;
                else return null;
                requested = Get("tracking_command_camera");
                observed = Get("camera_offset");
                break;
            default:
                return null;
        }
        if (requested != expected) return null;

        if (Number("cancelled_revision", out long cancelled) && cancelled >= revision)
            return cancelled == revision && written <= sample ? $"Command {revision} was cancelled." : null;
        if (Get("injector_error") is { Length: > 0 }) return null;
        if (ack < revision) return $"Waiting for injector acknowledgment of command {revision}.";
        if (written > sample || observed != requested ||
            (setting != "Tracking.CameraSlot" &&
             (!Number("tracking_revision", out long tracking) || tracking != revision)))
            return null;

        return $"Injector acknowledged this value in command {revision}.";
    }
}
