using System.Globalization;
using System.Text;
using Ugevr;

namespace UGEVR.Controller;

internal static partial class Program
{
    // Supplemental evidence only. A partial, invalid, or superseded command supplies no tracking claim.
    static void AddTrackingCommandEvidence(string directory, Dictionary<string, string> view, long revision)
    {
        if (revision <= 0 || view.GetValueOrDefault("injector_status") != "fresh" ||
            !view.ContainsKey("profile_game_id")) return;

        try
        {
            using var stream = new FileStream(Path.Combine(directory, "command.txt"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is 0 or > 4096) return;
            long written = File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            var command = new Dictionary<string, string>(StringComparer.Ordinal);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                int separator = line.IndexOf('=');
                if (separator <= 0 || !command.TryAdd(line[..separator], line[(separator + 1)..])) return;
            }
            if (command.GetValueOrDefault("run_id") != view["run_id"] ||
                command.GetValueOrDefault("revision") != Number(revision) ||
                command.GetValueOrDefault("enabled") != "true" ||
                command.Keys.Any(key => key is not ("run_id" or "revision" or "enabled" or "units_per_meter" or
                    "retain_game_tilt" or "camera" or "recenter")) ||
                command.TryGetValue("recenter", out var recenter) && recenter != "false" && !IsRecenter(recenter))
                return;

            var fields = new Dictionary<string, string>();
            if (command.TryGetValue("units_per_meter", out var units))
                fields["tracking_command_units"] = ProfileModel.Validate("Tracking.UnitsPerMeter", units);
            if (command.TryGetValue("retain_game_tilt", out var tilt))
            {
                if (tilt is not ("true" or "false")) return;
                fields["tracking_command_tilt"] = tilt;
            }
            if (command.TryGetValue("camera", out var camera))
            {
                var parsed = CameraOffset.Parse(camera);
                if (parsed.Slot != "custom" && parsed.ToString() == Preset(view, parsed.Slot).ToString())
                    fields["tracking_command_camera"] = parsed.ToString();
            }
            if (fields.Count == 0) return;
            view["tracking_command_revision"] = Number(revision);
            view["tracking_command_run_id"] = view["run_id"];
            view["tracking_command_write_utc_ticks"] = written.ToString(CultureInfo.InvariantCulture);
            foreach (var field in fields) view[field.Key] = field.Value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException or KeyNotFoundException)
        {
            // Leave the ordinary status fields available without supplemental evidence.
        }
    }
}
