using System.Globalization;

namespace UGEVR.Controller;

internal static partial class Program
{
    static readonly string[] QuickFields = ["Tracking_RetainGamePitchAndRoll", "Tracking_UnitsPerMeter", "Tracking_CameraSlot"];
    static readonly string[] QuickRestartFields = ["render_scale", "eye_near_clip_limit_meters",
        "Tracking_CameraPreset1", "Tracking_CameraPreset2", "Tracking_CameraPreset3"];
    const float QuickScaleMinimum = .1f, QuickScaleMaximum = 10f;

    static Options? QuickProfileOptions(Options launch, string directory, Dictionary<string, string> session)
    {
        if (!launch.Has("storage-root") || !launch.Has("game-id") || launch.Has("session-config") ||
            launch.Has("provider-exe") || session.GetValueOrDefault("profile_game_id") != launch.Required("game-id"))
            return null;
        return new(["--session-dir", directory, "--storage-root", launch.Required("storage-root"),
            "--game-id", launch.Required("game-id")]);
    }

    static async Task ServiceQuickProfile(string directory, Dictionary<string, string> session, Options options)
    {
        var path = Path.Combine(directory, "quick-profile-request");
        if (!File.Exists(path)) return;
        string[] request;
        bool expired;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 256 || (info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            request = File.ReadAllText(path).Split('|');
            if (request.Length != 4 || request[0] != session["run_id"] ||
                !Guid.TryParseExact(request[1], "N", out _) ||
                request[2] is not ("review" or "restart" or "apply" or "toggle" or "save" or "scale-up" or "scale-down" or "slot-next") ||
                (request[2] is "review" or "restart" ? request[3] != "-" : !ProfileStore.ValidHash(request[3]))) return;
            // Consume before attempting either mutation. A failure is never replayed automatically.
            expired = DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromSeconds(5);
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }

        string response = "unavailable";
        try
        {
            if (expired) throw new IOException("Quick Settings request expired.");
            var profile = Preview(options);
            if (profile["run_id"] != session["run_id"] || !IsAlive(session))
                throw new IOException("Quick Settings session changed.");
            var digest = profile["plan_sha256"];
            var current = QuickFields.Select(field => profile["current_" + field]).ToArray();
            var saved = QuickFields.Select(field => profile["desired_" + field]).ToArray();
            var result = profile["operation_result"];
            if (request[2] == "review")
            {
                response = string.Join('|', new[] { result, digest }.Concat(current).Concat(saved));
            }
            else if (request[2] == "restart")
            {
                response = string.Join('|', new[] { "restart", result }.Concat(QuickRestartFields.SelectMany(
                    field => new[] { profile["current_" + field], profile["desired_" + field] })));
            }
            else if (request[3] != digest) response = "stale";
            else if (result == "restart_required") response = result;
            else if (request[2] == "apply")
            {
                if (result == "unchanged") response = "unchanged";
                else
                {
                    var apply = new Options([..options.Arguments, "--expected-plan", digest]);
                    var command = new Options(["--session-dir", directory, "--expected-run-id", session["run_id"],
                        "--timeout-seconds", "3"]);
                    response = await Command(command, true, null, emit: false, apply: apply) == 0
                        ? "applied" : "unavailable";
                }
            }
            else if (request[2] != "save")
            {
                var review = new Options([..options.Arguments, "--expected-plan", digest]);
                string[] setting;
                switch (request[2])
                {
                    case "toggle":
                        setting = ["--retain-game-tilt", current[0] == "true" ? "false" : "true"];
                        break;
                    case "slot-next":
                        int slot = current[2] == "custom" ? 3 : int.Parse(current[2], CultureInfo.InvariantCulture);
                        setting = ["--camera-preset", ((slot + 1) % 4).ToString(CultureInfo.InvariantCulture)];
                        break;
                    default:
                        float scale = float.Parse(current[1], CultureInfo.InvariantCulture);
                        float next = request[2] == "scale-up"
                            ? Math.Min(QuickScaleMaximum, scale * 1.1f)
                            : Math.Max(QuickScaleMinimum, scale / 1.1f);
                        if (request[2] == "scale-up" ? next <= scale : next >= scale)
                            throw new InvalidOperationException("World scale step is outside the Quick Settings range.");
                        setting = ["--units-per-meter", next.ToString("R", CultureInfo.InvariantCulture)];
                        break;
                }
                var command = new Options(["--session-dir", directory, "--expected-run-id", session["run_id"],
                    "--expected-command-revision", profile["acknowledged_revision"], ..setting, "--timeout-seconds", "3"]);
                response = await Command(command, true, null, emit: false, quickReview: review) == 0
                    ? "applied" : "unavailable";
            }
            else if (current[2] == "custom") response = "unavailable";
            else if (current.SequenceEqual(saved, StringComparer.Ordinal)) response = "unchanged";
            else
            {
                var deadline = DateTime.UtcNow.AddSeconds(2);
                using var enable = await CommandLease(directory, "enable.lock", deadline);
                using var writer = await CommandLease(directory, "command.lock", deadline);
                var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
                var revision = long.Parse(profile["personal_revision"], System.Globalization.CultureInfo.InvariantCulture);
                // Recheck the complete plan before saving acknowledged live values.
                if (Preview(options)["plan_sha256"] != digest) response = "stale";
                else
                {
                    var changes = QuickFields.Select((field, index) => (Key: field.Replace('_', '.'), Index: index))
                        .Where(item => current[item.Index] != saved[item.Index])
                        .ToDictionary(item => item.Key, item => current[item.Index], StringComparer.Ordinal);
                    store.SaveLiveSettings(revision, changes);
                    response = "saved";
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException
            or ArgumentException or InvalidOperationException) { }
        try { FlatYaml.AtomicText(Path.Combine(directory, "quick-profile-response"), request[1] + "|" + response); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
