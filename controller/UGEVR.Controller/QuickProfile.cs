namespace UGEVR.Controller;

internal static partial class Program
{
    const string QuickTilt = "Tracking.RetainGamePitchAndRoll";
    const string QuickTiltField = "Tracking_RetainGamePitchAndRoll";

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
            if (info.Length > 192 || (info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            request = File.ReadAllText(path).Split('|');
            if (request.Length != 4 || request[0] != session["run_id"] ||
                !Guid.TryParseExact(request[1], "N", out _) ||
                request[2] is not ("review" or "apply" or "toggle" or "save") ||
                (request[2] == "review" ? request[3] != "-" : !ProfileStore.ValidHash(request[3]))) return;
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
            var current = profile["current_" + QuickTiltField];
            var saved = profile["desired_" + QuickTiltField];
            var result = profile["operation_result"];
            if (result == "live_pending" && profile.Any(field =>
                field.Key.EndsWith("_pending", StringComparison.Ordinal) && field.Value == "true" &&
                field.Key != QuickTiltField + "_pending"))
                result = "desktop_required";
            if (request[2] == "review")
            {
                response = string.Join('|', result, digest, current, saved);
            }
            else if (request[3] != digest) response = "stale";
            else if (result is "restart_required" or "desktop_required") response = result;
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
            else if (request[2] == "toggle")
            {
                var review = new Options([..options.Arguments, "--expected-plan", digest]);
                var command = new Options(["--session-dir", directory, "--expected-run-id", session["run_id"],
                    "--expected-command-revision", profile["acknowledged_revision"], "--retain-game-tilt",
                    current == "true" ? "false" : "true", "--timeout-seconds", "3"]);
                response = await Command(command, true, null, emit: false, quickReview: review) == 0
                    ? "applied" : "unavailable";
            }
            else if (current == saved) response = "unchanged";
            else
            {
                var deadline = DateTime.UtcNow.AddSeconds(2);
                using var enable = await CommandLease(directory, "enable.lock", deadline);
                using var writer = await CommandLease(directory, "command.lock", deadline);
                var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
                var revision = long.Parse(profile["personal_revision"], System.Globalization.CultureInfo.InvariantCulture);
                // Recheck the complete plan before saving the acknowledged pitch/roll value.
                if (Preview(options)["plan_sha256"] != digest) response = "stale";
                else
                {
                    store.Edit("personal", revision, QuickTilt, current, reset: false);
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
