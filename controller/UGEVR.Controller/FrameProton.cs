using System.Diagnostics;
using System.Globalization;

namespace UGEVR.Controller;

internal static partial class Program
{
    static string SteamTool(Options o, string common, string option, string pattern, string file)
    {
        if (o.Has(option))
        {
            string path = Path.GetFullPath(o.Required(option));
            if (!File.Exists(Path.Join(path, file))) throw new IOException($"Missing {file} under {path}.");
            return path;
        }
        var matches = Directory.EnumerateDirectories(common, pattern)
            .Where(dir => File.Exists(Path.Join(dir, file))).ToArray();
        // Frame also installs the x86 sniper runtime for older games.
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
            System.Runtime.InteropServices.Architecture.Arm64)
        {
            var native = matches.Where(dir => option == "runtime"
                ? dir.EndsWith("-arm64", StringComparison.OrdinalIgnoreCase)
                : Directory.Exists(Path.Join(dir, "files/bin-arm64"))).ToArray();
            // Never silently launch an x86 tool when ARM64 discovery fails.
            matches = native;
        }
        if (matches.Length != 1)
            throw new IOException($"Select the installed Frame version with --{option} DIR (expected {file}).");
        return matches[0];
    }

    internal static string ProtonOverrides(string? current)
    {
        var groups = new List<string>();
        foreach (string group in (current ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = group.IndexOf('=');
            if (equals < 0) throw new ArgumentException("Malformed WINEDLLOVERRIDES.");
            var keep = group[..equals].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(n => !n.TrimStart('*').Equals("winhttp", StringComparison.OrdinalIgnoreCase)
                         && !n.TrimStart('*').Equals("winhttp.dll", StringComparison.OrdinalIgnoreCase));
            string names = string.Join(',', keep);
            if (names.Length != 0) groups.Add(names + group[equals..]);
        }
        groups.Add("winhttp=n,b");
        return string.Join(';', groups);
    }

    internal static ProcessStartInfo ProtonStart(Options o, string exe, string appId, string compat,
        string directory, Dictionary<string, string> session)
    {
        // Proton owns pfx beneath STEAM_COMPAT_DATA_PATH. Check that root and
        // its ancestors, leaving Wine's drive mappings inside the prefix alone.
        string prefix = Path.Join(compat, "pfx");
        ProfileStore.CheckPath(prefix);
        if (File.Exists(prefix))
            throw new IOException("Expected a directory for the Proton prefix.");

        string steam = o.Has("steam-root") ? Path.GetFullPath(o.Required("steam-root"))
            : Environment.GetEnvironmentVariable("STEAM_COMPAT_CLIENT_INSTALL_PATH")
                ?? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/Steam");
        string common = Path.Join(steam, "steamapps/common");
        string proton = SteamTool(o, common, "proton", "Proton*", "proton");
        string runtime = SteamTool(o, common, "runtime", "SteamLinuxRuntime*", "_v2-entry-point");
        string game = Path.GetDirectoryName(exe)!;
        var start = new ProcessStartInfo(Path.Join(runtime, "_v2-entry-point"))
        {
            UseShellExecute = false, WorkingDirectory = game,
            ArgumentList = { "--verb=waitforexitandrun", "--", Path.Join(proton, "proton"), "waitforexitandrun",
                             exe, "-force-d3d11", "-ugevrRuntimePacing", "-logFile", WinePath(directory) + @"\player.log" }
        };
        var env = start.Environment;
        // Gamescope reserves :0 for the Steam client in multi-Xwayland mode.
        if (env.TryGetValue("STEAM_MULTIPLE_XWAYLANDS", out var multiple) && multiple == "1" &&
            (!env.TryGetValue("DISPLAY", out var display) || display == ":0") && File.Exists("/tmp/.X11-unix/X1"))
            env["DISPLAY"] = ":1";
        foreach (var key in env.Keys.Where(k => k.StartsWith("UGEVR_", StringComparison.OrdinalIgnoreCase)).ToArray())
            env.Remove(key);
        env.Remove("WINEPREFIX");
        env.Remove("DOORSTOP_DISABLE");
        env.Remove("PROTON_USE_WINED3D");
        env["SteamAppId"] = env["SteamGameId"] = env["STEAM_COMPAT_APP_ID"] = appId;
        env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steam;
        env["STEAM_COMPAT_DATA_PATH"] = compat;
        env["STEAM_COMPAT_INSTALL_PATH"] = game;
        env["STEAM_COMPAT_TOOL_PATHS"] = proton + ":" + runtime;
        AppendMount(start, Path.GetDirectoryName(compat)!);
        env["STEAM_COMPAT_SHADER_PATH"] = Path.Join(compat, "shadercache");
        env["WINEDLLOVERRIDES"] = ProtonOverrides(Environment.GetEnvironmentVariable("WINEDLLOVERRIDES"));
        string selected = FrameRuntime(o);
        if (session.GetValueOrDefault("requested_runtime", "openvr") != selected)
            throw new InvalidOperationException("Frame session and launch runtime disagree.");
        env["UGEVR_FRAME_STANDALONE"] = "1";
        env["UGEVR_FRAME_RUNTIME"] = selected;
        env["UGEVR_SESSION_DIRECTORY"] = WinePath(directory);
        if (selected == "openxr")
        {
            string loader = Path.GetFullPath(o.Required("openxr-loader"));
            RejectReparsePoints(loader);
            if (!File.Exists(loader) || !Path.GetFileName(loader).Equals("openxr_loader.dll", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Expected a trusted Windows x64 openxr_loader.dll.");
            ApplyFrameOpenXr(start, loader, session["run_id"]);
        }
        else
        {
            env["UGEVR_SESSION_ID"] = session["run_id"];
            ApplyInjectorSettings(start, session);
        }
        return start;
    }

    static void AppendMount(ProcessStartInfo start, string directory)
    {
        string root = Path.GetPathRoot(directory) ?? "";
        if (directory.Length <= root.Length || directory.AsSpan(root.Length).Contains(':') || directory.Any(char.IsControl))
            throw new ArgumentException("Expected a non-root Steam runtime mount without separators.");
        var env = start.Environment;
        env.TryGetValue("STEAM_COMPAT_MOUNTS", out var mounts);
        env["STEAM_COMPAT_MOUNTS"] = string.IsNullOrEmpty(mounts) ? directory : mounts + ":" + directory;
    }

    internal static void ApplyFrameOpenXr(ProcessStartInfo start, string loader, string runId)
    {
        string wineLoader = WinePath(loader);
        var env = start.Environment;
        // Use a Linux mount for the container and one Windows path argument
        // for the loader. Preserve XR_RUNTIME_JSON for the native runtime.
        AppendMount(start, loader[..loader.LastIndexOf('/')]);
        // Heartbeats only. Never expose an OpenVR command session to OpenXR.
        env["UGEVR_FRAME_OPENXR_ID"] = runId;
        start.ArgumentList.Add("-ugevrOpenXR");
        start.ArgumentList.Add(wineLoader);
    }

    static string WinePath(string path)
    {
        if (!path.StartsWith('/') || path.Contains(':') || path.Contains('\\') || path.Any(char.IsControl))
            throw new ArgumentException("Use an absolute SteamOS workspace path representable on Wine's Z: drive.");
        return @"Z:" + path.Replace('/', '\\');
    }

    // A Wine process ID is not a host PID. Bind to the first reporting player
    // within the fresh run directory, and leave process ownership to Proton.
    internal static ulong FramePairs(Dictionary<string, string> status, Dictionary<string, string> session,
        DateTime modified)
    {
        var age = DateTime.UtcNow - modified;
        if (age.TotalSeconds is < -1 or > 10) return 0;
        var expected = session.GetValueOrDefault("requested_runtime", "openvr");
        if (expected is not ("openvr" or "openxr") || status.GetValueOrDefault("runtime") != expected)
            throw new FormatException($"Frame expected {expected} but the injector reported {status.GetValueOrDefault("runtime", "no runtime")}.");
        if (status.GetValueOrDefault("schema_version") != "1" ||
            status.GetValueOrDefault("run_id") != session["run_id"] ||
            !int.TryParse(status.GetValueOrDefault("process_id"), out int pid) || pid <= 0 ||
            (session.TryGetValue("process_id", out string? previous) && previous != status["process_id"]))
            throw new FormatException("Unexpected Frame injector identity.");
        session["process_id"] = status["process_id"];
        if (status.GetValueOrDefault("initialization_error") is { Length: > 0 } error)
            throw new InvalidOperationException(error);
        if (status.GetValueOrDefault("engine_ready") != "true" || status.GetValueOrDefault("runtime_ready") != "true" ||
            status.GetValueOrDefault("rendering_active") != "true") return 0;
        CheckEyeTarget(status, session);
        if (!ulong.TryParse(status.GetValueOrDefault("submitted_pairs"), NumberStyles.None, CultureInfo.InvariantCulture, out var pairs))
            throw new FormatException("Invalid stereo pair count.");
        return pairs;
    }

    internal static async Task<int> MonitorFrame(ProcessStartInfo start, string directory, Dictionary<string, string> session)
    {
        string runtime = session.GetValueOrDefault("requested_runtime") == "openxr" ? "OpenXR" : "OpenVR";
        string path = Path.Join(directory, "injector-status.yaml");
        using var process = Process.Start(start) ?? throw new IOException("The Steam runtime did not start.");
        var exit = process.WaitForExitAsync();
        bool rendered = false, failed = false;
        while (true)
        {
            bool done = exit.IsCompleted;
            if (!failed && File.Exists(path))
            {
                try
                {
                    var status = FlatYaml.ReadHeartbeat(path, out var modified);
                    ulong pairs = FramePairs(status, session, modified);
                    if (!rendered && pairs > 0)
                    {
                        Console.WriteLine($"{runtime} stereo pairs submitted: {pairs} at {session["eye_width"]}x{session["eye_height"]} per eye.");
                        rendered = true;
                    }
                }
                catch (Exception e) when (e is FormatException or InvalidOperationException or IOException)
                {
                    Console.Error.WriteLine(e.Message);
                    failed = true;
                }
            }
            if (done) break;
            await Task.WhenAny(exit, Task.Delay(250));
        }
        await exit;
        if (!rendered) Console.Error.WriteLine($"No active {runtime} stereo submission observed. Check {directory}/player.log and SteamVR.");
        return process.ExitCode != 0 ? process.ExitCode : rendered && !failed ? 0 : 3;
    }
}
