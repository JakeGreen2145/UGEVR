using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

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
            if (native.Length != 0) matches = native;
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

    static void ApplyFrameRuntimeTuning(IDictionary<string, string?> env)
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture !=
            System.Runtime.InteropServices.Architecture.Arm64)
            return;

        static void SetDefault(IDictionary<string, string?> target, string key, string value)
        {
            if (!target.TryGetValue(key, out var existing) || string.IsNullOrWhiteSpace(existing))
                target[key] = value;
        }

        // Proven-safe FEX JIT and DXVK latency defaults for ARM64 Steam Frame.
        // Caller-provided environment variables always take precedence.
        SetDefault(env, "STEAM_FEX_TSOENABLED", "0");
        SetDefault(env, "STEAM_FEX_MULTIBLOCK", "1");
        SetDefault(env, "FEX_TSOENABLED", "0");
        SetDefault(env, "FEX_VECTORTSOENABLED", "0");
        SetDefault(env, "FEX_HALFBARRIERTSOENABLED", "0");
        SetDefault(env, "FEX_MEMCPYSETTSOENABLED", "0");
        SetDefault(env, "FEX_X87REDUCEDPRECISION", "1");
        SetDefault(env, "FEX_MULTIBLOCK", "1");
        SetDefault(env, "FEX_MONOHACKS", "1");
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

    static int ApplyLinuxGameAffinity(string exeName, ulong mainMask, ulong workerMask, HashSet<int> pinnedTids)
    {
        if (!OperatingSystem.IsLinux() || mainMask == 0 || workerMask == 0 || string.IsNullOrEmpty(exeName))
            return 0;
        int applied = 0;
        try
        {
            foreach (string procDir in Directory.EnumerateDirectories("/proc"))
            {
                string pidName = Path.GetFileName(procDir);
                if (!int.TryParse(pidName, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 1)
                    continue;
                string cmdlinePath = Path.Join(procDir, "cmdline");
                string cmdline;
                try { cmdline = File.ReadAllText(cmdlinePath); }
                catch { continue; }
                if (!IsWineGameArgv0(cmdline, exeName)) continue;

                string taskDir = Path.Join(procDir, "task");
                if (!Directory.Exists(taskDir)) continue;
                foreach (string tidDir in Directory.EnumerateDirectories(taskDir))
                {
                    if (!int.TryParse(Path.GetFileName(tidDir), NumberStyles.None, CultureInfo.InvariantCulture, out int tid))
                        continue;
                    if (!pinnedTids.Add(tid)) continue;
                    ulong mask = tid == pid ? mainMask : workerMask;
                    if (LinuxSchedSetAffinity(tid, (nuint)sizeof(ulong), ref mask) == 0)
                        ++applied;
                }
                break;
            }
        }
        catch { }
        return applied;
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
        env["STEAM_COMPAT_MOUNTS"] = Path.GetDirectoryName(compat);
        env["STEAM_COMPAT_SHADER_PATH"] = Path.Join(compat, "shadercache");
        env["WINEDLLOVERRIDES"] = ProtonOverrides(Environment.GetEnvironmentVariable("WINEDLLOVERRIDES"));
        env["UGEVR_SESSION_ID"] = session["run_id"];
        env["UGEVR_FRAME_STANDALONE"] = "1";
        env["UGEVR_SESSION_DIRECTORY"] = WinePath(directory);
        ApplyFrameRuntimeTuning(env);
        ApplyInjectorSettings(start, session);
        return start;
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
        if (status.GetValueOrDefault("schema_version") != "1" || status.GetValueOrDefault("runtime") != "openvr" ||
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
        string path = Path.Join(directory, "injector-status.yaml");
        string? exeName = start.ArgumentList.Count >= 5 ? Path.GetFileName(start.ArgumentList[4]) : null;
        var (mainMask, workerMask) = DetectHostFrameAffinity();
        var pinnedTids = new HashSet<int>();
        bool affinityReported = false;
        int affinityTicks = 0;

        using var process = Process.Start(start) ?? throw new IOException("The Steam runtime did not start.");
        var exit = process.WaitForExitAsync();
        bool rendered = false, failed = false;
        while (true)
        {
            bool done = exit.IsCompleted;
            if (!done && mainMask != 0 && workerMask != 0 && exeName != null && (affinityTicks++ % 8 == 0))
            {
                int newlyPinned = ApplyLinuxGameAffinity(exeName, mainMask, workerMask, pinnedTids);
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
                    if (!rendered && pairs > 0)
                    {
                        Console.WriteLine($"OpenVR stereo pairs submitted: {pairs} at {session["eye_width"]}x{session["eye_height"]} per eye.");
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
        if (!rendered) Console.Error.WriteLine($"No active OpenVR stereo submission observed. Check {directory}/player.log and SteamVR.");
        return process.ExitCode != 0 ? process.ExitCode : rendered && !failed ? 0 : 3;
    }
}
