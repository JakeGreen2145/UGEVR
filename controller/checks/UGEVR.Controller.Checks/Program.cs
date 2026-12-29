extern alias AgentController;
using System.Diagnostics;
using System.IO.Compression;
using UGEVR.Controller;
using System.Text.Json;
using ControllerModel = AgentController::UGEVR.Controller;

if (args is ["--native-deployment"]) return NativeDeploymentChecks.Run();

// The packaged desktop launches a selected player without test-only game arguments.
if (args.Length == 0 && Path.GetFileName(Environment.ProcessPath) == "Example.exe" &&
    Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY") != null)
    args = ["child", "desktop"];

if (args is [var executable, "child", "provider-fixture", var scenario] && Path.IsPathFullyQualified(executable))
    return ProviderChecks.Provide(executable, scenario);

if (args.FirstOrDefault() == "child")
{
    var directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY")!;
    var run = Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")!;
    var mode = args.ElementAtOrDefault(1) ?? "good";
    if (mode == "agent-openxr") run = Environment.GetEnvironmentVariable("UGEVR_FRAME_OPENXR_ID");
    if (mode == "callbacks") return CallbackFixture.Produce(directory, run);
    File.WriteAllText(Path.Combine(directory, "child-environment.txt"), (Environment.GetEnvironmentVariable("SteamAppId") ?? "") + "\n" + (Environment.GetEnvironmentVariable("SteamGameId") ?? ""));
    if (mode == "snapshot")
        File.WriteAllText(Path.Combine(directory, "snapshot-request.txt"), Environment.GetEnvironmentVariable("UGEVR_SNAPSHOT_CAMERA") ?? "");
    if (mode == "profile")
        File.WriteAllText(Path.Combine(directory, "child-quick-profile.txt"),
            (Environment.GetEnvironmentVariable("UGEVR_QUICK_PROFILE") ?? "") + "|" +
            (Environment.GetEnvironmentVariable("UGEVR_FIREWATCH_QUICK_SETTINGS") ?? "") + "|" +
            (Environment.GetEnvironmentVariable("UGEVR_OUTER_WILDS_QUICK_SETTINGS") ?? "") + "|" +
            (Environment.GetEnvironmentVariable("UGEVR_QUICK_SETTINGS") ?? ""));
    var handoff = mode == "provider-fixture";
    if (handoff) ProviderChecks.RecordPlayer(directory, run);
    var limit = DateTime.UtcNow.AddSeconds(handoff ? 15 : mode == "natural" ? 3 : 90);
    bool initializationFailed = mode.StartsWith("initialization-failure", StringComparison.Ordinal);
    bool stale = mode is "stale" or "initialization-failure-stale";
    var producerDirectory = stale ? Path.Combine(directory, "staged-heartbeat") : directory;
    bool wrongRun = mode is "wrong" or "initialization-failure-wrong" || handoff && args[2] == "wrong-heartbeat";
    var producer = new Ugevr.InjectorSession(wrongRun ? Guid.Empty.ToString() : run, producerDirectory, mode == "wrongpid" ? Environment.ProcessId + 1 : Environment.ProcessId);
    if (mode == "agent-openxr")
    {
        producer.OpenXrFrame = true;
        producer.EyeTarget = new Ugevr.EyeTargetSize(512, 512, "1", 4096);
    }
    if (mode == "profile-rollback")
    {
        producer.AttachmentHost = producer.AttachmentLoaded = producer.LuaHost = true;
    }
    string Motion(string key) => producer.StartupValue(Ugevr.MotionSettings.Prefix + key);
    if (Environment.GetEnvironmentVariable("UGEVR_FOVEATED_MODE") is string foveation)
        File.WriteAllText(Path.Combine(directory, "graphics-profile.txt"), string.Join("/", foveation,
            Environment.GetEnvironmentVariable("UGEVR_FOVEATED_EYE_TRACKED"),
            Environment.GetEnvironmentVariable("UGEVR_VR_QUALITY_PRESET"),
            Environment.GetEnvironmentVariable("UGEVR_DYNAMIC_RESOLUTION")));
    if (mode == "profile")
    {
        var perfKeys = new[]
        {
            "UGEVR_PERFORMANCE_PRESET",
            "UGEVR_DYNAMIC_RESOLUTION",
            "UGEVR_SRP_DYNAMIC_RESOLUTION",
            "UGEVR_DYNAMIC_RESOLUTION_UPSCALER",
            "UGEVR_DYNAMIC_RESOLUTION_MIN_SCALE",
            "UGEVR_DYNAMIC_RESOLUTION_SHARPNESS",
            "UGEVR_VR_QUALITY_PRESET",
            "UGEVR_OPENXR_SPACE_WARP",
            "UGEVR_BUILTIN_SHADOW_REUSE",
            "UGEVR_HIDDEN_AREA_MESH",
            "UGEVR_FOVEATED_MODE",
            "UGEVR_FOVEATED_EYE_TRACKED",
            "UGEVR_VRS_PASS_SCOPE"
        };
        File.WriteAllLines(Path.Combine(directory, "performance-env.txt"),
            perfKeys.Select(k => k + "=" + (Environment.GetEnvironmentVariable(k) ?? "<unset>")));
    }
    if (Motion("Aim") != null || Motion("Movement") != null)
        File.WriteAllText(Path.Combine(directory, "motion-profile.txt"), string.Join("/", Motion("Aim"),
            Motion("Movement"), Motion("Turn"),
            Motion("SnapDegrees"), Motion("Haptics"),
            Motion("Roomscale")));
    var scale = Environment.GetEnvironmentVariable("UGEVR_RENDER_SCALE");
    if (mode != "legacy-clip")
    {
        Ugevr.EyeClipLimit.Select(producer.StartupValue(Ugevr.EyeClipLimit.EnvironmentKey), false, .08f, out producer.EyeNearClipLimitMeters);
        if (mode == "wrong-clip") producer.EyeNearClipLimitMeters = "0.5";
    }
    if (mode == "wrong-pose-wait") Environment.SetEnvironmentVariable(Ugevr.PoseCompletionBudget.EnvironmentKey, null);
    if (mode == "wrong-spectator") Environment.SetEnvironmentVariable(Ugevr.SpectatorSettings.EnvironmentKey, "off");
    if (mode == "legacy-spectator") Environment.SetEnvironmentVariable(Ugevr.SpectatorSettings.EnvironmentKey, null);
    if (mode == "legacy-suppression") producer.ApplyStartupSpectator();
    else producer.ApplyStartupDesktopSuppression();
    if (mode != "legacy-pose-wait") producer.ApplyStartupPoseWait(0);
    double units = 1;
    bool tilt = true;
    if (mode == "wrong-motion") Environment.SetEnvironmentVariable(Ugevr.CameraMotionSettings.EnvironmentKey, "0,0,0,0");
    if (mode == "wrong-tracking") Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS", "7");
    if (mode != "legacy-tracking" && producer.ApplyStartupTracking(ref units, ref tilt))
        File.WriteAllText(Path.Combine(directory, "first-tracking.txt"), FormattableString.Invariant($"{units}/{tilt}"));
    var preset = Environment.GetEnvironmentVariable("UGEVR_RENDER_PRESET") ?? "";
    producer.AppliedGamePreset = mode == "unexpected-game" ? "outer-wilds-v1" :
        Environment.GetEnvironmentVariable("UGEVR_GAME_PRESET") ?? "";
    producer.AppliedRenderPreset = mode switch
    {
        "legacy-preset" => "",
        "wrong-preset" => "slice-flush-tilt-v1",
        _ => preset
    };
    if (mode == "scale-mismatch") scale = "1";
    if (mode == "desktop") scale ??= "1";
    if (scale != null && mode != "legacy-scale")
        producer.EyeTarget = new Ugevr.EyeTargetSize(2101, 1602, scale, 4096);
    if (mode == "profile" && scale != null)
    {
        producer.StartupRenderScale = scale;
        producer.LiveSettings["Rendering_OverlayPanelWidthMeters"] = "1.8";
        producer.LiveSettings["Motion_Turn"] = Motion("Turn") ?? "snap";
    }
    if (mode == "good") producer.FeatureSummary = () => "openvr Pacing=enabled Input=off";
    if (mode == "tracking-warning") producer.FeatureSummary = () => new string('A', 1025);
    if (mode == "camera-warning") producer.FeatureSummary = () => "openvr Pacing=enabled\nstate: active";
    if (initializationFailed) producer.InitializationError = "OpenVR initialization failed: 216";
    if (mode == "legacy-error") producer.LastError = "OpenVR initialization failed: 216";
    if (mode == "camera-warning") producer.GameplayInputState = "expired";
    if (mode == "camera-warning") producer.LastError = "camera: no perspective camera found yet";
    if (mode == "tracking-warning") producer.LastError = "tracking: HMD pose is temporarily unavailable";
    if (mode == "command-warning") producer.LastError = "command: recenter requires a valid head sample";
    bool enabled = true;
    // Profile scenarios need an ordinary idle heartbeat, not a replacement on every poll.
    bool profileHeartbeat = mode is "frontend-profile" or "noack" or "desktop" or "profile-rollback" or "agent-openxr";
    if (profileHeartbeat)
    {
        string statusPath = Path.Combine(directory, "injector-status.yaml");
        string commandPath = Path.Combine(directory, "command.txt");
        // Keep the real protocol payload and command handling. The console fixtures
        // use the controller's atomic rename so status readers do not race File.Replace.
        producer.Files = new Ugevr.SessionFiles(() =>
        {
            try
            {
                using var input = new FileStream(commandPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (input.Length > 4096) throw new FormatException("Command exceeds 4096 bytes.");
                using var reader = new StreamReader(input, new System.Text.UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
                return reader.ReadToEnd();
            }
            catch (FileNotFoundException) { return null; }
        }, body => UGEVR.Controller.FlatYaml.AtomicText(statusPath, body));
    }
    ulong submitted = mode is "zero-pairs" or "desktop" ? 0UL : 8UL;
    while (DateTime.UtcNow < limit)
    {
        if ((handoff || mode is "frontend-profile" or "desktop") && File.Exists(Path.Combine(directory, "fixture-exit"))) break;
        if (mode == "desktop")
        {
            if (File.Exists(Path.Combine(directory, "..", "fixture-abort"))) break;
            if (File.Exists(Path.Combine(directory, "fixture-render"))) submitted++;
        }
        long priorAck = producer.AcknowledgedRevision;
        var command = producer.Poll(DateTime.UtcNow);
        if (mode == "waiting-pose" && command is { Enabled: true, Recenter: not null })
        {
            File.WriteAllText(Path.Combine(directory, "waiting-pose.txt"), command.Revision.ToString());
        }
        else if (command is { Enabled: true } &&
                 (mode == "cancel-enable" || mode == "cancel-first-enable" && command.Revision == 1))
        {
            producer.CancelPendingEnable(ref command);
            enabled = false;
        }
        else if (command?.Extension != null)
        {
            producer.AcknowledgeExtension(command, command.Extension is "inspect" or "context-snapshot" or "scene-query"
                or "capture-eyes" or "record-start" or "record-stop" or "editor-pin" or "editor-unpin" or "editor-clear-pins",
                new string('x', 3000));
        }
        else if (command is not null && mode != "noack")
        {
            if (mode == "profile-rollback" && command is { Revision: 2, Camera: not null })
                command.Camera = null; // Apply tracking and acknowledge, leaving the camera at its previous value.
            enabled = command.Enabled;
            producer.ApplyTracking(command, ref units, ref tilt);
            if (command.Camera != null) producer.AppliedCamera = command.Camera;
            if (command.Recenter != null) File.WriteAllText(Path.Combine(directory, "last-recenter.txt"), command.Recenter);
            if (command.RenderScale != null || command.Components != null)
            {
                try
                {
                    if (command.RenderScale != null)
                        producer.EyeTarget = new Ugevr.EyeTargetSize(2101, 1602, command.RenderScale, 4096);
                    if (command.Components != null)
                        foreach (var pair in command.Components) producer.LiveSettings[pair.Key] = pair.Value;
                    producer.AcknowledgeReload(command, null);
                }
                catch (ArgumentException error) { producer.AcknowledgeReload(command, error); }
            }
            else producer.Acknowledge(command);
        }
        if (mode != "missing")
        {
            if (enabled && producer.AcknowledgedRevision > 0 && mode is "advancing" or "render-paused" or "cancel-first-enable") submitted++;
            bool headsetAvailable = mode != "headset-loss" || !File.Exists(Path.Combine(directory, "headset-disconnected"));
            producer.Publish(DateTime.UtcNow, "controlled-child", true,
                headsetAvailable && !initializationFailed && mode != "legacy-error",
                headsetAvailable && enabled && !initializationFailed && mode is not ("legacy-error" or "render-paused"),
                submitted, force: !profileHeartbeat || producer.AcknowledgedRevision != priorAck);
            if (stale)
            {
                // Simulate a stalled producer. Never expose a fresh heartbeat,
                // even briefly, while preparing the stale initialization error.
                var staged = Path.Combine(producerDirectory, "injector-status.yaml");
                File.SetLastWriteTimeUtc(staged, DateTime.UtcNow.AddSeconds(-20));
                File.Move(staged, Path.Combine(directory, "injector-status.yaml"));
                var remaining = limit - DateTime.UtcNow;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
                break;
            }
        }
        await Task.Delay(50);
    }
    if (profileHeartbeat && !producer.Files.Flush(1000)) return 1;
    return 0;
}

var controller = Path.GetFullPath(args.FirstOrDefault() ?? throw new ArgumentException("Pass controller DLL path."));
var root = Path.Combine(Path.GetTempPath(), "UGEVR-controller-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var owned = new List<string>(); int checks = 0;
var previousSteamAppId = Environment.GetEnvironmentVariable("SteamAppId");
var previousSteamGameId = Environment.GetEnvironmentVariable("SteamGameId");
// Simulate inherited machine/session values in this test process only. Never write user or machine environment.
Environment.SetEnvironmentVariable("SteamAppId", "65535");
Environment.SetEnvironmentVariable("SteamGameId", "65536");
async Task<(int Code, string Output)> Cli(params string[] arguments)
{
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
    start.ArgumentList.Add(controller); foreach (var arg in arguments) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    try { await process.WaitForExitAsync(deadline.Token); }
    catch (OperationCanceledException) { process.Kill(); throw new Exception("CLI exceeded deadline: " + string.Join(' ', arguments)); }
    if ((await error).Length != 0) throw new Exception("Unexpected CLI stderr.");
    var receipt = await output;
    // Each fixture directory belongs to one run. Keep the fallback sweep for
    // sessions without a terminal stop receipt, including interrupted tests.
    if (arguments is ["stop", "--session-dir", var directory, ..] &&
        process.ExitCode is 0 or 3 &&
        Field(receipt, "process_alive", "false") && Field(receipt, "cleanup_complete", "true"))
        owned.Remove(directory);
    return (process.ExitCode, receipt);
}
void Require(bool value, string label) { if (!value) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
bool Field(string output, string key, string value) => output.Split('\n').Contains(key + ": " + JsonSerializer.Serialize(value));
async Task CheckAgent()
{
    var profile = Directory.CreateDirectory(Path.Combine(root, "agent-profiles")).FullName;
    var live = await Launch("profile-rollback", "--storage-root", profile, "--game-id", "steam:731", "--render-scale", "auto");
    Require(live.Code == 0, "launch Agent Studio session fixture");
    try
    {
        var prior = await Cli("configure", "--session-dir", live.Directory, "--enabled", "true", "--camera-offset-mm", "4,5,6");
        Require(prior.Code == 0, "set a custom live camera before the agent's profile edit");
        await AgentChecks.Run(controller, root, live.Directory, profile, Require);
    }
    finally { await Cli("stop", "--session-dir", live.Directory, "--force", "true", "--timeout-seconds", "3"); }
}

async Task CheckSupportBundle()
{
    string directory = Path.Combine(root, "support-bundle");
    Directory.CreateDirectory(directory);
    string run = Guid.NewGuid().ToString("D");
    const string privatePath = @"C:\Users\Example\private\save.fixture";
    string identity = $"schema_version: 1\nrun_id: '{run}'\nprocess_id: 42\n";
    File.WriteAllText(Path.Combine(directory, "session.yaml"), identity + $"executable: '{privatePath}'\n");
    File.WriteAllText(Path.Combine(directory, "save.fixture"), "save-data");
    var timeline = new Ugevr.SessionTimeline(directory, run, 42);
    for (int n = 0; n < 140; n++) timeline.Record("camera", privatePath, 1, (ulong)n, 0, 0);
    timeline.Flush();
    string status = Path.Combine(directory, "injector-status.yaml");
    File.WriteAllText(status, identity + "runtime: openvr\neye_width: 1024\neye_submit_generation: 1\n" +
        "eye_submit_frame: 139\neye_submit_status: -2\nleft_submit_error: 0\nright_submit_error: 104\n" +
        $"last_error: '{privatePath}'\n");
    string archive = Path.Combine(root, "support.zip");
    Task<(int Code, string Output)> Export(string expected, string path) =>
        Cli("support-bundle", "--session-dir", directory, "--expected-run-id", expected, "--archive", path);
    var export = await Export(run, archive);
    Require(export.Code == 0 && Field(export.Output, "operation_result", "exported"), "selected stopped session exports locally");
    using (var zip = ZipFile.OpenRead(archive))
    {
        string Read(string name)
        {
            using var reader = new StreamReader(zip.GetEntry(name)!.Open());
            return reader.ReadToEnd();
        }
        string transitions = Read("timeline.yaml");
        string eyes = Read("eye-diagnostics.yaml");
        Require(zip.Entries.Select(entry => entry.FullName).SequenceEqual(["summary.yaml", "timeline.yaml", "eye-diagnostics.yaml"]) &&
            !zip.Entries.Any(entry => Read(entry.FullName).Contains(privatePath, StringComparison.Ordinal)) &&
            transitions.Contains("dropped: 12\n") && transitions.Contains("sequence: 13\n") &&
            transitions.Contains("sequence: 140\n") && transitions.Contains("value: changed"), "bundle keeps bounded transitions and excludes paths and saves");
        Require(Field(eyes, "eye_submit_status", "-2") && Field(eyes, "right_submit_error", "104") &&
            Field(eyes, "left_submit_error", "0") && Field(eyes, "streaming_timing", "unavailable"),
            "bundle reports per-eye results and separate timing availability");
    }
    byte[] before = File.ReadAllBytes(archive);
    Require((await Export(run, archive)).Code == 2 && File.ReadAllBytes(archive).SequenceEqual(before),
        "support export preserves an existing ZIP");
    string other = Path.Combine(root, "other.zip");
    Require((await Export(Guid.NewGuid().ToString("D"), other)).Code == 2 && !File.Exists(other),
        "support export rejects a changed run");
    File.WriteAllText(status, identity.Replace("process_id: 42", "process_id: 43"));
    Require((await Export(run, other)).Code == 2 && !File.Exists(other), "support export rejects another process snapshot");
    File.WriteAllText(status, new string('x', 65537));
    Require((await Export(run, other)).Code == 2 && !File.Exists(other), "support export refuses an oversized snapshot");
}
async Task<(string Directory, int Code, string Output)> Launch(string mode, params string[] extra)
{
    var directory = Path.Combine(root, mode + "-" + Guid.NewGuid().ToString("N")); owned.Add(directory);
    var list = new List<string> { "launch", "--exe", ProviderChecks.AppHost, "--session-dir", directory, "--prepared", "true", "--game-arg", "child", "--game-arg", mode, "--timeout-seconds", "2" };
    list.AddRange(extra); var result = await Cli(list.ToArray()); return (directory, result.Code, result.Output);
}
async Task CheckDesktopSession()
{
    var live = await Launch("advancing");
    Require(live.Code == 0, live.Code == 0 ? "start desktop session fixture" : "desktop fixture refused: " + live.Code + " " + live.Output);
    var runLine = live.Output.Split('\n').Single(line => line.StartsWith("run_id: ", StringComparison.Ordinal));
    var run = JsonSerializer.Deserialize<string>(runLine["run_id: ".Length..]);
    string[] identity = ["--session-dir", live.Directory, "--expected-run-id", run, "--timeout-seconds", "3"];
    var off = await Cli(["disable", ..identity, "--expected-command-revision", "0"]);
    Require(off.Code == 0 && Field(off.Output, "rendering_active", "false") &&
        Field(off.Output, "process_alive", "true") && Field(off.Output, "acknowledged_revision", "1"),
        "desktop disable keeps the owned process alive");
    var stale = await Cli(["configure", ..identity, "--enabled", "true", "--expected-command-revision", "0"]);
    var status = await Cli("status", "--session-dir", live.Directory);
    Require(stale.Code == 2 && Field(status.Output, "last_command_revision", "1") &&
        Field(status.Output, "rendering_requested", "false"), "stale resume leaves disable intact");
    var on = await Cli(["configure", ..identity, "--enabled", "true", "--expected-command-revision", "1",
        "--wait-for-render", "true"]);
    Require(on.Code == 0 && Field(on.Output, "rendering_active", "true") &&
        Field(on.Output, "acknowledged_revision", "2") && on.Output.Contains("injector_sample_utc_ticks"),
        "guarded resume waits for fresh submissions on the same session");
    await Cli("stop", "--session-dir", live.Directory, "--force", "true", "--timeout-seconds", "3");
}
async Task CheckDesktopCancelledRecovery()
{
    var live = await Launch("cancel-first-enable");
    Require(live.Code == 0, "start cancelled VR recovery fixture");
    string run = JsonSerializer.Deserialize<string>(live.Output.Split('\n')
        .Single(line => line.StartsWith("run_id: ", StringComparison.Ordinal))["run_id: ".Length..]);
    string[] identity = ["--session-dir", live.Directory, "--expected-run-id", run, "--timeout-seconds", "3"];
    var cancelled = await Cli(["configure", ..identity, "--enabled", "true", "--recenter", "true"]);
    Require(cancelled.Code == 3 && Field(cancelled.Output, "cancelled_revision", "1") &&
        Field(cancelled.Output, "acknowledged_revision", "0"), "fixture cancels an enable without acknowledgment");
    var stale = await Cli(["disable", ..identity, "--expected-command-revision", "0"]);
    Require(stale.Code == 2, "recovery cannot replace a newer command using the earlier acknowledgment");
    var off = await Cli(["disable", ..identity, "--expected-command-revision", "1"]);
    Require(off.Code == 0 && Field(off.Output, "acknowledged_revision", "2") &&
        Field(off.Output, "rendering_active", "false") && Field(off.Output, "process_alive", "true"),
        "explicit recovery turns VR off and keeps the original owned process");
    var resumed = await Cli(["configure", ..identity, "--enabled", "true", "--expected-command-revision", "2", "--wait-for-render", "true"]);
    Require(resumed.Code == 0 && Field(resumed.Output, "acknowledged_revision", "3") &&
        Field(resumed.Output, "rendering_active", "true") && Field(resumed.Output, "run_id", run),
        "a separate explicit resume restores rendering in the same session");
    await Cli(["stop", ..identity, "--force", "true"]);
}

async Task CheckQuickProfile()
{
    string[] profile = ["--storage-root", Path.Combine(root, "quick-profile"), "--game-id", "steam:383870"];
    Task<(int Code, string Output)> Save(string key, string value, string revision) =>
        Cli(["profile", "save", ..profile, "--scope", "personal", "--setting", key, "--value", value,
            "--expected-revision", revision]);
    Require((await Save("Tracking.RetainGamePitchAndRoll", "false", "0")).Code == 0 &&
        (await Save("Tracking.CameraPreset1", "25,0,0", "1")).Code == 0, "prepare Quick Settings profile and loaded slot");
    foreach (var key in new[] { "Input.EnableFirewatchQuickSettings", "Input.EnableOuterWildsQuickSettings", "Input.RewiredDiagnosticProfile" })
        Require((await Save(key, "true", "2")).Code != 0, "stored profile refuses non-profile input key " + key);
    var withoutPreset = await Launch("profile", [..profile, "--firewatch-quick-settings", "true"]);
    Require(withoutPreset.Code == 2 && !Directory.Exists(withoutPreset.Directory),
        "Firewatch profile ID alone grants no input or menu consent");
    var wrongBuild = await Launch("profile", [..profile, "--firewatch-quick-settings", "true",
        "--game-preset", "firewatch-v1", "--steam-app-id", "383870"]);
    Require(wrongBuild.Code == 2 && !Directory.Exists(wrongBuild.Directory),
        "Firewatch opt-in keeps exact target validation before player start");

    string[] outerProfile = ["--storage-root", profile[1], "--game-id", "steam:753640", "--outer-wilds-quick-settings", "true"];
    var outerWithoutPreset = await Launch("profile", outerProfile);
    Require(outerWithoutPreset.Code == 2 && !Directory.Exists(outerWithoutPreset.Directory), "Outer Wilds requires a preset");
    foreach (string preset in new[] { "outer-wilds-v1", "outer-wilds-right-confirm-v1" })
    {
        var wrongOuter = await Launch("profile", [..outerProfile, "--game-preset", preset, "--steam-app-id", "753640"]);
        Require(wrongOuter.Code == 2 && !Directory.Exists(wrongOuter.Directory), "Outer Wilds requires the exact build");
    }

    const string outerFlag = "UGEVR_OUTER_WILDS_QUICK_SETTINGS";
    var inheritedOuter = Environment.GetEnvironmentVariable(outerFlag);
    const string firewatchFlag = "UGEVR_FIREWATCH_QUICK_SETTINGS";
    var inherited = Environment.GetEnvironmentVariable(firewatchFlag);
    (string Directory, int Code, string Output) launched;
    try
    {
        Environment.SetEnvironmentVariable(firewatchFlag, "1");
        Environment.SetEnvironmentVariable(outerFlag, "1");
        launched = await Launch("profile", [..profile, "--quick-settings", "true", "--wait-for-render", "true", "--render-scale", "auto"]);
    }
    finally
    {
        Environment.SetEnvironmentVariable(firewatchFlag, inherited);
        Environment.SetEnvironmentVariable(outerFlag, inheritedOuter);
    }
    Require(launched.Code == 0, "launch Quick Settings synthetic child: " + launched.Code);
    Require(File.ReadAllText(Path.Combine(launched.Directory, "child-quick-profile.txt")) == "1|||1" &&
        launched.Output.Contains("requested_quick_settings: \"true\"", StringComparison.Ordinal),
        "generic launch enables Quick Settings and profile access while scrubbing inherited specialized opt-ins");
    var run = JsonSerializer.Deserialize<string>(launched.Output.Split('\n')
        .Single(line => line.StartsWith("run_id: ", StringComparison.Ordinal))["run_id: ".Length..]);
    async Task<string[]> Request(string action, string digest)
    {
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(launched.Directory, "quick-profile-request");
        File.WriteAllText(path + ".tmp", $"{run}|{id}|{action}|{digest}");
        File.Move(path + ".tmp", path);
        var response = Path.Combine(launched.Directory, "quick-profile-response");
        var until = DateTime.UtcNow.AddSeconds(5);
        do
        {
            if (File.Exists(response))
            {
                var fields = File.ReadAllText(response).Split('|');
                if (fields[0] == id) return fields[1..];
            }
            await Task.Delay(100);
        } while (DateTime.UtcNow < until);
        throw new TimeoutException("No Quick Settings response for " + action);
    }

    var panel = new Ugevr.QuickProfileClient(launched.Directory, run!);
    async Task PanelAction(string action, string expected)
    {
        panel.Send(action);
        Require(panel.Pending, "panel queued " + action);
        var deadline = DateTime.UtcNow.AddSeconds(7);
        do
        {
            panel.Poll();
            if (!panel.Pending) break;
            await Task.Delay(75);
        } while (DateTime.UtcNow < deadline);
        Require(!panel.Pending && panel.Status == expected, "panel " + action + " acknowledged: " + panel.Status);
    }
    await PanelAction("review", "LIVE MATCHES SAVED");
    Require(panel.Values == "TILT NOW OFF  SAVED OFF", "panel reviews current and saved values");
    await PanelAction("toggle", "LIVE APPLIED");
    var review = await Request("review", "-");
    Require((await Request("scale-up", review[1])) is ["applied"], "world scale step waits for acknowledgment");
    review = await Request("review", "-");
    Require((await Request("slot-next", review[1])) is ["applied"], "loaded camera slot switch waits for acknowledgment");
    review = await Request("review", "-");
    var status = await Cli("status", "--session-dir", launched.Directory);
    Require(review is ["live_pending", _, "true", "1.1", "1", "false", "1", "0"] &&
        Field(status.Output, "camera_offset", "1:25,0,0"), "live values diverge from saved values and slot uses the loaded offset");
    Require(Field(status.Output, "tracking_command_camera", "1:25,0,0") &&
        Field(status.Output, "tracking_command_revision", "3") &&
        Field(status.Output, "tracking_command_run_id", run!) &&
        Field(status.Output, "acknowledged_revision", "3") &&
        !status.Output.Contains("tracking_command_units:", StringComparison.Ordinal),
        "status exposes only settings carried by the exact acknowledged command");
    await PanelAction("review", "LIVE CHANGES PENDING");
    Require(panel.CanSave, "panel permits persistence of acknowledged live values");
    await PanelAction("save", "LIVE SETTINGS SAVED");
    review = await Request("review", "-");
    var resolved = await Cli(["profile", "resolve", ..profile]);
    Require(review is ["unchanged", _, "true", "1.1", "1", "true", "1.1", "1"] &&
        Field(resolved.Output, "personal_revision", "3") &&
        Field(resolved.Output, "Tracking_CameraPreset1", "25,0,0"), "one profile revision preserves the stored slot position");
    Require((await Request("scale-down", review[1])) is ["applied"], "world scale can step down");
    review = await Request("review", "-");
    Require(review is ["live_pending", _, "true", "1", "1", "true", "1.1", "1"] &&
        (await Request("apply", review[1])) is ["applied"], "apply the reviewed live plan");
    review = await Request("review", "-");
    Require(review is ["unchanged", _, "true", "1.1", "1", "true", "1.1", "1"],
        "restoring the saved live plan is acknowledged and leaves the saved values intact: " + string.Join('|', review));
    Require((await Save("Tracking.CameraPreset1", "50,0,0", "3")).Code == 0 &&
        (await Save("Tracking.RetainGamePitchAndRoll", "false", "4")).Code == 0, "stage mixed plan");
    Require((await Request("apply", review[1])) is ["stale"], "refuse an outdated plan");
    review = await Request("review", "-");
    var mixedApply = await Request("apply", review[1]);
    var mixedSlot = await Request("slot-next", review[1]);
    var mixedScale = await Request("scale-up", review[1]);
    Require(review is ["restart_required", _, "true", "1.1", "1", "false", "1.1", "1"] &&
        mixedApply is ["restart_required"] && mixedSlot is ["restart_required"] && mixedScale is ["restart_required"],
        "refuse the entire mixed plan and preserve the live values: " + string.Join('|', review) +
        " apply=" + string.Join('|', mixedApply) + " slot=" + string.Join('|', mixedSlot) + " scale=" + string.Join('|', mixedScale));
    Require((await Save("Rendering.EyeNearClipLimitMeters", "0.05", "5")).Code == 0, "stage saved near clip");
    var restart = await Request("restart", "-");
    Require(restart is ["restart", "restart_required", "auto", "auto", "plugin", "0.05",
        "25,0,0", "50,0,0", "0,0,0", "0,0,0", "0,0,0", "0,0,0"], "review the five loaded and saved restart fields");
    Require(Field((await Cli("status", "--session-dir", launched.Directory)).Output, "last_command_revision", "5"),
        "restart review does not issue a live command");
    await Cli("stop", "--session-dir", launched.Directory, "--force", "true", "--timeout-seconds", "3");
}

async Task CheckDesktopHeadsetLoss()
{
    var live = await Launch("headset-loss");
    Require(live.Code == 0, "start desktop headset fixture");
    var marker = Path.Combine(live.Directory, "headset-disconnected");
    var statusArgs = new[] { "status", "--session-dir", live.Directory };
    async Task<string> Observe(string ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        do
        {
            var status = await Cli(statusArgs);
            if (status.Code == 0 && Field(status.Output, "runtime_ready", ready) &&
                Field(status.Output, "injector_status", "fresh")) return status.Output;
            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);
        throw new TimeoutException("Headset fixture readiness did not change.");
    }
    var initial = await Observe("true");
    File.WriteAllText(marker, "");
    var lost = await Observe("false");
    Require(Field(lost, "rendering_active", "false") && Field(lost, "process_alive", "true"),
        "headset loss keeps the exact game alive and reports rendering unavailable");
    File.Delete(marker);
    var recovered = await Observe("true");
    Require(Field(recovered, "rendering_active", "true") &&
        initial.Split('\n').Single(line => line.StartsWith("run_id: ", StringComparison.Ordinal)) ==
        recovered.Split('\n').Single(line => line.StartsWith("run_id: ", StringComparison.Ordinal)),
        "headset recovery reconnects the same session without a restart");
    Require((await Cli("stop", "--session-dir", live.Directory, "--force", "true", "--timeout-seconds", "3")).Code == 0,
        "clean up synthetic headset fixture");
}
async Task CheckSnapshot()
{
    var inherited = Environment.GetEnvironmentVariable("UGEVR_SNAPSHOT_CAMERA");
    try
    {
        Environment.SetEnvironmentVariable("UGEVR_SNAPSHOT_CAMERA", "untrusted");
        Directory.CreateDirectory(Path.Combine(root, "snapshot-store"));
        var missing = await Launch("snapshot", "--snapshot-camera", "true");
        Require(missing.Code == 2 && !Directory.Exists(missing.Directory), "refuse unidentified snapshot before launch");
        foreach (bool enabled in new[] { false, true })
        {
            var child = await Launch("snapshot", "--storage-root", Path.Combine(root, "snapshot-store"),
                "--game-id", "steam:303", "--snapshot-camera", enabled ? "true" : "false");
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(ProviderChecks.AppHost)));
            Require(child.Code == 0 && File.ReadAllText(Path.Combine(child.Directory, "snapshot-request.txt")) ==
                (enabled ? "steam:303|" + hash : ""), "snapshot launch identity and isolation " + enabled);
            Require((await Cli("stop", "--session-dir", child.Directory, "--force", "true")).Code == 0, "stop snapshot fixture");
        }
    }
    finally { Environment.SetEnvironmentVariable("UGEVR_SNAPSHOT_CAMERA", inherited); }
}

async Task CheckSpectator()
{
    string[] profile = ["--storage-root", Path.Combine(root, "spectator"), "--game-id", "steam:302"];
    Task<(int Code, string Output)> Save(string value, string revision) =>
        Cli(["profile", "save", ..profile, "--scope", "personal", "--setting", "Rendering.Spectator",
             "--value", value, "--expected-revision", revision]);
    Require((await Save("right", "0")).Code == 2, "reject spectator without orientation");
    Require((await Save("right-flipped", "0")).Code == 0, "save spectator");
    const string suppression = "Rendering.SuppressRedundantDesktopRender";
    Require((await Cli(["profile", "save", ..profile, "--scope", "personal", "--setting", suppression,
        "--value", "false", "--expected-revision", "1"])).Code == 0, "save desktop opt-out");
    var child = await Launch("profile", [..profile, "--render-scale", "auto"]);
    Require(child.Code == 0 && Field(child.Output, "spectator_mode", "right-flipped") &&
        Field(child.Output, "spectator_mode_source", "personal"), "acknowledge profile spectator");
    Require(Field(child.Output, "suppress_redundant_desktop_render", "false") &&
        Field(child.Output, "suppress_redundant_desktop_render_source", "personal"), "acknowledge desktop opt-out");
    Require((await Save("off", "2")).Code == 0, "save spectator off");
    Require((await Cli(["profile", "reset", ..profile, "--scope", "personal", "--setting", suppression,
        "--expected-revision", "3"])).Code == 0, "reset desktop setting to plugin");
    var preview = await Cli(["profile", "preview", ..profile, "--session-dir", child.Directory]);
    Require(preview.Code == 0 && Field(preview.Output, "operation_result", "restart_required") &&
        Field(preview.Output, "current_spectator_mode", "right-flipped") &&
        Field(preview.Output, "desired_spectator_mode", "off"), "spectator changes require restart" + (preview.Code == 0 ? "" : preview.Output));
    Require(Field(preview.Output, "current_suppress_redundant_desktop_render", "false") &&
        Field(preview.Output, "desired_suppress_redundant_desktop_render", "plugin") &&
        Field(preview.Output, "suppress_redundant_desktop_render_apply", "restart"), "desktop opt-out requires restart");
    Require((await Cli("stop", "--session-dir", child.Directory, "--force", "true")).Code == 0, "stop spectator fixture");
    var layer = Path.Combine(root, "spectator.txt");
    File.WriteAllText(layer, "[Rendering]\nSpectator=left-upright\nSuppressRedundantDesktopRender=false\n");
    foreach (string mode in new[] { "legacy-spectator", "wrong-spectator", "legacy-suppression" })
    {
        var refused = await Launch(mode, [..profile, "--session-config", layer]);
        Require(refused.Code != 0 && Field(refused.Output, "requested_spectator_mode", "left-upright"),
            "refuse " + mode);
        Require((await Cli("stop", "--session-dir", refused.Directory, "--force", "true")).Code == 0, "stop " + mode);
    }
}

async Task CheckMotion()
{
    string[] profile = ["--storage-root", Path.Combine(root, "motion"), "--game-id", "steam:301"];
    Require((await Cli(["profile", "save", ..profile, "--scope", "personal", "--setting", "Tracking.BaseXHalfLifeMs",
        "--value", "50", "--expected-revision", "0"])).Code == 0, "save personal motion");
    var layer = Path.Combine(root, "motion.txt");
    File.WriteAllText(layer, "[Tracking]\nBaseYHalfLifeMs=-1\nBaseYawHalfLifeMs=10000\n" +
        "[Rendering]\nDynamicResolution=true\nVrQualityPreset=Quality\n" +
        "[FoveatedRendering]\nMode=Conservative\nEyeTracked=false\n" +
        "[Motion]\nAim=two-left\nMovement=head\nTurn=snap\nSnapDegrees=45\nHaptics=true\nRoomscale=true\n");
    string[] selection = [..profile, "--session-config", layer];
    var child = await Launch("profile", [..selection, "--render-scale", "auto"]);
    Require(child.Code == 0 && Field(child.Output, "base_motion_ms", "50,-1,0,10000")
        && Field(child.Output, "Tracking_BaseYHalfLifeMs_source", "session"), "startup camera motion acknowledgment");
    Require(File.ReadAllText(Path.Combine(child.Directory, "motion-profile.txt")) == "two-left/head/snap/45/true/true",
        "motion profile reaches the injector session with independent aim and movement");
    Require(File.ReadAllText(Path.Combine(child.Directory, "graphics-profile.txt")) == "conservative/false/quality/true",
        "graphics choices reach the launched injector environment");
    File.WriteAllText(layer, "[Tracking]\nBaseZHalfLifeMs=10\n");
    var preview = await Cli(["profile", "preview", ..selection, "--session-dir", child.Directory]);
    Require(preview.Code == 0 && Field(preview.Output, "operation_result", "restart_required")
        && Field(preview.Output, "current_FoveatedRendering_Mode", "conservative")
        && Field(preview.Output, "FoveatedRendering_Mode_apply", "restart")
        && Field(preview.Output, "desired_Rendering_VrQualityPreset", "auto")
        && Field(preview.Output, "current_Motion_Aim", "two-left")
        && Field(preview.Output, "desired_Motion_Aim", "plugin")
        && Field(preview.Output, "Motion_Aim_apply", "restart")
        && Field(preview.Output, "current_Tracking_BaseYHalfLifeMs", "-1")
        && Field(preview.Output, "desired_Tracking_BaseZHalfLifeMs", "10"), "camera edits require restart" + (preview.Code == 0 ? "" : preview.Output));
    Require((await Cli("stop", "--session-dir", child.Directory, "--force", "true")).Code == 0, "stop motion child");
    File.WriteAllText(layer, "[Motion]\nAim=auto\nMovement=auto\nTurn=auto\nHaptics=auto\n");
    var automatic = await Launch("profile", selection);
    Require(automatic.Code == 0 && File.ReadAllText(Path.Combine(automatic.Directory, "motion-profile.txt")) ==
        "/auto/auto//auto/", "Automatic aim stays with the adapter while other automatic controls reach the injector");
    Require((await Cli("stop", "--session-dir", automatic.Directory, "--force", "true")).Code == 0, "stop auto motion child");
    File.WriteAllText(layer, "[Tracking]\nBaseZHalfLifeMs=10\n");
    var wrong = await Launch("wrong-motion", selection);
    Require(wrong.Code != 0 && Field(wrong.Output, "requested_Tracking_BaseZHalfLifeMs", "10"),
        "refuse unacknowledged motion");
    Require((await Cli("stop", "--session-dir", wrong.Directory, "--force", "true")).Code == 0, "stop wrong motion child");
}
async Task CheckPerformanceStandardization()
{
    // 1. Canonical PerformanceEnvironment map
    var expectedEnv = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Rendering.PerformancePreset"] = "UGEVR_PERFORMANCE_PRESET",
        ["Rendering.DynamicResolution"] = "UGEVR_DYNAMIC_RESOLUTION",
        ["Rendering.DynamicResolutionUpscaler"] = "UGEVR_DYNAMIC_RESOLUTION_UPSCALER",
        ["Rendering.DynamicResolutionMinScale"] = "UGEVR_DYNAMIC_RESOLUTION_MIN_SCALE",
        ["Rendering.DynamicResolutionSharpness"] = "UGEVR_DYNAMIC_RESOLUTION_SHARPNESS",
        ["Rendering.VrQualityPreset"] = "UGEVR_VR_QUALITY_PRESET",
        ["Rendering.OpenXrSpaceWarp"] = "UGEVR_OPENXR_SPACE_WARP",
        ["Rendering.BuiltInShadowReuse"] = "UGEVR_BUILTIN_SHADOW_REUSE",
        ["Rendering.HiddenAreaMesh"] = "UGEVR_HIDDEN_AREA_MESH",
        ["FoveatedRendering.Mode"] = "UGEVR_FOVEATED_MODE",
        ["FoveatedRendering.EyeTracked"] = "UGEVR_FOVEATED_EYE_TRACKED",
        ["FoveatedRendering.PassScope"] = "UGEVR_VRS_PASS_SCOPE"
    };
    Require(ControllerModel.ProfileModel.PerformanceEnvironment.Count == expectedEnv.Count &&
        expectedEnv.All(pair => ControllerModel.ProfileModel.PerformanceEnvironment.TryGetValue(pair.Key, out var actual) && actual == pair.Value) &&
        !ControllerModel.ProfileModel.PerformanceEnvironment.Values.Contains("UGEVR_SRP_DYNAMIC_RESOLUTION"),
        "PerformanceEnvironment maps all 12 performance settings to canonical UGEVR_* env vars");

    // 2. Settings metadata and HotReloadTier classification
    var expectedMeta = new (string Key, ControllerModel.ProfileValueType Type, string DefaultValue)[]
    {
        ("Rendering.PerformancePreset", ControllerModel.ProfileValueType.Preset, "auto"),
        ("Rendering.DynamicResolutionUpscaler", ControllerModel.ProfileValueType.Preset, "auto"),
        ("Rendering.DynamicResolutionMinScale", ControllerModel.ProfileValueType.Single, "auto"),
        ("Rendering.DynamicResolutionSharpness", ControllerModel.ProfileValueType.Single, ControllerModel.ProfileModel.PluginDefault),
        ("Rendering.OpenXrSpaceWarp", ControllerModel.ProfileValueType.Boolean, "auto"),
        ("Rendering.BuiltInShadowReuse", ControllerModel.ProfileValueType.Boolean, "auto"),
        ("Rendering.HiddenAreaMesh", ControllerModel.ProfileValueType.Boolean, ControllerModel.ProfileModel.PluginDefault),
        ("FoveatedRendering.PassScope", ControllerModel.ProfileValueType.Preset, "auto")
    };
    foreach (var (key, expectedType, expectedDefault) in expectedMeta)
    {
        var setting = ControllerModel.ProfileModel.Settings[key];
        Require(setting.Type == expectedType && setting.Apply == ControllerModel.ApplyRequirement.Restart && setting.DefaultValue == expectedDefault,
            $"profile descriptor for {key}");
    }
    Require(expectedEnv.Keys.All(key => ControllerModel.ProfileHotReload.ClassifyProfileSetting(key) == ControllerModel.HotReloadTier.GameRestart) &&
        ControllerModel.ProfileHotReload.ClassifySet(expectedEnv.Keys, []).SequenceEqual([ControllerModel.HotReloadTier.GameRestart]),
        "all performance profile settings classify as HotReloadTier.GameRestart");

    // 3. Valid normalization and Parse/Serialize round-trip
    foreach (var (key, input, normalized) in new[]
    {
        ("Rendering.PerformancePreset", "Auto", "auto"),
        ("Rendering.PerformancePreset", "Quality", "quality"),
        ("Rendering.PerformancePreset", "Balanced", "balanced"),
        ("Rendering.PerformancePreset", "Performance", "performance"),
        ("Rendering.PerformancePreset", "Custom", "custom"),
        ("Rendering.DynamicResolutionUpscaler", "Auto", "auto"),
        ("Rendering.DynamicResolutionUpscaler", "CAS", "cas"),
        ("Rendering.DynamicResolutionUpscaler", "Bilinear", "bilinear"),
        ("Rendering.DynamicResolutionMinScale", "Auto", "auto"),
        ("Rendering.DynamicResolutionMinScale", "0.50", "0.5"),
        ("Rendering.DynamicResolutionMinScale", "0.750", "0.75"),
        ("Rendering.DynamicResolutionMinScale", "1.0", "1"),
        ("Rendering.DynamicResolutionSharpness", "Plugin", "plugin"),
        ("Rendering.DynamicResolutionSharpness", "0.0", "0"),
        ("Rendering.DynamicResolutionSharpness", "0.6250", "0.625"),
        ("Rendering.DynamicResolutionSharpness", "1.00", "1"),
        ("Rendering.OpenXrSpaceWarp", "Auto", "auto"),
        ("Rendering.OpenXrSpaceWarp", "True", "true"),
        ("Rendering.OpenXrSpaceWarp", "False", "false"),
        ("Rendering.BuiltInShadowReuse", "Auto", "auto"),
        ("Rendering.BuiltInShadowReuse", "True", "true"),
        ("Rendering.BuiltInShadowReuse", "False", "false"),
        ("Rendering.HiddenAreaMesh", "Plugin", "plugin"),
        ("Rendering.HiddenAreaMesh", "True", "true"),
        ("Rendering.HiddenAreaMesh", "False", "false"),
        ("FoveatedRendering.PassScope", "Auto", "auto"),
        ("FoveatedRendering.PassScope", "Opaque", "opaque"),
        ("FoveatedRendering.PassScope", "Safe", "safe"),
        ("FoveatedRendering.PassScope", "Full", "full")
    })
    {
        Require(ControllerModel.ProfileModel.Validate(key, input) == normalized, $"validate {key}={input} -> {normalized}");
    }

    var perfLayerText =
        "[Rendering]\n" +
        "PerformancePreset=Balanced\n" +
        "DynamicResolution=True\n" +
        "DynamicResolutionUpscaler=CAS\n" +
        "DynamicResolutionMinScale=0.750\n" +
        "DynamicResolutionSharpness=0.50\n" +
        "VrQualityPreset=Performance\n" +
        "OpenXrSpaceWarp=True\n" +
        "BuiltInShadowReuse=False\n" +
        "HiddenAreaMesh=False\n" +
        "[FoveatedRendering]\n" +
        "Mode=Balanced\n" +
        "EyeTracked=True\n" +
        "PassScope=Safe\n";
    var parsedPerf = ControllerModel.ProfileModel.Parse(perfLayerText);
    var roundTripped = ControllerModel.ProfileModel.Parse(ControllerModel.ProfileModel.Serialize(parsedPerf));
    Require(parsedPerf.Values.Count == 12 &&
        roundTripped.Values.SequenceEqual(parsedPerf.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal)) &&
        roundTripped.Values["Rendering.DynamicResolutionMinScale"] == "0.75" &&
        roundTripped.Values["Rendering.DynamicResolutionSharpness"] == "0.5",
        "all 12 performance settings parse and serialize cleanly on round-trip");

    // 4. Reject malformed, NaN, Infinity, out-of-range, and wrong-sentinel values
    foreach (var (key, bad) in new[]
    {
        ("Rendering.PerformancePreset", "off"),
        ("Rendering.PerformancePreset", "plugin"),
        ("Rendering.PerformancePreset", "ultra"),
        ("Rendering.DynamicResolutionUpscaler", "fsr"),
        ("Rendering.DynamicResolutionUpscaler", "plugin"),
        ("Rendering.DynamicResolutionMinScale", "0.49"),
        ("Rendering.DynamicResolutionMinScale", "0.49999999"),
        ("Rendering.DynamicResolutionMinScale", "1.01"),
        ("Rendering.DynamicResolutionMinScale", "0"),
        ("Rendering.DynamicResolutionMinScale", "-0.5"),
        ("Rendering.DynamicResolutionMinScale", "+0.5"),
        ("Rendering.DynamicResolutionMinScale", "NaN"),
        ("Rendering.DynamicResolutionMinScale", "Infinity"),
        ("Rendering.DynamicResolutionMinScale", "-Infinity"),
        ("Rendering.DynamicResolutionMinScale", "0,75"),
        ("Rendering.DynamicResolutionMinScale", "7.5e-1"),
        ("Rendering.DynamicResolutionMinScale", "plugin"),
        ("Rendering.DynamicResolutionMinScale", ""),
        ("Rendering.DynamicResolutionSharpness", "-0.01"),
        ("Rendering.DynamicResolutionSharpness", "-0"),
        ("Rendering.DynamicResolutionSharpness", "1.01"),
        ("Rendering.DynamicResolutionSharpness", "NaN"),
        ("Rendering.DynamicResolutionSharpness", "Infinity"),
        ("Rendering.DynamicResolutionSharpness", "-Infinity"),
        ("Rendering.DynamicResolutionSharpness", "0,5"),
        ("Rendering.DynamicResolutionSharpness", "5e-1"),
        ("Rendering.DynamicResolutionSharpness", "auto"),
        ("Rendering.DynamicResolutionSharpness", ""),
        ("Rendering.OpenXrSpaceWarp", "plugin"),
        ("Rendering.OpenXrSpaceWarp", "1"),
        ("Rendering.OpenXrSpaceWarp", "always"),
        ("Rendering.BuiltInShadowReuse", "plugin"),
        ("Rendering.BuiltInShadowReuse", "0"),
        ("Rendering.HiddenAreaMesh", "auto"),
        ("Rendering.HiddenAreaMesh", "1"),
        ("FoveatedRendering.PassScope", "plugin"),
        ("FoveatedRendering.PassScope", "extended"),
        ("FoveatedRendering.PassScope", "0")
    })
    {
        bool rejected = false;
        try { ControllerModel.ProfileModel.Validate(key, bad); }
        catch (FormatException) { rejected = true; }
        Require(rejected, $"reject invalid {key}='{bad}'");
    }

    // 5. End-to-end CLI save/resolve, canonical env forwarding, default suppression, and preview restart diff
    string[] perfProfile = ["--storage-root", Path.Combine(root, "perf-standardization"), "--game-id", "steam:305"];
    Require((await Cli(["profile", "save", ..perfProfile, "--scope", "personal", "--setting", "Rendering.DynamicResolutionMinScale",
        "--value", "0.49", "--expected-revision", "0"])).Code == 2, "CLI profile save rejects out-of-range min scale");
    Require((await Cli(["profile", "save", ..perfProfile, "--scope", "personal", "--setting", "Rendering.PerformancePreset",
        "--value", "Quality", "--expected-revision", "0"])).Code == 0, "CLI profile save persists Rendering.PerformancePreset");
    var explicitLayer = Path.Combine(root, "perf-explicit.txt");
    File.WriteAllText(explicitLayer, perfLayerText);
    string[] perfSelection = [..perfProfile, "--session-config", explicitLayer];
    var resolvedExplicit = await Cli(["profile", "resolve", ..perfSelection]);
    Require(resolvedExplicit.Code == 0 &&
        Field(resolvedExplicit.Output, "Rendering_PerformancePreset", "balanced") &&
        Field(resolvedExplicit.Output, "Rendering_DynamicResolutionUpscaler", "cas") &&
        Field(resolvedExplicit.Output, "Rendering_DynamicResolutionMinScale", "0.75") &&
        Field(resolvedExplicit.Output, "Rendering_DynamicResolutionSharpness", "0.5") &&
        Field(resolvedExplicit.Output, "Rendering_OpenXrSpaceWarp", "true") &&
        Field(resolvedExplicit.Output, "Rendering_BuiltInShadowReuse", "false") &&
        Field(resolvedExplicit.Output, "Rendering_HiddenAreaMesh", "false") &&
        Field(resolvedExplicit.Output, "FoveatedRendering_PassScope", "safe"),
        "profile resolve reports normalized values for all new performance settings");

    var explicitChild = await Launch("profile", [..perfSelection, "--render-scale", "auto"]);
    Require(explicitChild.Code == 0, "launch child with explicit standardized performance settings");
    var explicitEnv = File.ReadAllLines(Path.Combine(explicitChild.Directory, "performance-env.txt"))
        .Select(line => line.Split('=', 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
    Require(
        explicitEnv["UGEVR_PERFORMANCE_PRESET"] == "balanced" &&
        explicitEnv["UGEVR_DYNAMIC_RESOLUTION"] == "true" &&
        explicitEnv["UGEVR_SRP_DYNAMIC_RESOLUTION"] == "<unset>" &&
        explicitEnv["UGEVR_DYNAMIC_RESOLUTION_UPSCALER"] == "cas" &&
        explicitEnv["UGEVR_DYNAMIC_RESOLUTION_MIN_SCALE"] == "0.75" &&
        explicitEnv["UGEVR_DYNAMIC_RESOLUTION_SHARPNESS"] == "0.5" &&
        explicitEnv["UGEVR_VR_QUALITY_PRESET"] == "performance" &&
        explicitEnv["UGEVR_OPENXR_SPACE_WARP"] == "true" &&
        explicitEnv["UGEVR_BUILTIN_SHADOW_REUSE"] == "false" &&
        explicitEnv["UGEVR_HIDDEN_AREA_MESH"] == "false" &&
        explicitEnv["UGEVR_FOVEATED_MODE"] == "balanced" &&
        explicitEnv["UGEVR_FOVEATED_EYE_TRACKED"] == "true" &&
        explicitEnv["UGEVR_VRS_PASS_SCOPE"] == "safe",
        "explicit performance profile forwards all 12 canonical env vars and omits legacy UGEVR_SRP_DYNAMIC_RESOLUTION");

    // Mutate session config back to defaults and verify profile preview requires restart for every changed performance key
    File.WriteAllText(explicitLayer,
        "[Rendering]\nPerformancePreset=auto\nDynamicResolutionUpscaler=auto\nDynamicResolutionMinScale=auto\n" +
        "DynamicResolutionSharpness=plugin\nOpenXrSpaceWarp=auto\nBuiltInShadowReuse=auto\nHiddenAreaMesh=plugin\n" +
        "[FoveatedRendering]\nPassScope=auto\n");
    var perfPreview = await Cli(["profile", "preview", ..perfSelection, "--session-dir", explicitChild.Directory]);
    Require(perfPreview.Code == 0 &&
        Field(perfPreview.Output, "operation_result", "restart_required") &&
        Field(perfPreview.Output, "current_Rendering_PerformancePreset", "balanced") &&
        Field(perfPreview.Output, "desired_Rendering_PerformancePreset", "auto") &&
        Field(perfPreview.Output, "Rendering_PerformancePreset_apply", "restart") &&
        Field(perfPreview.Output, "current_Rendering_DynamicResolutionMinScale", "0.75") &&
        Field(perfPreview.Output, "desired_Rendering_DynamicResolutionMinScale", "auto") &&
        Field(perfPreview.Output, "current_Rendering_DynamicResolutionSharpness", "0.5") &&
        Field(perfPreview.Output, "desired_Rendering_DynamicResolutionSharpness", "plugin") &&
        Field(perfPreview.Output, "current_Rendering_OpenXrSpaceWarp", "true") &&
        Field(perfPreview.Output, "desired_Rendering_OpenXrSpaceWarp", "auto") &&
        Field(perfPreview.Output, "current_Rendering_BuiltInShadowReuse", "false") &&
        Field(perfPreview.Output, "desired_Rendering_BuiltInShadowReuse", "auto") &&
        Field(perfPreview.Output, "current_Rendering_HiddenAreaMesh", "false") &&
        Field(perfPreview.Output, "desired_Rendering_HiddenAreaMesh", "plugin") &&
        Field(perfPreview.Output, "current_FoveatedRendering_PassScope", "safe") &&
        Field(perfPreview.Output, "desired_FoveatedRendering_PassScope", "auto"),
        "profile preview marks all changed performance settings as restart_required");
    Require((await Cli("stop", "--session-dir", explicitChild.Directory, "--force", "true")).Code == 0, "stop explicit performance child");

    // Launch with default auto/plugin values and confirm none are forwarded as env vars
    var defaultChild = await Launch("profile", [..perfSelection, "--render-scale", "auto"]);
    Require(defaultChild.Code == 0, "launch child with default auto/plugin performance settings");
    var defaultEnv = File.ReadAllLines(Path.Combine(defaultChild.Directory, "performance-env.txt"))
        .Select(line => line.Split('=', 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
    Require(defaultEnv.Values.All(v => v == "<unset>"),
        "default auto and plugin performance values are not forwarded to child environment");
    Require((await Cli("stop", "--session-dir", defaultChild.Directory, "--force", "true")).Code == 0, "stop default performance child");
}
async Task CheckDepthControls()
{
    const string route = "standalone-openxr-d3d11";
    var description = await Cli("depth-controls");
    Require(description.Code == 0 && Field(description.Output, "supported_route", route)
        && Field(description.Output, "depth_check_apply", "startup")
        && Field(description.Output, "depth_check_default", "off")
        && Field(description.Output, "depth_scale_default", "1")
        && Field(description.Output, "depth_scale_range", "0.5..2")
        && Field(description.Output, "verification_phase", "before_each_eye_pair")
        && Field(description.Output, "near_meters_type", "Meters")
        && Field(description.Output, "far_meters_type", "Meters")
        && Field(description.Output, "direction_choices", "forward,reversed")
        && !description.Output.Contains("check_argument:"), "describe depth without selecting it");
    string[] planes = ["--near-meters", "0.25", "--far-meters", "12"];
    foreach (var direction in new[] { "forward", "reversed" })
    {
        var preview = await Cli(["depth-controls", "--route", route, ..planes, "--direction", direction]);
        Require(preview.Code == 0 && Field(preview.Output, "operation", "preview")
            && Field(preview.Output, "runtime_verified", "false")
            && Field(preview.Output, "depth_argument", "-ugevrDepth")
            && Field(preview.Output, "submitted_near_meters", "0.25")
            && !preview.Output.Contains("scale_argument:")
            && Field(preview.Output, "check_argument", "-ugevrDepthCheck=0.25,12," + direction),
            "preserve physical plane order for " + direction);
        foreach (var (scale, near, far) in new[] { ("0.5", "0.125", "6"), ("1.250", "0.3125", "15"), ("2", "0.5", "24") })
        {
            var scaled = await Cli(["depth-controls", "--route", route, ..planes, "--direction", direction,
                "--depth-scale", scale]);
            Require(scaled.Code == 0 && Field(scaled.Output, "scale_argument", "-ugevrDepthScale=" + scale)
                && Field(scaled.Output, "check_argument", "-ugevrDepthCheck=0.25,12," + direction)
                && Field(scaled.Output, "submitted_near_meters", near) && Field(scaled.Output, "submitted_far_meters", far),
                "independent depth adjustment " + scale + " " + direction);
        }
    }
    foreach (var invalid in new[] { "0.499", "2.001", "1e0", "NaN", "1,25", "-1" })
        Require((await Cli(["depth-controls", "--route", route, ..planes, "--direction", "reversed",
            "--depth-scale", invalid])).Code == 2, "reject depth scale " + invalid);
    foreach (var other in new[] { "openvr", "openxr-v5", "hosted-il2cpp" })
    {
        var unavailable = await Cli("depth-controls", "--route", other);
        Require(unavailable.Code == 0 && Field(unavailable.Output, "depth_check_apply", "unavailable")
            && unavailable.Output.Contains("reason:") && !unavailable.Output.Contains("check_argument:"),
            "explain unsupported route " + other);
        var denied = await Cli(["depth-controls", "--route", other, ..planes, "--direction", "forward"]);
        Require(denied.Code == 2 && denied.Output.Contains("error:") && !denied.Output.Contains("check_argument:"),
            "refuse depth on " + other);
        Require((await Cli(["depth-controls", "--route", other, ..planes, "--direction", "forward",
            "--depth-scale", "2"])).Code == 2, "refuse depth scale on " + other);
    }
    foreach (var bad in new string[][]
    {
        [..planes, "--direction", "forward"],
        ["--route", "unknown"],
        ["--route", route, ..planes],
        ["--route", route, "--depth-scale", "2"],
        ["--route", route, "--near-meters", "1", "--far-meters", "200000000000000000000000000000000000000",
            "--direction", "forward", "--depth-scale", "2"],
        ["--route", route, "--direction", "forward"],
        ["--route", route, ..planes, "--direction", "auto"],
        ["--route", route, ..planes, "--direction", "forward", "--direction", "reversed"],
        ["--route", route, ..planes, "--direction", "forward", "--units-per-meter", "2"],
        ["--route", route, "--session-dir", root],
        ["--route", route, "--apply", "true"]
    })
        Require((await Cli(["depth-controls", ..bad])).Code == 2, "refuse " + string.Join(' ', bad));
    foreach (var near in new[] { "NaN", "Infinity", "-1", "0", "1e-2", "0,25", "12", "11.99999999", "13" })
        Require((await Cli("depth-controls", "--route", route, "--near-meters", near, "--far-meters", "12",
            "--direction", "reversed")).Code == 2, "reject invalid or collapsed clip " + near);
}

async Task CheckEyeHdrControls()
{
    const string command = "eye-hdr-controls";
    const string flag = "-ugevrDisableEyeHDR";
    string[] supported = ["--route", "openvr", "--pipeline", "builtin"];
    Require((await Cli("help")).Output.Contains(command), "discover HDR preview in desktop help");
    var description = await Cli(command);
    Require(description.Code == 0 && Field(description.Output, "operation", "describe")
        && Field(description.Output, "supported_route", "openvr")
        && Field(description.Output, "supported_pipeline", "builtin")
        && Field(description.Output, "disable_eye_hdr_type", "Boolean")
        && Field(description.Output, "disable_eye_hdr_default", "false")
        && Field(description.Output, "disable_eye_hdr_apply", "startup")
        && Field(description.Output, "runtime_verified", "false")
        && description.Output.Contains("camera_stack") && !description.Output.Contains(flag),
        "describe HDR without selecting it or claiming player verification");
    var declared = await Cli([command, ..supported]);
    Require(declared.Code == 0 && declared.Output == description.Output
        && !declared.Output.Contains("player_argument:") && !declared.Output.Contains("disable_eye_hdr:"),
        "declaring Built-in OpenVR alone keeps the read-only default");
    foreach (var value in new[] { "true", "false" })
    {
        var preview = await Cli([command, ..supported, "--disable-eye-hdr", value]);
        Require(preview.Code == 0 && Field(preview.Output, "operation", "preview")
            && Field(preview.Output, "disable_eye_hdr", value)
            && Field(preview.Output, "scope", "each_scene_eye_draw")
            && Field(preview.Output, "restore", "after_each_draw_if_owned")
            && preview.Output.Contains("Highlights may clip")
            && (value == "true" ? Field(preview.Output, "player_argument", flag)
                : !preview.Output.Contains("player_argument:") && !preview.Output.Contains(flag)),
            "preview HDR argument only on opt-in " + value);
    }
    await CheckSceneRefusals(command, "disable_eye_hdr_apply", flag, [["--disable-eye-hdr","true"], ["--disable-eye-hdr","false"]],
        ["--route","openvr","--pipeline","unknown"], ["--route","openxr-v5","--pipeline","builtin"],
        ["--route","hosted-il2cpp","--pipeline","builtin"]);
    foreach (string[] bad in new string[][]
    {
        ["--disable-eye-hdr","true"], ["--pipeline","builtin"], ["--route","unknown"],
        ["--route","openvr","--pipeline","custom"], [..supported,"--disable-eye-hdr","on"],
        [..supported,"--disable-eye-hdr","true","--disable-eye-hdr","false"],
        [..supported,"--disable-eye-hdr","true","--session-dir",root]
    })
        Require((await Cli([command, ..bad])).Code == 2, "reject HDR input " + string.Join(' ', bad));
}

async Task CheckSceneRefusals(string command, string apply, string forbidden, string[][] previews, params string[][] conflicts)
{
    List<string[]> routes =
    [
        ["--route","openvr"], ["--route","openvr","--pipeline","urp"], ["--route","openvr","--pipeline","hdrp"],
        ["--route","standalone-openxr-d3d11"], ["--route","openxr-v5"], ["--route","hosted-il2cpp"], ..conflicts
    ];
    if (command != "eye-hdr-controls") routes.Add(["--route","openvr","--pipeline","builtin","--game-preset","firewatch-v1"]);
    if (command != "eye-clip-controls") routes.Add(["--route","standalone-openxr-d3d11","--pipeline","builtin"]);
    foreach (var args in routes)
    {
        var info = await Cli([command, ..args]);
        Require(info.Code == 0 && Field(info.Output, apply, "unavailable") && info.Output.Contains("reason:")
            && !info.Output.Contains(forbidden), $"describe unavailable {command} {string.Join(' ', args)}");
        foreach (var inputs in previews)
        {
            var denied = await Cli([command, ..args, ..inputs]);
            Require(denied.Code == 2 && denied.Output.Contains("error:") && !denied.Output.Contains(forbidden)
                && !denied.Output.Contains("player_argument:"), $"refuse {command} {string.Join(' ', args)}");
        }
    }
}

async Task CheckShadowControls()
{
    const string command = "eye-shadow-controls";
    string[] route = ["--route", "openvr", "--pipeline", "builtin"];
    string[] sample = ["--cap-meters", "20", "--units-per-meter", "0.875", "--current-distance-units", "80"];
    Require((await Cli("help")).Output.Contains(command), "discover eye shadow cap");
    var description = await Cli(command);
    Require(description.Code == 0 && Field(description.Output, "shadow_cap_type", "Meters")
        && Field(description.Output, "shadow_cap_apply", "startup")
        && Field(description.Output, "shadow_cap_default_meters", "0")
        && Field(description.Output, "setting", "Rendering.EyeShadowDistanceMeters")
        && Field(description.Output, "restore", "after_each_draw_if_owned")
        && description.Output.Contains("nested_cameras") && description.Output.Contains("Distant shadows")
        && !description.Output.Contains("during_draw_units:"), "describe shadow quality and ownership without measuring");
    foreach (var (cap, scale, before, during, effect) in new[]
    {
        ("20","0.875","80","17.5","shorten"), ("20","1.25","80","25","shorten"),
        ("0","1","80","80","disabled"), ("20","1","10","10","unchanged"),
        ("1","1","1","1","unchanged"), ("10000","1","0","0","unchanged")
    })
    {
        var result = await Cli([command, ..route, "--cap-meters", cap, "--units-per-meter", scale,
            "--current-distance-units", before]);
        Require(result.Code == 0 && Field(result.Output, "runtime_verified", "false")
            && Field(result.Output, "before_units", before) && Field(result.Output, "during_draw_units", during)
            && Field(result.Output, "effect", effect), $"preview shadow cap {cap} at {scale} on {before}");
    }
    await CheckSceneRefusals(command, "shadow_cap_apply", "during_draw_units:", [sample]);
    foreach (string[] bad in new string[][]
    {
        sample, [..route,"--cap-meters","20"], [..route, ..sample,"--cap-meters","10"],
        [..route, ..sample,"--session-dir",root], [..route,"--game-preset","custom"]
    })
        Require((await Cli([command, ..bad])).Code == 2, "refuse shadow arguments " + string.Join(' ', bad));
    foreach (var (cap, scale, before) in new[]
    {
        ("0.9","1","10"), ("10001","1","10"), ("NaN","1","10"), ("1,5","1","10"),
        ("1","0","10"), ("1","Infinity","10"), ("10000","1e38","10"), ("1","1","-1"), ("1","1","NaN")
    })
        Require((await Cli([command, ..route, "--cap-meters", cap, "--units-per-meter", scale,
            "--current-distance-units", before])).Code == 2, $"reject shadow values {cap} {scale} {before}");
}

async Task CheckCullingControls()
{
    const string command = "eye-culling-controls";
    const string matrix = "--use-eye-culling-matrix", occlusion = "--disable-occlusion-culling";
    string[] route = ["--route", "openvr", "--pipeline", "builtin"];
    Require((await Cli("help")).Output.Contains(command), "discover culling controls");
    var info = await Cli(command);
    Require(info.Code == 0 && Field(info.Output, "operation", "describe")
        && Field(info.Output, "matrix_setting", "UseEyeCullingMatrix")
        && Field(info.Output, "occlusion_setting", "DisableOcclusionCulling")
        && Field(info.Output, "use_eye_culling_matrix_default", "false")
        && Field(info.Output, "disable_occlusion_culling_default", "false")
        && Field(info.Output, "culling_apply", "startup") && Field(info.Output, "setting_type", "Boolean")
        && info.Output.Contains("rejects the pair") && info.Output.Contains("More objects may draw")
        && !info.Output.Contains("use_eye_culling_matrix:") && !info.Output.Contains("disable_occlusion_culling:"),
        "describe default preservation and culling tradeoffs without selecting either setting");
    foreach (var value in new[] {"true","false"})
    {
        var one = await Cli([command, ..route, matrix, value]);
        Require(one.Code == 0 && Field(one.Output, "use_eye_culling_matrix", value)
            && !one.Output.Contains("disable_occlusion_culling:"), "frustum alone " + value);
        var other = await Cli([command, ..route, occlusion, value]);
        Require(other.Code == 0 && Field(other.Output, "disable_occlusion_culling", value)
            && !other.Output.Contains("use_eye_culling_matrix:"), "occlusion alone " + value);
        var both = await Cli([command, ..route, matrix, value, occlusion, "true"]);
        Require(both.Code == 0 && Field(both.Output, "operation", "preview")
            && Field(both.Output, "use_eye_culling_matrix", value)
            && Field(both.Output, "disable_occlusion_culling", "true")
            && Field(both.Output, "runtime_verified", "false")
            && Field(both.Output, "restore", "restore_desktop_camera_on_pair_disposal"),
            "preview independent culling values " + value);
    }
    string[] taa = [..route, "--outer-wilds-taa", "true"];
    var compatible = await Cli([command, ..taa, matrix, "false", occlusion, "true"]);
    Require(compatible.Code == 0 && Field(compatible.Output, "matrix_enable_available", "false")
        && Field(compatible.Output, "disable_occlusion_culling", "true"), "TAA only blocks enabling frustum replacement");
    await CheckSceneRefusals(command, "culling_apply", "section:", [[matrix,"true",occlusion,"true"]],
        [..route,"--render-preset","slice-copy-tilt-v1"]);
    foreach (string[] bad in new string[][]
    {
        [matrix,"true"], [..taa,matrix,"true",occlusion,"true"], [..route,matrix,"1"],
        [..route,occlusion,"on"], [..route,matrix,"true",matrix,"false"], [..route,"--outer-wilds-taa","yes"],
        [..route,"--game-preset","firewatch-v1","--render-preset","slice-flush-tilt-v1"],
        [..route,"--game-preset","custom"], [..route,"--render-preset","custom"], [..route,"--session-dir",root]
    })
        Require((await Cli([command, ..bad])).Code == 2, "refuse culling input " + string.Join(' ', bad));
}

async Task CheckClipControls()
{
    const string command = "eye-clip-controls";
    string[] route = ["--route","openvr","--pipeline","builtin"];
    string[] Inputs(string near="0.1", string far="20", string scale="0.875", string start="0.5", string end="80") =>
        ["--near-limit-meters",near,"--far-limit-meters",far,"--units-per-meter",scale,
         "--camera-near-units",start,"--camera-far-units",end];
    var info = await Cli(command);
    Require((await Cli("help")).Output.Contains(command) && info.Code == 0
        && Field(info.Output,"operation","describe") && Field(info.Output,"clip_limits_apply","startup")
        && Field(info.Output,"near_setting","Rendering.EyeNearClipLimitMeters")
        && Field(info.Output,"near_default","plugin") && Field(info.Output,"far_default","off")
        && Field(info.Output,"limit_type","Meters") && !info.Output.Contains("player_argument:"),
        "discover clip limits without selecting them");
    foreach (var (inputs, near, far) in new[]
    {
        (Inputs(),"0.0875","17.5"), (Inputs(scale:"1.25"),"0.125","25"),
        (Inputs("0","off"),"0.5","80"), (Inputs("0","20.125","1"),"0.5","20.125"),
        (Inputs("0.01","off","1"),"0.01","80"), (Inputs("1","10000","1"),"0.5","80"),
        (Inputs("0.1","1","1","2","3"),"0.1","1")
    })
    {
        var preview = await Cli([command,..route,..inputs]);
        Require(preview.Code == 0 && Field(preview.Output,"operation","preview")
            && Field(preview.Output,"runtime_verified","false") && Field(preview.Output,"units_per_meter",inputs[5])
            && Field(preview.Output,"effective_near_units",near) && Field(preview.Output,"effective_far_units",far)
            && (inputs[3]=="off" ? !preview.Output.Contains("player_argument:")
                : Field(preview.Output,"player_argument","-ugevrEyeFarClipMeters="+inputs[3])),
            "clip preview " + string.Join(' ',inputs));
    }
    string[] xr = ["--route", "standalone-openxr-d3d11", "--pipeline", "builtin"];
    foreach (var pipeline in new[] { "builtin", "urp", "hdrp" })
    {
        var preview = await Cli([command, ..xr[..3], pipeline, ..Inputs()]);
        Require(preview.Code == 0 && Field(preview.Output, "runtime_verified", "false") &&
            Field(preview.Output, "supported_route", xr[1]) && Field(preview.Output, "pipeline", pipeline) &&
            Field(preview.Output, "effective_near_units", "0.0875") && Field(preview.Output, "effective_far_units", "17.5") &&
            Field(preview.Output, "player_argument", "-ugevrEyeFarClipMeters=20"), "OpenXR clips " + pipeline);
    }
    var unbounded = await Cli([command, ..xr, ..Inputs("0", "off", start:"0.000000000001")]);
    Require(unbounded.Code == 2 && !unbounded.Output.Contains("effective_far_units:"),
        "OpenXR validates perspective depth even without a far cap");
    await CheckSceneRefusals(command, "clip_limits_apply", "effective_far_units:", [Inputs()],
        [..xr,"--camera-stack","true"], [..xr,"--game-preset","firewatch-v1"],
        [..route,"--render-preset","slice-copy-tilt-v1"], [..route,"--camera-stack","true"],
        [..route,"--capture-overlay-canvases","true"], [..route,"--desktop-jitter","true"], [..route,"--outer-wilds-taa","true"]);
    foreach (string[] invalid in new string[][]
    {
        Inputs("plugin"), Inputs("0.10"), Inputs("0.001"), Inputs(far:"0"), Inputs(far:"1e2"),
        Inputs(far:"10001"), Inputs(scale:"0"), Inputs(scale:"NaN"), Inputs(scale:"1e38"),
        Inputs(start:"0"), Inputs(end:"Infinity"), Inputs(start:"80"), Inputs(start:"81"),
        Inputs("0","1","1","1","2"), Inputs("1","1","1","2","3"),
        Inputs("0","1","1","0.999999999","3"), Inputs("0","10","1","0.000000000001","80"),
        Inputs()[2..], Inputs()[..^2], [..Inputs(),"--units-per-meter","2"], [..Inputs(),"--session-dir",root]
    })
    {
        var denied = await Cli([command,..route,..invalid]);
        Require(denied.Code == 2 && !denied.Output.Contains("player_argument:") && !denied.Output.Contains("effective_far_units:"),
            "reject invalid clip combination " + string.Join(' ',invalid));
    }
    Require((await Cli([command,..Inputs()])).Code == 2, "require explicit route for a clip preview");
}

async Task CheckHistoryControls()
{
    const string command = "eye-history-controls";
    string[] Route(string version="2019.4.31f1", string major="7", string aa="taa") =>
        ["--route","openvr","--pipeline","hdrp","--unity-version",version,"--hdrp-major",major,"--aa",aa];
    string[] Preview(string enabled, string delta) => ["--reset-on-frame-gap",enabled,"--frame-delta",delta];
    var info = await Cli(command);
    Require((await Cli("help")).Output.Contains(command) && info.Code == 0
        && Field(info.Output,"operation","describe") && Field(info.Output,"reset_apply","startup")
        && Field(info.Output,"setting","Rendering.ResetHdrpHistoryOnFrameGap")
        && Field(info.Output,"reset_default","false") && Field(info.Output,"runtime_verified","false")
        && info.Output.Contains("exposure") && info.Output.Contains("motion blur")
        && !info.Output.Contains("reset_requested:"), "describe private HDRP history without selecting a reset");
    var examples = new Dictionary<string, string>();
    foreach (var (enabled, delta, requested, decision) in new[]
    {
        ("true","first","false","no_prior_write"), ("false","first","false","no_prior_write"),
        ("true","1","false","consecutive"), ("true","2","true","nonconsecutive"),
        ("true","0","true","nonconsecutive"), ("false","2","false","disabled"),
        ("true","12","true","nonconsecutive")
    })
    {
        var result = await Cli([command,..Route(),..Preview(enabled,delta)]);
        Require(result.Code == 0 && Field(result.Output,"operation","preview")
            && Field(result.Output,"reset_on_frame_gap",enabled) && Field(result.Output,"frame_delta",delta)
            && Field(result.Output,"reset_requested",requested) && Field(result.Output,"decision",decision)
            && Field(result.Output,"pose_prediction_changed","false")
            && Field(result.Output,"scope","private_eye_post_processing_before_render"),
            $"private history reset {enabled} with delta {delta}");
        if (enabled == "true" && delta is "1" or "2") examples.Add(delta, result.Output);
    }
    string[] xr = ["--route", "standalone-openxr-d3d11", ..Route()[2..]];
    foreach (var example in examples)
    {
        var preview = await Cli([command, ..xr, ..Preview("true", example.Key)]);
        Require(preview.Code == 0 && preview.Output == example.Value.Replace("\"openvr\"", "\"standalone-openxr-d3d11\""),
            "Both HDRP transports use the same frame-gap decision " + example.Key);
    }
    // The documented 120 -> 121 and 120 -> 122 cases differ only in the
    // interval and reset decision. Compare the full responses, including scope.
    static Dictionary<string,string> ExampleFields(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
              .Select(line => line.Split(':', 2))
              .ToDictionary(parts => parts[0], parts => JsonSerializer.Deserialize<string>(parts[1])!);
    var consecutive = ExampleFields(examples["1"]);
    var skipped = ExampleFields(examples["2"]);
    Require(consecutive["runtime_verified"] == "false" && consecutive["reset_requested"] == "false"
        && skipped["reset_requested"] == "true"
        && consecutive.Keys.ToHashSet().SetEquals(skipped.Keys)
        && consecutive.Keys.Where(key => consecutive[key] != skipped[key]).ToHashSet()
            .SetEquals(["frame_delta", "reset_requested", "decision"]),
        "same-eye history 120 to 121 vs 120 to 122 changes only the interval and reset decision");
    async Task Unavailable(string[] args)
    {
        var details = await Cli([command,..args]);
        var denied = await Cli([command,..args,..Preview("true","2")]);
        Require(details.Code == 0 && Field(details.Output,"reset_apply","unavailable")
            && details.Output.Contains("reason:") && denied.Code == 2 && !denied.Output.Contains("reset_requested:"),
            "refuse history reset " + string.Join(' ',args));
    }
    foreach (string[] args in new string[][]
    {
        ["--route","openvr"], ["--route","openvr","--pipeline","builtin"], ["--route","openvr","--pipeline","urp"],
        ["--route","standalone-openxr-d3d11"], ["--route","openxr-v5"], ["--route","hosted-il2cpp"],
        [..xr, "--camera-stack", "true"], ["--route","openxr-v5", ..Route()[2..]],
        ["--route","hosted-il2cpp", ..Route()[2..]], Route(version:"2019.4.32f1"), Route(major:"8"), Route(aa:"none"), Route(aa:"smaa"), Route()[..^2]
    }) await Unavailable(args);
    foreach (string flag in new[]{"dynamic-resolution","custom-render","fullscreen-passthrough","camera-stack",
        "capture-overlay-canvases","desktop-jitter","use-eye-culling-matrix","restore-borrowed-camera-current",
        "outer-wilds-taa","use-universal-camera-pass"})
        await Unavailable([..Route(),"--"+flag,"true"]);
    foreach (string[] invalid in new string[][]
    {
        Preview("true","2"), [..Route(),"--reset-on-frame-gap","true"], [..Route(),"--frame-delta","1"],
        [..Route(),..Preview("yes","2")], [..Route(),..Preview("true","-1")], [..Route(),..Preview("true","2.0")],
        [..Route(),..Preview("true","2147483648")], [..Route(),..Preview("true","2"),"--frame-delta","1"],
        [..Route(),"--session-dir",root], [..Route(),"--prediction-ms","10"]
    })
        Require((await Cli([command,..invalid])).Code == 2, "refuse history input " + string.Join(' ',invalid));
}

async Task CheckEyeControls()
{
    await CheckHistoryControls();
    await CheckClipControls();
    await CheckCullingControls();
    await CheckShadowControls();
    await CheckEyeHdrControls();
    await CheckDepthControls();
    const string key = "Rendering.EyeNearClipLimitMeters";
    string[] profile = ["--storage-root", Path.Combine(root, "eye-controls"), "--game-id", "steam:300"];
    Task<(int Code, string Output)> Save(string value, string revision) =>
        Cli(["profile", "save", ..profile, "--scope", "personal", "--setting", key,
            "--value", value, "--expected-revision", revision]);
    foreach (var flag in new[] { "-ugevrDepth", "-UGEVROPENXR", "-ugevrOpenXRV5", "-ugevrDepthCheck=0.25,12,reversed",
        "-ugevrDepthScale=1.25" })
    {
        var refused = await Launch("profile", "--runtime", "openvr", "--game-arg", flag);
        var reason = flag switch
        {
            "-UGEVROPENXR" => "conflicts with --runtime openvr",
            "-ugevrOpenXRV5" => "absolute local openxr_loader.dll path",
            _ => "Matched depth requires OpenXR"
        };
        Require(refused.Code == 2 && !Directory.Exists(refused.Directory) &&
            refused.Output.Contains(reason), "reject standalone option " + flag);
    }
    foreach (var invalid in new[] { "NaN", "-1", "1.01", "0.009", "0.10", "1e-1", "0,2", "0.0100000001" })
        Require((await Save(invalid, "0")).Code == 2, "reject invalid cap " + invalid);
    var inherited = Environment.GetEnvironmentVariable(Ugevr.EyeClipLimit.EnvironmentKey);
    try
    {
        Environment.SetEnvironmentVariable(Ugevr.EyeClipLimit.EnvironmentKey, "0.3");
        Require(Ugevr.EyeClipLimit.Select(null, false, .2f, out _) == .2f, "standalone ignores controller settings");
        bool rejected = false;
        try { Ugevr.EyeClipLimit.Select("0.3", true, .2f, out _); }
        catch (ArgumentException) { rejected = true; }
        Require(rejected, "game preset refuses a profile cap");
        var baseline = await Launch("profile");
        Require(baseline.Code == 0 && Field(baseline.Output, "eye_near_clip_limit_meters", "0.08")
            && Field(baseline.Output, "eye_projection", "asymmetric")
            && Field(baseline.Output, "depth_check_apply", "unavailable")
            && Field(baseline.Output, "depth_check_supported_route", "standalone-openxr-d3d11")
            && Field(baseline.Output, "matched_depth", "unavailable_openvr"), "clear inherited cap and report OpenVR controls");
        Require((await Cli("stop", "--session-dir", baseline.Directory, "--force", "true")).Code == 0, "stop baseline");
    }
    finally { Environment.SetEnvironmentVariable(Ugevr.EyeClipLimit.EnvironmentKey, inherited); }

    Require((await Save("0.04", "0")).Code == 0, "save near clip cap");
    var resolved = await Cli(["profile", "resolve", ..profile]);
    Require(resolved.Code == 0 && Field(resolved.Output, "Rendering_EyeNearClipLimitMeters_type", "Meters")
        && Field(resolved.Output, "Rendering_EyeNearClipLimitMeters_apply", "restart"), "meter descriptor");
    var child = await Launch("profile", [..profile, "--render-scale", "auto", "--render-preset", "slice-copy-tilt-fov-v1"]);
    Require(child.Code == 0 && Field(child.Output, "eye_projection", "asymmetric_with_eye_fov")
        && Field(child.Output, "eye_near_clip_control", "restart")
        && Field(child.Output, "eye_near_clip_limit_meters_source", "personal")
        && Field(child.Output, "eye_near_clip_limit_meters", "0.04"), "startup selection and projection");
    Require((await Save("0", "1")).Code == 0, "explicitly preserve the game plane");
    string[] selection = [..profile, "--session-dir", child.Directory];
    var preview = await Cli(["profile", "preview", ..selection]);
    Require(preview.Code == 0 && Field(preview.Output, "operation_result", "restart_required")
        && Field(preview.Output, "current_eye_near_clip_limit_meters", "0.04")
        && Field(preview.Output, "desired_eye_near_clip_limit_meters", "0"), "preview clip change");
    var digest = JsonSerializer.Deserialize<string>(preview.Output.Split('\n').Single(x => x.StartsWith("plan_sha256: "))[13..]);
    var held = await Cli(["profile", "apply", ..selection, "--expected-plan", digest]);
    Require(held.Code == 4 && Field(held.Output, "eye_near_clip_limit_meters_pending", "true")
        && !File.Exists(Path.Combine(child.Directory, "command.txt")), "no live cap edit");
    Require((await Cli("stop", "--session-dir", child.Directory, "--force", "true")).Code == 0, "stop clip child");
    foreach (var mode in new[] { "wrong-clip", "legacy-clip" })
    {
        var bad = await Launch(mode, profile);
        Require(bad.Code == 4 && Field(bad.Output, "injector_status", "invalid"), "reject missing or conflicting acknowledgment");
        Require((await Cli("stop", "--session-dir", bad.Directory, "--force", "true")).Code == 0, "stop " + mode);
    }
}

async Task CheckPoseWait()
{
    const string key = "Rendering.PoseCompletionWaitMs";
    string[] profile = ["--storage-root", Path.Combine(root, "pose-wait"), "--game-id", "steam:300"];
    Task<(int Code, string Output)> SaveWait(string value, string revision) =>
        Cli(["profile", "save", ..profile, "--scope", "personal", "--setting", key,
            "--value", value, "--expected-revision", revision]);
    foreach (var invalid in new[] { "16", "-1", "+1", "01", "1.0", " 1" })
        Require((await SaveWait(invalid, "0")).Code == 2, "reject noncanonical pose wait " + invalid);
    Require((await SaveWait("15", "0")).Code == 0, "save maximum pose wait after invalid edits");
    var resolved = await Cli(["profile", "resolve", ..profile]);
    Require(resolved.Code == 0 && Field(resolved.Output, "Rendering_PoseCompletionWaitMs_type", "Milliseconds")
        && Field(resolved.Output, "Rendering_PoseCompletionWaitMs_apply", "restart"), "typed restart-only wait descriptor");
    var child = await Launch("profile", [..profile, "--render-scale", "auto", "--render-preset", "slice-copy-tilt-v1"]);
    Require(child.Code == 0 && Field(child.Output, "requested_pose_completion_wait_ms", "15")
        && Field(child.Output, "pose_completion_wait_ms_source", "personal") && Field(child.Output, "pose_completion_wait_ms", "15"),
        "preset startup acknowledges the saved pose wait");
    Require((await SaveWait("0", "1")).Code == 0, "save explicit asynchronous polling");
    string[] selection = [..profile, "--session-dir", child.Directory];
    var preview = await Cli(["profile", "preview", ..selection]);
    Require(preview.Code == 0 && Field(preview.Output, "operation_result", "restart_required")
        && Field(preview.Output, "current_pose_completion_wait_ms", "15")
        && Field(preview.Output, "desired_pose_completion_wait_ms", "0"), "pose wait change requires restart");
    var digest = JsonSerializer.Deserialize<string>(preview.Output.Split('\n').Single(x => x.StartsWith("plan_sha256: "))[13..]);
    var held = await Cli(["profile", "apply", ..selection, "--expected-plan", digest]);
    Require(held.Code == 4 && Field(held.Output, "pose_completion_wait_ms_pending", "true")
        && !File.Exists(Path.Combine(child.Directory, "command.txt")), "hold pose wait edits without a live command");
    Require((await Cli("stop", "--session-dir", child.Directory, "--force", "true")).Code == 0, "stop pose wait child");
    var layer = Path.Combine(root, "pose-wait.txt");
    File.WriteAllText(layer, "[Rendering]\nPoseCompletionWaitMs=12\n");
    foreach (var mode in new[] { "legacy-pose-wait", "wrong-pose-wait" })
    {
        var refusal = await Launch(mode, [..profile, "--session-config", layer]);
        Require(refusal.Code == 4 && Field(refusal.Output, "injector_status", "invalid")
            && Field(refusal.Output, "requested_pose_completion_wait_ms", "12")
            && Field(refusal.Output, "pose_completion_wait_ms_source", "session"),
            "refuse missing or wrong session-layer pose wait acknowledgment " + mode);
        Require((await Cli("stop", "--session-dir", refusal.Directory, "--force", "true")).Code == 0, "stop " + mode);
    }
    Require((await SaveWait("plugin", "2")).Code == 0, "restore plugin-selected wait");
    var inherited = Environment.GetEnvironmentVariable(Ugevr.PoseCompletionBudget.EnvironmentKey);
    try
    {
        Environment.SetEnvironmentVariable(Ugevr.PoseCompletionBudget.EnvironmentKey, "13");
        var omitted = await Launch("profile", profile);
        Require(omitted.Code == 0 && Field(omitted.Output, "requested_pose_completion_wait_ms", "")
            && Field(omitted.Output, "pose_completion_wait_ms", "0"), "plugin default clears inherited wait");
        Require((await Cli("stop", "--session-dir", omitted.Directory, "--force", "true")).Code == 0, "stop default wait child");
    }
    finally { Environment.SetEnvironmentVariable(Ugevr.PoseCompletionBudget.EnvironmentKey, inherited); }
}
async Task CheckLiveProfileAndAuthoring()
{
    var rollbackStore = Path.Combine(root, "live-profile");
    Directory.CreateDirectory(rollbackStore);
    var rollbackSession = await Launch("profile-rollback", "--storage-root", rollbackStore, "--game-id", "steam:200", "--render-scale", "auto");
    Require(rollbackSession.Code == 0, "launch rollback fixture");
    var rollbackArgs = new[] { "--session-dir", rollbackSession.Directory };
    string[] sessionArgs = ["--storage-root", rollbackStore, "--game-id", "steam:200", .. rollbackArgs];
    var offset = await Cli(["configure", .. rollbackArgs, "--enabled", "true", "--camera-offset-mm", "-10,25,0",
        "--units-per-meter", "1.5", "--retain-game-tilt", "false"]);
    Require(offset.Code == 0, "establish prior custom camera and tracking");
    var review = await Cli(["profile", "preview", .. sessionArgs]);
    string PlanHash(string output) => JsonSerializer.Deserialize<string>(
        output.Split('\n').Single(x => x.StartsWith("plan_sha256: "))[13..])!;
    Require(review.Code == 0 && Field(review.Output, "operation_result", "live_pending"),
        "preview live changes before a mismatched acknowledgment");
    var reviewHash = PlanHash(review.Output);
    var rolledBack = await Cli(["profile", "apply", .. sessionArgs, "--expected-plan", reviewHash, "--timeout-seconds", "3"]);
    Require(rolledBack.Code == 4 && Field(rolledBack.Output, "rollback_result", "acknowledged") &&
        Field(rolledBack.Output, "rollback_revision", "3") && Field(rolledBack.Output, "camera_offset", "custom:-10,25,0") &&
        Field(rolledBack.Output, "live_Tracking_UnitsPerMeter", "1.5") &&
        Field(rolledBack.Output, "live_Tracking_RetainGamePitchAndRoll", "false"),
        "mismatched profile acknowledgment rolls back and verifies the previous live settings");
    var newReview = await Cli(["profile", "preview", .. sessionArgs]);
    var newHash = PlanHash(newReview.Output);
    var applied = await Cli(["profile", "apply", .. sessionArgs, "--expected-plan", newHash, "--timeout-seconds", "3"]);
    Require(applied.Code == 0 && Field(applied.Output, "applied_plan_sha256", newHash) &&
        Field(applied.Output, "live_Tracking_UnitsPerMeter", "1") && Field(applied.Output, "camera_offset", "0:0,0,0"),
        "reviewed profile retry applies and verifies live settings");
    var committed = File.ReadAllText(Path.Combine(rollbackSession.Directory, "command.txt"));
    Require((await Cli(["profile", "apply", .. sessionArgs, "--expected-plan", newHash])).Code == 2 &&
        File.ReadAllText(Path.Combine(rollbackSession.Directory, "command.txt")) == committed,
        "a completed profile plan cannot be replayed");
    Require((await Cli("profile", "save", "--storage-root", rollbackStore, "--game-id", "steam:200", "--scope", "personal",
        "--expected-revision", "0", "--setting", "Tracking.BaseYawHalfLifeMs", "--value", "15")).Code == 0,
        "save restart-only setting");
    var restartReview = await Cli(["profile", "preview", .. sessionArgs]);
    var deferred = await Cli(["profile", "apply", .. sessionArgs, "--expected-plan", PlanHash(restartReview.Output)]);
    Require(deferred.Code == 4 && Field(deferred.Output, "operation_result", "restart_required") &&
        File.ReadAllText(Path.Combine(rollbackSession.Directory, "command.txt")) == committed,
        "restart-only settings are refused before publishing a command");
    var liveRun = JsonSerializer.Deserialize<string>(
        rollbackSession.Output.Split('\n').Single(x => x.StartsWith("run_id: "))[8..])!;
    string[] liveArgs = ["--expected-run-id", liveRun, .. rollbackArgs];
    string Revision(string output) => JsonSerializer.Deserialize<string>(
        output.Split('\n').Single(x => x.StartsWith("acknowledged_revision: "))["acknowledged_revision: ".Length..])!;
    string revision = Revision(applied.Output);
    var inspected = await Cli(["live", "inspect", .. liveArgs, "--expected-command-revision", revision]);
    Require(inspected.Code == 0 && Field(inspected.Output, "attachment_host", "loaded") &&
        Field(inspected.Output, "lua_host", "available") && Field(inspected.Output, "extension_operation", "inspect") &&
        Field(inspected.Output, "extension_detail", new string('x', 2048)), "live inspection receives a bounded matching receipt");
    Require((await Cli(["live", "attachment-detach", .. liveArgs, "--expected-command-revision", revision])).Code == 2,
        "stale extension control cannot detach");
    Require((await Cli(["live", "lua-load", .. liveArgs])).Code == 2, "live Lua requires explicit source approval");
    var refusedLua = await Cli(["live", "lua-load", .. liveArgs, "--approved-sha256", new string('a', 64)]);
    Require(refusedLua.Code == 4 && Field(refusedLua.Output, "operation_result", "extension_failed"),
        "live Lua failure is surfaced by the acknowledged command");
    revision = Revision(refusedLua.Output);
    foreach (string action in new[] { "context-snapshot", "scene-query", "capture-eyes", "record-start", "record-stop",
        "editor-pin", "editor-unpin", "editor-clear-pins" })
    {
        var response = await Cli(["live", action, .. liveArgs, "--expected-command-revision", revision]);
        Require(response.Code == 0 && Field(response.Output, "extension_operation", action) &&
            Field(response.Output, "extension_result", "ok"), "live agent receipt " + action);
        revision = Revision(response.Output);
    }
    Require((await Cli(["live", "record-forever", .. liveArgs])).Code == 2 &&
        (await Cli(["live", "capture-eyes", .. liveArgs, "--approved-sha256", new string('a', 64)])).Code == 2,
        "agent command allowlist and Lua approval isolation");
    foreach (var (option, value) in new[] { ("--recenter", "yaw"), ("--camera-preset", "1"),
        ("--units-per-meter", "1.25"), ("--retain-game-tilt", "true") })
    {
        var adjusted = await Cli(["configure", .. liveArgs, "--enabled", "true",
            "--expected-command-revision", revision, option, value]);
        Require(adjusted.Code == 0 && Field(adjusted.Output, "operation_result", "acknowledged"),
            "guarded session change " + option);
        revision = Revision(adjusted.Output);
    }
    Require((await Cli(["stop", .. rollbackArgs, "--force", "true", "--timeout-seconds", "3"])).Code == 0, "stop rollback fixture");

    // The disposable child reports via the standalone OpenXR identity. It
    // never loads these discovery markers or starts a graphics runtime.
    string player = Directory.CreateDirectory(Path.Combine(root, "openxr-player")).FullName;
    foreach (var ext in new[] { ".exe", ".dll", ".runtimeconfig.json", ".deps.json" })
    {
        string file = Path.ChangeExtension(ProviderChecks.AppHost, ext);
        File.Copy(file, Path.Combine(player, Path.GetFileName(file)));
    }
    File.WriteAllBytes(Path.Combine(player, "UGEVR.OpenXR.dll"), []);
    File.WriteAllBytes(Path.Combine(player, "openxr_loader.dll"), []);
    string directory = Path.Combine(root, "agent-openxr");
    owned.Add(directory);
    var xr = await Cli("launch", "--exe", Path.Combine(player, Path.GetFileName(ProviderChecks.AppHost)),
        "--session-dir", directory, "--prepared", "true", "--runtime", "openxr",
        "--game-arg", "child", "--game-arg", "agent-openxr", "--timeout-seconds", "4");
    Require(xr.Code == 0 && Field(xr.Output, "runtime", "openxr"), "standalone OpenXR agent fixture " +
        (xr.Code == 0 ? "" : xr.Output));
    string xrRun = JsonSerializer.Deserialize<string>(xr.Output.Split('\n').Single(x => x.StartsWith("run_id: "))[8..]);
    string[] identity = ["--session-dir", directory, "--expected-run-id", xrRun];
    Require((await Cli(["live", "inspect", .. identity])).Code == 2, "OpenXR keeps cooperative operations closed");
    var snapshot = await Cli(["live", "context-snapshot", .. identity, "--expected-command-revision", "0"]);
    Require(snapshot.Code == 0 && Field(snapshot.Output, "extension_operation", "context-snapshot"),
        "OpenXR accepts guarded agent operations");
    Require((await Cli(["stop", .. identity, "--force", "true", "--timeout-seconds", "4"])).Code == 0, "stop OpenXR fixture");
}


try
{
    if (args.Length == 1 || args.ElementAtOrDefault(1) == "--agent-chat-only")
    {
        await AgentChatChecks.Run(root, Require);
        if (args.Length != 1) return 0;
    }
    if (args.ElementAtOrDefault(1) == "--support-bundle-only")
    {
        await CheckSupportBundle();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--live-profile-only")
    {
        await CheckLiveProfileAndAuthoring();
        Console.WriteLine($"Completed {checks} public live profile and authoring checks.");
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--agent-only")
    {
        await CheckAgent();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--quick-profile-only")
    {
        await CheckQuickProfile();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--desktop-cancelled-recovery-only")
    {
        await CheckDesktopCancelledRecovery();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--desktop-session-only")
    {
        await CheckDesktopSession();
        await CheckDesktopCancelledRecovery();
        await CheckDesktopHeadsetLoss();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--snapshot-only")
    {
        await CheckLiveProfileAndAuthoring();
    await CheckSnapshot();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--spectator-only")
    {
        await CheckSpectator();
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--eye-controls-only")
    {
        await CheckEyeControls();
        Console.WriteLine($"Completed {checks} public eye control checks.");
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--pose-wait-only")
    {
        await CheckMotion();
        await CheckPoseWait();
        Console.WriteLine($"Completed {checks} public camera motion and pose wait checks.");
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--callbacks-only")
    {
        var child = await Launch("callbacks");
        Require(child.Code == 0 && Field(child.Output, "engine_callback_epoch", "1"),
            "launch waits for recurring owner callbacks");
        await CallbackFixture.Check(child.Directory, Cli, Require, Field);
        Console.WriteLine($"Completed {checks} public callback checks.");
        return 0;
    }
    if (args.ElementAtOrDefault(1) == "--provider-only")
    {
        await ProviderChecks.Run(root, Cli, Require, Field);
        Console.WriteLine($"Completed {checks} cooperative provider checks. No Unity or VR runtime was launched.");
        return 0;
    }
    if (args.ElementAtOrDefault(1) != "--recovery-only")
    {
        await CheckSupportBundle();
        static string Value(string text, string key) =>
            JsonSerializer.Deserialize<string>(text.Split('\n').Single(line => line.StartsWith(key + ": "))[(key.Length+2)..]);
        var failed = await Launch("initialization-failure");
        Require(failed.Code == 3, "controlled initialization refusal before explicit retry");
        var oldId = Value(failed.Output, "run_id");
        var oldPid = Value(failed.Output, "process_id");
        var oldTicks = Value(failed.Output, "process_start_utc_ticks");
        var retry = new[] { "--retry-session-dir", failed.Directory, "--retry-run-id", oldId };
        var running = await Launch("good", retry);
        Require(running.Code == 2 && !Directory.Exists(running.Directory), "no restart while failed game still runs");
        var stopped = await Cli("stop", "--session-dir", failed.Directory, "--expected-run-id", oldId,
            "--force", "true", "--timeout-seconds", "3");
        Require(Field(stopped.Output, "cleanup_complete", "true") && Field(stopped.Output, "process_alive", "false"),
            "retry waits for process exit and cleanup");
        var original = Path.Combine(failed.Directory, "session.yaml");
        var receipt = File.ReadAllText(original);
        var wrongRun = await Launch("good", "--retry-session-dir", failed.Directory, "--retry-run-id", Guid.NewGuid().ToString("D"));
        Require(wrongRun.Code == 2 && !Directory.Exists(wrongRun.Directory), "reject another run before launch");
        var incompleteReceipt = Path.Combine(root,"incomplete");
        Directory.CreateDirectory(incompleteReceipt);
        foreach (var (key, replacement) in new[] { ("deployment_restored", "false"), ("cleanup_complete", "false"),
            ("owned_process", "false"), ("executable_sha256", new string('0',64)) })
        {
            File.WriteAllLines(Path.Combine(incompleteReceipt, "session.yaml"), File.ReadAllLines(original)
                .Select(line => line.StartsWith(key + ": ") ? key + ": " + JsonSerializer.Serialize(replacement) : line));
            var held = await Launch("good", "--retry-session-dir", incompleteReceipt, "--retry-run-id", oldId);
            Require(held.Code == 2 && !Directory.Exists(held.Directory), "reject retry with invalid " + key);
        }
        var digest = new string('A', 64);
        foreach (var (route, pin) in new[] { ("il2cpp_host_unavailable", digest), ("mono_candidate", digest[..63]),
            ("mono_candidate", "z" + digest[1..]), ("mono_candidate", ""), ("", digest) })
        {
            var fields = UGEVR.Controller.FlatYaml.Parse(receipt);
            if (route.Length > 0) fields["adapter_route"] = route;
            if (pin.Length > 0) fields["adapter_inputs_sha256"] = pin;
            UGEVR.Controller.FlatYaml.Write(Path.Combine(incompleteReceipt, "session.yaml"), fields);
            var held = await Launch("good", "--retry-session-dir", incompleteReceipt, "--retry-run-id", oldId);
            Require(held.Code == 2 && held.Output.Contains("Invalid session adapter identity") && !Directory.Exists(held.Directory),
                "reject unsupported, malformed or partial adapter identity before retry");
        }
        var next = Path.Combine(root, "new session");
        owned.Add(next);
        var observer = Cli("wait-session", "--session-dir", next, "--exe", ProviderChecks.AppHost,
            "--wait-for-render", "true", "--timeout-seconds", "8");
        await Task.Delay(300);
        Require(!observer.IsCompleted && !Directory.Exists(next), "waiting creates no session or process");
        var fresh = await Cli(["launch", "--exe", ProviderChecks.AppHost, "--session-dir", next, "--prepared", "true",
            "--game-arg", "child", "--game-arg", "good", "--timeout-seconds", "5", ..retry]);
        var selected = await observer;
        Require(fresh.Code == 0 && selected.Code == 0 && Field(selected.Output, "operation_result", "session_selected")
            && Field(selected.Output, "run_id", Value(fresh.Output, "run_id")) && !Field(selected.Output, "run_id", oldId)
            && Field(selected.Output, "retry_of_run_id", oldId) && Field(selected.Output, "previous_process_id", oldPid)
            && Field(selected.Output, "previous_process_start_utc_ticks", oldTicks)
            && !Field(selected.Output, "process_start_utc_ticks", oldTicks) && !File.Exists(Path.Combine(next,"command.txt")),
            "separate client observes a fresh ready process without issuing commands");
        Require(File.ReadAllText(original) == receipt && receipt.Contains("OpenVR initialization failed: 216"),
            "new session preserves first refusal");
        var oldSelection = await Cli("wait-session", "--session-dir", next, "--exe", ProviderChecks.AppHost,
            "--process-id", oldPid, "--process-start-utc-ticks", oldTicks);
        Require(oldSelection.Code == 3, "restart cannot satisfy a stale process selection");
        Require((await Cli("stop", "--session-dir", next, "--force", "true", "--timeout-seconds", "3")).Code == 0,
            "independently stop the new owned child");
        if (args.ElementAtOrDefault(1) == "--selection-only")
        {
            Console.WriteLine($"Completed {checks} selection and retry checks.");
            return 0;
        }
    }
    {
        var stalled = await Launch("waiting-pose");
        Require(stalled.Code == 0, "launch pending pose fixture");
        var runId = JsonSerializer.Deserialize<string>(stalled.Output.Split('\n').Single(x => x.StartsWith("run_id: "))[8..]);
        foreach (var (key, replacement, reason) in new[] {
            ("executable", controller, "executable_mismatch"),
            ("process_start_utc_ticks", "1", "creation_time_mismatch") })
        {
            // Copy the genuine heartbeat but point the session at a different image
            // or creation time. The live controlled child must remain untouched.
            var copy = Path.Combine(root, reason);
            Directory.CreateDirectory(copy);
            File.Copy(Path.Combine(stalled.Directory, "injector-status.yaml"), Path.Combine(copy, "injector-status.yaml"));
            var lines = File.ReadAllLines(Path.Combine(stalled.Directory, "session.yaml"));
            File.WriteAllLines(Path.Combine(copy, "session.yaml"), lines.Select(line => line.StartsWith(key + ": ")
                ? key + ": " + JsonSerializer.Serialize(replacement) : line)
                .Append("feature_admission: \"openvr Input=enabled\""));
            var snapshot = await Cli("status", "--session-dir", copy);
            Require(snapshot.Code == 0 && Field(snapshot.Output, "process_identity", reason) &&
                Field(snapshot.Output, "injector_status", "identity_mismatch") && Field(snapshot.Output, "runtime_ready", "false"),
                "suppress reused heartbeat on " + reason);
            Require(!snapshot.Output.Contains("feature_admission"), "stale feature decisions cannot survive " + reason);
            foreach (var action in new[] { "disable", "stop" })
                Require((await Cli(action, "--session-dir", copy, "--expected-run-id", runId)).Code == 2 &&
                    !File.Exists(Path.Combine(copy, "command.txt")) && !File.Exists(Path.Combine(copy, "stop-request.yaml")),
                    "refuse " + action + " on " + reason);
        }
        foreach (var action in new[] { "disable", "stop" })
        {
            var wrong = await Cli(action, "--session-dir", stalled.Directory, "--expected-run-id", Guid.NewGuid().ToString("D"));
            Require(wrong.Code == 2 && wrong.Output.Contains("Session run changed") &&
                !File.Exists(Path.Combine(stalled.Directory, "command.txt")) &&
                !File.Exists(Path.Combine(stalled.Directory, "stop-request.yaml")), action + " refuses another run before writing");
        }
        var waiting = Cli("configure", "--session-dir", stalled.Directory, "--enabled", "true",
            "--recenter", "yaw", "--timeout-seconds", "5");
        var until = DateTime.UtcNow.AddSeconds(3);
        var marker = Path.Combine(stalled.Directory, "waiting-pose.txt");
        while (!File.Exists(marker) && DateTime.UtcNow < until) await Task.Delay(25);
        Require(File.Exists(marker), "producer observed pending recenter");
        var statusBeforeRetry = await Cli("status", "--session-dir", stalled.Directory);
        Require(Field(statusBeforeRetry.Output, "last_command_revision", "1") &&
            Field(statusBeforeRetry.Output, "acknowledged_revision", "0"), "distinguish a published command from the acknowledged revision");
        var commandPath = Path.Combine(stalled.Directory, "command.txt");
        var beforeRetry = File.ReadAllText(commandPath);
        var staleRetry = await Cli("disable", "--session-dir", stalled.Directory, "--expected-run-id", runId,
            "--expected-command-revision", "0");
        Require(staleRetry.Code == 2 && staleRetry.Output.Contains("Command changed") &&
            File.ReadAllText(commandPath) == beforeRetry, "outdated retry leaves a pending command intact");
        var overlap = await Cli("configure", "--session-dir", stalled.Directory, "--enabled", "true",
            "--timeout-seconds", "1");
        Require(overlap.Code == 2 && overlap.Output.Contains("command lock deadline"),
            "second enable cannot replace pending pose edit");
        var off = await Cli("disable", "--session-dir", stalled.Directory, "--timeout-seconds", "2", "--expected-run-id", runId,
            "--expected-command-revision", "1");
        var displaced = await waiting;
        Require(off.Code == 0 && Field(off.Output,"requested_revision","2") && Field(off.Output,"acknowledged_revision","2") &&
            Field(off.Output,"rendering_active","false"), "disable preempts unacknowledged recenter");
        Require(displaced.Code == 3 && Field(displaced.Output,"operation_result","superseded") &&
            Field(displaced.Output,"requested_revision","1"), "interrupted recenter cannot claim disable receipt");
        var retry = await Cli("configure", "--session-dir", stalled.Directory, "--enabled", "true",
            "--timeout-seconds", "2");
        Require(retry.Code == 0 && Field(retry.Output,"acknowledged_revision","3"),
            "explicit re-enable still works after preemption");
        File.Delete(marker);
        var retryPose = Cli("configure", "--session-dir", stalled.Directory, "--enabled", "true",
            "--recenter", "position", "--wait-for-render", "true", "--timeout-seconds", "6");
        until = DateTime.UtcNow.AddSeconds(3);
        while (!File.Exists(marker) && DateTime.UtcNow < until) await Task.Delay(25);
        Require(File.Exists(marker), "producer received second recenter before graceful stop");
        var stopping = await Cli("stop", "--session-dir", stalled.Directory, "--timeout-seconds", "1", "--expected-run-id", runId);
        Require(Field(stopping.Output, "disable_result", "acknowledged") &&
            Field((await retryPose).Output, "operation_result", "superseded"),
            "graceful stop drains during pending recenter with render wait");
        await Cli("stop", "--session-dir", stalled.Directory, "--force", "true", "--timeout-seconds", "3");
    }
    if (args.ElementAtOrDefault(1) == "--recovery-only")
    {
        Console.WriteLine($"Completed {checks} public recovery checks.");
        return 0;
    }
    await CheckSnapshot();
    await CheckSpectator();
    await CheckMotion();
    await CheckPerformanceStandardization();
    await CheckPoseWait();
    await CheckEyeControls();
    {
        // The real producer uses File.Replace. Alternate the age as well as the
        // contents so that a timestamp read from a second snapshot is detectable.
        var path = Path.Combine(root, "heartbeat.yaml");
        var fresh = DateTime.UtcNow.Date;
        var stale = fresh.AddDays(-1);
        void PublishSample(int sequence)
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, $"sequence: {sequence}\n");
            File.SetLastWriteTimeUtc(temp, sequence % 2 == 0 ? stale : fresh);
            if (sequence == 0) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
        int samples = 0;
        void CheckSample()
        {
            var snapshot = FlatYaml.ReadHeartbeat(path, out var modified);
            var expected = int.Parse(snapshot["sequence"]) % 2 == 0 ? stale : fresh;
            samples++;
            if (modified != expected) throw new Exception("Heartbeat timestamp belongs to another revision.");
        }
        PublishSample(0);
        CheckSample();
        var writer = Task.Run(() => { for (int i = 1; i <= 127; i++) PublishSample(i); });
        try { do { CheckSample(); } while (!writer.IsCompleted); }
        finally { await writer; }
        CheckSample();
        Require(samples >= 3, "heartbeat data and timestamp stay paired across atomic replacements");
    }
    // The controller, console and desktop compile the same receipt checks.
    var receiptView = new Dictionary<string,string> {
        ["state"]="active", ["engine_ready"]="true", ["runtime_ready"]="true", ["rendering_active"]="true",
        ["injector_status"]="fresh", ["owned_process"]="true", ["process_identity"]="matched",
        ["submitted_pairs"]="51", ["acknowledged_revision"]="3", ["stream_ready"]="false"
    };
    var active = new SessionStatus(receiptView);
    Require(active.Ready(true) && active.CanChange("3") && !active.CanChange("2") && !active.AwaitSupervisor &&
        receiptView["stream_ready"]=="false", "active submissions allow current changes without claiming stream readiness");
    foreach (string state in new[]{"waiting_for_injector","preparing","failed","stopping","stopped","unknown"})
    {
        var snapshot = new Dictionary<string,string>(receiptView) { ["state"]=state };
        var observed = new SessionStatus(snapshot);
        Require(!observed.Ready(false) && snapshot["state"]==state && observed.AwaitSupervisor==(state=="waiting_for_injector"),
            "ready flags never promote durable " + state);
    }
    foreach (var (key,value) in new[]{("engine_ready","false"),("runtime_ready","false"),("injector_status","stale"),
             ("owned_process","false"),("process_identity","exited"),("provider_executable","incomplete")})
    {
        var snapshot = new Dictionary<string,string>(receiptView) { [key]=value };
        var observed = new SessionStatus(snapshot);
        Require(!observed.Ready(false) && !observed.CanChange("3"), "unavailable session for " + key);
        snapshot["state"]="waiting_for_injector";
        Require(!observed.AwaitSupervisor, "skip acknowledgment wait for " + key);
    }
    foreach (var count in new[]{"0","-1","+1","18446744073709551616"})
    {
        var waiting = new SessionStatus(new Dictionary<string,string>(receiptView) { ["submitted_pairs"]=count });
        Require(waiting.Ready(false) && !waiting.Ready(true), "render wait requires a positive stereo pair count: " + count);
    }
    var disabled = new Dictionary<string,string>(receiptView) { ["rendering_active"]="false" };
    var disabledStatus = new SessionStatus(disabled);
    Require(!disabledStatus.Ready(true) && disabledStatus.CanChange("3", resume:true) && !disabledStatus.CanChange("3"), "disabled session allows only resume");
    disabled["state"]="waiting_for_injector";
    Require(disabledStatus.AwaitSupervisor && disabled["state"]=="waiting_for_injector", "disable waits without promoting supervisor state");
    disabled["failure_kind"]="initialization";
    Require(!disabledStatus.AwaitSupervisor, "initialization failure ends the supervisor wait");
    Environment.SetEnvironmentVariable("UGEVR_GAME_PRESET", "inherited-invalid");
    Environment.SetEnvironmentVariable("UGEVR_RENDER_PRESET", "inherited-invalid");
    Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS", "inherited-invalid");
    Environment.SetEnvironmentVariable("UGEVR_TRACKING_TILT", "inherited-invalid");
    Environment.SetEnvironmentVariable("UGEVR_CAMERA_OFFSET", "inherited-invalid");
    var overlay = Path.Combine(root, "session.txt");
    File.WriteAllText(overlay, "[Tracking]\nUnitsPerMeter=1.25\n[Rendering]\nRenderScale=0.750\n");
    string otherRunPlan = null;
    foreach (var (gameId, number, flag) in new[] { ("steam:100", "2", "true"), ("steam:200", "3", "false") })
    {
        var store = Path.Combine(root, "store-" + number);
        foreach (var (scope, key, value, revision) in new[] {
            ("global","UnitsPerMeter","4","0"), ("personal","UnitsPerMeter",number,"0"),
            ("personal","RetainGamePitchAndRoll",flag,"1") })
            Require((await Cli("profile","save","--storage-root",store,"--game-id",gameId,"--scope",scope,
                "--setting","Tracking."+key,"--value",value,"--expected-revision",revision)).Code == 0,
                $"save {gameId} {scope} {key}");
        var options = new List<string> { "--storage-root",store,"--game-id",gameId,"--render-preset","slice-copy-tilt-v1" };
        var presets = new[] { "100,0,0", "0,150,0", "0,0,-200" };
        for (int i=0; i<4; ++i)
            Require((await Cli("profile","save","--storage-root",store,"--game-id",gameId,"--scope","personal",
                "--setting",i==3 ? "Tracking.CameraSlot" : "Tracking.CameraPreset"+(i+1),
                "--value",i==3 ? "2" : presets[i],"--expected-revision",(i+2).ToString())).Code==0,"save camera setting "+i);
        if (number == "2") options.AddRange(new[] { "--session-config",overlay });
        Require((await Cli("profile","save","--storage-root",store,"--game-id",gameId,"--scope","personal",
            "--setting","Rendering.RenderScale","--value","1.25","--expected-revision","6")).Code==0,
            "save render scale alongside tracking");
        var result = await Launch("profile", options.ToArray());
        if (result.Code != 0) Console.WriteLine(result.Output);
        string expected = number == "2" ? "1.25" : number;
        Require(result.Code == 0 && Field(result.Output,"Tracking_UnitsPerMeter",expected)
            && Field(result.Output,"Tracking_UnitsPerMeter_source",number=="2" ? "session" : "personal")
            && Field(result.Output,"Tracking_RetainGamePitchAndRoll",flag)
            && File.ReadAllText(Path.Combine(result.Directory,"first-tracking.txt")) == expected + "/" + bool.Parse(flag),
            $"startup applies resolved {gameId} settings before first publish");
        Require(Field(result.Output,"camera_offset","2:0,150,0"),"startup camera from persisted slot");
        string scale = number == "2" ? "0.75" : "1.25";
        Require(Field(result.Output,"requested_render_scale",scale) && Field(result.Output,"render_scale",scale)
            && Field(result.Output,"render_scale_source",number=="2" ? "session" : "personal")
            && Field(result.Output,"eye_width",number=="2" ? "1576" : "2626")
            && Field(result.Output,"eye_height",number=="2" ? "1202" : "2003"),
            "startup applies profile scale to both dimensions independently of tracking");
        foreach (var slot in new[] { 3,1,2,0 })
        {
            var changed = await Cli("configure","--session-dir",result.Directory,"--enabled","true","--camera-preset",slot.ToString());
            Require(changed.Code==0 && Field(changed.Output,"camera_offset",slot+":"+(slot==0 ? "0,0,0" : presets[slot-1])),"switch slot "+slot);
        }
        var custom = await Cli("configure","--session-dir",result.Directory,"--enabled","true","--camera-offset-mm","-10,25,0");
        Require(custom.Code==0 && Field(custom.Output,"camera_offset","custom:-10,25,0"),"adjust live camera");
        foreach (var invalidOffset in new[] { "1,2", "10001,0,0", "0,x,1", "2,3,4,5" })
            Require((await Cli("configure","--session-dir",result.Directory,"--enabled","true","--camera-offset-mm",invalidOffset)).Code==2,
                "reject invalid live offset "+invalidOffset);
        var preserved = await Cli("status","--session-dir",result.Directory);
        if (!Field(preserved.Output,"camera_offset","custom:-10,25,0"))
            Console.Error.WriteLine($"Unexpected viewpoint status (exit {preserved.Code}): {preserved.Output}");
        Require(preserved.Code == 0 && Field(preserved.Output,"injector_status","fresh") &&
            Field(preserved.Output,"camera_offset","custom:-10,25,0"),"failed adjustments preserve viewpoint");
        var live = await Cli("configure","--session-dir",result.Directory,"--enabled","true",
            "--units-per-meter","1.50","--retain-game-tilt","false","--camera-preset","1");
        Require(live.Code==0 && Field(live.Output,"Tracking_UnitsPerMeter",expected)
            && Field(live.Output,"live_Tracking_UnitsPerMeter","1.5") && Field(live.Output,"live_Tracking_RetainGamePitchAndRoll","false")
            && Field(live.Output,"camera_offset","1:100,0,0"),"live tracking and camera preserve startup snapshot");
        var editPath = Path.Combine(result.Directory,"command.txt");
        var priorEdit = File.ReadAllText(editPath);
        foreach (var bad in new[] { "NaN", "Infinity", "-1", "0", "1,5" })
            Require((await Cli("configure","--session-dir",result.Directory,"--enabled","true","--units-per-meter",bad,
                "--retain-game-tilt","true")).Code==2 && File.ReadAllText(editPath)==priorEdit,"invalid scale leaves command intact "+bad);
        var tiltEdit = await Cli("configure","--session-dir",result.Directory,"--enabled","true","--retain-game-tilt","true");
        Require(tiltEdit.Code==0 && Field(tiltEdit.Output,"live_Tracking_UnitsPerMeter","1.5")
            && Field(tiltEdit.Output,"live_Tracking_RetainGamePitchAndRoll","true"),"tilt edit preserves live scale");
        var selection = new List<string> { "--storage-root",store,"--game-id",gameId,"--session-dir",result.Directory };
        if (number == "2") selection.AddRange(["--session-config",overlay]);
        async Task<string> Preview(string outcome)
        {
            var preview = await Cli(["profile","preview",..selection]);
            Require(preview.Code == 0 && Field(preview.Output,"operation_result",outcome),
                "preview " + outcome + " " + (preview.Code == 0 ? "" : preview.Output));
            return JsonSerializer.Deserialize<string>(preview.Output.Split('\n').Single(x => x.StartsWith("plan_sha256: "))[13..])!;
        }
        Task<(int Code,string Output)> Apply(string token) => Cli(["profile","apply",..selection,"--expected-plan",token]);
        async Task Save(string setting,string value,string revision)
        {
            Require((await Cli("profile","save","--storage-root",store,"--game-id",gameId,"--scope","personal",
                "--setting",setting,"--value",value,"--expected-revision",revision)).Code==0,"save "+setting);
        }
        var priorCommand = File.ReadAllText(editPath);
        var plan = await Preview("live_pending");
        if (otherRunPlan != null)
            Require((await Apply(otherRunPlan)).Code==2 && File.ReadAllText(editPath)==priorCommand,"reject another run's plan");
        otherRunPlan = plan;
        Require((await Cli("profile","preview","--storage-root",root,"--game-id",gameId,"--session-dir",result.Directory)).Code==2,
            "refuse wrong store or missing session overlay");
        await Save("Tracking.UnitsPerMeter","1.75","7");
        Require((await Apply(plan)).Code==2 && File.ReadAllText(editPath)==priorCommand,"reject stale saved revision");
        await Save("Rendering.RenderScale","1.5","8");
        if (number == "3")
        {
            await Save("Rendering.OverlayPanelWidthMeters","2.5","9");
            await Save("Motion.Turn","smooth","10");
            await Save("Tracking.BaseYawHalfLifeMs","20","11");
            await Save("Rendering.RenderScale","2","12");
            var failed = await Apply(await Preview("live_pending"));
            Require(failed.Code==4 && Field(failed.Output,"rollback_result","acknowledged") &&
                Field(failed.Output,"live_Rendering_RenderScale","1.25") && Field(failed.Output,"live_Motion_Turn","snap") &&
                Field(failed.Output,"live_Rendering_OverlayPanelWidthMeters","1.8") &&
                Field(failed.Output,"live_Tracking_UnitsPerMeter","1.5") && failed.Output.Contains("device limits"),
                "failed resize restores component and tracking tiers and retains the allocation error"+(failed.Code==4 ? "" : failed.Output));
            await Save("Rendering.RenderScale","1.5","13");
            var mixed = await Apply(await Preview("live_pending"));
            Require(mixed.Code==0 && Field(mixed.Output,"restart_fields","Tracking.BaseYawHalfLifeMs") &&
                Field(mixed.Output,"live_tiers","Instant,ComponentReload,VrReinit") &&
                Field(mixed.Output,"live_Rendering_OverlayPanelWidthMeters","2.5") && Field(mixed.Output,"live_Motion_Turn","smooth") &&
                Field(mixed.Output,"live_Rendering_RenderScale","1.5") && Field(mixed.Output,"eye_width","3152") &&
                Field(mixed.Output,"eye_height","2403"), "mixed preview applies only the reviewed live tiers"+(mixed.Code==0 ? "" : mixed.Output));
            await Preview("restart_required");
            await Save("Tracking.BaseYawHalfLifeMs","0","14");
            await Save("Rendering.RenderScale","1.25","15");
        }
        var currentPlan = await Preview("live_pending");
        var applied = await Apply(currentPlan);
        Require(applied.Code==0 && Field(applied.Output,"applied_plan_sha256",currentPlan)
            && Field(applied.Output,"live_Tracking_UnitsPerMeter",number=="2" ? "1.25" : "1.75")
            && Field(applied.Output,"live_Tracking_RetainGamePitchAndRoll",flag)
            && Field(applied.Output,"camera_offset","2:0,150,0"),"acknowledge saved profile and respect overlay");
        var committed = File.ReadAllText(editPath);
        Require((await Apply(currentPlan)).Code==2 && File.ReadAllText(editPath)==committed,"refuse replay after acknowledgment");
        Require((await Apply(await Preview("unchanged"))).Code==0 && File.ReadAllText(editPath)==committed,"no-op preserves command");
        Require((await Cli("disable","--session-dir",result.Directory)).Code==0
            && (await Cli(["profile","preview",..selection])).Code==2,"profile reload cannot enable disabled rendering");
        Require((await Cli("stop","--session-dir",result.Directory,"--force","true","--timeout-seconds","3")).Code == 0,"stop profile child");
    }
    var scaleOptions = new[] { "--storage-root",root,"--game-id","steam:200","--session-config",overlay };
    var explicitScale = await Launch("profile",scaleOptions.Concat(new[]{"--render-scale","auto"}).ToArray());
    Require(explicitScale.Code==0 && Field(explicitScale.Output,"render_scale_source","command_line")
        && Field(explicitScale.Output,"render_scale","auto") && Field(explicitScale.Output,"eye_width","1400"),
        "command line auto overrides session resolution");
    Require((await Cli("stop","--session-dir",explicitScale.Directory,"--force","true")).Code==0,"stop scale override");
    foreach (var mode in new[] { "legacy-scale", "scale-mismatch" })
    {
        var rejectedProfile = await Launch(mode,scaleOptions);
        Require(rejectedProfile.Code==4 && Field(rejectedProfile.Output,"injector_status","invalid"),"reject missing or wrong profile scale "+mode);
        Require((await Cli("stop","--session-dir",rejectedProfile.Directory,"--force","true")).Code==0,"stop rejected profile scale "+mode);
    }
    var inherited = await Launch("legacy-scale","--storage-root",root,"--game-id","steam:200");
    Require(inherited.Code==0 && Field(inherited.Output,"requested_render_scale","")
        && Field(inherited.Output,"render_scale_source","built_in"),"omitted scale preserves plugin resolution");
    Require((await Cli("stop","--session-dir",inherited.Directory,"--force","true")).Code==0,"stop inherited scale");
    foreach (var malformed in new[] { "UnitsPerMeter=NaN", "Unknown=1", "RetainGamePitchAndRoll=maybe", "[Rendering]\nRenderScale=2.01" })
    {
        File.WriteAllText(overlay, "[Tracking]\n"+malformed);
        var result = await Launch("invalid-profile","--storage-root",root,"--game-id","steam:200","--session-config",overlay);
        Require(result.Code == 2 && !Directory.Exists(result.Directory),"reject before launch " + malformed);
        owned.Remove(result.Directory);
    }
    foreach (var mode in new[] { "wrong-tracking","legacy-tracking" })
    {
        var result = await Launch(mode,"--storage-root",root,"--game-id","steam:200");
        Require(result.Code == 4 && Field(result.Output,"injector_status","invalid"),"reject " + mode);
        Require((await Cli("stop","--session-dir",result.Directory,"--force","true","--timeout-seconds","3")).Code == 0,"stop " + mode);
    }
    var badWait = await Launch("invalid-wait", "--wait-for-render", "maybe");
    Require(badWait.Code == 2 && !Directory.Exists(badWait.Directory), "reject invalid render wait before creating session");
    owned.Remove(badWait.Directory);
    foreach (var (mode, wait, expected) in new[] { ("zero-pairs", true, 4), ("render-paused", true, 4), ("zero-pairs", false, 0), ("good", true, 0) })
    {
        var result = await Launch(mode, "--wait-for-render", wait ? "true" : "false");
        Require(result.Code == expected && Field(result.Output, "state", "active") &&
            (expected != 4 || Field(result.Output, "operation_result", "readiness_timeout")),
            $"wait-for-render={wait} {mode} uses current rendering and submitted pairs");
        Require((await Cli("stop","--session-dir",result.Directory,"--force","true","--timeout-seconds","3")).Code == 0,
            $"render wait leaves {mode} stoppable");
    }
    foreach (var (name, options) in new[]
    {
        ("unknown-game", new[] { "--game-preset", "unknown" }),
        ("wrong-build", new[] { "--game-preset", "firewatch-v1", "--steam-app-id", "383870" }),
        ("mixed-render-preset", new[] { "--game-preset", "outer-wilds-v1", "--render-preset", "slice-copy-tilt-v1" }),
        ("wrong-build-scale", new[] { "--game-preset", "outer-wilds-v1", "--steam-app-id", "753640", "--render-scale", "1" })
    })
    {
        var rejected = await Launch(name, options);
        Require(rejected.Code == 2 && !Directory.Exists(rejected.Directory), name + " rejected before deployment");
        owned.Remove(rejected.Directory);
    }
    var rejectedPreset = await Launch("invalid-preset", "--render-preset", "slice-copy-tilt-v2");
    Require(rejectedPreset.Code == 2 && !Directory.Exists(rejectedPreset.Directory), "unknown preset rejected before session creation");
    owned.Remove(rejectedPreset.Directory);
    foreach (var mode in new[] { "legacy-preset", "wrong-preset", "unexpected-game" })
    {
        var refusedPreset = await Launch(mode, "--render-preset", "slice-copy-tilt-v1");
        Require(refusedPreset.Code == 4 && Field(refusedPreset.Output, "injector_status", "invalid") &&
            Field(refusedPreset.Output, "runtime_ready", "false"), mode + " cannot satisfy explicit preset readiness");
        Require((await Cli("stop", "--session-dir", refusedPreset.Directory, "--force", "true", "--timeout-seconds", "3")).Code == 0,
            "stop remains available after " + mode);
    }
    foreach (var badScale in new[] { "0", "-1", "NaN", "Infinity", "2.01", "0.24999", "1,25", "1e1" })
    {
        var rejected = await Launch("invalid-scale", "--render-scale", badScale);
        Require(rejected.Code == 2 && !Directory.Exists(rejected.Directory), "invalid scale rejected before session creation: " + badScale);
        owned.Remove(rejected.Directory);
    }
    foreach (var mode in new[] { "legacy-scale", "scale-mismatch" })
    {
        var refusedScale = await Launch(mode, "--render-scale", "0.75");
        Require(refusedScale.Code == 4 && Field(refusedScale.Output, "runtime_ready", "false") &&
            Field(refusedScale.Output, "injector_status", "invalid"), mode + " cannot satisfy explicit scale readiness");
        Require((await Cli("stop", "--session-dir", refusedScale.Directory, "--force", "true", "--timeout-seconds", "3")).Code == 0,
            "stop remains available after " + mode);
    }
    var good = await Launch("good", "--steam-app-id", "753640", "--render-scale", "0.750", "--render-preset", "slice-copy-tilt-v1");
    Require(Field(good.Output,"render_preset","slice-copy-tilt-v1") && Field(good.Output,"requested_render_preset","slice-copy-tilt-v1"),
        "controller reports matching requested and applied presets");
    Require(Field(good.Output,"render_scale","0.75") && Field(good.Output,"recommended_width","2101") &&
        Field(good.Output,"recommended_height","1602") && Field(good.Output,"eye_width","1576") && Field(good.Output,"eye_height","1202"),
        "launch reports uncapped runtime-relative dimensions rounded independently at a half pixel");
    Require(good.Code == 0 && Field(good.Output, "state", "active") && Field(good.Output, "engine_ready", "true") && Field(good.Output, "runtime_ready", "true"), "launch requires correct live handshake and durable active state in its returned receipt");
    Require(Field(good.Output, "feature_admission", "openvr Pacing=enabled Input=off"), "controller reports the injector's feature decisions");
    Require(Field(good.Output, "stream_ready", "false"), "runtime readiness does not imply stream readiness");
    Require(File.ReadAllText(Path.Combine(good.Directory, "child-environment.txt")) == "753640\n753640", "Steam application identity is scoped to the child environment");
    Require(Environment.GetEnvironmentVariable("SteamAppId") == "65535" && Environment.GetEnvironmentVariable("SteamGameId") == "65536", "child Steam override preserves inherited caller environment");
    var borrowed = Path.Combine(root, "borrowed"); Directory.CreateDirectory(borrowed);
    File.WriteAllText(Path.Combine(borrowed, "session.yaml"), File.ReadAllText(Path.Combine(good.Directory, "session.yaml")).Replace("owned_process: \"true\"", "owned_process: \"false\""));
    var rejectedStop = await Cli("stop", "--session-dir", borrowed, "--force", "true");
    Require(rejectedStop.Code == 2 && Field((await Cli("status", "--session-dir", good.Directory)).Output, "process_alive", "true"), "stop refuses a borrowed process without touching its owning session");
    var refused = await Cli("launch", "--exe", ProviderChecks.AppHost, "--session-dir", good.Directory, "--prepared", "true");
    Require(refused.Code == 2, "existing sessions cannot be overwritten");
    var simultaneous = await Launch("good");
    Require(simultaneous.Code == 3 && simultaneous.Output.Contains("Another UGEVR session owns"), "second session cannot share a leased game directory");
    var configure = await Cli("configure", "--session-dir", good.Directory, "--enabled", "false", "--timeout-seconds", "2");
    Require(configure.Code == 0 && Field(configure.Output, "operation_result", "acknowledged") && Field(configure.Output, "rendering_active", "false"), "configuration waits for producer acknowledgment");
    var enable = await Cli("configure", "--session-dir", good.Directory, "--enabled", "true", "--recenter", "true", "--timeout-seconds", "2");
    Require(enable.Code == 0 && Field(enable.Output, "acknowledged_revision", "2"), "commands advance revisions and preserve recenter request");
    int calibrationRevision = 2;
    foreach (var operation in new[] { "horizontal", "horizon", "rotation", "reset-horizon", "height", "yaw" })
    {
        var applied = await Cli("configure", "--session-dir", good.Directory, "--enabled", "true", "--recenter", operation, "--timeout-seconds", "3");
        Require(applied.Code == 0 && Field(applied.Output,"acknowledged_revision",(++calibrationRevision).ToString())
            && File.ReadAllText(Path.Combine(good.Directory,"last-recenter.txt")) == operation, "received " + operation);
    }
    var graceful = await Cli("stop", "--session-dir", good.Directory, "--timeout-seconds", "1");
    Require(graceful.Code == 4 && Field(graceful.Output, "process_alive", "true"), "graceful stop never silently kills a console child");
    var force = await Cli("stop", "--session-dir", good.Directory, "--force", "true", "--timeout-seconds", "3");
    Require(force.Code == 0 && Field(force.Output, "process_alive", "false"), "explicit force terminates the owned child");
    var afterExit = await Cli("status", "--session-dir", good.Directory);
    Require(Field(afterExit.Output, "injector_status", "stale") && Field(afterExit.Output, "runtime_ready", "false"), "exited process invalidates producer readiness");
    var leasedCommand = await Launch("good");
    using (var commandOwner = new FileStream(Path.Combine(leasedCommand.Directory, "command.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        var leasedGraceful = await Cli("stop", "--session-dir", leasedCommand.Directory, "--timeout-seconds", "1");
        if (leasedGraceful.Code != 4) Console.WriteLine("STOP_LEASE_FAILURE exit=" + leasedGraceful.Code + " " + leasedGraceful.Output.Trim());
        Require(leasedGraceful.Code == 4 && Field(leasedGraceful.Output, "process_alive", "true") && Field(leasedGraceful.Output, "disable_result", "unavailable"), "graceful stop survives a held command lease without terminating the owned child");
        Require(File.Exists(Path.Combine(leasedCommand.Directory, "stop-request.yaml")) && File.ReadAllText(Path.Combine(leasedCommand.Directory, "stop-request.yaml")).Contains("force: \"false\""), "held command lease does not prevent posting the graceful stop request");
        var leasedForce = await Cli("stop", "--session-dir", leasedCommand.Directory, "--force", "true", "--timeout-seconds", "3");
        Require(leasedForce.Code == 0 && Field(leasedForce.Output, "process_alive", "false") && Field(leasedForce.Output, "cleanup_complete", "true") && Field(leasedForce.Output, "disable_result", "unavailable"), "explicit owned termination and cleanup remain available while another command holds its lease");
        Require(leasedForce.Output.Contains("disable_error:") && leasedForce.Output.Contains("command lock deadline"), "stop discloses the separate unavailable disable request");
    }
    var initializationTimer = Stopwatch.StartNew();
    var initializationFailure = await Launch("initialization-failure");
    Require(initializationFailure.Code == 3 && Field(initializationFailure.Output, "operation_result", "initialization_failed") && Field(initializationFailure.Output, "state", "failed") && initializationTimer.Elapsed < TimeSpan.FromSeconds(2), "typed initialization failure reports before launch deadline");
    Require(Field(initializationFailure.Output, "process_alive", "true") && Field(initializationFailure.Output, "engine_ready", "true"), "initialization failure preserves the owned process and observed engine readiness");
    var initializationAck = await Cli("disable", "--session-dir", initializationFailure.Directory, "--timeout-seconds", "2");
    Require(initializationAck.Code == 0 && Field(initializationAck.Output, "injector_error", "") && Field(initializationAck.Output, "initialization_error", "OpenVR initialization failed: 216") && Field(initializationAck.Output, "state", "failed"), "normal acknowledgment cannot erase sticky initialization failure");
    var failureStop = await Cli("stop", "--session-dir", initializationFailure.Directory, "--force", "true", "--timeout-seconds", "3");
    Require(failureStop.Code == 0 && Field(failureStop.Output, "cleanup_complete", "true"), "explicit owned stop remains available after initialization failure");
    foreach (var warning in new[] { "camera-warning", "tracking-warning", "command-warning" })
    {
        var warned = await Launch(warning);
        bool accepted = warned.Code == 0 && !Field(warned.Output, "state", "failed") && !Field(warned.Output, "operation_result", "initialization_failed");
        if (!accepted) Console.Error.WriteLine($"Unexpected {warning} launch exit {warned.Code}: {warned.Output}");
        if (warning == "camera-warning")
            Require(Field(warned.Output, "gameplay_input_state", "expired"), "expired input is visible independently of rendering");
        Require(!warned.Output.Contains("feature_admission"), "missing or malformed feature summaries are omitted");
        Require(accepted, warning + " never implies terminal initialization failure");
        await Cli("stop", "--session-dir", warned.Directory, "--force", "true", "--timeout-seconds", "3");
    }
    var legacy = await Launch("legacy-error");
    Require(legacy.Code == 4 && Field(legacy.Output, "operation_result", "readiness_timeout") && !Field(legacy.Output, "state", "failed"), "freeform legacy error text is not classified as a terminal failure");
    await Cli("stop", "--session-dir", legacy.Directory, "--force", "true", "--timeout-seconds", "3");
    foreach (var rejected in new[] { "initialization-failure-wrong", "initialization-failure-stale" })
    {
        var failure = await Launch(rejected);
        bool refusedIdentity = failure.Code == 4 && Field(failure.Output, "injector_status", rejected.EndsWith("wrong") ? "identity_mismatch" : "stale") && !Field(failure.Output, "operation_result", "initialization_failed");
        if (!refusedIdentity) Console.Error.WriteLine($"Unexpected {rejected} launch exit {failure.Code}: {failure.Output}");
        Require(refusedIdentity, rejected + " cannot classify a terminal failure without valid fresh identity");
        await Cli("stop", "--session-dir", failure.Directory, "--force", "true", "--timeout-seconds", "3");
    }
    var brokenMonitor = await Launch("good");
    Require(File.ReadAllText(Path.Combine(brokenMonitor.Directory, "child-environment.txt")) == "65535\n65536", "launch without override preserves explicitly inherited Steam values");
    File.WriteAllText(Path.Combine(brokenMonitor.Directory, "stop-request.yaml"), "invalid-stop-request\n");
    var monitorDeadline = DateTime.UtcNow.AddSeconds(3);
    (int Code, string Output) monitor = default;
    do { monitor = await Cli("status", "--session-dir", brokenMonitor.Directory); if (Field(monitor.Output, "state", "failed")) break; await Task.Delay(50); } while (DateTime.UtcNow < monitorDeadline);
    Require(Field(monitor.Output, "state", "failed") && Field(monitor.Output, "process_alive", "true"), "monitor failure is visible while the child stays alive");
    var recoverStop = await Cli("stop", "--session-dir", brokenMonitor.Directory, "--force", "true", "--timeout-seconds", "3");
    Require(recoverStop.Code == 3 && Field(recoverStop.Output, "process_alive", "false") && Field(recoverStop.Output, "cleanup_complete", "true"), "explicit owned stop remains available after monitor failure");
    foreach (var mode in new[] { "wrong", "wrongpid", "missing", "stale" })
    {
        var failure = await Launch(mode);
        var expected = mode is "wrong" or "wrongpid" ? "identity_mismatch" : mode == "missing" ? "missing" : "stale";
        Require(failure.Code == 4 && Field(failure.Output, "injector_status", expected) && Field(failure.Output, "runtime_ready", "false"), mode + " handshake cannot pass launch gate");
        await Cli("stop", "--session-dir", failure.Directory, "--force", "true", "--timeout-seconds", "3");
    }
    await CheckQuickProfile();
    await CheckDesktopSession();
    foreach (var mode in new[] { "advancing", "render-paused", "frozen" })
    {
        var live = await Launch(mode);
        Require(live.Code == 0, "start render wait fixture " + mode);
        var invalidWait = await Cli("disable", "--session-dir", live.Directory, "--wait-for-render", "true");
        Require(invalidWait.Code == 2 && !File.Exists(Path.Combine(live.Directory, "command.txt")),
            "reject render wait on disable before writing command");
        var resume = await Cli("configure", "--session-dir", live.Directory, "--enabled", "true",
            "--recenter", "yaw", "--wait-for-render", "true", "--timeout-seconds", "2");
        var fields = resume.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(": ", 2)).ToDictionary(parts => parts[0], parts => parts[1].Trim('"', '\r'));
        var advanced = ulong.Parse(fields["submitted_pairs"]) > ulong.Parse(fields["pairs_at_ack"]);
        Require(Field(resume.Output, "acknowledged_revision", "1") && advanced == (mode != "frozen") &&
            (mode == "advancing" ? resume.Code == 0 && Field(resume.Output, "operation_result", "acknowledged")
                                 : resume.Code == 4 && Field(resume.Output, "operation_result", "render_timeout")),
            "configure waits for fresh active progress after acknowledgment " + mode);
        if (mode == "frozen")
        {
            var waiting = Cli("configure", "--session-dir", live.Directory, "--enabled", "true",
                "--wait-for-render", "true", "--timeout-seconds", "8");
            var until = DateTime.UtcNow.AddSeconds(3);
            while (!Field((await Cli("status", "--session-dir", live.Directory)).Output, "acknowledged_revision", "2")
                   && DateTime.UtcNow < until) await Task.Delay(50);
            var off = await Cli("disable", "--session-dir", live.Directory, "--timeout-seconds", "2");
            var displaced = await waiting;
            Require(off.Code == 0 && Field(off.Output,"acknowledged_revision","3") &&
                displaced.Code == 3 && Field(displaced.Output,"operation_result","superseded"),
                "disable interrupts a render wait without waiting for its deadline");
        }
        await Cli("stop", "--session-dir", live.Directory, "--force", "true", "--timeout-seconds", "3");
    }
    var interrupted = await Launch("cancel-enable");
    var cancelReceipt = await Cli("configure", "--session-dir", interrupted.Directory, "--enabled", "true", "--recenter", "true", "--timeout-seconds", "3");
    Require(cancelReceipt.Code == 3 && Field(cancelReceipt.Output,"operation_result","cancelled") &&
        Field(cancelReceipt.Output,"cancelled_revision","1") && Field(cancelReceipt.Output,"acknowledged_revision","0"),
        "cancelled recenter returns a terminal receipt without acknowledgment");
    var drain = await Cli("disable", "--session-dir", interrupted.Directory, "--timeout-seconds", "3");
    Require(drain.Code == 0 && Field(drain.Output,"acknowledged_revision","2") && !drain.Output.Contains("cancelled_revision"),
        "new disable supersedes cancelled enable");
    await Cli("stop", "--session-dir", interrupted.Directory, "--force", "true", "--timeout-seconds", "3");
    var noack = await Launch("noack"); Require(noack.Code == 0, "initial readiness is independent of command acknowledgment");
    var pending = await Cli("disable", "--session-dir", noack.Directory, "--timeout-seconds", "1");
    Require(pending.Code == 4 && Field(pending.Output, "operation_result", "pending"), "unacknowledged disable remains pending");
    await Cli("stop", "--session-dir", noack.Directory, "--force", "true", "--timeout-seconds", "3");
    var cancelled = await Launch("missing", "--cancel-after-seconds", "1");
    Require(cancelled.Code == 130 && File.Exists(Path.Combine(cancelled.Directory, "stop-request.yaml")), "cancelled launch records a graceful stop request");
    await Cli("stop", "--session-dir", cancelled.Directory, "--force", "true", "--timeout-seconds", "3");
    var invalid = await Cli("configure", "--session-dir", good.Directory, "--enabled", "perhaps"); Require(invalid.Code == 2, "invalid configuration is rejected");
    var unsupported = await Cli("attach", "--session-dir", good.Directory); Require(unsupported.Code == 2 && unsupported.Output.Contains("unavailable"), "unsupported attachment is explicit");
    if (args.Length > 1)
    {
        var deployment = Path.GetFullPath(args[1]);
        var gameRoot = Path.Combine(root, "synthetic-game"); Directory.CreateDirectory(gameRoot);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(ProviderChecks.AppHost)!)) File.Copy(file, Path.Combine(gameRoot, Path.GetFileName(file)));
        var gameExe = Path.Combine(gameRoot, Path.GetFileName(ProviderChecks.AppHost));
        var payload = Path.Combine(root, "payload"); Directory.CreateDirectory(payload);
        File.WriteAllText(Path.Combine(payload, "injected-a.txt"), "new-a"); File.WriteAllText(Path.Combine(payload, "injected-b.txt"), "new-b");
        File.WriteAllText(Path.Combine(gameRoot, "injected-a.txt"), "original-a"); File.WriteAllText(Path.Combine(gameRoot, "injected-b.txt"), "original-b");
        var mismatchedSession = Path.Combine(root, "mismatched-game-session");
        var originalFiles = Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories).ToDictionary(path => path, path => System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var mismatched = await Cli("launch", "--exe", ProviderChecks.AppHost, "--game-root", gameRoot, "--distribution-root", payload, "--deployment-script", deployment,
            "--session-dir", mismatchedSession, "--replace-path", "injected-a.txt");
        Require(mismatched.Code == 2 && mismatched.Output.Contains("inside the selected game root") && !Directory.Exists(mismatchedSession), "mismatched launch root is rejected before session creation");
        Require(Directory.GetFiles(gameRoot, "*", SearchOption.AllDirectories).Length == originalFiles.Count && originalFiles.All(file => file.Value.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.Key)))), "mismatched launch root cannot mutate any game target file");
        async Task<(string Directory, int Code, string Output)> Deployed(string script, string mode)
        {
            var dir = Path.Combine(root, "deployed-" + Guid.NewGuid().ToString("N")); owned.Add(dir);
            var result = await Cli("launch", "--exe", gameExe, "--game-root", gameRoot, "--distribution-root", payload, "--deployment-script", script,
                "--session-dir", dir, "--game-arg", "child", "--game-arg", mode, "--replace-path", "injected-a.txt", "--replace-path", "injected-b.txt", "--timeout-seconds", "8");
            return (dir, result.Code, result.Output);
        }
        var deployed = await Deployed(deployment, "good");
        Require(deployed.Code == 0 && File.ReadAllText(Path.Combine(gameRoot, "injected-a.txt")) == "new-a" && File.ReadAllText(Path.Combine(gameRoot, "injected-b.txt")) == "new-b", "real deployment accepts multiple explicit replacements before child launch");
        var deployedStop = await Cli("stop", "--session-dir", deployed.Directory, "--force", "true", "--timeout-seconds", "8");
        Require(deployedStop.Code == 0 && Field(deployedStop.Output, "deployment_restored", "true") && File.ReadAllText(Path.Combine(gameRoot, "injected-a.txt")) == "original-a" && File.ReadAllText(Path.Combine(gameRoot, "injected-b.txt")) == "original-b", "stop waits for real deployment restoration after exact child exit");
        string ScriptLiteral(string text) => "'" + text.Replace("'", "''") + "'";
        var delayedScript = Path.Combine(root, "delayed-deployment.ps1");
        var parameters = "param($Operation,$GameRoot,$SessionDirectory,$DistributionRoot,[string[]]$ReplaceRelativePath,$ExpectedGameProcessId)\n";
        File.WriteAllText(delayedScript, parameters + "if ($Operation -eq 'Restore') { Start-Sleep -Seconds 3 }\n& " + ScriptLiteral(deployment) + " @PSBoundParameters\n");
        var natural = await Deployed(delayedScript, "natural"); Require(natural.Code == 0, "natural-exit child launches under deployment");
        var exitDeadline = DateTime.UtcNow.AddSeconds(6);
        string naturalStatus;
        do { naturalStatus = (await Cli("status", "--session-dir", natural.Directory)).Output; if (Field(naturalStatus, "process_alive", "false")) break; await Task.Delay(50); } while (DateTime.UtcNow < exitDeadline);
        var cleanupPending = await Cli("stop", "--session-dir", natural.Directory, "--timeout-seconds", "1");
        Require(cleanupPending.Code == 4 && Field(cleanupPending.Output, "cleanup_complete", "false"), "dead process does not imply completed deployment cleanup");
        var cleanupDone = await Cli("stop", "--session-dir", natural.Directory, "--timeout-seconds", "6");
        Require(cleanupDone.Code == 0 && Field(cleanupDone.Output, "deployment_restored", "true"), "stop observes delayed natural-exit restoration");
        var failureScript = Path.Combine(root, "failing-deployment.ps1");
        File.WriteAllText(failureScript, parameters + "& " + ScriptLiteral(deployment) + " @PSBoundParameters\nif ($Operation -eq 'Restore') { throw 'controlled cleanup failure after restoration' }\n");
        var failing = await Deployed(failureScript, "natural"); Require(failing.Code == 0, "cleanup-failure case reaches launch gate");
        var failedStop = await Cli("stop", "--session-dir", failing.Directory, "--timeout-seconds", "8");
        Require(failedStop.Code == 3 && Field(failedStop.Output, "state", "failed") && Field(failedStop.Output, "deployment_restored", "false"), "cleanup failure is returned after natural process exit");
    }
    await CheckAgent();
    Console.WriteLine($"Completed {checks} public CLI checks. No Unity or VR runtime was launched."); return 0;
}
finally
{
    Environment.SetEnvironmentVariable("SteamAppId", previousSteamAppId);
    Environment.SetEnvironmentVariable("SteamGameId", previousSteamGameId);
    foreach (var directory in owned.ToArray())
    {
        if (!File.Exists(Path.Combine(directory, "session.yaml"))) continue;
        try { await Cli("stop", "--session-dir", directory, "--force", "true", "--timeout-seconds", "3"); }
        catch (Exception e) { Console.Error.WriteLine("Owned child cleanup failed: " + e.Message); }
    }
    bool alive = false;
    foreach (var directory in owned.Where(Directory.Exists))
    {
        if (!File.Exists(Path.Combine(directory, "session.yaml"))) continue;
        var status = await Cli("status", "--session-dir", directory);
        if (Field(status.Output, "process_alive", "true")) alive = true;
    }
    if (!alive) Directory.Delete(root, true); else Console.Error.WriteLine("Retained session records: " + root);
}
