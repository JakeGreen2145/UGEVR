using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace UGEVR.Controller;

internal static partial class Program
{
    internal static string ProtonOverrides(string? current) =>
        LinuxProton.ComposeWineDllOverrides(current, LinuxTranslationLayer.None);

    internal static (ulong MainMask, ulong WorkerMask) DetectFrameAffinityMasks(
        string cpuInfoText, Func<int, long?>? readMaxFreqKHz)
    {
        if (string.IsNullOrWhiteSpace(cpuInfoText)) return (0, 0);
        var cpus = new List<(int Id, int Part, long Freq)>();
        int currentId = -1;
        int currentPart = -1;

        void Flush()
        {
            if (currentId is >= 0 and < 64)
            {
                long freq = readMaxFreqKHz?.Invoke(currentId) ?? 0;
                cpus.Add((currentId, currentPart, freq));
            }
            currentId = -1;
            currentPart = -1;
        }

        foreach (string raw in cpuInfoText.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) { Flush(); continue; }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();
            if (key.Equals("processor", StringComparison.OrdinalIgnoreCase))
            {
                if (currentId >= 0) Flush();
                if (int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                    currentId = id;
            }
            else if (key.Equals("CPU part", StringComparison.OrdinalIgnoreCase))
            {
                string hex = val.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? val[2..] : val;
                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int part))
                    currentPart = part;
            }
        }
        Flush();

        if (cpus.Count < 4) return (0, 0);

        // Classify ARM64 big.LITTLE microarchitecture tiers (e.g. Cortex-X > Cortex-A7xx > Cortex-A5xx).
        static int ArmPartTier(int part) => part switch
        {
            0xd44 or 0xd48 or 0xd4e or 0xd82 or 0xd85 => 3, // Cortex-X1/X2/X3/X4/X925 (prime)
            0xd41 or 0xd47 or 0xd4d or 0xd81 or 0xd87 => 2, // Cortex-A78/A710/A715/A720/A725 (performance)
            0xd05 or 0xd46 or 0xd80 => 1,                   // Cortex-A55/A510/A520 (efficiency)
            _ => 0
        };

        bool hasKnownTiers = cpus.Any(c => ArmPartTier(c.Part) > 0);
        List<(int Id, int Tier, long Freq)> ranked;
        if (hasKnownTiers)
        {
            ranked = cpus.Select(c => (c.Id, Tier: ArmPartTier(c.Part), c.Freq)).ToList();
            if (ranked.Select(r => r.Tier).Distinct().Count() < 2) return (0, 0);
        }
        else
        {
            var distinctFreqs = cpus.Select(c => c.Freq).Where(f => f > 0).Distinct().OrderBy(f => f).ToList();
            if (distinctFreqs.Count < 2) return (0, 0);
            ranked = cpus.Select(c => (c.Id, Tier: distinctFreqs.IndexOf(c.Freq) + 1, c.Freq)).ToList();
        }

        int minTier = ranked.Min(r => r.Tier);
        int maxTier = ranked.Max(r => r.Tier);
        var primeCandidates = ranked.Where(r => r.Tier == maxTier).OrderByDescending(r => r.Freq).ThenByDescending(r => r.Id).ToList();
        var nonLittle = ranked.Where(r => r.Tier > minTier).ToList();
        if (primeCandidates.Count == 0 || nonLittle.Count < 3) return (0, 0);

        int primeCpu = primeCandidates[0].Id;
        ulong mainMask = 1UL << primeCpu;
        ulong workerMask = 0;
        foreach (var cpu in nonLittle)
        {
            if (cpu.Id != primeCpu) workerMask |= 1UL << cpu.Id;
        }
        return workerMask == 0 ? (0, 0) : (mainMask, workerMask);
    }

    internal static void ApplyFrameRuntimeTuning(
        IDictionary<string, string?> env,
        Architecture hostArch,
        LinuxTranslationLayer translationLayer,
        bool? fexTsoEnabled,
        bool isIl2Cpp = false)
    {
        if (hostArch != Architecture.Arm64)
            return;

        static void SetDefault(IDictionary<string, string?> target, string key, string value)
        {
            if (!target.TryGetValue(key, out var existing) || string.IsNullOrWhiteSpace(existing))
                target[key] = value;
        }

        // ARM64 Steam Frame FEX JIT and DXVK latency defaults.
        // Explicit CLI flags (--fex-tso-enabled) and caller-provided env vars take precedence.
        if (fexTsoEnabled != true)
        {
            SetDefault(env, "STEAM_FEX_TSOENABLED", "0");
            SetDefault(env, "FEX_TSOENABLED", "0");
            SetDefault(env, "FEX_VECTORTSOENABLED", "0");
            SetDefault(env, "FEX_HALFBARRIERTSOENABLED", "0");
            SetDefault(env, "FEX_MEMCPYSETTSOENABLED", "0");
        }
        SetDefault(env, "STEAM_FEX_MULTIBLOCK", "1");
        SetDefault(env, "FEX_X87REDUCEDPRECISION", "1");
        SetDefault(env, "FEX_MULTIBLOCK", "1");
        if (!isIl2Cpp)
            SetDefault(env, "FEX_MONOHACKS", "1");
        if (translationLayer == LinuxTranslationLayer.Dxvk)
            SetDefault(env, "DXVK_CONFIG", "dxgi.syncInterval=0; d3d11.maxFrameLatency=1; d3d11.cachedDynamicResources=a");
    }

    [DllImport("libc", EntryPoint = "sched_setaffinity", SetLastError = true)]
    static extern int LinuxSchedSetAffinity(int pid, nuint cpusetsize, ref ulong mask);

    static (ulong MainMask, ulong WorkerMask) DetectHostFrameAffinity()
    {
        if (!OperatingSystem.IsLinux() ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ||
            !File.Exists("/proc/cpuinfo"))
            return (0, 0);
        try
        {
            string cpuInfo = File.ReadAllText("/proc/cpuinfo");
            return DetectFrameAffinityMasks(cpuInfo, id =>
            {
                string p = $"/sys/devices/system/cpu/cpu{id}/cpufreq/cpuinfo_max_freq";
                return File.Exists(p) && long.TryParse(File.ReadAllText(p).Trim(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out long khz) ? khz : null;
            });
        }
        catch { return (0, 0); }
    }

    internal static bool IsWineGameArgv0(string cmdline, string exeName)
    {
        if (string.IsNullOrEmpty(cmdline) || string.IsNullOrEmpty(exeName)) return false;
        int nul = cmdline.IndexOf('\0');
        string argv0 = nul >= 0 ? cmdline[..nul] : cmdline;
        if (!argv0.EndsWith(exeName, StringComparison.OrdinalIgnoreCase)) return false;
        if (argv0.Length == exeName.Length) return true;
        char before = argv0[argv0.Length - exeName.Length - 1];
        return before == '\\' || before == '/';
    }

    internal static bool ProcessMatchesSession(
        string cmdline, string environText, string exeName, string sessionEnvKey, string sessionId)
    {
        if (string.IsNullOrEmpty(sessionEnvKey) || string.IsNullOrEmpty(sessionId)) return false;
        if (!IsWineGameArgv0(cmdline, exeName)) return false;
        if (string.IsNullOrEmpty(environText)) return false;
        string expected = sessionEnvKey + "=" + sessionId;
        foreach (string entry in environText.Split('\0'))
        {
            if (string.Equals(entry, expected, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    static long ReadLinuxProcStartTime(string procDir)
    {
        try
        {
            string stat = File.ReadAllText(Path.Join(procDir, "stat"));
            int close = stat.LastIndexOf(')');
            if (close < 0 || close + 2 >= stat.Length) return -1;
            string[] fields = stat[(close + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // Field 22 in /proc/<pid>/stat is index 19 after ') '.
            return fields.Length > 19 && long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out long start)
                ? start : -1;
        }
        catch { return -1; }
    }

    static int ApplyLinuxGameAffinity(
        string exeName, string sessionEnvKey, string sessionId,
        ulong mainMask, ulong workerMask, HashSet<int> pinnedTids)
    {
        if (!OperatingSystem.IsLinux() || mainMask == 0 || workerMask == 0 ||
            string.IsNullOrEmpty(exeName) || string.IsNullOrEmpty(sessionEnvKey) || string.IsNullOrEmpty(sessionId))
            return 0;
        int applied = 0;
        try
        {
            foreach (string procDir in Directory.EnumerateDirectories("/proc"))
            {
                string pidName = Path.GetFileName(procDir);
                if (!int.TryParse(pidName, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 1)
                    continue;
                // Read process start time BEFORE inspecting cmdline/environ so a PID recycled
                // between identity verification and affinity pinning is always detected.
                long startBefore = ReadLinuxProcStartTime(procDir);
                if (startBefore < 0) continue;

                string cmdline, environText;
                try
                {
                    cmdline = File.ReadAllText(Path.Join(procDir, "cmdline"));
                    if (!IsWineGameArgv0(cmdline, exeName)) continue;
                    environText = File.ReadAllText(Path.Join(procDir, "environ"));
                }
                catch { continue; }
                if (!ProcessMatchesSession(cmdline, environText, exeName, sessionEnvKey, sessionId))
                    continue;
                if (ReadLinuxProcStartTime(procDir) != startBefore)
                    continue;

                string taskDir = Path.Join(procDir, "task");
                if (!Directory.Exists(taskDir)) continue;
                foreach (string tidDir in Directory.EnumerateDirectories(taskDir))
                {
                    if (!int.TryParse(Path.GetFileName(tidDir), NumberStyles.None, CultureInfo.InvariantCulture, out int tid))
                        continue;
                    if (pinnedTids.Contains(tid)) continue;
                    if (ReadLinuxProcStartTime(procDir) != startBefore || !Directory.Exists(tidDir))
                        break;
                    ulong mask = tid == pid ? mainMask : workerMask;
                    if (LinuxSchedSetAffinity(tid, (nuint)sizeof(ulong), ref mask) == 0)
                    {
                        pinnedTids.Add(tid);
                        ++applied;
                    }
                }
                break;
            }
        }
        catch { }
        return applied;
    }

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
        var runtime = LinuxProton.SelectSteamRuntime(o, steam, hostArch, strictX64, proton);
        bool isIl2Cpp = session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true";
        bool isX86Player = session.GetValueOrDefault("player_architecture") == "x86";
        if (isX86Player && !isIl2Cpp && (launch.GraphicsApi != LinuxGraphicsApi.D3D11 || launch.VrRuntime != "openvr"))
            throw new IOException("Select OpenVR and D3D11 for x86 Mono.");
        string game = Path.GetDirectoryName(exe)!;
        var start = new ProcessStartInfo(Path.Join(runtime.Path, "_v2-entry-point"))
        {
            UseShellExecute = false, WorkingDirectory = game,
            ArgumentList = { "--verb=waitforexitandrun", "--", Path.Join(proton.Path, "proton"), "waitforexitandrun",
                             exe, LinuxProton.UnityGraphicsArgument(launch.GraphicsApi) }
        };
        if (!isIl2Cpp)
            start.ArgumentList.Add("-ugevrRuntimePacing");
        start.ArgumentList.Add("-logFile");
        start.ArgumentList.Add(WinePath(directory) + @"\player.log");
        var env = start.Environment;
        if (environment != null)
        {
            env.Clear();
            foreach (var pair in environment.EnvironmentVariables)
                env[pair.Key] = pair.Value;
        }
        // Gamescope reserves :0 for the Steam client in multi-Xwayland mode,
        // and non-interactive shells (e.g. SSH) on ARM64 Steam Frame may have DISPLAY unset.
        env.TryGetValue("DISPLAY", out var display);
        bool multiXwayland = env.TryGetValue("STEAM_MULTIPLE_XWAYLANDS", out var multiple) && multiple == "1";
        if (ResolveDisplayOverride(hostArch, display, multiXwayland, File.Exists("/tmp/.X11-unix/X1")) is { } resolvedDisplay)
            env["DISPLAY"] = resolvedDisplay;
        var preservedPerfEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in env)
        {
            if (PreservedPerformanceEnvKeys.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(pair.Value))
                preservedPerfEnv[pair.Key] = pair.Value.Trim();
        }
        foreach (var key in env.Keys.Where(k => k.StartsWith("UGEVR_", StringComparison.OrdinalIgnoreCase)).ToArray())
            env.Remove(key);
        foreach (var pair in preservedPerfEnv)
            env[pair.Key] = pair.Value;
        string? ambientArm64FexTso = hostArch == Architecture.Arm64 &&
            env.TryGetValue("STEAM_FEX_TSOENABLED", out var rawTso) && !string.IsNullOrWhiteSpace(rawTso)
            ? rawTso.Trim() : null;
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
        env["WINEDLLOVERRIDES"] = LinuxProton.ComposeWineDllOverrides(
            currentOverrides, launch.TranslationLayer, selected, isIl2Cpp, isX86Player);

        if (launch.ProtonEnableNvapi == true)
            env["PROTON_ENABLE_NVAPI"] = "1";
        if (launch.Vkd3dConfig is { } vkd3dConfig)
            env["VKD3D_CONFIG"] = vkd3dConfig;
        bool? effectiveFexTso = launch.FexTsoEnabled;
        if (launch.FexTsoEnabled is { } fexTso)
            env["STEAM_FEX_TSOENABLED"] = fexTso ? "1" : "0";
        else if (ambientArm64FexTso != null)
        {
            env["STEAM_FEX_TSOENABLED"] = ambientArm64FexTso;
            if (!string.Equals(ambientArm64FexTso, "0", StringComparison.Ordinal) &&
                !string.Equals(ambientArm64FexTso, "false", StringComparison.OrdinalIgnoreCase))
                effectiveFexTso = true;
        }

        // UGEVR_FRAME_STANDALONE enables controller heartbeat reporting on all Linux Proton launches;
        // ARM64 Steam Frame-specific rendering defaults are gated separately on UGEVR_LINUX_HOST_ARCH=arm64.
        env["UGEVR_FRAME_STANDALONE"] = "1";
        env["UGEVR_FRAME_RUNTIME"] = selected;
        env["UGEVR_LINUX_HOST_ARCH"] = LinuxProton.ArchitectureName(hostArch);
        env["UGEVR_LINUX_GRAPHICS_API"] = LinuxProton.GraphicsApiName(launch.GraphicsApi);
        env["UGEVR_LINUX_TRANSLATION_LAYER"] = LinuxProton.TranslationLayerName(launch.TranslationLayer);
        env["UGEVR_SESSION_DIRECTORY"] = WinePath(directory);
        // Match Steam launch options for the i386 OpenVR hidden-area mesh workaround.
        if (isX86Player && !isIl2Cpp)
            env["UGEVR_HIDDEN_AREA_MESH"] = "0";
        if (isIl2Cpp)
        {
            env["UGEVR_IL2CPP_STEREO"] = "1";
            env["UGEVR_VR_RUNTIME"] = selected;
        }
        ApplyFrameRuntimeTuning(env, hostArch, launch.TranslationLayer, effectiveFexTso, isIl2Cpp);
        if (selected == "openxr")
        {
            string loader = Path.GetFullPath(launch.OpenXrLoader!);
            RejectReparsePoints(loader);
            if (!File.Exists(loader) || !Path.GetFileName(loader).Equals("openxr_loader.dll", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Expected a trusted Windows {(isX86Player ? "x86" : "x64")} openxr_loader.dll.");
            if (launch.OpenXrRuntimeJson is { } explicitRuntimeJson)
            {
                string fullJson = Path.GetFullPath(explicitRuntimeJson);
                var xrInfo = LinuxProton.InspectOpenXrRuntime(
                    new Options(["--openxr-runtime-json", fullJson, "--openxr-loader", loader]),
                    proton, envProbe, isX86Player);
                if (xrInfo.Issues.Contains("openxr_runtime_json_not_found") ||
                    xrInfo.Issues.Contains("openxr_runtime_json_dangling_link") ||
                    xrInfo.Issues.Contains("openxr_runtime_json_invalid") ||
                    xrInfo.Issues.Contains("openxr_library_missing"))
                    throw new IOException("Invalid OpenXR runtime JSON: " + string.Join(", ", xrInfo.Issues));
                env["XR_RUNTIME_JSON"] = fullJson;
            }
            ApplyFrameOpenXr(start, loader, session["run_id"], isIl2Cpp);
            ApplyPresentationSettings(start, session);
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

    internal static void ApplyFrameOpenXr(ProcessStartInfo start, string loader, string runId, bool isIl2Cpp = false)
    {
        string wineLoader = WinePath(loader);
        var env = start.Environment;
        // Use a Linux mount for the container and one Windows path argument
        // (or UGEVR_OPENXR_LOADER for native IL2CPP). Preserve XR_RUNTIME_JSON
        // for the native runtime and expose its runtime paths read-only inside pressure-vessel.
        AppendMount(start, loader[..loader.LastIndexOf('/')]);
        if (env.TryGetValue("XR_RUNTIME_JSON", out var xrRuntimeJson) && !string.IsNullOrWhiteSpace(xrRuntimeJson))
            LinuxProton.AppendOpenXrRuntimeMounts(start, xrRuntimeJson);
        // Heartbeats only. Never expose an OpenVR command session to OpenXR.
        env.Remove("UGEVR_SESSION_ID");
        env["UGEVR_FRAME_OPENXR_ID"] = runId;
        if (isIl2Cpp)
        {
            env["UGEVR_OPENXR_LOADER"] = wineLoader;
        }
        else
        {
            start.ArgumentList.Add("-ugevrOpenXR");
            start.ArgumentList.Add(wineLoader);
        }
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
        // Proton owns the process. Only the injector fields are shared with desktop sessions.
        var heartbeat = new SessionStatus(status);
        if (!heartbeat.RuntimeReady || !heartbeat.Rendering) return 0;
        CheckEyeTarget(status, session);
        if (!heartbeat.TryReadPairs(out var pairs))
            throw new FormatException("Invalid stereo pair count.");
        return pairs;
    }

    internal static void ApplyDesktopProfile(Dictionary<string, string> session, ProfileStore store, string executable)
    {
        var profile = store.Resolve(null, HashFileSha256Lower(executable));
        session["profile_game_id"] = store.GameId;
        // The portal only occupies part of each submitted eye. Half-resolution
        // output makes menu text unreadable even at a high source resolution.
        if (session.GetValueOrDefault("requested_runtime") != "openxr" &&
            string.IsNullOrWhiteSpace(session.GetValueOrDefault("requested_render_scale")))
        {
            string scale = profile.Values["Rendering.RenderScale"].Value;
            session["requested_render_scale"] = scale != ProfileModel.PluginScale ? scale :
                profile.Values["Rendering.PortalMode"].Value == "true" ? "1" :
                session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true" ? "auto" : "0.5";
        }
        foreach (var (key, setting) in profile.Values)
            if (key.StartsWith("Tracking.", StringComparison.Ordinal) || key.StartsWith("Motion.", StringComparison.Ordinal) ||
                (setting.Source != "built_in" && ProfileModel.PerformanceEnvironment.ContainsKey(key)))
                session["requested_" + key.Replace('.', '_')] = setting.Value;
        foreach (string field in Ugevr.LiveComponents.Overlay)
            session["requested_" + field] = profile.Values[field.Replace('_', '.')].Value;
        foreach (string key in ProfileModel.PortalKeys)
        {
            var setting = profile.Values["Rendering." + key];
            if (setting.Source != "built_in")
                session["requested_Rendering_" + key] = setting.Value;
        }
        session["requested_camera_offset"] = Preset(session, session["requested_Tracking_CameraSlot"]).ToString();
    }

    // This DREDGE build terminates itself with -1 (Proton 255) even without a loader.
    // Only accept an observed Unity quit after a verified, rendering session.
    internal static bool DredgeQuit(Dictionary<string,string> session, Dictionary<string,string> status) =>
        session.GetValueOrDefault("steam_app_id") == "1562430" &&
        session.GetValueOrDefault("executable_sha256") == "64707769579ec19306dd3e0882ff518f781777b5c748c848165f089ff11e544e" &&
        session.GetValueOrDefault("player_architecture") == "x86" &&
        status.GetValueOrDefault("application_quit") == "true" &&
        status.GetValueOrDefault("engine_callback_state") == "stopped" &&
        status.GetValueOrDefault("engine_ready") == "false" &&
        status.GetValueOrDefault("rendering_active") == "false" &&
        status.GetValueOrDefault("runtime_ready") == "false" &&
        status.GetValueOrDefault("last_error") == "" && status.GetValueOrDefault("initialization_error") == "" &&
        status.GetValueOrDefault("left_submit_error") == "0" && status.GetValueOrDefault("right_submit_error") == "0" &&
        new SessionStatus(status).TryReadPairs(out var count) && count > 0;

    internal static async Task<int> MonitorFrame(ProcessStartInfo start, string directory, Dictionary<string, string> session)
    {
        string runtime = session.GetValueOrDefault("requested_runtime") == "openxr" ? "OpenXR" : "OpenVR";
        string sessionEnvKey = runtime == "OpenXR" ? "UGEVR_FRAME_OPENXR_ID" : "UGEVR_SESSION_ID";
        string sessionRunId = session.GetValueOrDefault("run_id", "");
        string path = Path.Join(directory, "injector-status.yaml");
        string? exeName = start.ArgumentList.Count >= 5 ? Path.GetFileName(start.ArgumentList[4]) : null;
        var (mainMask, workerMask) = DetectHostFrameAffinity();
        var pinnedTids = new HashSet<int>();
        bool affinityReported = false;
        int affinityTicks = 0;

        using var process = Process.Start(start) ?? throw new IOException("The Steam runtime did not start.");
        var exit = process.WaitForExitAsync();
        bool rendered = false, failed = false, confirmedQuit = false;
        while (true)
        {
            bool done = exit.IsCompleted;
            if (!done && mainMask != 0 && workerMask != 0 && exeName != null && (affinityTicks++ % 8 == 0))
            {
                int newlyPinned = ApplyLinuxGameAffinity(exeName, sessionEnvKey, sessionRunId, mainMask, workerMask, pinnedTids);
                if (newlyPinned > 0 && !affinityReported)
                {
                    affinityReported = true;
                    Console.WriteLine($"Frame ARM64 affinity active: main=0x{mainMask:x} workers=0x{workerMask:x} ({pinnedTids.Count} threads).");
                }
            }
            if (!failed && File.Exists(path))
            {
                try
                {
                    var status = FlatYaml.ReadHeartbeat(path, out var modified);
                    ulong pairs = FramePairs(status, session, modified);
                    confirmedQuit = rendered && done && process.ExitCode == 255 &&
                        (DateTime.UtcNow - modified).TotalSeconds is >= -1 and <= 10 && DredgeQuit(session, status);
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
        if (!failed && confirmedQuit)
        {
            Console.WriteLine("DREDGE reported Unity shutdown after stereo rendering (Proton exit 255).");
            return 0;
        }
        return process.ExitCode != 0 ? process.ExitCode : rendered && !failed ? 0 : 3;
    }

    static readonly string[] PreservedPerformanceEnvKeys =
    [
        "UGEVR_PERFORMANCE_PRESET",
        "UGEVR_SRP_DYNAMIC_RESOLUTION",
        "UGEVR_DYNRES_ENABLED",
        "UGEVR_DYNRES_MIN_SCALE",
        "UGEVR_DYNRES_UPSCALER",
        "UGEVR_HDRP_VR_PERFORMANCE_MODE",
        "UGEVR_OPENXR_SPACE_WARP",
        "UGEVR_OPENXR_DEPTH_HANDOFF",
        "UGEVR_FOVEATED_MODE",
        "UGEVR_FOVEATED_EYE_TRACKED",
        "UGEVR_D3D12_VRS",
        "UGEVR_D3D11_VRS"
    ];

    internal static string? ResolveDisplayOverride(Architecture hostArch, string? display, bool multiXwayland, bool x1SocketExists)
    {
        if (!x1SocketExists) return null;
        bool missingOrZero = string.IsNullOrWhiteSpace(display) || string.Equals(display, ":0", StringComparison.Ordinal);
        if (multiXwayland && missingOrZero)
            return ":1";
        if (hostArch == Architecture.Arm64 && string.IsNullOrWhiteSpace(display))
            return ":1";
        return null;
    }
}
