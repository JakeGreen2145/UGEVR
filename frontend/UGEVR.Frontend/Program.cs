using System.Diagnostics;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static DisplayPreferences preferences = new();

    static string Display(string value)
    {
        for (int i = 0; i < value.Length; ++i)
        {
            if (char.IsControl(value[i]))
            {
                return string.Create(value.Length, value, static (span, src) =>
                {
                    for (int j = 0; j < src.Length; ++j)
                        span[j] = char.IsControl(src[j]) ? ' ' : src[j];
                });
            }
        }
        return value;
    }

    static Task<(int Exit, string Text)> Query(params string[] arguments) => Query(20, arguments);

    static async Task<(int Exit, string Text)> Query(int seconds, string[] arguments)
    {
        var command = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        command.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.dll"));
        foreach (var argument in arguments) command.ArgumentList.Add(argument);
        using var child = Process.Start(command) ?? throw new IOException("Cannot start the controller.");
        var output = child.StandardOutput.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try { await child.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill();
            if (arguments is ["selector", "save", ..]) throw new IOException("Save timed out. Load the selector before retrying.");
            if (arguments is ["profile", "import", ..]) throw new IOException("Import timed out. Inspect shared settings before retrying.");
            if (arguments is ["profile", "convert-uevr", ..]) throw new IOException("Conversion timed out. Check the ZIP destination before retrying.");
            if (arguments is ["profile", "select-component" or "revoke-component", ..])
                throw new IOException("Component change timed out. Review the archive path before retrying.");
            if (arguments is ["profile", "issue-lua-request", ..])
                throw new IOException("Lua request issuance timed out. Review the host and component before retrying.");
            throw new IOException(arguments[0] is "configure" or "disable" or "stop" or "launch" || arguments is ["profile", "apply", ..] ? "Controller timed out. Inspect session status before another attempt."
                : "Controller read timed out. Check file access before refreshing.");
        }
        return (child.ExitCode, await output);
    }

    static async Task<string?> Inspect(string path, List<string>? details = null, Action<string, string>? recordBuild = null)
    {
        void Line(string text)
        {
            if (details == null) Console.WriteLine(text);
            else details.Add(text);
        }
        void Field(string name, string value, string? help = null)
        {
            if (details == null) preferences.Field(name, value, help);
            else details.Add($"{name}: {value}");
        }
        var (exit, text) = await Query("inspect", "--game-exe", path, "--format", "json");
        using var document = JsonDocument.Parse(text);
        var report = document.RootElement;
        if (report.GetProperty("schema_version").GetInt32() != 1 || report.GetProperty("command").GetString() != "inspect")
            throw new FormatException("Unsupported inspection report.");
        Line("File inspection only. Runtime support and loader compatibility are unverified.");
        bool hasAdapter = report.TryGetProperty("engine_adapter", out var adapter) &&
                          adapter.ValueKind == JsonValueKind.Object;
        if (hasAdapter)
        {
            Field("Adapter route", Display(adapter.GetProperty("route").GetString() ?? "unknown"),
                              "Engine adapter route from file evidence");
            if (adapter.TryGetProperty("openxr_scheduler", out var scheduler))
            {
                var missing = scheduler.GetProperty("missing");
                Field("OpenXR scheduler", scheduler.GetProperty("sources").GetArrayLength() != 1
                    ? "CoreModule unavailable or ambiguous"
                    : missing.GetArrayLength() == 0 ? "Both declarations present, runtime unverified"
                    : "Missing " + string.Join(", ", missing.EnumerateArray().Select(item => item.GetString())));
            }
            Field("Inputs SHA256", Display(adapter.GetProperty("inputs_sha256").GetString() ?? "unavailable"),
                              "Adapter input fingerprint (SHA-256)");
            Field("Next step", Display(adapter.GetProperty("next_step").GetString() ?? "Review the inspection report."));
        }
        if (exit != 0)
        {
            var reason = "incomplete inventory";
            if (report.TryGetProperty("reason_code", out var code)) reason = code.ToString();
            else if (report.GetProperty("selected_executable") is { ValueKind: JsonValueKind.Object } selected)
                reason = selected.GetProperty("reason_code").GetString() ?? selected.GetProperty("state").ToString();
            var message = $"Inspection refused ({reason}). Check the selected player path and read access.";
            if (details != null) throw new LaunchPreflightRefusal(message);
            throw new IOException(message);
        }
        if (recordBuild != null && report.GetProperty("selected_executable").TryGetProperty("sha256", out var build))
        {
            var product = report.GetProperty("loader").GetProperty("product");
            recordBuild(build.GetString() ?? "", product.GetProperty("state").GetString() ?? "");
        }
        var pe = report.GetProperty("selected_executable").GetProperty("pe");
        var machine = pe.GetProperty("machine").GetString();
        var unity = report.GetProperty("unity").GetProperty("interpretation").GetString();
        var backend = report.GetProperty("backend").GetProperty("interpretation").GetString();
        var loader = report.GetProperty("loader").GetProperty("interpretation").GetString();
        Field("Architecture", machine!, "Executable architecture");
        Field("Engine", unity!, "Unity engine evidence");
        Field("Backend", backend!, "Scripting backend evidence");
        Field("Loader", loader!, "Loader evidence");
        if (!report.GetProperty("evidence_complete").GetBoolean())
            Line("Inventory incomplete. Review inaccessible or refused files in the inspect report.");
        if (machine != "x64" || pe.GetProperty("image_kind").GetString() != "executable_image")
            Line("Select the x64 player executable for the startup route.");
        if (unity != "unity_content_candidate" || pe.GetProperty("managed").ValueKind != JsonValueKind.Null)
            Line("Check the actual Unity player path. Provider handoff requires a trusted cooperative launcher and a prepared player.");
        if (!hasAdapter && backend != "mono_content_candidate")
            Line("Verify Mono player files before using this adapter.");
        if (loader != "no_known_artifacts_observed")
            Line("Review existing loader ownership before deployment. No files were replaced.");
        if (!hasAdapter || adapter.GetProperty("route").GetString() != "mono_candidate" ||
            !report.GetProperty("evidence_complete").GetBoolean()) return null;
        var hash = adapter.GetProperty("inputs_sha256").GetString();
        return hash is { Length: 64 } && hash.All(Uri.IsHexDigit) ? hash : null;
    }

    record Identity(string Run, string Path, string Pid, string Ticks);

    static Identity Identify(Dictionary<string, string> view) =>
        new(view["run_id"], view["executable"], view["process_id"], view["process_start_utc_ticks"]);

    static async Task<(int Exit, string Directory, Identity? Target)> WaitForSelection(string[] args, CallbackHistory? history = null)
    {
        var options = new Options(args[1..]);
        options.Allow("session-dir", "exe", "expected-run-id", "process-id", "process-start-utc-ticks",
                      "wait-for-render", "timeout-seconds");
        string directory = options.Required("session-dir");
        string executable = options.Required("exe");
        if (!Path.IsPathFullyQualified(directory) || !Path.IsPathFullyQualified(executable))
            throw new ArgumentException("Select an absolute session directory and executable path.");
        if (options.Has("process-id") != options.Has("process-start-utc-ticks"))
            throw new ArgumentException("Supply process ID and creation time together.");
        int seconds = options.Integer("timeout-seconds", 30, 1, 300);
        bool render = options.Boolean("wait-for-render", false);
        if (!options.Has("timeout-seconds")) args = [.. args, "--timeout-seconds", "30"];
        preferences.Field("Session path", Display(directory), "Selected game session directory");
        preferences.Field("Executable", Display(executable), "Selected game executable");
        Console.WriteLine($"Waiting up to {seconds} seconds for the controller session. No game will be launched.");
        var (exit, text) = await Query(seconds + 20, args);
        var view = FlatYaml.Parse(text);
        if (exit is 3 or 4)
        {
            Console.WriteLine(exit == 4 ? "Session selection timed out." : "Session selection refused.");
            preferences.Field("Result", Display(view["operation_result"]), "Controller result");
            preferences.Field("Reason", Display(view["reason"]), "Controller reason");
            Console.WriteLine(view["reason"] switch
            {
                "waiting_for_session" or "waiting_for_process" => "Check the controller launch and session directory.",
                "waiting_for_runtime" => "Check VR runtime initialization and the injector log.",
                "waiting_for_render" => "Check rendering and stereo submissions in the current session.",
                "session_failed" or "session_stopped" or "session_stopping" or "stop_requested" =>
                    "Review the session error and cleanup receipt.",
                "waiting_for_engine" or "waiting_for_supervisor" or "injector_missing" or "injector_stale" =>
                    "Review the injector heartbeat and controller status.",
                _ => "Check the selected executable, process identity and run ID."
            });
            return (exit, directory, null);
        }
        if (exit != 0) throw new IOException(view.GetValueOrDefault("error", "Session selection failed."));
        var target = Identify(view);
        if (view["operation_result"] != "session_selected" || view["state"] != "active" ||
            view["owned_process"] != "true" || !HasProviderOwnership(view) || view["process_identity"] != "matched" ||
            view["injector_status"] != "fresh" || view["engine_ready"] != "true" || view["runtime_ready"] != "true" ||
            (render && (view["rendering_active"] != "true" || !ulong.TryParse(view["submitted_pairs"], out var pairs) || pairs == 0)) ||
            !string.Equals(target.Path, Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase) ||
            (options.Has("expected-run-id") && options.Required("expected-run-id") != target.Run) ||
            (options.Has("process-id") && (options.Required("process-id") != target.Pid ||
                                           options.Required("process-start-utc-ticks") != target.Ticks)) ||
            MatchProcess(target, view["process_alive"]) != "matched")
            throw new IOException("Selection no longer matches a ready game session. Review the target and try again.");
        Console.WriteLine("Selected game session. Headset delivery requires a separate check.");
        return (0, directory, ShowStatus(view, history));
    }

    static async Task<Dictionary<string, string>> ReadStatus(string directory, Identity? selected)
    {
        var (exit, text) = await Query("status", "--session-dir", directory);
        var view = FlatYaml.Parse(text);
        if (exit != 0) throw new IOException(view.GetValueOrDefault("error", "Controller status unavailable."));
        if (selected != null && selected != Identify(view))
            throw new IOException("Session identity changed. Reopen the intended game session explicitly.");
        return view;
    }

    // One history per interactive read loop. ReadStatus pins the session and process.
    sealed class CallbackHistory
    {
        record Sample(string Epoch, string Thread, long Updates, long Frames);
        Sample? previous;

        public void Clear() => previous = null;

        public void Observe(Dictionary<string, string> view, string state)
        {
            if (state != "running") { Clear(); return; }
            var current = new Sample(view["engine_callback_epoch"], view["engine_thread_id"],
                long.Parse(view["engine_update_count"], System.Globalization.CultureInfo.InvariantCulture),
                long.Parse(view["engine_end_frame_count"], System.Globalization.CultureInfo.InvariantCulture));
            var prior = previous;
            previous = current;
            if (prior is null) return;
            string change;
            if (prior.Epoch != current.Epoch || prior.Thread != current.Thread)
                change = "New epoch or thread. Starting a new comparison.";
            else if (current.Updates < prior.Updates || current.Frames < prior.Frames)
                change = "Counters decreased. Starting a new comparison.";
            else if (current == prior)
                change = "No change observed. Refresh after the next heartbeat.";
            else
                change = $"+{current.Updates - prior.Updates} updates, +{current.Frames - prior.Frames} end-of-frame callbacks";
            preferences.Field("Since refresh", change, "Unity callbacks since the previous read");
        }
    }

    static Identity ShowStatus(Dictionary<string, string> view, CallbackHistory? history = null)
    {
        var identity = Identify(view);
        bool provider = view.ContainsKey("provider_executable");
        preferences.Field("Run", Display(identity.Run), "Game session identifier");
        preferences.Field(provider ? "Player executable" : "Executable", Display(identity.Path), "Game executable path");
        preferences.Field(provider ? "Player PID" : "PID", Display(identity.Pid),
                          provider ? "Player process identifier" : "Process identifier");
        preferences.Field(provider ? "Player UTC ticks" : "UTC ticks", Display(identity.Ticks),
                          provider ? "Player creation time in UTC ticks" : "Process creation time in UTC ticks");
        preferences.Field("Session", Display(view["state"]), "Game session state");
        preferences.Field("Cleanup done", Display(view["cleanup_complete"]), "Session cleanup complete");
        preferences.Field("Files restored", Display(view.GetValueOrDefault("deployment_restored", "unknown")), "Deployment restored");
        string process = view.GetValueOrDefault("process_identity") switch
        {
            "executable_mismatch" => "executable mismatch",
            "creation_time_mismatch" => "creation time mismatch",
            "unavailable" => "identity unavailable",
            _ => MatchProcess(identity, view["process_alive"])
        };
        if (provider) ShowProviderHandoff(view, process);
        bool trusted = process == "matched" && view["injector_status"] == "fresh" && HasProviderOwnership(view);
        string Field(string key) => trusted ? Display(view.GetValueOrDefault(key, "unknown")) : "unknown";
        preferences.Field("Process", process, "Process identity");
        preferences.Field("Injector", Display(view["injector_status"]) + " (controller heartbeat)", "Injector status");
        preferences.Field("Engine ready", Field("engine_ready"), "Unity engine ready");
        var callbacks = trusted ? view.GetValueOrDefault("engine_callback_state") : null;
        if (callbacks != null)
        {
            preferences.Field("Callbacks", Field("engine_callback_state"), "Unity callback state");
            preferences.Field("Epoch", Field("engine_callback_epoch"), "Unity callback epoch");
            preferences.Field("Thread", Field("engine_thread_id"), "Unity callback thread identifier");
            preferences.Field("Updates", Field("engine_update_count"), "Unity update callbacks");
            preferences.Field("End of frame", Field("engine_end_frame_count"), "Unity end-of-frame callbacks");
            history?.Observe(view, callbacks);
        }
        else history?.Clear();
        preferences.Field("Runtime ready", Field("runtime_ready"), "Virtual reality runtime ready");
        preferences.Field("Rendering", Field("rendering_active"), "Stereo rendering active");
        preferences.Field("Pairs so far", Field("submitted_pairs"), "Stereo pairs submitted");
        if (trusted && view.ContainsKey("eye_projection"))
        {
            preferences.Field("Eye projection", Field("eye_projection"), "OpenVR asymmetric frustum per eye");
            preferences.Field("Near clip limit (m)", Field("eye_near_clip_limit_meters"),
                "Startup limit. Zero keeps the game plane. A smaller plane can reduce depth precision.");
            preferences.Field("Near clip control", Field("eye_near_clip_control"), "Restores the owned plane after the eye pair");
            preferences.Field("Matched depth", Field("matched_depth"), "Standalone OpenXR only");
        }
        if (trusted && view.ContainsKey("panel_placement"))
            preferences.Field("Panel placement", Field("panel_placement"), "Applied default for the controlled panel");
        if (trusted && view.ContainsKey("profile_game_id"))
        {
            string Tracking(string field) => Field(view.ContainsKey("tracking_revision") ? "live_" + field : field);
            preferences.Field("Render scale", Field("render_scale"), "Rendering scale");
            if (view.ContainsKey("spectator_mode"))
                preferences.Field("Spectator selection", Field("spectator_mode"), "Startup selection only. Desktop output is unverified.");
            if (view.ContainsKey("suppress_redundant_desktop_render"))
                preferences.Field("Desktop scene suppression", Field("suppress_redundant_desktop_render"), "Profile override for redundant desktop scene draws.");
            if (view.ContainsKey("pose_completion_wait_ms"))
                preferences.Field("Pose wait (ms)", Field("pose_completion_wait_ms"), "Pose completion wait budget in milliseconds");
            if (view.ContainsKey("base_motion_ms"))
                preferences.Field("Base X/Y/Z/yaw (ms)", Field("base_motion_ms"), "Camera half-lives in milliseconds. -1 freezes, 0 follows immediately.");
            preferences.Field("Units/meter", Tracking("Tracking_UnitsPerMeter"), "Game units per meter");
            preferences.Field("Keep tilt", Tracking("Tracking_RetainGamePitchAndRoll"), "Retain game pitch and roll");
            preferences.Field("Camera (mm)", Field("camera_offset"), "Camera offset in millimeters");
            preferences.Field("Command ack", Field("acknowledged_revision"), "Acknowledged command revision");
        }
        if (trusted && view.GetValueOrDefault("calibration_state") == "calibrated")
        {
            preferences.Field("Origin X/Z (m)", Field("calibration_horizontal_m"), "Horizontal tracking origin in meters");
            preferences.Field("Height (m)", Field("calibration_height_m"), "Tracking origin height in meters");
            preferences.Field("Yaw (degrees)", Field("calibration_yaw_deg"), "Tracking origin yaw in degrees");
            preferences.Field("Horizon XYZW", Field("calibration_horizon_xyzw"), "Tracking horizon quaternion");
            preferences.Field("Calibration source", Field("calibration_source"));
            if (view.GetValueOrDefault("calibration_revision") != "0")
                preferences.Field("Calibration command", $"{Field("calibration_operation")} (revision {Field("calibration_revision")})");
            preferences.Field("Camera selection", Field("calibration_camera_selection"));
        }
        preferences.Field("Stream", Display(view["stream_status"]), "Headset stream status");
        preferences.Field("Headset image", "unverified");
        foreach (var reason in new[] { view["last_error"], view.GetValueOrDefault("injector_error") }.Distinct())
            if (!string.IsNullOrWhiteSpace(reason)) Console.WriteLine($"Reported      {Display(reason)}");
        if (view["state"] is "stopped" or "failed" && view["process_identity"] == "exited")
            Console.WriteLine("The recorded process exited. Review cleanup before a new launch.");
        else if (process != "matched" && !provider)
            Console.WriteLine("Check process identity and access. For a cooperative provider, review the handoff receipt. Late attachment is unavailable.");
        else if (process == "matched" && !trusted)
            Console.WriteLine("Check the selected run and injector log before refreshing.");
        else if (callbacks == "suspended")
            Console.WriteLine("Unity callbacks are suspended. Resume the player and refresh to check for a new epoch.");
        else if (callbacks == "stopped")
            Console.WriteLine("Unity callbacks have stopped. Review the session and cleanup before another launch.");
        else if (callbacks == "running" && view["engine_ready"] != "true")
            Console.WriteLine("Waiting for two Unity updates. Refresh to check startup progress.");
        else if (trusted && view["runtime_ready"] != "true")
            Console.WriteLine("Check the VR runtime and injector initialization log.");
        if (view["state"] is "failed" or "stopped" && view["cleanup_complete"] != "true")
            Console.WriteLine("Cleanup incomplete. Review the session receipt before another launch.");
        return identity;
    }

    static long RequireActive(Dictionary<string, string> view, string operation = "Disable")
    {
        var target = Identify(view);
        var processMatch = MatchProcess(target, view["process_alive"]);
        if (!Guid.TryParse(target.Run, out var id) || id == Guid.Empty || target.Run != id.ToString("D") ||
            view["owned_process"] != "true" || !HasProviderOwnership(view) ||
            view["state"] != "active" || view["injector_status"] != "fresh" ||
            processMatch != "matched" ||
            !long.TryParse(view["acknowledged_revision"], out var revision) || revision < 0)
            throw new IOException($"{operation} requires an active owned process and a fresh matching injector. " +
                $"Session {view["state"]}, owned {view["owned_process"]}, process {processMatch}, injector {view["injector_status"]}.");
        return revision;
    }

    static void RequireStopTarget(Dictionary<string,string> view)
    {
        var target = Identify(view);
        if (!Guid.TryParseExact(target.Run, "D", out var id) || id == Guid.Empty || id.ToString("D") != target.Run ||
            view["owned_process"] != "true" || !HasProviderOwnership(view) ||
            view["state"] is not ("active" or "failed" or "waiting_for_injector") ||
            MatchProcess(target, view["process_alive"]) != "matched")
            throw new IOException("Stop requires a matching live process owned by this session.");
    }

    static async Task<(int Code, long Revision, string Message)> SendDisable(
        string directory, Identity target, long prior, bool retry)
    {
        List<string> command = ["disable", "--session-dir", directory, "--expected-run-id", target.Run,
                                "--timeout-seconds", "5"];
        if (retry) command.AddRange(["--expected-command-revision", prior.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        var (exit, text) = await Query(command.ToArray());
        var response = FlatYaml.Parse(text);
        if (response.TryGetValue("error", out var error)) throw new IOException(error);
        if (Identify(response) != target || !long.TryParse(response.GetValueOrDefault("requested_revision"), out long revision)
            || revision <= prior || (retry && revision != prior + 1))
            throw new IOException("Mismatched run, process or command revision.");
        if (exit == 4 && response["operation_result"] == "pending")
            return (4, revision, $"Disable pending for revision {revision}.");
        if (exit != 0 || response["operation_result"] != "acknowledged" || response["injector_status"] != "fresh" ||
            response["acknowledged_revision"] != response["requested_revision"])
            throw new IOException("No matching acknowledgement. Inspect the session before acting again.");
        if (response["rendering_active"] != "false")
            return (2, revision, $"No matching acknowledgement with rendering inactive for revision {revision}.");
        return (0, revision, $"Disable acknowledged for revision {revision}. Rendering reported inactive.");
    }

    // A pending receipt can resolve during either user prompt. Never retry a completed disable.
    static int? CheckRetry(Dictionary<string, string> view, long revision)
    {
        long acknowledged = RequireActive(view);
        if (!long.TryParse(view.GetValueOrDefault("last_command_revision"), out var latest) ||
            latest != revision || acknowledged > revision)
            throw new IOException("Command changed or unavailable. No retry sent.");
        if (acknowledged < revision)
        {
            Console.WriteLine($"Revision {revision} still pending. No retry sent.");
            return 4;
        }
        if (view["rendering_active"] == "false")
        {
            Console.WriteLine($"Disable acknowledged for revision {revision}. Rendering reported inactive. No retry sent.");
            return 0;
        }
        return null;
    }

    static async Task<int> Disable(string directory, Identity target, long prior, string confirmation)
    {
        var first = await SendDisable(directory, target, prior, retry: false);
        Console.WriteLine(first.Message);
        if (first.Code == 0) return 0;
        Console.WriteLine("R checks whether one retry is safe. Enter exits.");
        if (!string.Equals(Console.ReadLine(), "r", StringComparison.OrdinalIgnoreCase)) return first.Code;

        var review = await ReadStatus(directory, target);
        ShowStatus(review);
        Console.WriteLine($"First result  {first.Message}");
        if (CheckRetry(review, first.Revision) is int result) return result;
        Console.WriteLine($"Type {confirmation} to retry once. Enter cancels.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Cancelled. No retry sent.");
            return 2;
        }
        var current = await ReadStatus(directory, target);
        if (CheckRetry(current, first.Revision) is int updated) return updated;
        var second = await SendDisable(directory, target, first.Revision, retry: true);
        Console.WriteLine(second.Message);
        return second.Code;
    }

    static async Task<int> Recover(string directory, bool stop)
    {
        var view = await ReadStatus(directory, null);
        var target = ShowStatus(view);
        if (stop) RequireStopTarget(view);
        else RequireActive(view);
        string confirmation = (stop ? "STOP " : "DISABLE ") + target.Run;
        string action = stop ? "request game exit and cleanup. Save your progress first" : "disable VR and leave the game running";
        Console.WriteLine($"Type {confirmation} to {action}. Enter cancels.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Cancelled. No command sent.");
            return 2;
        }

        // Confirmation may have taken arbitrarily long. Recheck the entire identity before sending.
        var current = await ReadStatus(directory, target);
        if (!stop) return await Disable(directory, target, RequireActive(current), confirmation);
        RequireStopTarget(current);
        var (exit, text) = await Query("stop", "--session-dir", directory, "--expected-run-id", target.Run,
                                      "--timeout-seconds", "5");
        var response = FlatYaml.Parse(text);
        if (response.TryGetValue("error", out var error))
            throw new IOException(error);
        if (Identify(response) != target) throw new IOException("Stop receipt belongs to another process.");
        preferences.Field("Disable", Display(response["disable_result"]), "Disable result");
        preferences.Field("Cleanup done", Display(response["cleanup_complete"]), "Session cleanup complete");
        preferences.Field("Files restored", Display(response.GetValueOrDefault("deployment_restored", "unknown")), "Deployment restored");
        if (exit == 4 && response["operation_result"] == "stop_pending")
        {
            Console.WriteLine("Stop pending. Inspect session status before another attempt.");
            return 4;
        }
        if (exit != 0 || response["state"] != "stopped" || response["process_alive"] != "false" ||
            response["cleanup_complete"] != "true" || response["deployment_restored"] is not ("true" or "not_applicable"))
            throw new IOException("Exit or cleanup unconfirmed. Inspect the session receipt.");
        Console.WriteLine("Game exited and controller cleanup completed.");
        return 0;
    }

    static string MatchProcess(Identity identity, string alive)
    {
        if (alive != "true") return "absent or creation time mismatch";
        try
        {
            using var process = Process.GetProcessById(int.Parse(identity.Pid));
            if (process.StartTime.ToUniversalTime().Ticks != long.Parse(identity.Ticks)) return "creation time mismatch";
            return string.Equals(process.MainModule?.FileName, identity.Path, StringComparison.OrdinalIgnoreCase)
                ? "matched" : "executable mismatch";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "exited or inaccessible"; }
    }

    internal sealed class LaunchPreflightRefusal(string message) : IOException(message);
    internal sealed class ControllerLaunchRefusal(string message) : IOException(message);

    static async Task<int> Launch(string[] arguments, bool retry, ApproveDesktopLaunch? approveDesktop = null)
    {
        var options = new Options(arguments);
        if (options.Has("retry-run-id"))
            throw new ArgumentException("Confirm the displayed run ID at the prompt.");
        string Absolute(string key)
        {
            var value = options.Required(key);
            if (!Path.IsPathFullyQualified(value) || value.Any(char.IsControl))
                throw new ArgumentException($"Use an absolute path for --{key}.");
            return Path.GetFullPath(value);
        }
        string next = Absolute("session-dir"), exe = Absolute("exe");
        bool prepared = options.Boolean("prepared", false);
        var provider = options.Has("provider-exe")
            ? ReviewProvider(options, Absolute("provider-exe"), exe, prepared) : null;
        int timeout = options.Integer("timeout-seconds", 30, 1, 300);
        string? fingerprint = null;
        string build = "", loaderState = "";
        DesktopDeployment? deployment = null;
        if (approveDesktop != null)
        {
            if (retry) throw new InvalidOperationException("Desktop launch requires a fresh review.");
            options.Allow("exe", "session-dir", "game-id", "storage-root", "wait-for-render");
        }
        List<string>? details = approveDesktop == null ? null : new();
        Identity? target = null;
        if (retry)
        {
            string previous = Absolute("retry-session-dir");
            var view = await ReadStatus(previous, null);
            target = ShowStatus(view);
            preferences.Field("First failure", Display(view.GetValueOrDefault("failure_kind", "unspecified")));
            if (!Guid.TryParseExact(target.Run, "D", out _) ||
                !string.Equals(target.Path, exe, StringComparison.OrdinalIgnoreCase) ||
                view["owned_process"] != "true" || !HasProviderOwnership(view) || view["state"] is not ("failed" or "stopped") ||
                view["cleanup_complete"] != "true" ||
                !(view.GetValueOrDefault("deployment_restored") == "true" ||
                  view.GetValueOrDefault("prepared_mode") == "true" && view.GetValueOrDefault("deployment_restored") == "not_applicable") ||
                !(view["process_identity"] is "exited" or "creation_time_mismatch" || target.Pid == "0" && target.Ticks == "0"))
                throw new InvalidOperationException("Select the same executable and an exited owned session with confirmed cleanup and restoration.");
        }
        else
        {
            if (options.Has("retry-session-dir"))
                throw new ArgumentException("Use retry-launch to select a previous session.");
            preferences.Field("Executable", exe);
            fingerprint = await Inspect(exe, details, approveDesktop == null ? null :
                (hash, loader) => (build, loaderState) = (hash, loader));
            if (fingerprint == null)
            {
                const string message = "Launch requires a complete Mono candidate inspection.";
                if (details == null) throw new InvalidOperationException(message);
                var reason = details.Find(line => line.StartsWith("Adapter route: ", StringComparison.Ordinal));
                var remedy = details.Find(line => line.StartsWith("Next step: ", StringComparison.Ordinal));
                throw new LaunchPreflightRefusal($"{reason ?? message} {remedy ?? "Check the selected x64 Unity player and its files."}");
            }
            if (options.Has("expected-adapter-sha256") &&
                !fingerprint.Equals(options.Required("expected-adapter-sha256"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Adapter inputs changed. Review the selected player.");
        }
        preferences.Field("New session", next);
        if (approveDesktop != null)
        {
            try { deployment = DesktopDeployment.Resolve(loaderState, AppContext.BaseDirectory); }
            catch (IOException e) { throw new LaunchPreflightRefusal(e.Message); }
            prepared = deployment == null;
            arguments = [.. arguments, .. (deployment?.Arguments(exe) ?? ["--prepared", "true"])];
            if (deployment != null)
            {
                details!.Add("Game folder: " + Path.GetDirectoryName(exe));
                details.Add("Temporary payload: " + deployment.Payload);
                details.Add("Deployment script: " + deployment.Script);
            }
        }
        else if (prepared) Console.WriteLine("Prepared player. No deployment requested.");
        else
        {
            preferences.Field("Game root", Absolute("game-root"));
            preferences.Field("Payload", Absolute("distribution-root"));
            preferences.Field("Deploy script", Absolute("deployment-script"));
        }
        foreach (var key in new[] { "storage-root", "session-config" })
            if (options.Has(key)) preferences.Field(key, Absolute(key));
        foreach (var path in options.All("replace-path"))
            preferences.Field("Replace", Display(path));
        if (options.Boolean("snapshot-camera", false))
            Console.WriteLine("Records the first selected camera subtree, including private object names, in the session directory.");
        Console.WriteLine($"Starting a new process with {options.All("game-arg").Count()} supplied game arguments. Review the command before continuing.");
        string confirmation = target == null ? "LAUNCH " + Path.GetFileName(exe) : "RETRY " + target.Run;
        if (provider != null)
        {
            preferences.Field("Provider executable", provider.Path, "Trusted cooperative launcher executable");
            preferences.Field("Provider SHA256", provider.Digest);
            preferences.Field("Selected player", exe);
            Console.WriteLine("The provider starts first. The controller owns a player only after it verifies the handoff and injector heartbeat.");
            confirmation = target == null
                ? $"LAUNCH VIA {Path.GetFileName(provider.Path)} {Path.GetFileName(exe)}"
                : $"RETRY VIA {Path.GetFileName(provider.Path)} {target.Run}";
        }
        bool approved;
        DesktopLaunchApproval? desktopApproval = null;
        if (approveDesktop == null)
        {
            bool outerMenu = options.Boolean("outer-wilds-quick-settings", false);
            if (outerMenu || options.Boolean("firewatch-quick-settings", false))
            {
                Console.WriteLine(outerMenu
                    ? "Outer Wilds Quick Settings uses the paired Unity Input System gamepad. Navigate with the right stick."
                    : "Firewatch Quick Settings uses paired Rewired input. Aim with the right controller.");
                Console.WriteLine("Click the right stick to toggle and pull the right trigger to select. Paired gameplay input stays neutral until close and release. Save Profile writes acknowledged changes to the stored game profile.");
            }
            Console.WriteLine($"Type {confirmation} to launch once. Enter cancels.");
            approved = Console.ReadLine() == confirmation;
        }
        else approved = (desktopApproval = approveDesktop(exe, build, details!, deployment)) != null;
        if (!approved)
        {
            Console.WriteLine("Cancelled. No launch requested.");
            return 2;
        }
        // The controller repeats the build check before creating the session or deploying.
        if (target != null)
        {
            await ReadStatus(Absolute("retry-session-dir"), target);
            arguments = [.. arguments, "--retry-run-id", target.Run];
        }
        else if (!options.Has("expected-adapter-sha256"))
            arguments = [.. arguments, "--expected-adapter-sha256", fingerprint!];
        if (desktopApproval is { } review)
        {
            arguments = [.. arguments, "--expected-profile-sha256", review.ProfileDigest];
            if (review.QuickSettings is { } menu)
            {
                if (options.Has("session-config") || options.Has("provider-exe") || options.Has("game-preset") ||
                    options.Has("steam-app-id") || options.Has("firewatch-quick-settings") || options.Has("outer-wilds-quick-settings") ||
                    menu != QuickSettingsTarget.Match(exe, build, options.Required("game-id")))
                    throw new InvalidOperationException("The selected launch is ineligible for Quick Settings.");
                arguments = [.. arguments, .. menu.Arguments()];
            }
        }
        var (exit, text) = provider == null
            ? await Query(timeout + 20, ["launch", .. arguments])
            : await QueryProviderLaunch(provider, timeout, arguments);
        var result = FlatYaml.Parse(text);
        if (provider != null && exit == 130)
        {
            Console.WriteLine("Provider launch cancelled. Check session status for handoff ownership and cleanup.");
            return 130;
        }
        if (result.TryGetValue("error", out var error))
        {
            if (exit == 2 && result.Count == 1) throw new ControllerLaunchRefusal(error);
            throw new IOException(error);
        }
        if (!Guid.TryParseExact(result.GetValueOrDefault("run_id"), "D", out _) ||
            !string.Equals(result["executable"], exe, StringComparison.OrdinalIgnoreCase) ||
            result.GetValueOrDefault("retry_of_run_id") != target?.Run ||
            (target != null && result["run_id"] == target.Run) ||
            (target == null && result.GetValueOrDefault("adapter_inputs_sha256") != fingerprint) ||
            (desktopApproval != null && (result.GetValueOrDefault("launch_profile_sha256") != desktopApproval.ProfileDigest ||
                result.GetValueOrDefault("prepared_mode") != (prepared ? "true" : "false"))) ||
            (desktopApproval?.QuickSettings is { } approvedMenu &&
                (result.GetValueOrDefault(approvedMenu.Receipt) != "true" || result.GetValueOrDefault("requested_game_preset") != approvedMenu.Preset)) ||
            (provider != null && (!provider.Matches(result) || (exit == 0 && !HasProviderOwnership(result)))))
            throw new IOException("Unconfirmed launch identity. Inspect the new session before another attempt.");
        Console.WriteLine("New launch result");
        if (approveDesktop == null) ShowStatus(result);
        if (exit == 4) Console.WriteLine("Readiness timed out. The new process may still be running. Check its session before retrying.");
        if (provider != null && exit == 4 &&
            HasProviderOwnership(result) && result.GetValueOrDefault("engine_ready") == "true")
            Console.WriteLine("The player handoff completed. Requested readiness remains pending.");
        return exit;
    }

    [STAThread]
    static async Task<int> Main(string[] args)
    {
#if WINDOWS
        if (args.Length == 0 || args is ["desktop"]) return ShowDesktopLibrary();
#endif
        bool managing = args.FirstOrDefault() == "preferences";
        try
        {
            if (managing)
            {
                DisplayPreferences.Manage(args);
                return 0;
            }
            preferences = DisplayPreferences.Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or JsonException or ArgumentException)
        {
            Console.Error.WriteLine($"Preferences unavailable. {Display(e.Message)}");
            if (managing) return 2;
            Console.Error.WriteLine("Using built-in display defaults.");
        }
        bool profile = args.FirstOrDefault() is "review-profile" or "edit-profile" or "import-profile" or "convert-uevr-profile"
            or "review-components" or "revoke-component" or "request-lua-component" or "select-object";
        bool launch = args.FirstOrDefault() is "launch" or "retry-launch";
        bool wait = args.FirstOrDefault() == "wait-session";
        if (args.FirstOrDefault() == "command-console") return await RunCommandConsole(args[1..]);
        if (!wait && !profile && !launch && (args.Length != 2 || args[0] is not ("inspect" or "session" or "disable" or "stop") || !Path.IsPathFullyQualified(args[1])))
        {
            Console.WriteLine("UGEVR.Frontend inspect <absolute game.exe> | session|disable|stop <absolute session directory>");
            Console.WriteLine("UGEVR.Frontend command-console <absolute session directory> [--metadata [panel-placement|all] | --startup <absolute YAML file>]");
            Console.WriteLine("UGEVR.Frontend wait-session --session-dir PATH --exe PATH [--expected-run-id GUID] [--process-id PID --process-start-utc-ticks TICKS] [--wait-for-render true|false] [--timeout-seconds 1..300]");
            Console.WriteLine("UGEVR.Frontend select-object --snapshot PATH --storage-root PATH --game-id ID --build-sha256 HASH --expected-revision N [--filter TEXT]");
            Console.WriteLine("UGEVR.Frontend import-profile --storage-root PATH --game-id ID --build-sha256 HASH --archive PATH.zip [--keep-shared KEY[,KEY]]");
            Console.WriteLine("UGEVR.Frontend review-components --storage-root PATH --game-id ID --build-sha256 HASH --archive PATH.zip [--select native|managed|lua]");
            Console.WriteLine("UGEVR.Frontend revoke-component --storage-root PATH --game-id ID --archive PATH.zip --component native|managed|lua");
            Console.WriteLine("UGEVR.Frontend request-lua-component --storage-root PATH --game-id ID --build-sha256 HASH --profile-id GUID --archive PATH.zip --host-id HASH");
            Console.WriteLine("UGEVR.Frontend convert-uevr-profile --uevr-config PATH.txt --game-id ID --build-sha256 HASH --profile-id GUID --archive PATH.zip");
            Console.WriteLine("UGEVR.Frontend edit-profile --storage-root PATH --game-id ID --scope personal|global [--setting KEY --value VALUE | [--setting KEY] --reset true]");
            Console.WriteLine("UGEVR.Frontend review-profile --session-dir PATH --game-id ID --storage-root PATH [--session-config PATH]");
            Console.WriteLine("UGEVR.Frontend launch --session-dir NEW --exe PATH <explicit launch options>");
            Console.WriteLine("UGEVR.Frontend launch --prepared true --provider-exe PATH --session-dir NEW --exe PLAYER");
            Console.WriteLine("UGEVR.Frontend retry-launch --retry-session-dir OLD --session-dir NEW --exe PATH <explicit launch options>");
            Console.WriteLine("UGEVR.Frontend preferences show | reset | save compact|spacious short|expanded");
            return 2;
        }
        var history = new CallbackHistory();
        Identity? selected = null;
        string? firstError = null;
        int result;
        do
        {
            try
            {
                if (args[0] == "select-object") return await SelectObject(args[1..]);
                if (args[0] == "import-profile") return await ImportProfile(args[1..]);
                if (args[0] == "review-components") return await ReviewComponents(args[1..]);
                if (args[0] == "revoke-component") return await RevokeComponent(args[1..]);
                if (args[0] == "request-lua-component") return await RequestLuaComponent(args[1..]);
                if (args[0] == "convert-uevr-profile") return await ConvertUevrProfile(args[1..]);
                if (profile) return args[0] == "edit-profile" ? EditProfile(args[1..]) : await ReviewProfile(args[1..]);
                if (launch) return await Launch(args[1..], args[0] == "retry-launch");
                if (wait)
                {
                    var selection = await WaitForSelection(args, history);
                    if (selection.Exit != 0) return selection.Exit;
                    selected = selection.Target;
                    args = ["session", selection.Directory];
                    wait = false;
                }
                else
                {
                    Console.WriteLine($"UGEVR   {Display(args[1])}");
                    if (args[0] is "disable" or "stop") return await Recover(args[1], args[0] == "stop");
                    if (args[0] == "inspect") await Inspect(args[1]);
                    else selected = ShowStatus(await ReadStatus(args[1], selected), history);
                }
                result = 0;
            }
            catch (Exception e) when (e is IOException or FormatException or JsonException or KeyNotFoundException or ArgumentException
                or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                if (profile)
                {
                    Console.WriteLine($"Profile review unconfirmed. {Display(e.Message)}");
                    return 2;
                }
                if (launch)
                {
                    var operation = args[0] == "launch" ? "Launch" : "Retry";
                    Console.WriteLine($"{operation} unconfirmed. {Display(e.Message)}");
                    return 2;
                }
                if (wait)
                {
                    Console.WriteLine($"Session selection failed. {Display(e.Message)}");
                    return 2;
                }
                if (args[0] is "disable" or "stop")
                {
                    Console.WriteLine($"{(args[0] == "stop" ? "Stop" : "Disable")} unconfirmed. {Display(e.Message)}");
                    return 2;
                }
                history.Clear();
                firstError ??= Display(e.Message);
                Console.WriteLine($"Read failed   {Display(e.Message)}");
                result = 2;
            }
            if (firstError != null) Console.WriteLine($"First refusal {firstError}");
            Console.WriteLine("R refreshes this read-only view. Enter exits.");
        } while (string.Equals(Console.ReadLine(), "r", StringComparison.OrdinalIgnoreCase));
        return result;
    }
}
