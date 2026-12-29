using System.Security.Cryptography;
using System.Text.Json;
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
        ["--exe", path, "--session-dir", session, "--game-id", first.GameId,
         "--storage-root", profiles, "--wait-for-render", "true"]), "tile defers setup until inspection and retains the profile");
    void Refuses(Action action, string reason)
    {
        try { action(); }
        catch (IOException) { Check(true, reason); return; }
        throw new InvalidOperationException(reason);
    }
    var package = Path.Combine(root.FullName, "Extracted package");
    var controller = Directory.CreateDirectory(Path.Combine(package, "controller")).FullName;
    var digest = new string('a', 64);
    foreach (var (route, pinned, other) in new[] {
        (AdapterLaunch.MonoCandidate, AdapterLaunch.MonoPinned, AdapterLaunch.Il2CppNative),
        (AdapterLaunch.Il2CppCandidate, AdapterLaunch.Il2CppNative, AdapterLaunch.MonoPinned) })
    {
        var prepared = new AdapterLaunch(route, digest, null, pinned);
        if (!prepared.IsIl2Cpp)
            Check(DesktopDeployment.Resolve(prepared, controller) == null, "prepared Mono player needs no package");
        foreach (var state in new[] { other, "diagnostic_pins_only", "partial_or_unknown", "mixed_or_foreign", "incomplete", null })
            Refuses(() => DesktopDeployment.Resolve(prepared with { LoaderState = state }, controller),
                route + " rejects mismatched or incomplete loader " + state);
    }
    var clean = new AdapterLaunch(AdapterLaunch.MonoCandidate, digest, null, "absent");
    Refuses(() => DesktopDeployment.Resolve(clean, controller), "missing distribution cannot trigger setup");
    var manifest = new List<string> { "source_files:", "files:" };
    foreach (var item in new[] {
        "payload-x86/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll", "payload-x86/UnityVRRenderBridge.dll", "payload-x86/openvr_api.dll",
        "payload-il2cpp-x86/version.dll", "payload-il2cpp-x86/UgevrUnityD3D12.dll",
        "payload-il2cpp-x86/UGEVR/UgevrIl2CppPlayer.dll", "payload-il2cpp-x86/UGEVR/UgevrIl2CppStereoRuntime.dll",
        "payload-il2cpp-x86/UGEVR/openvr_api.dll", "payload-il2cpp-x86/UGEVR/UGEVR.OpenXR.dll",
        "payload-il2cpp/version.dll", "payload-il2cpp/UGEVR/UgevrIl2CppPlayer.dll",
        "payload-il2cpp/UGEVR/UgevrIl2CppStereoRuntime.dll", "payload-il2cpp/UGEVR/openvr_api.dll",
        "payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll", "payload/UnityVRRenderBridge.dll", "payload/openvr_api.dll" })
    {
        var filePath = Path.Combine(package, item);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllText(filePath, item);
        manifest.Add("  - path: " + JsonSerializer.Serialize(item));
        manifest.Add("    sha256: " + JsonSerializer.Serialize(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(filePath)))));
    }
    File.WriteAllLines(Path.Combine(package, "distribution.yaml"), manifest);
    Refuses(() => DesktopDeployment.Resolve(clean with { Route = AdapterLaunch.Il2CppCandidate }, controller),
        "desktop Mono payload cannot deploy to a clean IL2CPP player");
    foreach (var state in new[] { AdapterLaunch.Il2CppCandidate, AdapterLaunch.Il2CppNative })
    {
        var native = new AdapterLaunch(AdapterLaunch.Il2CppCandidate, digest, null, state);
        var launch = DesktopDeployment.Resolve(native, controller)!;
        launch.Verify();
        Check(launch.Arguments(path).SequenceEqual(["--game-root", root.FullName, "--distribution-root",
            Path.Combine(package, "payload-il2cpp")]), state + " uses the native payload and preserves the player's graphics API");
    }
    var report = JsonSerializer.SerializeToElement(new
    {
        evidence_complete = true,
        engine_adapter = new { route = AdapterLaunch.Il2CppCandidate, inputs_sha256 = digest, next_step = "", player_architecture = "x86" },
        loader = new { product = new { state = AdapterLaunch.Il2CppCandidate } }
    });
    var x86 = AdapterLaunch.FromReport(report);
    var win32 = DesktopDeployment.Resolve(x86, controller)!;
    Check(x86.IsX86 && win32.Payload == Path.Combine(package, "payload-il2cpp-x86"), "x86 inspection selects Win32 IL2CPP");
    win32.Verify();
    var plugin = Path.Combine(win32.Payload, "UgevrUnityD3D12.dll");
    var originalPlugin = File.ReadAllBytes(plugin);
    File.AppendAllText(plugin, "changed");
    Refuses(win32.Verify, "changed Win32 plugin rejected");
    File.Delete(plugin);
    Refuses(win32.Verify, "missing Win32 plugin rejected");
    File.WriteAllBytes(plugin, originalPlugin);
    var mono32 = DesktopDeployment.Resolve(clean with { PlayerArchitecture = "x86" }, controller)!;
    Check(mono32.Payload == Path.Combine(package, "payload-x86"), "x86 Mono selects Win32 payload");
    mono32.Verify();
    var bridge = Path.Combine(mono32.Payload, "UnityVRRenderBridge.dll");
    var originalBridge = File.ReadAllBytes(bridge);
    File.Delete(bridge);
    Refuses(mono32.Verify, "missing Win32 Mono bridge rejected");
    File.WriteAllBytes(bridge, originalBridge);
    var setup = DesktopDeployment.Resolve(clean, controller + Path.DirectorySeparatorChar)!;
    setup.Verify();
    Check(setup.Arguments(path).SequenceEqual(["--game-root", root.FullName, "--distribution-root",
        Path.Combine(package, "payload")]),
        "temporary setup uses only the bundled package beside the controller, with no replacements");
    string extra = Path.Combine(setup.Payload, "extra.txt");
    File.WriteAllText(extra, "not shipped");
    Refuses(setup.Verify, "undeclared payload file rejected");
    File.Delete(extra);
    var legacyDirectory = Directory.CreateDirectory(Path.Combine(package, "scripts"));
    var legacyScript = Path.Combine(legacyDirectory.FullName, "Deploy-Session.ps1");
    File.WriteAllText(legacyScript, "throw 'legacy script should never run'");
    manifest.Add("  - path: \"scripts/Deploy-Session.ps1\"");
    manifest.Add("    sha256: " + JsonSerializer.Serialize(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(legacyScript)))));
    File.WriteAllLines(Path.Combine(package, "distribution.yaml"), manifest);
    var legacySetup = DesktopDeployment.Resolve(clean, controller)!;
    legacySetup.Verify();
    Check(legacySetup.Arguments(path).SequenceEqual(setup.Arguments(path)), "legacy manifest keeps native deployment arguments");
    File.AppendAllText(legacyScript, "changed");
    Refuses(legacySetup.Verify, "changed legacy script rejected after review");
    Check(!Directory.Exists(session), "setup review creates no session");

    if (args is [var extractedController, ..])
    {
        DesktopDeployment.Resolve(clean, extractedController)!.Verify();
        DesktopDeployment.Resolve(new AdapterLaunch(AdapterLaunch.Il2CppCandidate, digest, null, AdapterLaunch.Il2CppCandidate),
            extractedController)!.Verify();
        if (args.Contains("--require-x86")) DesktopDeployment.Resolve(x86, extractedController)!.Verify();
        Check(true, "the extracted package contains complete Mono and IL2CPP deployments");
    }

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
        ["engine_ready"] = "true", ["runtime_ready"] = "true", ["injector_status"] = "fresh",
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
        ("engine_ready", "false"), ("tracking_command_units", "2"), ("injector_status", "stale"),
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
