using System.Globalization;

namespace UGEVR.Controller;

internal static partial class Program
{
    static readonly string[] QuickCurrentKeys = ["current_Tracking_RetainGamePitchAndRoll", "current_Tracking_UnitsPerMeter", "current_Tracking_CameraSlot"];
    static readonly string[] QuickDesiredKeys = ["desired_Tracking_RetainGamePitchAndRoll", "desired_Tracking_UnitsPerMeter", "desired_Tracking_CameraSlot"];
    static readonly string[] QuickProfileKeys = ["Tracking.RetainGamePitchAndRoll", "Tracking.UnitsPerMeter", "Tracking.CameraSlot"];
    static readonly string[] QuickRestartCurrentKeys = [
        "current_render_scale", "current_eye_near_clip_limit_meters",
        "current_Tracking_CameraPreset1", "current_Tracking_CameraPreset2", "current_Tracking_CameraPreset3"];
    static readonly string[] QuickRestartDesiredKeys = [
        "desired_render_scale", "desired_eye_near_clip_limit_meters",
        "desired_Tracking_CameraPreset1", "desired_Tracking_CameraPreset2", "desired_Tracking_CameraPreset3"];
    const float QuickScaleMinimum = .1f, QuickScaleMaximum = 10f;

    static Options? QuickProfileOptions(Options launch, string directory, Dictionary<string, string> session)
    {
        if (!launch.Has("storage-root") || !launch.Has("game-id") || launch.Has("session-config") ||
            launch.Has("provider-exe") || session.GetValueOrDefault("profile_game_id") != launch.Required("game-id"))
            return null;
        if (session.ContainsKey("requested_game_preset"))
        {
            long.TryParse(session.GetValueOrDefault("profile_personal_revision"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var revision);
            if (!QuickSettingsTarget.HasStoredProfile(revision, session.GetValueOrDefault("shared_profile"))) return null;
        }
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
            string current0 = profile[QuickCurrentKeys[0]];
            string current1 = profile[QuickCurrentKeys[1]];
            string current2 = profile[QuickCurrentKeys[2]];
            string saved0 = profile[QuickDesiredKeys[0]];
            string saved1 = profile[QuickDesiredKeys[1]];
            string saved2 = profile[QuickDesiredKeys[2]];
            // The in-headset review only displays the three tracking values.
            var result = profile["restart_fields"].Length != 0 ? "restart_required" :
                profile["live_tiers"] is "" or "Instant" ? profile["operation_result"] : "unavailable";
            if (request[2] == "review")
            {
                response = string.Join('|', result, digest, current0, current1, current2, saved0, saved1, saved2);
            }
            else if (request[2] == "restart")
            {
                var parts = new string[2 + QuickRestartCurrentKeys.Length * 2];
                parts[0] = "restart";
                parts[1] = result;
                for (int i = 0; i < QuickRestartCurrentKeys.Length; i++)
                {
                    parts[2 + i * 2] = profile[QuickRestartCurrentKeys[i]];
                    parts[3 + i * 2] = profile[QuickRestartDesiredKeys[i]];
                }
                response = string.Join('|', parts);
            }
            else if (request[3] != digest) response = "stale";
            else if (result is "restart_required" or "unavailable") response = result;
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
                        setting = ["--retain-game-tilt", current0 == "true" ? "false" : "true"];
                        break;
                    case "slot-next":
                        int slot = current2 == "custom" ? 3 : int.Parse(current2, CultureInfo.InvariantCulture);
                        setting = ["--camera-preset", ((slot + 1) % 4).ToString(CultureInfo.InvariantCulture)];
                        break;
                    default:
                        float scale = float.Parse(current1, CultureInfo.InvariantCulture);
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
            else if (current2 == "custom") response = "unavailable";
            else if (string.Equals(current0, saved0, StringComparison.Ordinal) &&
                     string.Equals(current1, saved1, StringComparison.Ordinal) &&
                     string.Equals(current2, saved2, StringComparison.Ordinal)) response = "unchanged";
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
                    var changes = new Dictionary<string, string>(3, StringComparer.Ordinal);
                    if (!string.Equals(current0, saved0, StringComparison.Ordinal)) changes[QuickProfileKeys[0]] = current0;
                    if (!string.Equals(current1, saved1, StringComparison.Ordinal)) changes[QuickProfileKeys[1]] = current1;
                    if (!string.Equals(current2, saved2, StringComparison.Ordinal)) changes[QuickProfileKeys[2]] = current2;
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
