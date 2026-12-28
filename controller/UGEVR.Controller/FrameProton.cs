using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace UGEVR.Controller;

internal static partial class Program
{
    internal static string ProtonOverrides(string? current) =>
        LinuxProton.ComposeWineDllOverrides(current, LinuxTranslationLayer.None);

    internal static ProcessStartInfo ProtonStart(Options o, string exe, string appId, string compat,
        string directory, Dictionary<string, string> session) =>
        ProtonStart(o, exe, appId, compat, directory, session, hostArchitecture: null, environment: null);

    internal static ProcessStartInfo ProtonStart(Options o, string exe, string appId, string compat,
        string directory, Dictionary<string, string> session, Architecture? hostArchitecture,
        LinuxProtonEnvironment? environment = null)
    {
        // Proton owns pfx beneath STEAM_COMPAT_DATA_PATH. Check that root and
        // its ancestors, leaving Wine's drive mappings inside the prefix alone.
        string prefix = Path.Join(compat, "pfx");
        ProfileStore.CheckPath(prefix);
        if (File.Exists(prefix))
            throw new IOException("Expected a directory for the Proton prefix.");
        var prefixInfo = LinuxProton.InspectCompatPrefix(compat);
        if (prefixInfo.State == "incompatible_win32")
            throw new IOException("32-bit Wine/Proton prefixes (#arch=win32) are unsupported. Recreate a 64-bit prefix.");

        var envProbe = environment ?? LinuxProtonEnvironment.Current(hostArchitecture);
        Architecture hostArch = hostArchitecture ?? envProbe.HostArchitecture;
        var launch = LinuxProton.ParseLaunchOptions(o, hostArch, requireOpenXrLoader: true);

        var (steam, _, _) = LinuxProton.ResolveSteamRoot(o, envProbe, probeStandardPaths: false);
        bool strictX64 = envProbe.IsLinuxHost && hostArch == Architecture.X64;
        var proton = LinuxProton.SelectProton(o, steam, hostArch, strictX64);
        var runtime = LinuxProton.SelectSteamRuntime(o, steam, hostArch, strictX64);
        string game = Path.GetDirectoryName(exe)!;
        var start = new ProcessStartInfo(Path.Join(runtime.Path, "_v2-entry-point"))
        {
            UseShellExecute = false, WorkingDirectory = game,
            ArgumentList = { "--verb=waitforexitandrun", "--", Path.Join(proton.Path, "proton"), "waitforexitandrun",
                             exe, LinuxProton.UnityGraphicsArgument(launch.GraphicsApi), "-ugevrRuntimePacing",
                             "-logFile", WinePath(directory) + @"\player.log" }
        };
        var env = start.Environment;
        if (environment != null)
        {
            env.Clear();
            foreach (var pair in environment.EnvironmentVariables)
                env[pair.Key] = pair.Value;
        }
        // Gamescope reserves :0 for the Steam client in multi-Xwayland mode.
        if (env.TryGetValue("STEAM_MULTIPLE_XWAYLANDS", out var multiple) && multiple == "1" &&
            (!env.TryGetValue("DISPLAY", out var display) || display == ":0") && File.Exists("/tmp/.X11-unix/X1"))
            env["DISPLAY"] = ":1";
        foreach (var key in env.Keys.Where(k => k.StartsWith("UGEVR_", StringComparison.OrdinalIgnoreCase)).ToArray())
            env.Remove(key);
        env.Remove("WINEPREFIX");
        env.Remove("DOORSTOP_DISABLE");
        env.Remove("PROTON_USE_WINED3D");
        env.Remove("PROTON_ENABLE_NVAPI");
        env.Remove("VKD3D_CONFIG");
        env.Remove("STEAM_FEX_TSOENABLED");
        env["SteamAppId"] = env["SteamGameId"] = env["STEAM_COMPAT_APP_ID"] = appId;
        env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steam;
        env["STEAM_COMPAT_DATA_PATH"] = compat;
        env["STEAM_COMPAT_INSTALL_PATH"] = game;
        env["STEAM_COMPAT_TOOL_PATHS"] = proton.Path + ":" + runtime.Path;
        AppendMount(start, Path.GetDirectoryName(compat)!);
        if (!string.Equals(Path.GetDirectoryName(compat), game, StringComparison.Ordinal))
            AppendMount(start, game);
        env["STEAM_COMPAT_SHADER_PATH"] = Path.Join(compat, "shadercache");

        string selected = launch.VrRuntime;
        if (session.GetValueOrDefault("requested_runtime", "openvr") != selected)
            throw new InvalidOperationException("Frame session and launch runtime disagree.");

        string? currentOverrides = environment != null
            ? envProbe.GetEnv("WINEDLLOVERRIDES")
            : Environment.GetEnvironmentVariable("WINEDLLOVERRIDES");
        env["WINEDLLOVERRIDES"] = LinuxProton.ComposeWineDllOverrides(currentOverrides, launch.TranslationLayer, selected);

        if (launch.ProtonEnableNvapi == true)
            env["PROTON_ENABLE_NVAPI"] = "1";
        if (launch.Vkd3dConfig is { } vkd3dConfig)
            env["VKD3D_CONFIG"] = vkd3dConfig;
        if (launch.FexTsoEnabled is { } fexTso)
            env["STEAM_FEX_TSOENABLED"] = fexTso ? "1" : "0";

        env["UGEVR_FRAME_STANDALONE"] = "1";
        env["UGEVR_FRAME_RUNTIME"] = selected;
        env["UGEVR_LINUX_HOST_ARCH"] = LinuxProton.ArchitectureName(hostArch);
        env["UGEVR_LINUX_GRAPHICS_API"] = LinuxProton.GraphicsApiName(launch.GraphicsApi);
        env["UGEVR_LINUX_TRANSLATION_LAYER"] = LinuxProton.TranslationLayerName(launch.TranslationLayer);
        env["UGEVR_SESSION_DIRECTORY"] = WinePath(directory);
        if (selected == "openxr")
        {
            string loader = Path.GetFullPath(launch.OpenXrLoader!);
            RejectReparsePoints(loader);
            if (!File.Exists(loader) || !Path.GetFileName(loader).Equals("openxr_loader.dll", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Expected a trusted Windows x64 openxr_loader.dll.");
            if (launch.OpenXrRuntimeJson is { } explicitRuntimeJson)
            {
                string fullJson = Path.GetFullPath(explicitRuntimeJson);
                var xrInfo = LinuxProton.InspectOpenXrRuntime(
                    new Options(["--openxr-runtime-json", fullJson, "--openxr-loader", loader]),
                    proton, envProbe);
                if (xrInfo.Issues.Contains("openxr_runtime_json_not_found") ||
                    xrInfo.Issues.Contains("openxr_runtime_json_dangling_link") ||
                    xrInfo.Issues.Contains("openxr_runtime_json_invalid") ||
                    xrInfo.Issues.Contains("openxr_library_missing"))
                    throw new IOException("Invalid OpenXR runtime JSON: " + string.Join(", ", xrInfo.Issues));
                env["XR_RUNTIME_JSON"] = fullJson;
            }
            ApplyFrameOpenXr(start, loader, session["run_id"]);
        }
        else
        {
            env["UGEVR_SESSION_ID"] = session["run_id"];
            ApplyInjectorSettings(start, session);
        }
        return start;
    }

    static void AppendMount(ProcessStartInfo start, string directory) =>
        LinuxProton.AppendColonPath(start.Environment, "STEAM_COMPAT_MOUNTS", directory);

    internal static void ApplyFrameOpenXr(ProcessStartInfo start, string loader, string runId)
    {
        string wineLoader = WinePath(loader);
        var env = start.Environment;
        // Use a Linux mount for the container and one Windows path argument
        // for the loader. Preserve XR_RUNTIME_JSON for the native runtime and
        // expose its runtime paths read-only inside pressure-vessel.
        AppendMount(start, loader[..loader.LastIndexOf('/')]);
        if (env.TryGetValue("XR_RUNTIME_JSON", out var xrRuntimeJson) && !string.IsNullOrWhiteSpace(xrRuntimeJson))
            LinuxProton.AppendOpenXrRuntimeMounts(start, xrRuntimeJson);
        // Heartbeats only. Never expose an OpenVR command session to OpenXR.
        env.Remove("UGEVR_SESSION_ID");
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
