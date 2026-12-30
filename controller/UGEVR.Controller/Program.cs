using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace UGEVR.Controller;

internal static partial class Program
{
    private static readonly CancellationTokenSource Cancellation = new();

    internal static string HashFileSha256Lower(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        Span<byte> digest = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(stream, digest);
        return Convert.ToHexStringLower(digest);
    }

    public static async Task<int> Main(string[] args)
    {
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Cancellation.Cancel(); };
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help")
            {
                Console.WriteLine("UGEVR launch --exe PATH --session-dir PATH [--runtime auto|openxr|openvr] [--retry-session-dir OLD_PATH --retry-run-id GUID] --game-root PATH --distribution-root PAYLOAD [--deployment-script native|PATH] [--game-preset firewatch-v1|firewatch-observed-v1|firewatch-observed-pause-v1|firewatch-observed-menu-v1|outer-wilds-v1|outer-wilds-right-confirm-v1 (enables paired input)] [--quick-settings true|false] [--firewatch-quick-settings true|false] [--outer-wilds-quick-settings true|false] [--game-arg VALUE] [--steam-app-id ID] [--game-id ID --storage-root PATH [--session-config PATH]] [--snapshot-camera true|false] [--wait-for-render true|false] [--render-scale auto|0.25..2] [--render-preset slice-copy-tilt-v1|slice-copy-tilt-fov-v1|slice-flush-tilt-v1] [--timeout-seconds 30]\nDevelopment: replace deployment arguments with --prepared true.\nUGEVR status --session-dir PATH\nUGEVR disable|stop --session-dir PATH [--expected-run-id GUID] [--timeout-seconds 10]\nUGEVR configure --session-dir PATH --enabled true|false [--wait-for-render true|false] [--recenter true|position|horizontal|height|yaw|horizon|rotation|reset-horizon|false] [--camera-preset 0|1|2|3 OR --camera-offset-mm X,Y,Z] [--units-per-meter VALUE] [--retain-game-tilt true|false]\nUGEVR configure --session-dir PATH --enabled true --panel-placement fixed|head-follow\nUGEVR stop --session-dir PATH --force true terminates only this session's verified process.\nRepeated --replace-path RELATIVE_PATH explicitly selects deployment conflicts.\n--cancel-after-seconds N uses the Ctrl+C cancellation path.\nPrepared cooperative launch: --prepared true --provider-exe ABS. Steam client launch and late attachment are unavailable.");
                Console.WriteLine("UGEVR profile validate|resolve --game-id steam:ID|assigned:GUID [--storage-root PATH] [--session-config PATH] [--build-sha256 HASH]\nUGEVR profile save --game-id ID --scope global|personal --expected-revision N --setting " + string.Join("|", ProfileModel.Settings.Keys) + " --value VALUE\nUGEVR profile reset --game-id ID --scope global|personal --expected-revision N [--setting KEY]\nUGEVR profile export|inspect-package|import --game-id ID --build-sha256 HASH --archive PATH.zip [--storage-root PATH] [--expected-plan SHA256 (import only)]\nUGEVR profile rollback --game-id ID --build-sha256 HASH --rollback-id SHA256 [--storage-root PATH]\nUGEVR profile preview|apply --session-dir PATH --storage-root PATH --game-id ID [--session-config PATH] [--expected-plan SHA256 (required for apply)]\nOnly profile apply changes a running game.");
                Console.WriteLine("UGEVR profile inspect-package|import accepts --keep-shared KEY[,KEY] to preserve named installed values. Import requires --expected-plan when keeping settings.");
                Console.WriteLine("UGEVR profile export accepts --authoring-selector PATH.yaml and optional --native-component PATH.dll, --managed-component PATH.dll or --lua-component PATH.lua. UEVR conversion accepts a reviewed --authoring-selector and --lua-component.");
                Console.WriteLine("UGEVR profile inspect-components|select-component|revoke-component --game-id ID --archive PATH.zip [--storage-root PATH] [--build-sha256 HASH (inspect/select)] [--component native|managed|lua (select/revoke)] [--expected-plan SHA256 (select)]");
                Console.WriteLine("UGEVR profile inspect-lua-request|issue-lua-request --storage-root PATH --archive PATH.zip --game-id ID --build-sha256 HASH --profile-id GUID --host-id HASH [--expected-plan SHA256 (issue)]");
                Console.WriteLine("UGEVR profile inspect-uevr|convert-uevr --uevr-config PATH.txt --game-id ID --build-sha256 HASH --profile-id GUID [--select-setting OpenXR_ResolutionScale] [--archive PATH.zip (required for selection or conversion)] [--expected-plan SHA256 (required for conversion)]");
                Console.WriteLine("UGEVR live inspect|attachment-save|attachment-reload|attachment-detach|lua-load|lua-reload|lua-disable|lua-status --session-dir PATH --expected-run-id GUID [--approved-sha256 HASH (Lua load or reload)] [--timeout-seconds 30]\nLive extensions require a registered cooperative Unity host.");
                Console.WriteLine("UGEVR live editor-enable|editor-disable|editor-status|editor-cancel|editor-world|editor-left|editor-right|editor-head|editor-translate|editor-rotate|editor-scale|editor-pin|editor-unpin|editor-clear-pins --session-dir PATH --expected-run-id GUID [--timeout-seconds 30]\nAim and press trigger to select and pin. Grip to drag, release to commit. Menu or OpenXR primary cancels.");
                Console.WriteLine("UGEVR live context-snapshot|scene-query|capture-eyes|record-start|record-stop --session-dir PATH --expected-run-id GUID [--timeout-seconds 30]");
                Console.WriteLine(FrameUsage);
                Console.WriteLine(LinuxProton.Usage);
                Console.WriteLine("UGEVR support-bundle --session-dir PATH --expected-run-id GUID --archive PATH.zip (local export)");
                Console.WriteLine(OpenXRBindingCli.Usage);
                Console.WriteLine("UGEVR selector save|load --storage-root PATH --game-id ID --build-sha256 HASH [--input PATH.yaml (save only)]");
                Console.WriteLine("UGEVR attachment save|load|remove|save-calibration|load-calibration|resolve --storage-root PATH --game-id ID --build-sha256 HASH --selector-revision N [--rule-revision N --calibration-revision N (resolve)] [--expected-revision N (writes)] [--source Hmd|LeftAim|LeftGrip|RightAim|RightGrip (save and calibration)] [--offset-world X,Y,Z --rotation-xyzw X,Y,Z,W (save-calibration)]");
                Console.WriteLine("UGEVR inspect --game-exe ABSOLUTE_PATH [--runtime auto|openxr|openvr] [--game-arg VALUE] [--format yaml|json]\nInstalled-file inspection is read-only and establishes no runtime support. YAML is the default.");
                Console.WriteLine("UGEVR hosted-chart prepare|launch|status|stop --session-dir ABSOLUTE_PATH (controlled IL2CPP chart only, see hosted-chart help)");
                Console.WriteLine("Pin launch to inspected player files with --expected-adapter-sha256 HASH.");
                Console.WriteLine("UGEVR depth-controls [--route standalone-openxr-d3d11|openvr|openxr-v5|hosted-il2cpp] [--near-meters N --far-meters F --direction forward|reversed [--depth-scale 0.5..2]] (read-only startup preview)");
                Console.WriteLine("UGEVR eye-hdr-controls [--route openvr|standalone-openxr-d3d11|openxr-v5|hosted-il2cpp [--pipeline builtin|urp|hdrp|unknown]] [--disable-eye-hdr true|false] (read-only startup preview, requires openvr and builtin)");
                Console.WriteLine("UGEVR eye-shadow-controls [--route openvr --pipeline builtin] [--game-preset NAME] [--cap-meters 0|1..10000 --units-per-meter SCALE --current-distance-units N] (read-only scene shadow preview)");
                Console.WriteLine("UGEVR eye-culling-controls [--route openvr --pipeline builtin] [--game-preset NAME | --render-preset NAME] [--outer-wilds-taa true|false] [--use-eye-culling-matrix true|false] [--disable-occlusion-culling true|false] (read-only startup preview)");
                Console.WriteLine("UGEVR eye-clip-controls [--route openvr --pipeline builtin | --route standalone-openxr-d3d11 --pipeline builtin|urp|hdrp] [--camera-near-units N --camera-far-units F --units-per-meter SCALE --near-limit-meters 0|0.01..1 --far-limit-meters off|1..10000] (read-only startup preview)");
                Console.WriteLine("UGEVR eye-history-controls [--route openvr|standalone-openxr-d3d11 --pipeline hdrp --unity-version 2019.4.31f1 --hdrp-major 7 --aa taa] [--reset-on-frame-gap true|false --frame-delta first|N] (read-only private eye history preview)");
                Console.WriteLine("UGEVR wait-session --session-dir ABSOLUTE_PATH --exe ABSOLUTE_PATH [--expected-run-id GUID] [--expected-adapter-sha256 HASH] [--process-id PID --process-start-utc-ticks TICKS] [--wait-for-render true|false] [--timeout-seconds 30]");
                Console.WriteLine(AgentMcpServer.Usage);
                Console.WriteLine(AgentSessionLoop.Usage);
                return 0;
            }
            if (args[0] is "mcp" or "agent") return await RunAgent(args[0], new Options(args[1..]), Cancellation.Token);
            if (args[0] == "live") return await LiveAuthoring(args[1..]);
            if (args[0] == "frame") return await Frame(args[1..]);
            if (args[0] == "linux-proton")
                return args.ElementAtOrDefault(1) switch
                {
                    "launch-options" => LinuxProton.RunLaunchOptionsCli(args[2..]),
                    "steam-launch" => await LinuxProton.RunSteamLaunchCli(args[2..], Cancellation.Token),
                    _ => await LinuxProtonCommand(args[1..])
                };
            if (args[0] == "profile" && args.Length > 1 && args[1] is "preview" or "apply")
                return await ProfileCommand(new Options(args[2..]), args[1] == "apply");
            if (args[0] == "profile") return ProfileCli.Run(args.Skip(1).ToArray());
            if (args[0] == "openxr-bindings") return OpenXRBindingCli.Run(args[1..]);
            if (args[0] == "selector") return AuthoringCli.Run(args[1..]);
            if (args[0] == "attachment") return AttachmentCli.Run(args[1..]);
            if (args[0] == "hosted-chart") return await HostedChart(args[1..]);
            if (args[0] == "inspect") return PlayerInspectionCli.Run(args.Skip(1).ToArray());
            if (args[0] == "depth-controls") return DepthControls.Describe(new Options(args[1..]));
            if (args[0] == "eye-hdr-controls") return EyeHdrControls.Describe(new Options(args[1..]));
            if (args[0] == "eye-shadow-controls") return EyeShadowControls.Describe(new Options(args[1..]));
            if (args[0] == "eye-culling-controls") return EyeCullingControls.Describe(new Options(args[1..]));
            if (args[0] == "eye-clip-controls") return EyeClipControls.Describe(new Options(args[1..]));
            if (args[0] == "eye-history-controls") return EyeHistoryControls.Describe(new Options(args[1..]));
            var o = new Options(args.Skip(1).ToArray());
            if (o.Has("cancel-after-seconds")) Cancellation.CancelAfter(TimeSpan.FromSeconds(o.Integer("cancel-after-seconds", 30, 1, 300)));
            return args[0] switch
            {
                "launch" => await Launch(o), "supervise" => await Supervise(o), "status" => Status(o),
                "wait-session" => await WaitSession(o),
                "support-bundle" => ExportSupportBundle(o),
                "configure" => await Command(o, o.Boolean("enabled"), o.Has("recenter") ? o.Required("recenter") : null),
                "disable" => await Command(o, false, null), "stop" => await Stop(o),
                "attach" => throw new ArgumentException("Late attachment is unavailable. Use startup launch."),
                _ => throw new ArgumentException("Unknown operation. Run help.")
            };
        }
        catch (OperationCanceledException) when (args.FirstOrDefault() is "mcp" or "agent") { return 130; }
        catch (OperationCanceledException) { FlatYaml.Print(new() { ["error"] = "Operation cancelled; session ownership remains recorded." }); return 130; }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or FormatException or JsonException or OverflowException)
        {
            if (args.FirstOrDefault() is "mcp" or "agent") Console.Error.WriteLine(e.Message);
            else FlatYaml.Print(new() { ["error"] = e.Message });
            return 2;
        }
    }
    private static string DirectoryPath(Options o) => Path.GetFullPath(o.Required("session-dir"));
    private static string SessionPath(string directory) => Path.Combine(directory, "session.yaml");
    private static TimeSpan Timeout(Options o) => TimeSpan.FromSeconds(o.Integer("timeout-seconds", 30, 1, 300));
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static async Task<int> Launch(Options o)
    {
        o.Allow("exe", "runtime", "provider-exe", "session-dir", "retry-session-dir", "retry-run-id", "game-arg", "timeout-seconds", "game-root", "distribution-root", "deployment-script", "prepared", "replace-path", "cancel-after-seconds", "steam-app-id", "render-scale", "render-preset", "wait-for-render", "game-preset", "game-id", "storage-root", "session-config", "expected-adapter-sha256", "snapshot-camera", "expected-profile-sha256", "firewatch-quick-settings", "outer-wilds-quick-settings", "quick-settings", "il2cpp-opt-in");
        bool waitForRender = o.Boolean("wait-for-render", false);
        bool il2cppOptIn = o.Boolean("il2cpp-opt-in", false);
        if (il2cppOptIn && o.Has("game-preset"))
            throw new ArgumentException("--il2cpp-opt-in cannot be combined with a Mono --game-preset.");
        var renderPreset = o.Has("render-preset") ? Ugevr.RenderPreset.Validate(o.Required("render-preset")) : "";
        var renderScale = o.Has("render-scale") ? Ugevr.EyeTargetSize.ValidateScale(o.Required("render-scale")) : "";
        var directory = DirectoryPath(o); var executable = Path.GetFullPath(o.Required("exe"));
        if (!File.Exists(executable)) throw new ArgumentException("Executable does not exist.");
        _ = Timeout(o);
        if (o.Has("steam-app-id") && (!uint.TryParse(o.Required("steam-app-id"), NumberStyles.None, CultureInfo.InvariantCulture, out var steamId) || steamId == 0)) throw new ArgumentException("--steam-app-id must be a positive decimal Steam application ID.");
        bool prepared = o.Boolean("prepared", false);
        if (o.Has("provider-exe") && !prepared)
            throw new ArgumentException("Provider launch requires --prepared true. An unseen target could outlive transient deployment.");
        if (prepared && (o.Has("deployment-script") || o.Has("game-root") || o.Has("distribution-root") || o.Has("replace-path"))) throw new ArgumentException("Prepared mode cannot include deployment options.");
        if (!prepared)
        {
            foreach (var key in new[] { "game-root", "distribution-root" }) _ = o.Required(key);
            if (o.Has("deployment-script"))
            {
                var script = o.Required("deployment-script");
                if (!script.Equals("native", StringComparison.OrdinalIgnoreCase) && !File.Exists(Path.GetFullPath(script)))
                    throw new ArgumentException("Deployment script does not exist.");
            }
            var root = Path.GetFullPath(o.Required("game-root")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!Directory.Exists(root)) throw new ArgumentException("Game root must exist.");
            if (!executable.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Executable must be inside the selected game root.");
            RejectReparsePoints(executable);
        }
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new ArgumentException("Use an empty, unique session directory. Existing sessions are never overwritten.");
        var run = Guid.NewGuid().ToString("D");
        var launch = new Dictionary<string,string>
        {
            ["schema_version"] = "1", ["run_id"] = run, ["state"] = "preparing", ["executable"] = executable,
            ["process_id"] = "0", ["process_start_utc_ticks"] = "0", ["owned_process"] = "true", ["last_error"] = "",
            ["requested_render_scale"] = renderScale,
            ["render_scale_source"] = renderScale.Length == 0 ? "plugin" : "command_line",
            ["requested_eye_near_clip_limit_meters"] = "",
            ["eye_near_clip_limit_meters_source"] = "plugin",
            ["requested_pose_completion_wait_ms"] = "",
            ["pose_completion_wait_ms_source"] = "plugin",
            ["requested_render_preset"] = renderPreset,
            ["prepared_mode"] = prepared ? "true" : "false", ["deployment_restored"] = prepared ? "not_applicable" : "false",
            ["executable_sha256"] = HashFileSha256Lower(executable),
            ["cleanup_complete"] = "false"
        };
        if (o.Has("provider-exe"))
            PrepareProvider(o, launch);
        ProfileResolution? profile = null;
        Ugevr.GamePreset? game = null;
        if (o.Has("game-preset"))
        {
            game = Ugevr.GamePreset.Parse(o.Required("game-preset"));
            if (o.Has("render-preset"))
                throw new ArgumentException("--game-preset already selects the rendering path. Remove --render-preset.");
            game.CheckTarget(o.Required("steam-app-id"), Path.GetFileName(executable), launch["executable_sha256"]);
            ApplyGamePreset(launch, game, renderScale);
        }
        if (o.Has("expected-profile-sha256") && (!o.Has("game-id") || !o.Has("storage-root") ||
            !ProfileStore.ValidHash(o.Required("expected-profile-sha256"))))
            throw new ArgumentException("A reviewed profile digest requires a valid digest, game ID and profile store.");
        if (o.Has("game-id") || o.Has("storage-root") || o.Has("session-config"))
        {
            var store = new ProfileStore(o.Required("storage-root"), o.Required("game-id"));
            if (launch.TryGetValue("profile_game_id", out var presetId) && store.GameId != presetId)
                throw new ArgumentException("Profile game ID must match the selected game preset.");
            if (!Directory.Exists(store.Root)) throw new ArgumentException("Selected profile store must exist.");
            if (store.GameId.StartsWith("steam:", StringComparison.Ordinal) && o.Has("steam-app-id") &&
                store.GameId != "steam:" + o.Required("steam-app-id"))
                throw new ArgumentException("Profile game ID conflicts with --steam-app-id.");
            string? overlay = o.Has("session-config") ? o.Required("session-config") : null;
            profile = store.Resolve(overlay, launch["executable_sha256"]);
            if (o.Has("expected-profile-sha256"))
            {
                var actual = profile.LaunchDigest(store.GameId, launch["executable_sha256"]);
                if (o.Required("expected-profile-sha256") != actual)
                    throw new InvalidOperationException("The launch profile changed. Review the effective settings before launching.");
                launch["launch_profile_sha256"] = actual;
            }
            launch["profile_binding"] = ProfileBinding(store, overlay);
            launch["profile_storage_root"] = store.Root;
            if (overlay != null) launch["profile_session_config"] = Path.GetFullPath(overlay);
            launch["profile_game_id"] = store.GameId;
            launch["profile_global_revision"] = Number(profile.GlobalRevision);
            launch["profile_personal_revision"] = Number(profile.PersonalRevision);
            foreach (var entry in profile.Metadata) launch[entry.Key] = entry.Value;
            // Preserve the pre-layer baseline for later resets, including game presets.
            launch["baseline_scale"] = launch["requested_render_scale"];
            launch["baseline_scale_source"] = launch["render_scale_source"];
            foreach (var field in TrackingFields)
                launch["baseline_" + field] = launch.GetValueOrDefault("requested_" + field, "");
            foreach (var (field, setting) in SelectedSettings(launch, profile))
            {
                launch["requested_" + field] = setting.Value;
                launch[field + "_source"] = setting.Source;
            }
        }
        if (o.Boolean("quick-settings", false))
        {
            if (game != null || o.Has("provider-exe"))
                throw new ArgumentException("--quick-settings is for local launches without a game preset.");
            launch["requested_quick_settings"] = "true";
        }
        if (o.Boolean("firewatch-quick-settings", false))
        {
            if (!Ugevr.GamePreset.AllowsFirewatchQuickSettings(game!, QuickProfileOptions(o, directory, launch) != null))
                throw new ArgumentException("--firewatch-quick-settings requires a verified Firewatch game preset and its stored profile, without a session overlay or provider.");
            launch["requested_firewatch_quick_settings"] = "true";
        }
        if (o.Boolean("outer-wilds-quick-settings", false))
        {
            if (!Ugevr.GamePreset.AllowsOuterQuickSettings(game!, QuickProfileOptions(o, directory, launch) != null))
                throw new ArgumentException("--outer-wilds-quick-settings requires a verified Outer Wilds game preset and its stored profile, without a session overlay or provider.");
            launch["requested_outer_wilds_quick_settings"] = "true";
        }
        if (o.Boolean("snapshot-camera", false))
        {
            if (!launch.ContainsKey("profile_game_id"))
                throw new ArgumentException("Camera snapshot requires an explicit game profile or game preset.");
            launch["snapshot_camera"] = "true";
        }
        if (launch.ContainsKey("profile_game_id"))
            launch["requested_camera_offset"] = Preset(launch, launch["requested_Tracking_CameraSlot"]).ToString();
        string? expected = o.Has("expected-adapter-sha256") ? o.Required("expected-adapter-sha256") : null;
        if (o.Has("retry-session-dir") || o.Has("retry-run-id"))
        {
            var previous = CheckRetry(o, launch);
            if (previous != null && expected != null && !previous.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Retry requires the previous adapter inputs. Review changed builds in a new launch.");
            expected ??= previous;
        }
        // Prepared non-player helpers and generic deployment fixtures have no Unity payload.
        var parent = Path.GetDirectoryName(executable)!;
        var payload = prepared ? parent : Path.GetFullPath(o.Required("distribution-root"));
        string? injector = null;
        WrapperFacts? scheduler = null;
        if (il2cppOptIn || expected != null || o.Has("game-preset") ||
            Directory.Exists(Path.Combine(parent, Path.GetFileNameWithoutExtension(executable) + "_Data")) ||
            File.Exists(Path.Combine(parent, "GameAssembly.dll")) ||
            File.Exists(Path.Combine(parent, "UnityPlayer.dll")) ||
            PlayerInspection.HasStartupFiles(parent) || (!prepared && PlayerInspection.RequiresPayloadCheck(payload)))
        {
            var plan = PlayerInspection.CheckLaunch(executable, launch["executable_sha256"], expected,
                prepared ? null : payload, prepared ? null : Path.GetFullPath(o.Required("game-root")), il2cppOptIn);
            injector = plan.InjectorPayload;
            scheduler = plan.Adapter.OpenxrScheduler;
            launch["loader_product"] = plan.Loader;
            launch["player_architecture"] = plan.Adapter.PlayerArchitecture!;
            launch["adapter_route"] = plan.Adapter.Route;
            launch["adapter_inputs_sha256"] = plan.Adapter.InputsSha256!;
            if (plan.Modules.Length > 0)
            {
                launch["il2cpp_bootstrap_enabled"] = "true";
                launch["il2cpp_verified_subsystems"] = string.Join(",", plan.Modules);
            }
        }
        RuntimeSelection.Plan(o, launch, payload, injector, profile, scheduler);
        Directory.CreateDirectory(directory);
        // CreateNew gives simultaneous launch callers one owner of this directory.
        using (new FileStream(Path.Combine(directory, "launch-owner"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        FlatYaml.Write(SessionPath(directory), launch);
        var start = SelfStart(); start.ArgumentList.Add("supervise");
        foreach (var argument in o.Arguments) start.ArgumentList.Add(argument);
        using var supervisor = Process.Start(start) ?? throw new InvalidOperationException("Cannot start supervisor.");
        var deadline = DateTime.UtcNow + Timeout(o);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                Cancellation.Token.ThrowIfCancellationRequested();
                var view = View(directory);
                if (view.GetValueOrDefault("failure_kind") == "initialization")
                { view["operation_result"] = "initialization_failed"; FlatYaml.Print(view); return 3; }
                if (view["state"] is "failed" or "stopped") { FlatYaml.Print(view); return 3; }
                if (new SessionStatus(view).Ready(waitForRender))
                { FlatYaml.Print(view); return 0; }
                await Task.Delay(100, Cancellation.Token);
            }
            var pending = View(directory); pending["operation_result"] = "readiness_timeout";
            FlatYaml.Print(pending); return 4;
        }
        catch (OperationCanceledException)
        {
            FlatYaml.Write(Path.Combine(directory, "stop-request.yaml"), new() { ["run_id"] = run, ["force"] = "false" });
            throw;
        }
    }
    private static ProcessStartInfo SelfStart()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate controller runtime.");
        // ShellExecute launches the hidden supervisor without inheriting the CLI caller's pipe handles.
        // A redirected CreateProcess child can otherwise keep stdout open after the launch command exits.
        var start = new ProcessStartInfo(executable) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Program).Assembly.Location);
        return start;
    }

    private static void RejectReparsePoints(string path)
    {
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Selected executable cannot cross a reparse point: " + part);
    }

    private static async Task<int> Supervise(Options o)
    {
        var directory = DirectoryPath(o); var session = ReadSession(directory);
        session["supervisor_process_id"] = Number(Environment.ProcessId);
        session["supervisor_start_utc_ticks"] = Number(Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks);
        FlatYaml.Write(SessionPath(directory), session);
        Process? game = null;
        FileStream? gameLease = null;
        bool leaseHeld = false;
        bool nativeDeployment = false;
        try
        {
            var leaseRoot = o.Boolean("prepared", false) ? Path.GetDirectoryName(session["executable"])! : Path.GetFullPath(o.Required("game-root"));
            var leaseKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(leaseRoot.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())));
            var lockDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UGEVR", "locks");
            Directory.CreateDirectory(lockDirectory);
            try { gameLease = new FileStream(Path.Combine(lockDirectory, leaseKey + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); leaseHeld = true; }
            catch (IOException) { throw new IOException("Another UGEVR session owns this game directory."); }
            bool prepared = o.Boolean("prepared", false);
            PlayerInspection.LaunchPlan? plan = null;
            if (AdapterLaunch.ReceiptPin(session) is { } expected)
            {
                plan = PlayerInspection.CheckLaunch(session["executable"], session["executable_sha256"], expected,
                    prepared ? null : Path.GetFullPath(o.Required("distribution-root")), prepared ? null : leaseRoot);
                if (plan.Loader != session["loader_product"] || plan.Adapter.Route != session["adapter_route"] ||
                    string.Join(",", plan.Modules) != session.GetValueOrDefault("il2cpp_verified_subsystems", ""))
                    throw new IOException("Loader selection changed after preflight.");
            }
            if (!prepared)
            {
                nativeDeployment = NativeSessionDeployment.UsesNativeBackend(o);
                using var payload = RuntimePayload.Prepare(Path.GetFullPath(o.Required("distribution-root")),
                    plan?.InjectorPayload, session["executable"], plan?.Adapter.PlayerArchitecture ?? "x64");
                await Deployment(o, directory, "Deploy", 0, nativeDeployment, payload?.Root);
            }
            if (plan != null && !prepared)
            {
                using var pinned = PinBuild(session["executable"], session["executable_sha256"]);
                var deployed = PlayerInspection.CheckLaunch(session["executable"], session["executable_sha256"], null, null, null);
                if (deployed.Loader != plan.Loader || !plan.Backend.SequenceEqual(deployed.Backend) ||
                    !plan.Modules.SequenceEqual(deployed.Modules))
                    throw new IOException("Player backend or loader changed during deployment.");
            }
            var start = new ProcessStartInfo(session["executable"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(session["executable"])! };
            foreach (var argument in o.All("game-arg")) start.ArgumentList.Add(argument);
            start.Environment["UGEVR_SESSION_DIRECTORY"] = directory;
            RuntimeSelection.Configure(start, session);
            var quickProfiles = QuickProfileOptions(o, directory, session);
            start.Environment.Remove("UGEVR_QUICK_PROFILE");
            if (quickProfiles != null) start.Environment["UGEVR_QUICK_PROFILE"] = "1";
            start.Environment.Remove(Ugevr.GamePreset.QuickSettingsEnvironmentKey);
            if (session.GetValueOrDefault("requested_quick_settings") == "true")
                start.Environment[Ugevr.GamePreset.QuickSettingsEnvironmentKey] = "1";
            start.Environment.Remove(Ugevr.GamePreset.FirewatchQuickSettingsEnvironmentKey);
            if (quickProfiles != null && session.GetValueOrDefault("requested_firewatch_quick_settings") == "true")
                start.Environment[Ugevr.GamePreset.FirewatchQuickSettingsEnvironmentKey] = "1";
            start.Environment.Remove(Ugevr.GamePreset.OuterQuickSettingsEnvironmentKey);
            if (quickProfiles != null && session.GetValueOrDefault("requested_outer_wilds_quick_settings") == "true")
                start.Environment[Ugevr.GamePreset.OuterQuickSettingsEnvironmentKey] = "1";
            start.Environment.Remove("UGEVR_SNAPSHOT_CAMERA");
            if (session.GetValueOrDefault("snapshot_camera") == "true")
                start.Environment["UGEVR_SNAPSHOT_CAMERA"] = session["profile_game_id"] + "|" + session["executable_sha256"];
            ApplyInjectorSettings(start, session);
            // Only the freshly inspected module set can enable a subsystem.
            Ugevr.Il2Cpp.Il2CppModules.Configure(start.Environment,
                plan != null && session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true"
                    ? new HashSet<string>(plan.Modules, StringComparer.OrdinalIgnoreCase) : null);
            if (o.Has("steam-app-id")) { start.Environment["SteamAppId"] = o.Required("steam-app-id"); start.Environment["SteamGameId"] = o.Required("steam-app-id"); }
            Task stdout = Task.CompletedTask, stderr = Task.CompletedTask;
            if (session.ContainsKey("provider_executable"))
            {
                try { game = await ProviderHandoff(start, directory, session, Timeout(o)); }
                catch { session["failure_kind"] = "provider_handoff"; throw; }
                session["owned_process"] = "true";
            }
            else
            {
                using var playerBuild = PinBuild(session["executable"], session["executable_sha256"]);
                game = Process.Start(start) ?? throw new InvalidOperationException("Game process did not start.");
                stdout = Drain(game.StandardOutput, Path.Combine(directory, "process-stdout.log"));
                stderr = Drain(game.StandardError, Path.Combine(directory, "process-stderr.log"));
            }
            session["process_id"] = Number(game.Id);
            session["process_start_utc_ticks"] = Number(game.StartTime.ToUniversalTime().Ticks);
            session["state"] = "waiting_for_injector"; FlatYaml.Write(SessionPath(directory), session);
            bool gracefulRequested = false;
            Task? quickProfileOperation = null;
            while (!game.HasExited)
            {
                var stopPath = Path.Combine(directory, "stop-request.yaml");
                if (File.Exists(stopPath))
                {
                    var stop = FlatYaml.Read(stopPath);
                    if (stop.GetValueOrDefault("run_id") == session["run_id"])
                    {
                        session["state"] = "stopping";
                        if (stop.GetValueOrDefault("force") == "true") game.Kill(entireProcessTree: false);
                        else if (!gracefulRequested) { game.CloseMainWindow(); gracefulRequested = true; }
                    }
                }
                if (session["state"] != "stopping")
                {
                    var view = View(directory);
                    if (view.GetValueOrDefault("failure_kind") == "initialization")
                    {
                        session["state"] = "failed"; session["failure_kind"] = "initialization";
                        session["initialization_error"] = view["initialization_error"]; session["last_error"] = view["initialization_error"];
                    }
                    else session["state"] = new SessionStatus(view).RuntimeReady ? "active" : "waiting_for_injector";
                }
                if (session["state"] == "active" && quickProfiles != null &&
                    (quickProfileOperation == null || quickProfileOperation.IsCompleted))
                    quickProfileOperation = ServiceQuickProfile(directory, new(session), quickProfiles);
                FlatYaml.Write(SessionPath(directory), session);
                await Task.Delay(200);
            }
            await Task.WhenAll(stdout, stderr);
            session["exit_code"] = Number(game.ExitCode); session["state"] = "stopped";
        }
        catch (Exception e)
        {
            session["state"] = "failed"; session["last_error"] = e.Message;
            FlatYaml.Write(SessionPath(directory), session);
            // Leave running game untouched if monitoring fails. Restore is unsafe until its recorded process exits.
            while (game is not null && !game.HasExited)
            {
                try
                {
                    var stopPath = Path.Combine(directory, "stop-request.yaml");
                    if (File.Exists(stopPath))
                    {
                        var stop = FlatYaml.Read(stopPath);
                        if (stop.GetValueOrDefault("run_id") == session["run_id"])
                        {
                            if (stop.GetValueOrDefault("force") == "true") game.Kill(entireProcessTree: false);
                            else if (stop.GetValueOrDefault("force") == "false") game.CloseMainWindow();
                        }
                    }
                }
                catch (Exception stopError) when (stopError is IOException or FormatException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                await Task.Delay(200);
            }
        }
        finally
        {
            if (leaseHeld && !o.Boolean("prepared", false) && File.Exists(Path.Combine(directory, NativeSessionDeployment.ReceiptName)))
            {
                try { await Deployment(o, directory, "Restore", game?.Id ?? 0, nativeDeployment); session["deployment_restored"] = "true"; }
                catch (Exception e) { session["deployment_restored"] = "false"; session["last_error"] += "; restore failed: " + e.Message; session["state"] = "failed"; }
            }
            session["cleanup_complete"] = "true";
            game?.Dispose(); FlatYaml.Write(SessionPath(directory), session);
            gameLease?.Dispose();
        }
        return session["state"] == "failed" ? 3 : 0;
    }
    private static void ApplyGamePreset(Dictionary<string, string> launch, Ugevr.GamePreset game, string renderScale)
    {
        launch["requested_game_preset"] = game.Name;
        if (renderScale.Length == 0)
        {
            launch["requested_render_scale"] = game.Scale;
            launch["render_scale_source"] = game.Name;
        }
        launch["requested_render_preset"] = game.Render;
        launch["profile_game_id"] = "steam:" + game.SteamId;
        foreach (var (key, value) in QuickSettingsTarget.TrackingDefaults(game))
        {
            launch["requested_Tracking_" + key] = value;
            launch["Tracking_" + key + "_source"] = game.Name;
        }
    }

    private static void ApplyPresentationSettings(ProcessStartInfo start, Dictionary<string, string> session)
    {
        foreach (var field in Ugevr.LiveComponents.Overlay)
        {
            var name = "UGEVR_" + field;
            start.Environment.Remove(name);
            if (session.TryGetValue("requested_" + field, out var value) && value != ProfileModel.PluginDefault)
                start.Environment[name] = Ugevr.LiveComponents.Validate(field, value);
        }
        foreach (var key in ProfileModel.PortalKeys)
        {
            start.Environment.Remove(Ugevr.PortalModeSettings.EnvironmentKey(key));
            if (session.GetValueOrDefault("requested_Rendering_" + key) is { Length: > 0 } portal)
                start.Environment[Ugevr.PortalModeSettings.EnvironmentKey(key)] = key == Ugevr.PortalModeSettings.Mode
                    ? (ProfileModel.Validate("Rendering." + key, portal) == "true" ? "1" : "0")
                    : ProfileModel.Validate("Rendering." + key, portal);
        }
        // Legacy Unity players can start a second OpenVR client during scene
        // loading, resetting the origin after the portal has been anchored.
        if (start.Environment.TryGetValue("UGEVR_PORTAL_MODE", out var portalMode) && portalMode == "1" &&
            !start.ArgumentList.Contains("-vrmode", StringComparer.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("-vrmode");
            start.ArgumentList.Add("none");
        }
    }

    private static void ApplyInjectorSettings(ProcessStartInfo start, Dictionary<string, string> session)
    {
        ApplyPresentationSettings(start, session);
        foreach (var (key, environment) in ProfileModel.PerformanceEnvironment)
        {
            var value = session.GetValueOrDefault("requested_" + key.Replace('.', '_'));
            if (value is not (null or "auto" or ProfileModel.PluginDefault))
                start.Environment[environment] = ProfileModel.Validate(key, value);
        }
        foreach (var key in Ugevr.MotionSettings.Keys)
        {
            var name = Ugevr.MotionSettings.Prefix + key;
            start.Environment.Remove(name);
            if (session.TryGetValue("requested_Motion_" + key, out var value) && value != ProfileModel.PluginDefault &&
                !(key == "Aim" && value == "auto")) // Let the game adapter or plugin choose the aim route.
                start.Environment[name] = Ugevr.MotionSettings.Validate(key, value);
        }
        start.Environment.Remove("UGEVR_TRACKING_UNITS");
        start.Environment.Remove("UGEVR_TRACKING_TILT");
        start.Environment.Remove(Ugevr.CameraMotionSettings.EnvironmentKey);
        start.Environment.Remove(Ugevr.CameraOffset.EnvironmentKey);
        start.Environment.Remove(Ugevr.CameraOffset.SlotsKey);
        if (session.ContainsKey("profile_game_id"))
        {
            start.Environment["UGEVR_TRACKING_UNITS"] = session["requested_Tracking_UnitsPerMeter"];
            start.Environment["UGEVR_TRACKING_TILT"] = session["requested_Tracking_RetainGamePitchAndRoll"];
            var motion = RequestedMotion(session);
            if (motion != Ugevr.CameraMotionSettings.Default)
                start.Environment[Ugevr.CameraMotionSettings.EnvironmentKey] = motion;
            start.Environment[Ugevr.CameraOffset.EnvironmentKey] = session["requested_camera_offset"];
            start.Environment[Ugevr.CameraOffset.SlotsKey] = string.Join("|",
                Enumerable.Range(1,3).Select(n => session["requested_Tracking_CameraPreset" + n]));
        }
        start.Environment.Remove(Ugevr.EyeTargetSize.EnvironmentKey);
        start.Environment.Remove(Ugevr.SpectatorSettings.EnvironmentKey);
        if (session.GetValueOrDefault("requested_spectator_mode") is { Length: > 0 } spectator)
            start.Environment[Ugevr.SpectatorSettings.EnvironmentKey] = Ugevr.SpectatorSettings.Validate(spectator);
        start.Environment.Remove(Ugevr.SpectatorSettings.SuppressionEnvironmentKey);
        if (session.GetValueOrDefault("requested_suppress_redundant_desktop_render") is { Length: > 0 } suppression)
            start.Environment[Ugevr.SpectatorSettings.SuppressionEnvironmentKey] = Ugevr.SpectatorSettings.ValidateSuppression(suppression);
        start.Environment.Remove(Ugevr.EyeClipLimit.EnvironmentKey);
        if (session.GetValueOrDefault("requested_eye_near_clip_limit_meters") is { Length: > 0 } clip)
            start.Environment[Ugevr.EyeClipLimit.EnvironmentKey] = Ugevr.EyeClipLimit.Validate(clip);
        start.Environment.Remove(Ugevr.PoseCompletionBudget.EnvironmentKey);
        if (session.GetValueOrDefault("requested_pose_completion_wait_ms") is { Length: > 0 } wait)
            start.Environment[Ugevr.PoseCompletionBudget.EnvironmentKey] = Ugevr.PoseCompletionBudget.Validate(wait);
        start.Environment.Remove(Ugevr.GamePreset.EnvironmentKey);
        if (session.TryGetValue("requested_game_preset", out var gamePreset))
            start.Environment[Ugevr.GamePreset.EnvironmentKey] = gamePreset;
        start.Environment.Remove(Ugevr.RenderPreset.EnvironmentKey);
        if (session.GetValueOrDefault("requested_render_preset") is { Length: > 0 } preset)
            start.Environment[Ugevr.RenderPreset.EnvironmentKey] = preset;
        if (session.GetValueOrDefault("requested_render_scale") is { Length: > 0 } scale)
            start.Environment[Ugevr.EyeTargetSize.EnvironmentKey] = scale;
    }

    static string RequestedMotion(Dictionary<string,string> session) =>
        string.Join(",", Ugevr.CameraMotionSettings.Axes.Select(axis =>
            Ugevr.CameraMotionSettings.Validate(session.GetValueOrDefault("requested_Tracking_Base" + axis + "HalfLifeMs", "0"))));

    private static async Task Deployment(Options o, string directory, string operation, int expectedPid, bool native, string? payload = null)
    {
        if (native)
        {
            var root = o.Required("game-root");
            if (operation == "Deploy") NativeSessionDeployment.Deploy(root, directory, payload ?? o.Required("distribution-root"), o.All("replace-path"), expectedPid);
            else NativeSessionDeployment.Restore(root, directory, expectedPid);
            return;
        }
        var start = new ProcessStartInfo("pwsh.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        var command = "$ErrorActionPreference='Stop'; & " + Literal(Path.GetFullPath(o.Required("deployment-script"))) + " -Operation " + Literal(operation) + " -SessionDirectory " + Literal(directory) + " -GameRoot " + Literal(Path.GetFullPath(o.Required("game-root")));
        if (operation == "Deploy")
        {
            command += " -DistributionRoot " + Literal(payload ?? Path.GetFullPath(o.Required("distribution-root")));
            var replacements = o.All("replace-path").ToArray();
            if (replacements.Length > 0) command += " -ReplaceRelativePath @(" + string.Join(",", replacements.Select(Literal)) + ")";
        }
        if (expectedPid != 0) command += " -ExpectedGameProcessId " + Number(expectedPid);
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command)) }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start deployment.");
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: false); throw new IOException("Deployment exceeded 60 seconds; inspect receipt before retrying."); }
        await output; var detail = await error;
        if (detail.Length > 8192) detail = detail[..8192] + " [truncated]";
        if (process.ExitCode != 0) throw new IOException($"Deployment {operation} failed: {detail.Trim()}");
    }

    private static async Task Drain(StreamReader source, string path)
    {
        using var destination = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
        var buffer = new char[4096]; int retained = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer);
            if (read == 0) break;
            int count = Math.Min(read, Math.Max(0, 65536 - retained));
            if (count > 0) { await destination.WriteAsync(buffer.AsMemory(0, count)); await destination.FlushAsync(); retained += count; }
        }
    }

    private static Dictionary<string, string> ReadSession(string directory)
    {
        var session = FlatYaml.Read(SessionPath(directory));
        if (session.GetValueOrDefault("schema_version") != "1" || !Guid.TryParse(session.GetValueOrDefault("run_id"), out _)) throw new FormatException("Invalid session identity or schema.");
        foreach (var key in new[] { "state", "executable", "process_id", "process_start_utc_ticks", "owned_process", "last_error", "cleanup_complete" }) if (!session.ContainsKey(key)) throw new FormatException("Missing session field: " + key);
        return session;
    }
    private static string ProcessIdentity(Dictionary<string, string> session)
    {
        if (!int.TryParse(session["process_id"], out var pid) || pid <= 0 ||
            !long.TryParse(session["process_start_utc_ticks"], out var ticks) || ticks <= 0)
            return "unrecorded";
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return "exited";
            if (process.StartTime.ToUniversalTime().Ticks != ticks) return "creation_time_mismatch";
            var image = process.MainModule?.FileName;
            if (string.IsNullOrEmpty(image)) return "unavailable";
            return string.Equals(image, session["executable"], StringComparison.OrdinalIgnoreCase)
                ? "matched" : "executable_mismatch";
        }
        catch (ArgumentException) { return "exited"; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "unavailable"; }
    }

    private static bool IsAlive(Dictionary<string, string> session)
    {
        var identity = ProcessIdentity(session);
        if (identity is "unavailable" or "executable_mismatch" ||
            identity == "creation_time_mismatch" && session["cleanup_complete"] != "true")
            throw new InvalidOperationException("Cannot verify session process: " + identity);
        return identity == "matched";
    }

    private static Dictionary<string, string> View(string directory) => View(directory, ReadSession(directory));

    private static Dictionary<string, string> View(string directory, Dictionary<string,string> session)
    {
        var identity = ProcessIdentity(session);
        var view = new Dictionary<string, string>(session)
        {
            ["process_identity"] = identity, ["process_alive"] = identity == "matched" ? "true" : "false", ["engine_ready"] = "false", ["runtime_ready"] = "false",
            ["rendering_active"] = "false", ["stream_ready"] = "false", ["stream_status"] = "unavailable", ["injector_status"] = "missing"
        };
        foreach (var field in Ugevr.LiveComponents.Input.Concat(Ugevr.LiveComponents.Overlay).Append("Rendering_RenderScale"))
        {
            view.Remove("startup_" + field);
            view.Remove("live_" + field);
        }
        view.Remove("render_scale_revision");
        view.Remove("component_revision");
        view.Remove("reload_error");
        view.Remove("attachment_host");
        view.Remove("lua_host");
        view.Remove("extension_operation");
        view.Remove("extension_result");
        view.Remove("extension_detail");
        view.Remove("feature_admission");
        // Only a fresh producer can supply live callback observations.
        foreach (var field in CallbackFields) view.Remove(field);
        foreach (var field in CalibrationFields) view.Remove(field);
        if (identity is "creation_time_mismatch" or "executable_mismatch" or "unavailable")
        {
            view["injector_status"] = identity == "unavailable" ? "identity_unavailable" : "identity_mismatch";
            return view;
        }
        var path = Path.Combine(directory, "injector-status.yaml");
        try
        {
            var producer = FlatYaml.ReadHeartbeat(path, out var modifiedUtc);
            if (producer.GetValueOrDefault("schema_version") != "1" || producer.GetValueOrDefault("run_id") != session["run_id"] || producer.GetValueOrDefault("process_id") != session["process_id"])
            { view["injector_status"] = "identity_mismatch"; return view; }
            var age = DateTime.UtcNow - modifiedUtc;
            if (view["process_alive"] != "true" || age > TimeSpan.FromSeconds(10) || age < TimeSpan.FromSeconds(-1))
            { view["injector_status"] = "stale"; return view; }
            foreach (var boolean in new[] { "engine_ready", "runtime_ready", "rendering_active" })
                if (producer.GetValueOrDefault(boolean) is not ("true" or "false")) throw new FormatException("Invalid injector boolean: " + boolean);
            if (!long.TryParse(producer.GetValueOrDefault("acknowledged_revision"), out var ack) || ack < 0 || !new SessionStatus(producer).TryReadPairs(out _)) throw new FormatException("Invalid injector counter.");
            if (producer.TryGetValue("cancelled_revision", out var cancelled))
            {
                if (!long.TryParse(cancelled, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision <= ack)
                    throw new FormatException("Invalid cancelled revision.");
                view["cancelled_revision"] = Number(revision);
            }
            var expectedRuntime = session.GetValueOrDefault("requested_runtime", "openvr");
            if (session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true" &&
                session.GetValueOrDefault("requested_runtime_preference") == "auto")
                expectedRuntime = producer.GetValueOrDefault("runtime", "");
            if (expectedRuntime is not ("openvr" or "openxr") || producer.GetValueOrDefault("runtime") != expectedRuntime)
                throw new FormatException("Injector runtime differs from the launch selection.");
            if (session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true") view["runtime"] = expectedRuntime;
            if (producer["runtime_ready"] == "true")
            {
                CheckEyeTarget(producer, view);
                CheckComponents(producer, view, ack);
                if (producer.TryGetValue("reload_error", out var reloadError))
                    view["reload_error"] = reloadError;
                if (producer.TryGetValue("gameplay_input_state", out var inputState))
                {
                    if (inputState is not ("waiting" or "active" or "disabled" or "releasing" or "stopped" or
                                           "expired" or "recovering" or "recovered" or "cleanup_unconfirmed"))
                        throw new FormatException("Invalid gameplay input state.");
                    view["gameplay_input_state"] = inputState;
                }
                CheckLiveTracking(producer, view, ack);
                if (producer.TryGetValue("panel_placement", out var panelPlacement))
                    view["panel_placement"] = Ugevr.PanelPlacementSettings.FormatDefault(
                        Ugevr.PanelPlacementSettings.ParseDefault(panelPlacement));
                if (producer.TryGetValue("camera_offset", out var camera))
                {
                    var actual = Ugevr.CameraOffset.Parse(camera);
                    if (actual.Slot != "custom" && actual.ToString() != Preset(session, actual.Slot).ToString())
                        throw new FormatException("Injector camera offset differs from the selected slot.");
                    view["camera_offset"] = actual.ToString();
                }
                if (producer.TryGetValue("camera_shortcut_count",out var count))
                {
                    if (!ulong.TryParse(count,NumberStyles.None,CultureInfo.InvariantCulture,out var actions)
                        || !session.ContainsKey("profile_game_id") || !view.ContainsKey("camera_offset")
                        || producer.GetValueOrDefault("startup_camera_offset") != session.GetValueOrDefault("requested_camera_offset"))
                        throw new FormatException("Invalid camera shortcut status.");
                    view["camera_shortcut_count"]=actions.ToString(CultureInfo.InvariantCulture);
                }
                if (ack == 0 && view.GetValueOrDefault("camera_shortcut_count","0") == "0" &&
                    view.GetValueOrDefault("camera_offset", "0:0,0,0") != session.GetValueOrDefault("requested_camera_offset", "0:0,0,0"))
                    throw new FormatException("Injector startup camera does not match launch request.");
            }
            if (producer.GetValueOrDefault("attachment_host") is "loaded" or "empty")
                view["attachment_host"] = producer["attachment_host"];
            if (producer.GetValueOrDefault("lua_host") == "available")
                view["lua_host"] = "available";
            if (producer.TryGetValue("extension_result", out var extensionResult))
            {
                var operation = producer.GetValueOrDefault("extension_operation");
                var detail = producer.GetValueOrDefault("extension_detail");
                if (ack <= 0 || extensionResult is not ("ok" or "failed") || detail is not { Length: <= 2048 } ||
                    !IsLiveOperation(operation))
                    throw new FormatException("Invalid live extension acknowledgment.");
                view["extension_operation"] = operation!;
                view["extension_result"] = extensionResult;
                view["extension_detail"] = detail;
            }
            CheckEngineCallbacks(producer, view);
            CheckCalibration(producer, view, ack);
            foreach (var field in new[] { "unity_version", "engine_ready", "runtime", "runtime_ready", "rendering_active", "submitted_pairs", "acknowledged_revision" }) view[field] = producer.GetValueOrDefault(field, "");
            view["injector_error"] = producer.GetValueOrDefault("last_error", ""); view["injector_status"] = "fresh";
            view["injector_sample_utc_ticks"] = Number(modifiedUtc.Ticks);
            if (producer.TryGetValue("feature_admission", out var admission) && admission.Length <= 1024 &&
                admission.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or '-' or '='))
                view["feature_admission"] = admission;
            var initializationError = producer.GetValueOrDefault("initialization_error", "");
            view["initialization_error"] = initializationError;
            if (initializationError.Length > 0)
            {
                view["state"] = "failed"; view["failure_kind"] = "initialization";
                view["last_error"] = initializationError;
                view["runtime_ready"] = "false"; view["rendering_active"] = "false";
            }
        }
        catch (FileNotFoundException) { return view; }
        catch (Exception e) when (e is IOException or FormatException or JsonException)
        { view["injector_status"] = "invalid"; view["injector_error"] = e.Message; }
        return view;
    }
    private static readonly string[] CallbackFields =
        ["engine_callback_state", "engine_callback_epoch", "engine_update_count", "engine_end_frame_count", "engine_thread_id"];

    private static void CheckEngineCallbacks(Dictionary<string,string> producer, Dictionary<string,string> view)
    {
        if (!CallbackFields.Any(producer.ContainsKey)) return; // Older heartbeat without callback telemetry.
        var state = producer.GetValueOrDefault("engine_callback_state");
        var culture = CultureInfo.InvariantCulture;
        if (state is not ("running" or "suspended" or "stopped") ||
            !long.TryParse(producer.GetValueOrDefault("engine_callback_epoch"), NumberStyles.None, culture, out var epoch) || epoch <= 0 ||
            !long.TryParse(producer.GetValueOrDefault("engine_update_count"), NumberStyles.None, culture, out var updates) || updates < 0 ||
            !long.TryParse(producer.GetValueOrDefault("engine_end_frame_count"), NumberStyles.None, culture, out var frames) || frames < 0 ||
            !int.TryParse(producer.GetValueOrDefault("engine_thread_id"), NumberStyles.None, culture, out var thread) || thread <= 0)
            throw new FormatException("Invalid or incomplete engine callback report.");
        if ((producer["engine_ready"] == "true") != (state == "running" && updates >= 2) ||
            state != "running" && (producer["runtime_ready"] == "true" || producer["rendering_active"] == "true"))
            throw new FormatException("Engine callback state disagrees with readiness.");
        foreach (var field in CallbackFields) view[field] = producer[field];
    }

    private static void CheckLiveTracking(Dictionary<string,string> producer, Dictionary<string,string> view, long ack)
    {
        const string units = "live_Tracking_UnitsPerMeter", tilt = "live_Tracking_RetainGamePitchAndRoll";
        if (!producer.ContainsKey("tracking_revision") && !producer.ContainsKey(units) && !producer.ContainsKey(tilt)) return;
        if (!view.ContainsKey("profile_game_id") ||
            !long.TryParse(producer.GetValueOrDefault("tracking_revision"), NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            || revision < 0 || revision > ack || !producer.ContainsKey(units)
            || producer.GetValueOrDefault(tilt) is not ("true" or "false"))
            throw new FormatException("Invalid live tracking report.");
        view[units] = ProfileModel.Validate("Tracking.UnitsPerMeter", producer[units]);
        view[tilt] = producer[tilt];
        view["tracking_revision"] = Number(revision);
    }

    static long LiveRevision(Dictionary<string,string> producer, string key, long ack)
    {
        if (!long.TryParse(producer.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            || revision < 0 || revision > ack) throw new FormatException("Invalid " + key);
        return revision;
    }

    static void CheckComponents(Dictionary<string,string> producer, Dictionary<string,string> view, long ack)
    {
        if (!producer.ContainsKey("component_revision")) return;
        view["component_revision"] = Number(LiveRevision(producer, "component_revision", ack));
        foreach (var field in Ugevr.LiveComponents.Input.Concat(Ugevr.LiveComponents.Overlay))
        {
            if (!producer.TryGetValue("live_" + field, out var value)) continue;
            if (!producer.TryGetValue("startup_" + field, out var startup))
                throw new FormatException("Missing component baseline.");
            view["live_" + field] = Ugevr.LiveComponents.Validate(field, value);
            view["startup_" + field] = Ugevr.LiveComponents.Validate(field, startup);
        }
    }

    private static void CheckEyeTarget(Dictionary<string,string> producer, Dictionary<string,string> view)
    {
        if (view.ContainsKey("profile_game_id") && producer.GetValueOrDefault("runtime") != "openxr")
        {
            const string units = "Tracking_UnitsPerMeter", tilt = "Tracking_RetainGamePitchAndRoll";
            if (!float.TryParse(producer.GetValueOrDefault(units), NumberStyles.Float, CultureInfo.InvariantCulture, out var applied)
                || !float.IsFinite(applied) || applied <= 0 ||
                applied != float.Parse(view["requested_" + units], CultureInfo.InvariantCulture) ||
                producer.GetValueOrDefault(tilt) != view["requested_" + tilt])
                throw new FormatException("Injector tracking settings do not match launch profile.");
            view[units] = producer[units];
            view[tilt] = producer[tilt];
        }
        var game = producer.GetValueOrDefault("game_preset", "");
        if (game != view.GetValueOrDefault("requested_game_preset", ""))
            throw new FormatException("Injector game preset does not match launch request.");
        if (game.Length > 0) view["game_preset"] = game;
        var preset = producer.GetValueOrDefault("render_preset", "");
        if (preset != view.GetValueOrDefault("requested_render_preset", ""))
            throw new FormatException("Injector render preset does not match launch request.");
        if (preset.Length > 0) view["render_preset"] = preset;
        CheckEyeControls(producer, view, game, preset);
        var motion = RequestedMotion(view);
        if (producer.GetValueOrDefault("base_motion_ms", Ugevr.CameraMotionSettings.Default) != motion)
            throw new FormatException("Injector camera motion does not match the launch profile.");
        if (motion != Ugevr.CameraMotionSettings.Default) view["base_motion_ms"] = motion;
        var spectator = view.GetValueOrDefault("requested_spectator_mode", "");
        if (producer.GetValueOrDefault("spectator_mode", "") != spectator)
            throw new FormatException("Injector did not acknowledge the selected spectator mode.");
        if (spectator.Length > 0) view["spectator_mode"] = Ugevr.SpectatorSettings.Validate(spectator);
        var suppression = view.GetValueOrDefault("requested_suppress_redundant_desktop_render", "");
        if (producer.GetValueOrDefault("suppress_redundant_desktop_render", "") != suppression)
            throw new FormatException("Injector did not acknowledge the desktop render setting.");
        if (suppression.Length > 0) view["suppress_redundant_desktop_render"] = Ugevr.SpectatorSettings.ValidateSuppression(suppression);
        var wait = view.GetValueOrDefault("requested_pose_completion_wait_ms", "");
        if (producer.TryGetValue("pose_completion_wait_ms", out var appliedWait))
        {
            if (wait.Length != 0 && wait != appliedWait)
                throw new FormatException("Injector applied a different pose completion wait.");
            view["pose_completion_wait_ms"] = Ugevr.PoseCompletionBudget.Validate(appliedWait);
        }
        else if (wait.Length != 0)
            throw new FormatException("Injector did not acknowledge the requested pose completion wait.");
        var requested = view.GetValueOrDefault("requested_render_scale", "");
        if (!producer.TryGetValue("render_scale", out var scale))
        {
            if (requested.Length != 0) throw new FormatException("Injector did not acknowledge the requested render scale.");
            return; // Older injectors have no eye allocation report.
        }
        var startup = scale;
        if (producer.ContainsKey("render_scale_revision") || producer.ContainsKey("live_Rendering_RenderScale"))
        {
            var revision = LiveRevision(producer, "render_scale_revision", LiveRevision(producer, "acknowledged_revision", long.MaxValue));
            if (!producer.TryGetValue("startup_Rendering_RenderScale", out startup) ||
                producer.GetValueOrDefault("live_Rendering_RenderScale") != scale || revision == 0 && startup != scale)
                throw new FormatException("Inconsistent live eye scale.");
            try { view["startup_Rendering_RenderScale"] = Ugevr.EyeTargetSize.ValidateScale(startup); }
            catch (ArgumentException error) { throw new FormatException(error.Message, error); }
            view["live_Rendering_RenderScale"] = scale;
            view["render_scale_revision"] = Number(revision);
        }
        if (requested.Length != 0 && requested != startup)
            throw new FormatException("Injector applied a different startup render scale.");
        uint Dimension(string key) =>
            uint.TryParse(producer.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                ? value : throw new FormatException("Invalid injector dimension: " + key);
        try
        {
            bool nativeXr = view.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true" && producer["runtime"] == "openxr";
            var target = new Ugevr.EyeTargetSize(Dimension("recommended_width"), Dimension("recommended_height"),
                nativeXr ? "1" : scale, 16384);
            if (Dimension("eye_width") != target.Width || Dimension("eye_height") != target.Height)
                throw new FormatException("Injector eye dimensions disagree with the runtime recommendation and render scale.");
        }
        catch (ArgumentException error) { throw new FormatException(error.Message, error); }
        foreach (var field in new[] { "render_scale", "recommended_width", "recommended_height", "eye_width", "eye_height" })
            view[field] = producer[field];
    }

    private static int Status(Options o)
    {
        o.Allow("session-dir");
        var directory = DirectoryPath(o);
        var view = View(directory);
        var last = LastCommand(Path.Combine(directory, "command.txt"));
        view["last_command_revision"] = Number(last.Revision);
        view["rendering_requested"] = last.Disabled ? "false" : "true";
        AddTrackingCommandEvidence(directory, view, last.Revision);
        CheckRun(ReadSession(directory), view["run_id"]);
        FlatYaml.Print(view);
        return 0;
    }

    private static Ugevr.CameraOffset Preset(Dictionary<string,string> session, string slot)
    {
        if (Ugevr.CameraOffset.ValidateSlot(slot) == "0") return Ugevr.CameraOffset.Default;
        if (!session.TryGetValue("requested_Tracking_CameraPreset" + slot, out var mm))
            throw new FormatException("Camera slots require a launch with --game-id and --storage-root.");
        return Ugevr.CameraOffset.Parse(slot + ":" + mm);
    }

    private static async Task<FileStream> CommandLease(string directory, string name, DateTime deadline, bool rollback = false,
        CancellationToken? cancellation = null)
    {
        while (DateTime.UtcNow < deadline)
        {
            try { return new FileStream(Path.Combine(directory, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(100, rollback ? CancellationToken.None : cancellation ?? Cancellation.Token); }
        }
        throw new IOException("Another command is pending; command lock deadline expired.");
    }

    private static (long Revision, bool Disabled) LastCommand(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            long? revision = null;
            bool disabled = false;
            while (reader.ReadLine() is string line)
            {
                if (line == "enabled=false") disabled = true;
                if (!line.StartsWith("revision=", StringComparison.Ordinal)) continue;
                if (revision.HasValue || !long.TryParse(line[9..], out var number) || number < 0 || number == long.MaxValue)
                    throw new FormatException("Invalid prior command revision.");
                revision = number;
            }
            return (revision ?? throw new FormatException("Missing prior command revision."), disabled);
        }
        catch (FileNotFoundException) { return (0, false); }
    }

    private static void CheckRun(Dictionary<string,string> session, string expected)
    {
        if (!Guid.TryParseExact(expected, "D", out var id) || id.ToString("D") != expected ||
            session["run_id"] != expected)
            throw new InvalidOperationException("Session run changed. Review current status before retrying.");
    }

    private static async Task<int> Command(Options o, bool enabled, string? recenter, bool emit = true, Options? apply = null, Options? quickReview = null,
        string? extension = null, string? approval = null, Action<Dictionary<string, string>>? report = null,
        CancellationToken? cancellation = null)
    {
        o.Allow("session-dir", "enabled", "recenter", "timeout-seconds", "cancel-after-seconds", "camera-preset", "camera-offset-mm", "units-per-meter", "retain-game-tilt", "panel-placement", "wait-for-render", "expected-run-id", "expected-command-revision");
        if (apply != null)
        {
            if (o.Has("expected-run-id")) CheckRun(ReadSession(DirectoryPath(o)), o.Required("expected-run-id"));
            return await ApplyProfile(apply, emit, Timeout(o));
        }
        bool guarded = o.Has("expected-command-revision");
        int edits = new[] { "retain-game-tilt", "panel-placement", "camera-preset", "camera-offset-mm",
            "units-per-meter", "recenter" }.Count(o.Has);
        bool guardedResume = guarded && enabled && edits == 0 && extension == null;
        if (guarded && (!o.Has("expected-run-id") || (enabled && quickReview == null && extension == null &&
            !guardedResume && (edits != 1 || o.Has("camera-offset-mm") || o.Has("wait-for-render")))))
            throw new ArgumentException("A revision guard requires --expected-run-id and a disable, resume or single live adjustment.");
        bool waitForRender = o.Boolean("wait-for-render", false);
        if (waitForRender && !enabled) throw new ArgumentException("Render wait requires enabled rendering.");
        if (recenter is not (null or "false") && !IsRecenter(recenter)) throw new ArgumentException("Unsupported recenter operation.");
        if (!enabled && recenter is not (null or "false")) throw new ArgumentException("Recenter requires enabled rendering.");
        var directory = DirectoryPath(o); var session = ReadSession(directory);
        if (o.Has("expected-run-id")) CheckRun(session, o.Required("expected-run-id"));
        if (session.GetValueOrDefault("requested_runtime") == "openxr" &&
            (!IsAgentOperation(extension) || session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true"))
            throw new InvalidOperationException("Standalone OpenXR supports status, stop and Mono agent operations only.");
        var units = o.Has("units-per-meter") ? ProfileModel.Validate("Tracking.UnitsPerMeter", o.Required("units-per-meter")) : null;
        var tilt = o.Has("retain-game-tilt") ? ProfileModel.Validate("Tracking.RetainGamePitchAndRoll", o.Required("retain-game-tilt")) : null;
        if ((units != null || tilt != null) && (!enabled || !session.ContainsKey("profile_game_id")))
            throw new ArgumentException("Tracking changes require enabled rendering and a launch profile.");
        if (o.Has("camera-preset") && o.Has("camera-offset-mm"))
            throw new ArgumentException("Select either a camera preset or a custom offset.");
        var camera = o.Has("camera-preset") ? Preset(session, o.Required("camera-preset"))
            : o.Has("camera-offset-mm") ? Ugevr.CameraOffset.Parse("custom:" + o.Required("camera-offset-mm")) : null;
        var panelPlacement = o.Has("panel-placement") ? Ugevr.PanelPlacementSettings.FormatDefault(
            Ugevr.PanelPlacementSettings.ParseDefault(o.Required("panel-placement"))) : null;
        if (panelPlacement != null && (!enabled || recenter != null || units != null || tilt != null ||
            camera != null || waitForRender))
            throw new ArgumentException("Panel placement requires an enabled placement-only command.");
        if (!enabled && camera != null) throw new ArgumentException("Camera adjustment requires enabled rendering.");
        if (!IsAlive(session)) throw new InvalidOperationException("The owned process is no longer alive.");
        var deadline = DateTime.UtcNow + Timeout(o);
        var path = Path.Combine(directory, "command.txt");
        var queuedAt = enabled ? LastCommand(path).Revision : 0;
        // Serialize calibration edits through acknowledgment. A disable needs
        // only the writer lock, which it retains through the native drain.
        var token = cancellation ?? Cancellation.Token;
        token.ThrowIfCancellationRequested();
        using var enableLease = enabled ? await CommandLease(directory, "enable.lock", deadline, cancellation: token) : null;
        using (var lease = await CommandLease(directory, "command.lock", deadline, cancellation: token))
        {
            var locked = ReadSession(directory);
            CheckRun(locked, session["run_id"]);
            if (!IsAlive(locked) || locked["process_id"] != session["process_id"] ||
                locked["process_start_utc_ticks"] != session["process_start_utc_ticks"] ||
                locked["executable"] != session["executable"])
                throw new InvalidOperationException("Session process changed before command.");
            var prior = LastCommand(path);
            if (guarded && o.Required("expected-command-revision") != Number(prior.Revision))
                throw new InvalidOperationException("Command changed. Review current status before retrying.");
            if (enabled && prior.Disabled && prior.Revision > queuedAt)
                throw new InvalidOperationException("A disable superseded the queued enable. Retry explicitly to resume.");
            if (enabled && File.Exists(Path.Combine(directory, "stop-request.yaml")))
                throw new InvalidOperationException("Cannot enable a stopping session.");
            if ((guarded && enabled) || extension != null || panelPlacement != null)
            {
                var view = View(directory, locked);
                if (prior.Disabled != guardedResume || !new SessionStatus(view).CanChange(Number(prior.Revision), guardedResume))
                    throw new InvalidOperationException("Guarded changes require an owned session in the expected rendering state and no pending command.");
                if (panelPlacement != null && !view.ContainsKey("panel_placement"))
                    throw new InvalidOperationException("Panel placement requires a rendering session with placement support and no pending command.");
            }
            if (quickReview != null)
            {
                var snapshot = Preview(quickReview);
                if (snapshot["run_id"] != session["run_id"] ||
                    snapshot["plan_sha256"] != quickReview.Required("expected-plan"))
                    throw new InvalidOperationException("Quick Settings review is stale.");
            }
            long revision = prior.Revision + 1;
            token.ThrowIfCancellationRequested();
            FlatYaml.AtomicText(path, $"run_id={session["run_id"]}\nrevision={revision}\nenabled={enabled.ToString().ToLowerInvariant()}\n"
                + (recenter is not null ? "recenter=" + recenter + "\n" : "")
                + (units != null ? "units_per_meter=" + units + "\n" : "")
                + (tilt != null ? "retain_game_tilt=" + tilt + "\n" : "")
                + (camera != null ? "camera=" + camera + "\n" : "")
                + (panelPlacement != null ? "panel_placement=" + panelPlacement + "\n" : "")
                + (extension != null ? "extension=" + extension + "\n" : "")
                + (approval != null ? "extension_approval=" + approval + "\n" : ""));
            if (enabled) lease.Dispose();
            ulong? pairsAtAck = null;
            int Finish(Dictionary<string,string> receipt, string result, int code)
            {
                receipt["operation_result"] = result;
                receipt["requested_revision"] = Number(revision);
                if (pairsAtAck.HasValue) receipt["pairs_at_ack"] = pairsAtAck.Value.ToString(CultureInfo.InvariantCulture);
                if (emit) FlatYaml.Print(receipt);
                report?.Invoke(receipt);
                return code;
            }
            while (DateTime.UtcNow < deadline)
            {
                var view = View(directory);
                if (view["run_id"] != session["run_id"]) throw new InvalidOperationException("Session changed during command.");
                if (pairsAtAck.HasValue && (view["process_alive"] != "true" || view["state"] is "failed" or "stopping" or "stopped"))
                    return Finish(view, "render_interrupted", 3);
                if (enabled && view["injector_status"] == "fresh" &&
                    (long.Parse(view["acknowledged_revision"], CultureInfo.InvariantCulture) > revision ||
                     (long.TryParse(view.GetValueOrDefault("cancelled_revision"), out var cancelled) && cancelled > revision)))
                    return Finish(view, "superseded", 3);
                if (enabled && view["injector_status"] == "fresh" && view.GetValueOrDefault("cancelled_revision") == Number(revision))
                {
                    return Finish(view, "cancelled", 3);
                }
                if (view["injector_status"] == "fresh" && view.GetValueOrDefault("acknowledged_revision") == Number(revision))
                {
                    if (extension != null)
                    {
                        if (view.GetValueOrDefault("extension_operation") != extension)
                            return Finish(view, "extension_acknowledgment_missing", 4);
                        return view["extension_result"] == "ok"
                            ? Finish(view, "acknowledged", 0)
                            : Finish(view, "extension_failed", 4);
                    }
                    // Stop's internal drain should return immediately. For public commands
                    // keep the last matching receipt if a later observation is unavailable.
                    if (!emit && quickReview == null) return 0;
                    for (int retry = 0; !waitForRender && retry < 5 && new SessionStatus(view).AwaitSupervisor &&
                         DateTime.UtcNow.AddMilliseconds(100) < deadline; ++retry)
                    {
                        await Task.Delay(100, token);
                        Dictionary<string,string> next;
                        try { next = View(directory); }
                        catch (Exception e) when (e is IOException or FormatException) { break; }
                        if (next["run_id"] != session["run_id"]) throw new InvalidOperationException("Session changed during acknowledgment.");
                        if (next["injector_status"] != "fresh" ||
                            next.GetValueOrDefault("acknowledged_revision") != Number(revision)) break;
                        view = next;
                    }
                    if (camera != null && view.GetValueOrDefault("camera_offset") != camera.ToString())
                        throw new InvalidOperationException("Acknowledged camera offset does not match command.");
                    if (panelPlacement != null && view.GetValueOrDefault("panel_placement") != panelPlacement)
                        throw new InvalidOperationException("Acknowledged panel placement does not match command.");
                    if (IsRecenter(recenter) && view.ContainsKey("calibration_state") &&
                        (view.GetValueOrDefault("calibration_revision") != Number(revision) ||
                         view.GetValueOrDefault("calibration_operation") != recenter))
                        throw new InvalidOperationException("Acknowledged calibration does not match command.");
                    if ((units != null || tilt != null) &&
                        (view.GetValueOrDefault("tracking_revision") != Number(revision) ||
                         (units != null && view.GetValueOrDefault("live_Tracking_UnitsPerMeter") != units) ||
                         (tilt != null && view.GetValueOrDefault("live_Tracking_RetainGamePitchAndRoll") != tilt)))
                        throw new InvalidOperationException("Acknowledged tracking settings do not match command.");
                    if (waitForRender)
                    {
                        var status = new SessionStatus(view);
                        if (!status.TryReadPairs(out var pairs)) throw new FormatException("Invalid stereo pair count.");
                        if (!pairsAtAck.HasValue)
                        {
                            // The first matching heartbeat can still describe the
                            // preceding frame. Let disable/stop interrupt this wait.
                            pairsAtAck = pairs;
                            enableLease!.Dispose();
                        }
                        else if (status.Connected && status.Rendering && pairs > pairsAtAck.Value)
                            return Finish(view, "acknowledged", 0);
                    }
                    else return Finish(view, "acknowledged", 0);
                }
                if (view["process_alive"] != "true") break;
                await Task.Delay(100, token);
            }
            var pending = View(directory);
            CheckRun(pending, session["run_id"]);
            return Finish(pending, pairsAtAck.HasValue ? "render_timeout" : "pending", 4);
        }
    }
    private static async Task<int> Stop(Options o)
    {
        o.Allow("session-dir", "timeout-seconds", "force", "cancel-after-seconds", "expected-run-id");
        var directory = DirectoryPath(o); var session = ReadSession(directory); var timeout = Timeout(o); bool force = o.Boolean("force", false);
        if (o.Has("expected-run-id")) CheckRun(session, o.Required("expected-run-id"));
        if (session.GetValueOrDefault("owned_process") != "true") throw new InvalidOperationException("This session does not own the process.");
        string disableResult = "not_requested";
        string? disableError = null;
        Dictionary<string, string> StopView()
        {
            var view = View(directory);
            CheckRun(view, session["run_id"]);
            view["disable_result"] = disableResult;
            if (disableError is not null) view["disable_error"] = disableError;
            return view;
        }
        if (IsAlive(session) && session.GetValueOrDefault("requested_runtime") != "openxr")
        {
            try
            {
                var result = await Command(new Options(new[] { "--session-dir", directory, "--timeout-seconds", "1", "--expected-run-id", session["run_id"] }), false, null, emit: false);
                disableResult = result == 0 ? "acknowledged" : "pending";
            }
            catch (InvalidOperationException) when (!IsAlive(ReadSession(directory))) { disableResult = "process_exited"; }
            catch (IOException error)
            {
                // A held writer lease cannot veto an explicit stop.
                // The supervisor still owns and verifies the actual process.
                disableResult = "unavailable"; disableError = error.Message;
            }
        }
        CheckRun(ReadSession(directory), session["run_id"]);
        FlatYaml.Write(Path.Combine(directory, "stop-request.yaml"), new() { ["run_id"] = session["run_id"], ["force"] = force ? "true" : "false" });
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var current = ReadSession(directory);
            CheckRun(current, session["run_id"]);
            if (!IsAlive(current) && current.GetValueOrDefault("cleanup_complete") == "true" && current["state"] is "stopped" or "failed") { FlatYaml.Print(StopView()); return current["state"] == "failed" ? 3 : 0; }
            await Task.Delay(100, Cancellation.Token);
        }
        var pending = StopView(); pending["operation_result"] = "stop_pending"; FlatYaml.Print(pending); return 4;
    }
}
