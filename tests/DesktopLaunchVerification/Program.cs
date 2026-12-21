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
}
finally { root.Delete(recursive: true); }
