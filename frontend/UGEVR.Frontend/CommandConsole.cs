using System.Globalization;
using System.Text;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    const string Tilt = "Tracking_RetainGamePitchAndRoll";
    const string TiltHelp = "Retain the game's pitch and roll in stereo. Set the previous value to undo.";
    const string PlacementHelp = "Choose fixed or head-follow for the next controlled panel opened with the session default.";
    enum ConsoleAction { Status, GetTilt, SetTilt, GetPlacement, SetPlacement, Help, Quit }
    enum StartupPhase { Selected, RenderingReady }
    readonly record struct ConsoleCommand(ConsoleAction Action, string? Value = null);
    readonly record struct StartupCommand(StartupPhase Phase, int Line, ConsoleCommand Command);

    static ConsoleCommand ParseConsoleCommand(string line) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) switch
    {
        ["status"] => new(ConsoleAction.Status),
        ["get", "retain-game-tilt"] => new(ConsoleAction.GetTilt),
        ["set", "retain-game-tilt", var value] when value is "true" or "false" => new(ConsoleAction.SetTilt, value),
        ["set", "retain-game-tilt", ..] => throw new FormatException("Expected set retain-game-tilt true|false."),
        ["get", "panel-placement"] => new(ConsoleAction.GetPlacement),
        ["set", "panel-placement", var value] => new(ConsoleAction.SetPlacement,
            Ugevr.PanelPlacementSettings.FormatDefault(Ugevr.PanelPlacementSettings.ParseDefault(value))),
        ["set", "panel-placement", ..] => throw new FormatException("Expected set panel-placement fixed|head-follow."),
        ["help"] => new(ConsoleAction.Help),
        ["quit"] => new(ConsoleAction.Quit),
        _ => throw new FormatException("Unsupported command. Type help for available commands.")
    };

    static (string Syntax, string Help) Describe(ConsoleAction action) => action switch
    {
        ConsoleAction.Status => ("status", "Show session, command state and availability."),
        ConsoleAction.GetTilt => ("get retain-game-tilt", "Read the selected session's Boolean setting."),
        ConsoleAction.SetTilt => ("set retain-game-tilt true|false", TiltHelp),
        ConsoleAction.GetPlacement => ("get panel-placement", "Read the selected session's applied default."),
        ConsoleAction.SetPlacement => ("set panel-placement fixed|head-follow", PlacementHelp),
        ConsoleAction.Help => ("help", "List commands."),
        ConsoleAction.Quit => ("quit", "Exit."),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    static void ShowConsoleHelp()
    {
        foreach (var action in Enum.GetValues<ConsoleAction>())
        {
            var (syntax, help) = Describe(action);
            Console.WriteLine($"{syntax}   {help}");
        }
        Console.WriteLine("Run command-console with --metadata [panel-placement|all] to export YAML.");
    }

    static bool StartupAllowed(ConsoleAction action, StartupPhase phase) => action switch
    {
        ConsoleAction.Help or ConsoleAction.Quit => false,
        ConsoleAction.SetTilt or ConsoleAction.SetPlacement => phase == StartupPhase.RenderingReady,
        _ => true
    };

    static void ExportCommands(Dictionary<string, string> view)
    {
        var actions = Enum.GetValues<ConsoleAction>();
        var fields = new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["provider"] = "ugevr-session",
            ["command_count"] = actions.Length.ToString(CultureInfo.InvariantCulture)
        };
        var tilt = CurrentTilt(view);
        var placement = CurrentPlacement(view);
        for (int i = 0; i < actions.Length; ++i)
        {
            var action = actions[i];
            var (syntax, help) = Describe(action);
            var prefix = $"command_{i}_";
            fields[prefix + "syntax"] = syntax;
            fields[prefix + "help"] = help;
            bool write = action is ConsoleAction.SetTilt or ConsoleAction.SetPlacement;
            bool interactiveOnly = action is ConsoleAction.Help or ConsoleAction.Quit;
            fields[prefix + "startup_phases"] = StartupAllowed(action, StartupPhase.Selected)
                ? "session-selected,rendering-ready"
                : StartupAllowed(action, StartupPhase.RenderingReady) ? "rendering-ready" : "none";
            if (interactiveOnly || action == ConsoleAction.Status)
            {
                fields[prefix + "type"] = "command";
                fields[prefix + "available"] = "true";
                continue;
            }
            bool panel = action is ConsoleAction.GetPlacement or ConsoleAction.SetPlacement;
            string? current = panel ? placement : tilt;
            fields[prefix + "setting"] = panel ? "panel-placement" : "retain-game-tilt";
            fields[prefix + "type"] = panel ? "enum" : "boolean";
            fields[prefix + "current_value"] = current ?? "unavailable";
            bool available = write ? SettingWritable(view, current) : current != null;
            fields[prefix + "available"] = available ? "true" : "false";
        }
        FlatYaml.Print(fields);
    }

    static StartupCommand[] ReadConsoleStartup(string path)
    {
        using var file = File.OpenRead(path);
        byte[] buffer = new byte[8193];
        int count = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (count == buffer.Length) throw new FormatException("Startup file exceeds 8192 bytes.");
        var source = new UTF8Encoding(false, true).GetString(buffer, 0, count);
        using var reader = new StringReader(source.TrimStart('\uFEFF'));
        var entries = new List<StartupCommand>();
        StartupPhase? phase = null;
        for (int number = 1; reader.ReadLine() is string line; number++)
        {
            try
            {
                if (line.Length > 256) throw new FormatException("Startup line exceeds 256 characters.");
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                if (line == "session-selected:" && phase == null)
                    phase = StartupPhase.Selected;
                else if (line == "rendering-ready:" && phase != StartupPhase.RenderingReady)
                    phase = StartupPhase.RenderingReady;
                else if (phase != null && line.StartsWith("  - ", StringComparison.Ordinal))
                {
                    var command = ParseConsoleCommand(line[4..]);
                    if (!StartupAllowed(command.Action, phase.Value))
                        throw new FormatException("Command is unavailable in this startup phase.");
                    if (entries.Count == 16) throw new FormatException("Startup file exceeds 16 commands.");
                    entries.Add(new(phase.Value, number, command));
                }
                else throw new FormatException("Expected an ordered phase heading or a two-space-indented command.");
            }
            catch (FormatException e) { throw new FormatException($"Startup line {number}: {e.Message}"); }
        }
        if (entries.Count == 0) throw new FormatException("Startup file contains no commands.");
        return entries.ToArray();
    }

    static string? CurrentTilt(Dictionary<string, string> view)
    {
        if (!view.ContainsKey("profile_game_id") || view["injector_status"] != "fresh" ||
            MatchProcess(Identify(view), view["process_alive"]) != "matched" ||
            view["acknowledged_revision"] != view["last_command_revision"])
            return null;
        var value = view.GetValueOrDefault(view.ContainsKey("tracking_revision") ? "live_" + Tilt : Tilt);
        return value is "true" or "false" ? value : null;
    }

    static bool SettingWritable(Dictionary<string, string> view, string? current) =>
        current != null && view["owned_process"] == "true" && view["state"] == "active" &&
        view["engine_ready"] == "true" && view["runtime_ready"] == "true" && view["rendering_active"] == "true";

    static string? CurrentPlacement(Dictionary<string, string> view)
    {
        if (!HasProviderOwnership(view) || view["injector_status"] != "fresh" ||
            MatchProcess(Identify(view), view["process_alive"]) != "matched" ||
            view["acknowledged_revision"] != view["last_command_revision"])
            return null;
        return view.GetValueOrDefault("panel_placement") is string value
            ? Ugevr.PanelPlacementSettings.FormatDefault(Ugevr.PanelPlacementSettings.ParseDefault(value))
            : null;
    }

    static bool ConsoleRenderingReady(Dictionary<string, string> view) =>
        view["state"] == "active" && view["engine_ready"] == "true" &&
        view["runtime_ready"] == "true" && view["rendering_active"] == "true" &&
        ulong.TryParse(view.GetValueOrDefault("submitted_pairs"), out var pairs) && pairs > 0;

    static async Task<int> ExecuteConsoleCommand(string directory, Identity selected, ConsoleCommand command,
        bool confirm, StartupPhase? phase = null)
    {
        var view = await ReadStatus(directory, selected);
        bool placement = command.Action is ConsoleAction.GetPlacement or ConsoleAction.SetPlacement;
        var setting = placement ? "panel-placement" : "retain-game-tilt";
        var settingLabel = placement ? "Panel placement" : "Tilt";
        var current = placement ? CurrentPlacement(view) : CurrentTilt(view);
        bool writable = SettingWritable(view, current);
        if (phase == StartupPhase.RenderingReady)
        {
            RequireActive(view, "Startup rendering-ready phase");
            if (!ConsoleRenderingReady(view))
                throw new IOException("The selected session has not reached rendering readiness.");
        }
        if (command.Action == ConsoleAction.Status)
        {
            ShowStatus(view);
            Console.WriteLine($"retain-game-tilt   read {(current == null ? "unavailable" : "available")}, set {(writable ? "available" : "unavailable")}");
            var panelDefault = CurrentPlacement(view);
            Console.WriteLine($"panel-placement   read {(panelDefault == null ? "unavailable" : "available")}, set {(SettingWritable(view, panelDefault) ? "available" : "unavailable")}");
            return 0;
        }
        if (current == null) throw new IOException(placement
            ? "Panel placement unavailable. A fresh matching session with placement support and no pending command is required."
            : "Tilt value unavailable. A fresh matching profile session with no pending command is required.");
        Console.WriteLine($"{setting} = {current}");
        if (command.Action is ConsoleAction.GetTilt or ConsoleAction.GetPlacement) return 0;
        if (!writable) throw new IOException($"{settingLabel} changes require an active owned session with rendering ready.");
        if (current == command.Value)
        {
            Console.WriteLine("Setting already has the requested value.");
            return 0;
        }
        long prior = RequireActive(view, settingLabel + " change");
        var revision = prior.ToString(CultureInfo.InvariantCulture);
        Console.WriteLine($"Run {selected.Run}, revision {revision}: set {setting} {command.Value}. Undo with set {setting} {current}.");
        if (confirm)
        {
            var phrase = $"SET {selected.Run} {revision} {command.Value}";
            Console.WriteLine($"Type {phrase} to apply. Enter cancels.");
            if (Console.ReadLine() != phrase) throw new IOException("Change cancelled.");
            var latest = await ReadStatus(directory, selected);
            var latestValue = placement ? CurrentPlacement(latest) : CurrentTilt(latest);
            if (!SettingWritable(latest, latestValue) || latestValue != current ||
                latest["acknowledged_revision"] != revision)
                throw new IOException("Setting or availability changed during confirmation. Review current status.");
        }
        var (exit, output) = await Query("configure", "--session-dir", directory, "--enabled", "true",
            "--" + setting, command.Value!, "--expected-run-id", selected.Run,
            "--expected-command-revision", revision, "--timeout-seconds", "5");
        var response = FlatYaml.Parse(output);
        if (response.TryGetValue("error", out var error)) throw new IOException(error);
        var requested = (prior + 1).ToString(CultureInfo.InvariantCulture);
        if (Identify(response) != selected || response.GetValueOrDefault("requested_revision") != requested)
            throw new IOException("Mismatched command receipt. Inspect session status.");
        if (exit == 0 && response.GetValueOrDefault("operation_result") == "acknowledged" &&
            response.GetValueOrDefault("injector_status") == "fresh" &&
            response.GetValueOrDefault("acknowledged_revision") == requested &&
            (placement ? response.GetValueOrDefault("panel_placement") == command.Value :
                response.GetValueOrDefault("tracking_revision") == requested &&
                response.GetValueOrDefault("live_" + Tilt) == command.Value))
        {
            Console.WriteLine($"{settingLabel} change acknowledged at revision {requested}.");
            return 0;
        }
        Console.WriteLine($"{settingLabel} revision {requested}: {Display(response.GetValueOrDefault("operation_result", "unconfirmed"))}. Inspect session status before retrying.");
        return exit == 4 ? 4 : 2;
    }

    static bool IsConsoleFailure(Exception error) => error is IOException or FormatException or ArgumentException
        or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    static async Task<int> RunCommandConsole(string[] args)
    {
        try
        {
            if (args is not ([_] or [_, "--metadata"] or [_, "--metadata", "panel-placement" or "all"] or [_, "--startup", _]) ||
                !Path.IsPathFullyQualified(args[0]) ||
                (args is [_, "--startup", var path] && !Path.IsPathFullyQualified(path)))
                throw new ArgumentException("Usage: command-console <absolute session directory> [--metadata [panel-placement|all] | --startup <absolute YAML file>]");
            var startup = args is [_, "--startup", var script] ? ReadConsoleStartup(script) : [];
            var directory = args[0];
            var initial = await ReadStatus(directory, null);
            var selected = Identify(initial);
            if (args.Length >= 2 && args[1] == "--metadata")
            {
                if (args is [_, _, "all"])
                {
                    ExportCommands(initial);
                    return 0;
                }
                bool placement = args.Length == 3;
                var setting = placement ? "panel-placement" : "retain-game-tilt";
                var current = placement ? CurrentPlacement(initial) : CurrentTilt(initial);
                FlatYaml.Print(new Dictionary<string, string>
                {
                    ["schema_version"] = "1", ["provider"] = "ugevr-session",
                    ["setting"] = setting, ["type"] = placement ? "enum" : "boolean", ["help"] = placement ? PlacementHelp : TiltHelp,
                    ["status_command"] = Describe(ConsoleAction.Status).Syntax,
                    ["query_command"] = Describe(placement ? ConsoleAction.GetPlacement : ConsoleAction.GetTilt).Syntax,
                    ["set_command"] = Describe(placement ? ConsoleAction.SetPlacement : ConsoleAction.SetTilt).Syntax,
                    ["set_phase"] = "rendering-ready",
                    ["current_value"] = current ?? "unavailable",
                    ["read_available"] = current != null ? "true" : "false",
                    ["set_available"] = SettingWritable(initial, current) ? "true" : "false"
                });
                return 0;
            }
            bool enteredRenderingPhase = false;
            foreach (var entry in startup)
            {
                string phase = entry.Phase == StartupPhase.Selected ? "session-selected" : "rendering-ready";
                try
                {
                    Console.WriteLine($"Startup {phase}, line {entry.Line}");
                    if (entry.Phase == StartupPhase.RenderingReady && !enteredRenderingPhase)
                    {
                        var view = await ReadStatus(directory, selected);
                        if (!ConsoleRenderingReady(view))
                        {
                            var selection = await WaitForSelection(["wait-session", "--session-dir", directory,
                                "--exe", selected.Path, "--expected-run-id", selected.Run,
                                "--process-id", selected.Pid, "--process-start-utc-ticks", selected.Ticks,
                                "--wait-for-render", "true", "--timeout-seconds", "15"]);
                            if (selection.Exit != 0)
                            {
                                Console.Error.WriteLine($"Startup {phase}, line {entry.Line}: rendering readiness was not confirmed.");
                                return selection.Exit;
                            }
                            if (selection.Target != selected) throw new IOException("Selected session changed.");
                        }
                        enteredRenderingPhase = true;
                    }
                    int result = await ExecuteConsoleCommand(directory, selected, entry.Command, false, entry.Phase);
                    if (result != 0) return result;
                }
                catch (Exception e) when (IsConsoleFailure(e))
                {
                    throw new IOException($"Startup {phase}, line {entry.Line}: {e.Message}");
                }
            }
            Console.WriteLine($"UGEVR session command console for {Display(selected.Run)}. Type help for commands.");
            int exit = 0;
            while (Console.ReadLine() is string line)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (line.Length > 256) throw new FormatException("Command exceeds 256 characters.");
                    var command = ParseConsoleCommand(line);
                    if (command.Action == ConsoleAction.Quit) break;
                    if (command.Action == ConsoleAction.Help) ShowConsoleHelp();
                    else exit = await ExecuteConsoleCommand(directory, selected, command, true);
                }
                catch (Exception e) when (IsConsoleFailure(e))
                {
                    Console.Error.WriteLine(Display(e.Message));
                    exit = 2;
                }
            }
            return exit;
        }
        catch (Exception e) when (IsConsoleFailure(e))
        {
            Console.Error.WriteLine(Display(e.Message));
            return 2;
        }
    }
}
