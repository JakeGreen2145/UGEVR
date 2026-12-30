using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace UGEVR.Controller;

internal static partial class Program
{
    const string FrameUsage = """
        UGEVR frame prepare --exe PATH --workspace NEW_DIR --steam-app-id ID [--distribution-root PAYLOAD]
        UGEVR frame inspect [--workspace DIR] [--exe PATH] [--backend mono|il2cpp] [--player-arch x64|x86] [--steam-root DIR] [--runtime DIR] [--proton DIR] [--compat-data DIR] [--steam-app-id ID] [--vr-runtime openvr|openxr] [--openxr-loader PATH] [--openxr-runtime-json PATH] [--openvr-paths PATH] [--graphics-api d3d11|d3d12] [--proton-enable-nvapi true|false] [--vkd3d-config FLAGS] [--fex-tso-enabled true|false] [--host-arch x64|arm64] [--format yaml|json]
        UGEVR frame run --workspace DIR [--steam-root DIR] [--runtime DIR] [--proton DIR] [--compat-data DIR] [--vr-runtime openvr|openxr] [--openxr-loader PATH] [--openxr-runtime-json PATH] [--graphics-api d3d11|d3d12] [--render-scale 0.5] [--game-preset NAME] [--proton-enable-nvapi true|false] [--vkd3d-config FLAGS] [--fex-tso-enabled true|false]
        """;

    static Task<int> Frame(string[] args) => RunLinuxProtonCommand("frame", FrameUsage, args);

    static Task<int> LinuxProtonCommand(string[] args) => RunLinuxProtonCommand("linux-proton", LinuxProton.Usage, args);

    static async Task<int> RunLinuxProtonCommand(string command, string usage, string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help")
        {
            Console.WriteLine(usage);
            return 0;
        }
        if (args[0] == "inspect")
            return LinuxProton.RunInspectCli(args[1..], $"{command} inspect");

        var options = new Options(args[1..]);
        string workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Required("workspace")));
        ProfileStore.CheckPath(workspace);
        switch (args[0])
        {
            case "prepare":
                options.Allow("workspace", "exe", "distribution-root", "steam-app-id");
                string? distributionRoot = options.Has("distribution-root") ? Path.GetFullPath(options.Required("distribution-root")) : null;
                PrepareFrame(workspace, Path.GetFullPath(options.Required("exe")), distributionRoot, options.Required("steam-app-id"));
                Console.WriteLine($"Prepared local game in {workspace}");
                return 0;
            case "run":
                options.Allow("workspace", "steam-root", "runtime", "proton", "compat-data", "render-scale", "game-preset",
                    "vr-runtime", "openxr-loader", "openxr-runtime-json", "graphics-api",
                    "proton-enable-nvapi", "vkd3d-config", "fex-tso-enabled");
                if (!OperatingSystem.IsLinux()) throw new InvalidOperationException("Run the prepared copy on Linux or SteamOS.");
                return await RunFrame(workspace, options);
            default:
                throw new ArgumentException(usage);
        }
    }

    static void CheckAppId(string id)
    {
        if (!uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
            n == 0 || id != n.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("Expected a positive Steam app ID.");
    }

    static string ResolveFramePayloadRoot(string? explicitRoot, bool isIl2Cpp, string playerArch)
    {
        string folderName = isIl2Cpp
            ? (playerArch == "x86" ? "payload-il2cpp-x86" : "payload-il2cpp")
            : (playerArch == "x86" ? "payload-x86" : "payload");
        if (explicitRoot == null)
            return Path.Join(AppContext.BaseDirectory, folderName);

        bool DirectMatch(string dir) => isIl2Cpp
            ? File.Exists(Path.Join(dir, "version.dll")) && File.Exists(Path.Join(dir, PlayerInspection.NativeDirectory, "UgevrIl2CppPlayer.dll"))
            : File.Exists(Path.Join(dir, "UnityVRRenderBridge.dll")) && PlayerInspection.HasStartupFiles(dir);

        if (DirectMatch(explicitRoot))
            return explicitRoot;
        string nested = Path.Join(explicitRoot, folderName);
        if (Directory.Exists(nested))
            return nested;
        return explicitRoot;
    }

    // Keep the Steam installation read-only. Publish a separate, reusable copy
    // only once both the source and the deployed Mono or IL2CPP adapter pass inspection.
    internal static void PrepareFrame(string workspace, string exe, string? distributionRoot, string appId)
    {
        CheckAppId(appId);
        RejectReparsePoints(exe);
        string source = Path.GetDirectoryName(exe)!;
        if (Path.Exists(workspace) || !Directory.Exists(Path.GetDirectoryName(workspace)))
            throw new IOException("Choose a new workspace under an existing directory.");

        var probe = new PlayerInspection(exe);
        probe.Run();
        var probeAdapter = probe.Adapter;
        bool isIl2Cpp = probeAdapter?.Route == AdapterLaunch.Il2CppCandidate;
        string playerArch = probeAdapter?.PlayerArchitecture ?? "x64";
        string payload = ResolveFramePayloadRoot(distributionRoot, isIl2Cpp, playerArch);
        RejectReparsePoints(payload);

        foreach (var root in new[] { source, payload })
        {
            string relative = Path.GetRelativePath(root, workspace);
            if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Keep the workspace outside the game and payload.");
        }
        if (isIl2Cpp)
        {
            if (!File.Exists(Path.Join(payload, "version.dll")) ||
                !File.Exists(Path.Join(payload, PlayerInspection.NativeDirectory, "UgevrIl2CppPlayer.dll")) ||
                !File.Exists(Path.Join(payload, PlayerInspection.NativeDirectory, "UgevrIl2CppStereoRuntime.dll")) ||
                !File.Exists(Path.Join(payload, PlayerInspection.NativeDirectory, "openvr_api.dll")))
                throw new IOException($"Expected a complete {playerArch} IL2CPP distribution payload.");
            if (PlayerInspection.HasStartupFiles(source) || File.Exists(Path.Join(source, "version.dll")))
                throw new IOException("Select a clean game without a loader.");
        }
        else
        {
            if (!File.Exists(Path.Join(payload, "UnityVRRenderBridge.dll")) ||
                !File.Exists(Path.Join(payload, "openvr_api.dll")) || !PlayerInspection.HasStartupFiles(payload))
                throw new IOException("Expected a complete OpenVR distribution payload.");
            if (PlayerInspection.HasStartupFiles(source))
                throw new IOException("Select a clean game without a loader.");
        }
        string hash = HashFileSha256Lower(exe);
        var before = PlayerInspection.CheckLaunch(exe, hash, isIl2Cpp ? probeAdapter?.InputsSha256 : null, payload, source, il2cppOptIn: isIl2Cpp);
        bool payloadHasD3D12 = File.Exists(Path.Join(payload, "UgevrUnityD3D12.dll"));
        string staging = workspace + ".preparing-" + Guid.NewGuid().ToString("N");
        string game = Path.Join(staging, "game");
        Directory.CreateDirectory(game);
        try
        {
            CopyFrameTree(source, game);
            // Select exactly one managed injector. Frame owns D3D12 placement
            // and its hash in the workspace receipt.
            using var variants = isIl2Cpp ? null : RuntimePayload.Prepare(payload, before.InjectorPayload, exe, playerArch,
                stageGraphicsPlugin: false);
            CopyFrameTree(variants?.Root ?? payload, game);
            string name = Path.GetFileName(exe);
            string? d3d12Hash = payloadHasD3D12 ? StageFrameD3D12Plugin(game, name, playerArch) : null;
            if (isIl2Cpp && d3d12Hash != null)
                EnsureFrameIl2CppBootConfig(game, name);
            string? afterExpected = null;
            if (isIl2Cpp)
            {
                var afterProbe = new PlayerInspection(Path.Join(game, name));
                afterProbe.Run();
                afterExpected = afterProbe.Adapter?.InputsSha256;
            }
            var after = PlayerInspection.CheckLaunch(Path.Join(game, name), hash, afterExpected, null, game, il2cppOptIn: isIl2Cpp);
            if (!before.Backend.SequenceEqual(after.Backend)) throw new IOException("Player inputs changed during copy.");
            var receipt = new Dictionary<string, string>()
            {
                ["executable"] = name,
                ["steam_app_id"] = appId,
                ["executable_sha256"] = hash,
                ["adapter_sha256"] = after.Adapter.InputsSha256!,
                ["backend"] = isIl2Cpp ? "il2cpp" : "mono",
                ["player_architecture"] = playerArch
            };
            if (isIl2Cpp)
            {
                string nativeDir = Path.Join(game, PlayerInspection.NativeDirectory);
                receipt["proxy_sha256"] = HashFileSha256Lower(Path.Join(game, "version.dll"));
                receipt["il2cpp_player_sha256"] = HashFileSha256Lower(Path.Join(nativeDir, "UgevrIl2CppPlayer.dll"));
                receipt["il2cpp_stereo_sha256"] = HashFileSha256Lower(Path.Join(nativeDir, "UgevrIl2CppStereoRuntime.dll"));
                receipt["openvr_sha256"] = HashFileSha256Lower(Path.Join(nativeDir, "openvr_api.dll"));
                if (File.Exists(Path.Join(nativeDir, "UGEVR.OpenXR.dll")))
                    receipt["openxr_sha256"] = HashFileSha256Lower(Path.Join(nativeDir, "UGEVR.OpenXR.dll"));
            }
            else
            {
                receipt["bridge_sha256"] = HashFileSha256Lower(Path.Join(game, "UnityVRRenderBridge.dll"));
                receipt["openvr_sha256"] = HashFileSha256Lower(Path.Join(game, "openvr_api.dll"));
                if (File.Exists(Path.Join(payload, "UGEVR.OpenXR.dll")))
                    receipt["openxr_sha256"] = HashFileSha256Lower(Path.Join(game, "UGEVR.OpenXR.dll"));
            }
            if (d3d12Hash != null)
                receipt["d3d12_plugin_sha256"] = d3d12Hash;
            FlatYaml.Write(Path.Join(staging, "frame.yaml"), receipt);
            Directory.Move(staging, workspace);
        }
        catch
        {
            Console.Error.WriteLine($"Incomplete copy retained at {staging}");
            throw;
        }
    }

    static void EnsureFrameIl2CppBootConfig(string game, string exeName)
    {
        string dataDir = Path.Join(game, Path.GetFileNameWithoutExtension(exeName) + "_Data");
        if (!Directory.Exists(dataDir)) return;
        RejectReparsePoints(dataDir);
        string bootConfig = Path.Join(dataDir, "boot.config");
        if (Path.Exists(bootConfig))
            RejectReparsePoints(bootConfig);
        byte[]? original = null;
        if (File.Exists(bootConfig))
        {
            var info = new FileInfo(bootConfig);
            if (info.Length > 1024 * 1024)
                throw new IOException("Unity boot.config exceeds size limit.");
            original = File.ReadAllBytes(bootConfig);
            string text = new System.Text.UTF8Encoding(false, true).GetString(original).TrimStart('\uFEFF');
            if (text.Contains('\0'))
                throw new IOException("Unsupported Unity boot.config encoding.");
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?im)^[ \t]*xrsdk-pre-init-library[ \t]*="))
                return;
        }
        const string setting = "xrsdk-pre-init-library=UgevrUnityD3D12\n";
        string separator = original is { Length: > 0 } && original[^1] != '\n' ? "\n" : "";
        byte[] updated = [.. original ?? [], .. System.Text.Encoding.UTF8.GetBytes(separator + setting)];
        File.WriteAllBytes(bootConfig, updated);
    }

    static string? FindCaseInsensitiveEntry(string parentDir, string expectedName, bool requireExactDirectory)
    {
        string? match = null;
        foreach (string entry in Directory.EnumerateFileSystemEntries(parentDir))
        {
            if (!string.Equals(Path.GetFileName(entry), expectedName, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null)
                throw new IOException($"Conflicting Windows filename: {Path.Join(parentDir, expectedName)}");
            match = entry;
        }
        if (match == null) return null;
        RejectReparsePoints(match);
        if (!requireExactDirectory || !Directory.Exists(match) ||
            !string.Equals(Path.GetFileName(match), expectedName, StringComparison.Ordinal))
            throw new IOException($"Conflicting Windows filename: {match}");
        return match;
    }

    // Unity loads native rendering plugins from <Game>_Data/Plugins/<x86_64|x86>/.
    // Move the payload's UgevrUnityD3D12.dll there so only one instance exists
    // on disk; a duplicate copy in the game root breaks P/Invoke device state.
    internal static string? StageFrameD3D12Plugin(string game, string exeName, string playerArchitecture = "x64")
    {
        string d3d12CopiedRoot = Path.Join(game, "UgevrUnityD3D12.dll");
        if (!File.Exists(d3d12CopiedRoot)) return null;
        string dataDir = Path.Join(game, Path.GetFileNameWithoutExtension(exeName) + "_Data");
        if (!Directory.Exists(dataDir))
        {
            File.Delete(d3d12CopiedRoot);
            return null;
        }
        RejectReparsePoints(dataDir);
        string pluginArch = RuntimeSelection.PluginArchitecture(playerArchitecture);
        string? existingPlugins = FindCaseInsensitiveEntry(dataDir, "Plugins", requireExactDirectory: true);
        if (existingPlugins != null)
        {
            string? existingArch = FindCaseInsensitiveEntry(existingPlugins, pluginArch, requireExactDirectory: true);
            if (existingArch != null)
                FindCaseInsensitiveEntry(existingArch, "UgevrUnityD3D12.dll", requireExactDirectory: false);
        }
        string pluginsDir = Path.Join(dataDir, "Plugins", pluginArch);
        Directory.CreateDirectory(pluginsDir);
        string d3d12PluginDest = Path.Join(pluginsDir, "UgevrUnityD3D12.dll");
        File.Move(d3d12CopiedRoot, d3d12PluginDest);
        return HashFileSha256Lower(d3d12PluginDest);
    }

    static void CopyFrameTree(string source, string destination)
    {
        var names = Directory.EnumerateFileSystemEntries(destination)
            .Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            Cancellation.Token.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || !names.Add(entry.Name))
                throw new IOException($"Link or conflicting Windows filename: {entry.FullName}");
            string target = Path.Join(destination, entry.Name);
            if (entry is DirectoryInfo)
            {
                Directory.CreateDirectory(target);
                CopyFrameTree(entry.FullName, target);
            }
            else File.Copy(entry.FullName, target);
        }
    }

    internal static string FrameRuntime(Options options)
    {
        string runtime = options.Has("vr-runtime") ? options.Required("vr-runtime") : "openvr";
        if (runtime is not ("openvr" or "openxr"))
            throw new ArgumentException("Use --vr-runtime openvr or openxr. --runtime selects the Steam Linux Runtime directory.");
        if ((runtime == "openxr") != options.Has("openxr-loader"))
            throw new ArgumentException("Use --vr-runtime openxr together with --openxr-loader PATH.");
        if (runtime == "openxr" && (options.Has("game-preset") || options.Has("render-scale")))
            throw new ArgumentException("Frame OpenXR uses runtime-sized eyes and does not support OpenVR presets or render scale.");
        return runtime;
    }

    static async Task<int> RunFrame(string workspace, Options o)
    {
        RejectReparsePoints(Path.Join(workspace, "frame.yaml"));
        var receipt = FlatYaml.Read(Path.Join(workspace, "frame.yaml"));
        string Field(string key) => receipt.GetValueOrDefault(key) ?? throw new FormatException("Missing Frame field: " + key);
        string name = Field("executable"), appId = Field("steam_app_id");
        CheckAppId(appId);
        if (name != Path.GetFileName(name) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Expected a local Windows player name.");
        string game = Path.Join(workspace, "game"), exe = Path.Join(game, name);
        bool isIl2Cpp = string.Equals(receipt.GetValueOrDefault("backend"), "il2cpp", StringComparison.OrdinalIgnoreCase);
        string playerArch = receipt.GetValueOrDefault("player_architecture", "x64");
        string pluginArch = RuntimeSelection.PluginArchitecture(playerArch);
        var plan = PlayerInspection.CheckLaunch(exe, Field("executable_sha256"), Field("adapter_sha256"), null, game, il2cppOptIn: isIl2Cpp);
        if (isIl2Cpp)
        {
            string nativeDir = Path.Join(game, PlayerInspection.NativeDirectory);
            if (HashFileSha256Lower(Path.Join(game, "version.dll")) != Field("proxy_sha256") ||
                HashFileSha256Lower(Path.Join(nativeDir, "UgevrIl2CppPlayer.dll")) != Field("il2cpp_player_sha256") ||
                HashFileSha256Lower(Path.Join(nativeDir, "UgevrIl2CppStereoRuntime.dll")) != Field("il2cpp_stereo_sha256") ||
                HashFileSha256Lower(Path.Join(nativeDir, "openvr_api.dll")) != Field("openvr_sha256"))
                throw new IOException("Frame IL2CPP runtime libraries changed. Prepare a fresh copy.");
        }
        else if (HashFileSha256Lower(Path.Join(game, "UnityVRRenderBridge.dll")) != Field("bridge_sha256") ||
            HashFileSha256Lower(Path.Join(game, "openvr_api.dll")) != Field("openvr_sha256"))
            throw new IOException("Frame render libraries changed. Prepare a fresh copy.");

        var launch = LinuxProton.ParseLaunchOptions(o, RuntimeInformation.ProcessArchitecture, requireOpenXrLoader: true);
        string runtime = launch.VrRuntime;
        if (RuntimeSelection.LegacyRefusal(plan.InjectorPayload, runtime,
            launch.GraphicsApi == LinuxGraphicsApi.D3D12, plan.Adapter.OpenxrScheduler) is { } refusal)
            throw new IOException(refusal);
        if (runtime == "openxr")
        {
            string host = isIl2Cpp
                ? Path.Join(game, PlayerInspection.NativeDirectory, "UGEVR.OpenXR.dll")
                : Path.Join(game, "UGEVR.OpenXR.dll");
            RejectReparsePoints(host);
            if (!receipt.TryGetValue("openxr_sha256", out var expected) || !File.Exists(host) ||
                HashFileSha256Lower(host) != expected)
                throw new IOException(isIl2Cpp
                    ? "Missing or changed IL2CPP OpenXR host. Prepare a fresh copy containing UGEVR/UGEVR.OpenXR.dll."
                    : "Missing or changed OpenXR host. Prepare a fresh copy built with -IncludeOpenXRHost.");
        }
        if (launch.GraphicsApi == LinuxGraphicsApi.D3D12)
        {
            string d3d12Plugin = Path.Join(game, Path.GetFileNameWithoutExtension(name) + "_Data", "Plugins", pluginArch, "UgevrUnityD3D12.dll");
            RejectReparsePoints(d3d12Plugin);
            if (!receipt.TryGetValue("d3d12_plugin_sha256", out var expectedD3D12) || !File.Exists(d3d12Plugin) ||
                HashFileSha256Lower(d3d12Plugin) != expectedD3D12)
                throw new IOException("Missing or changed D3D12 Unity plugin. Prepare a fresh copy with UgevrUnityD3D12.dll in the payload.");
        }
        string scale = o.Has("render-scale") ? Ugevr.EyeTargetSize.ValidateScale(o.Required("render-scale")) : (isIl2Cpp ? "auto" : "0.5");
        var session = new Dictionary<string, string>
        {
            ["run_id"] = Guid.NewGuid().ToString("D"),
            ["requested_runtime"] = runtime,
            ["requested_graphics_api"] = LinuxProton.GraphicsApiName(launch.GraphicsApi),
            ["requested_translation_layer"] = LinuxProton.TranslationLayerName(launch.TranslationLayer),
            ["requested_render_scale"] = runtime == "openxr" ? "1" : scale,
            ["requested_render_preset"] = SteamOsBridge.DefaultRenderPreset(runtime, isIl2Cpp, plan.Adapter.MonoVersionFamily),
            ["player_architecture"] = playerArch,
            ["steam_app_id"] = appId,
            ["executable_sha256"] = Field("executable_sha256")
        };
        if (isIl2Cpp)
            session["il2cpp_bootstrap_enabled"] = "true";
        if (o.Has("game-preset"))
        {
            var preset = Ugevr.GamePreset.Parse(o.Required("game-preset"));
            preset.CheckTarget(appId, name, Field("executable_sha256"));
            ApplyGamePreset(session, preset, scale);
            session["requested_camera_offset"] = Preset(session, session["requested_Tracking_CameraSlot"]).ToString();
        }

        string directory = Path.Join(workspace, "sessions", session["run_id"]);
        string compat = launch.CompatDataOverride != null
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(launch.CompatDataOverride))
            : Path.Join(workspace, "compatdata");
        ProfileStore.CheckPath(directory);
        using var lease = new FileStream(Path.Join(workspace, "frame.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var start = ProtonStart(o, exe, appId, compat, directory, session);
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(compat);
        Console.WriteLine($"Linux Proton ({LinuxProton.ArchitectureName(RuntimeInformation.ProcessArchitecture)}, {LinuxProton.TranslationLayerName(launch.TranslationLayer)}) {runtime} session {directory}");
        return await MonitorFrame(start, directory, session);
    }
}
