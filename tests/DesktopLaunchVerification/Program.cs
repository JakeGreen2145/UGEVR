using UGEVR.Controller;
using UGEVR.Frontend;

static void Check(bool value, string reason)
{
    if (!value) throw new InvalidOperationException(reason);
    Console.WriteLine("PASS " + reason);
}

var root = Directory.CreateTempSubdirectory("ugevr-desktop-verification-");
try
{
    var file = Path.Combine(root.FullName, "library.json");
    var profiles = Path.Combine(root.FullName, "profiles");
    var path = Path.Combine(root.FullName, "First.exe");
    var library = new DesktopLibraryStore(file);
    var first = library.Select(path, add: true);
    var second = library.Select(Path.Combine(root.FullName, "Second.exe"), add: true);
    var reopened = new DesktopLibraryStore(file);
    Check(reopened.Read().Selected == second.Executable && reopened.Select(path, add: false) == first,
        "reopen library, restore selection, and switch game profile");
    var session = Path.Combine(root.FullName, "session");
    Check(DesktopLaunchReview.Arguments(first, session, profiles).SequenceEqual(
        ["--exe", path, "--session-dir", session, "--prepared", "true", "--game-id", first.GameId,
         "--storage-root", profiles, "--wait-for-render", "true"]), "tile uses the prepared launch route and selected profile");

    var comfort = DesktopLaunchReview.UnavailableComfort;
    Check(comfort.Select(setting => setting.Name).SequenceEqual(["Turning mode", "Movement reference"]) &&
        comfort[0].Help.Contains("local turn input", StringComparison.Ordinal) &&
        comfort[1].Help.Contains("local movement input", StringComparison.Ordinal),
        "prepared launch exposes individual help for both unavailable comfort settings");

    var build = new string('a', 64);
    var old = DesktopLaunchReview.Resolve(profiles, first, build);
    var store = new ProfileStore(profiles, first.GameId);
    store.Edit("personal", old.PersonalRevision, "Tracking.CameraPreset1", "50,0,0", false);
    var latest = DesktopLaunchReview.Resolve(profiles, first, build);
    Check(!DesktopLaunchReview.Matches(old, latest), "changed restart setting invalidates the reviewed launch summary");
    Check(DesktopLaunchReview.Matches(latest, DesktopLaunchReview.Resolve(profiles, reopened.Select(path, false), build)) &&
        latest.Values["Tracking.CameraPreset1"].Value == "50,0,0" &&
        DesktopLaunchReview.Resolve(profiles, second, build).Values["Tracking.CameraPreset1"].Value == "0,0,0",
        "restart setting persists when the library reopens and remains scoped to its game");

    var now = DateTime.UtcNow;
    var run = Guid.NewGuid().ToString("D");
    var tracking = new Dictionary<string, string>
    {
        ["executable"] = path, ["profile_game_id"] = first.GameId, ["run_id"] = run,
        ["owned_process"] = "true", ["process_identity"] = "matched", ["state"] = "active",
        ["runtime_ready"] = "true", ["injector_status"] = "fresh",
        ["injector_sample_utc_ticks"] = now.AddMilliseconds(-100).Ticks.ToString(),
        ["tracking_command_write_utc_ticks"] = now.AddMilliseconds(-200).Ticks.ToString(),
        ["last_command_revision"] = "2", ["tracking_command_revision"] = "2",
        ["tracking_command_run_id"] = run, ["acknowledged_revision"] = "2", ["tracking_revision"] = "2",
        ["tracking_command_units"] = "1", ["live_Tracking_UnitsPerMeter"] = "1",
        ["tracking_command_tilt"] = "false", ["live_Tracking_RetainGamePitchAndRoll"] = "false",
        ["tracking_command_camera"] = "0:0,0,0", ["camera_offset"] = "0:0,0,0"
    };
    string? Evidence(string setting = "Tracking.UnitsPerMeter") =>
        DesktopTrackingEvidence.Read(first, tracking, setting, latest, now);
    foreach (var key in new[] { "Tracking.UnitsPerMeter", "Tracking.RetainGamePitchAndRoll", "Tracking.CameraSlot" })
        Check(Evidence(key) == "Injector acknowledged this value in command 2.", key + " matches the exact command and runtime value");
    Check(Evidence("Tracking.CameraPreset1") == null, "restart-only position has no live acknowledgment");
    tracking["acknowledged_revision"] = "1";
    Check(Evidence() == "Waiting for injector acknowledgment of command 2.", "matching queued setting is waiting");
    tracking["injector_error"] = "command: rejected";
    Check(Evidence() == null, "an unattributed rejection is not presented as active or pending");
    tracking.Remove("injector_error");
    tracking["cancelled_revision"] = "2";
    Check(Evidence() == "Command 2 was cancelled.", "only exact cancellation is attributed");
    tracking.Remove("cancelled_revision");
    tracking["acknowledged_revision"] = "2";

    foreach (var (field, wrong) in new[] {
        ("tracking_command_run_id", Guid.NewGuid().ToString("D")), ("executable", second.Executable),
        ("last_command_revision", "3"), ("tracking_revision", "1"), ("live_Tracking_UnitsPerMeter", "2"),
        ("tracking_command_units", "2"), ("injector_status", "stale"),
        ("injector_sample_utc_ticks", now.AddSeconds(-11).Ticks.ToString()),
        ("tracking_command_write_utc_ticks", now.AddMilliseconds(-50).Ticks.ToString())
    })
    {
        var current = tracking[field];
        tracking[field] = wrong;
        Check(Evidence() == null, field + " mismatch leaves saved-only display");
        tracking[field] = current;
    }
    Check(DesktopTrackingEvidence.Read(first, null, "Tracking.UnitsPerMeter", latest, now) == null,
        "absent evidence leaves saved-only display");

}
finally { root.Delete(recursive: true); }
