using System.Diagnostics;
using System.Text.Json.Serialization;
using Ugevr;

namespace UGEVR.Controller;

internal sealed record RuntimeSelection(string Runtime, string NativePlugin, string? Injector)
{
    internal const string Setting = "Rendering.Runtime";
    internal const string LegacyInjector = "UnityVRInjector.V5.dll";
    internal const string DefaultInjector = "UnityVRInjector.dll";
    internal const string PluginDirectory = "BepInEx/plugins/UnityVRInjector/";
    internal const string LegacyPath = PluginDirectory + LegacyInjector;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Refusal { get; init; }

    internal static bool MonolithicFamily(string? version) =>
        version != null && (version.StartsWith("4.", StringComparison.Ordinal) ||
            version.StartsWith("5.", StringComparison.Ordinal) ||
            version.StartsWith("2017.1.", StringComparison.Ordinal));

    internal static string? MonoInjector(bool mono, string? versionFamily)
    {
        if (!mono) return null;
        if (!MonolithicFamily(versionFamily)) return DefaultInjector;
        // Earlier monolithic players may expose Camera.Render but lack the
        // canvas and camera APIs required by the shared injector.
        return MonoBuildProfile(versionFamily) != null ||
            versionFamily!.StartsWith("5.6.", StringComparison.Ordinal) ||
            versionFamily.StartsWith("2017.1.", StringComparison.Ordinal) ? LegacyInjector : null;
    }

    internal static string? MonoBuildProfile(string? versionFamily)
    {
        if (versionFamily == null) return null;
        if (versionFamily.StartsWith("5.2.", StringComparison.Ordinal)) return "Unity52";
        if (versionFamily.StartsWith("5.3.", StringComparison.Ordinal)) return "Unity53";
        if (versionFamily.StartsWith("5.4.", StringComparison.Ordinal)) return "Unity54";
        if (versionFamily.StartsWith("5.5.", StringComparison.Ordinal)) return "Unity55";
        return null;
    }

    // Build hints for isolated integer-event tests. Never feed these profiles
    // into MonoInjector, which controls automatic deployment.
    internal static string? ExperimentalMonoProfile(string? versionFamily) =>
        Version.TryParse(versionFamily, out var version) ? version switch
        {
            { Major: 4, Minor: >= 2 and <= 7, Build: >= 0 } => "UnityEarly",
            { Major: 5, Minor: 0, Build: 0 } => "UnityEarly",
            { Major: 5, Minor: 0, Build: >= 2 } => "Unity50",
            { Major: 5, Minor: 1, Build: >= 0 } => "Unity51",
            _ => null
        } : null;

    internal static bool RequiresLegacyRenderBridge(string? versionFamily) =>
        versionFamily != null && (versionFamily.StartsWith("4.", StringComparison.Ordinal) ||
            versionFamily.StartsWith("5.0.", StringComparison.Ordinal) ||
            versionFamily.StartsWith("5.1.", StringComparison.Ordinal) ||
            versionFamily.StartsWith("5.2.", StringComparison.Ordinal));

    internal static string PluginArchitecture(string machine) => machine == "x86" ? "x86" : "x86_64";
    internal static string PluginPath(string executable, string machine) =>
        $"{Path.GetFileNameWithoutExtension(executable)}_Data/Plugins/{PluginArchitecture(machine)}/{RuntimeDiscovery.D3D12}";

    internal static bool RequestsD3D12(IEnumerable<string> arguments)
    {
        var flags = arguments.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!flags.Contains("-force-d3d12")) return false;
        if (flags.Contains("-force-d3d11") || flags.Contains("-force-vulkan") || flags.Contains("-force-glcore"))
            throw new ArgumentException("Choose only one graphics API.");
        return true;
    }

    internal static bool ForcesOtherGraphics(IEnumerable<string> arguments) =>
        arguments.Any(arg => arg.ToLowerInvariant() is "-force-d3d9" or "-force-vulkan" or "-force-opengl"
            or "-force-gles" or "-force-gles20" or "-force-gles30" or "-force-gles31" or "-force-gles32"
            || arg.StartsWith("-force-glcore", StringComparison.OrdinalIgnoreCase));

    internal static string? LegacyRefusal(string? injector, string runtime, bool nonD3D11, WrapperFacts? scheduler)
    {
        if (injector != LegacyInjector) return null;
        if (nonD3D11) return "The monolithic Mono injector requires D3D11.";
        if (runtime == "openxr" && scheduler is not { Missing.Length: 0, Sources.Length: 1 })
            return "OpenXR requires CommandBuffer.IssuePluginEventAndData and Graphics.ExecuteCommandBuffer. Select OpenVR.";
        return null;
    }

    internal static RuntimeSelection Select(string root, string requested, bool d3d12, string? injector,
        string? explicitLoader = null, string? executable = null, bool x86 = false, WrapperFacts? scheduler = null,
        bool otherGraphics = false)
    {
        requested = RuntimeDiscovery.Validate(requested);
        if (LegacyRefusal(injector, requested, d3d12 || otherGraphics, scheduler) is { } refusal)
            return new(requested, "unavailable", injector) { Refusal = refusal };
        if (requested == "auto" && LegacyRefusal(injector, "openxr", d3d12, scheduler) != null)
            requested = "openvr";
        string? dataPath = executable == null ? null : Path.Combine(root, Path.GetFileNameWithoutExtension(executable) + "_Data");
        string? loader = RuntimeDiscovery.Resolve(requested, root, d3d12, explicitLoader, dataPath, x86);
        return new(loader == null ? "openvr" : "openxr", RuntimeDiscovery.Plugin(d3d12, loader != null), injector);
    }

    internal static bool RequiresOpenVrProfile(ProfileResolution? profile) =>
        profile?.Values.Any(p => p.Key != Setting && !ProfileModel.PerformanceEnvironment.ContainsKey(p.Key) &&
                !ProfileModel.PortalKeys.Any(key => p.Key == "Rendering." + key) &&
                p.Value.Source != "built_in" &&
                p.Value.Value != ProfileModel.Settings[p.Key].DefaultValue) == true;

    internal static void Plan(Options options, Dictionary<string, string> launch, string payload,
        string? injector, ProfileResolution? profile, WrapperFacts? scheduler = null)
    {
        var args = options.All("game-arg").ToArray();
        var requested = options.Has("runtime") ? RuntimeDiscovery.Validate(options.Required("runtime"))
            : profile?.Values[Setting].Value ?? "auto";
        string? explicitLoader = null;
        int flag = Array.FindIndex(args, a => a.StartsWith(RuntimeDiscovery.Option, StringComparison.OrdinalIgnoreCase));
        if (flag >= 0)
        {
            bool bare = args[flag].Equals(RuntimeDiscovery.Option, StringComparison.OrdinalIgnoreCase) &&
                (flag + 1 == args.Length || args[flag + 1].StartsWith('-'));
            if (!bare) explicitLoader = new SessionRoute([launch["executable"], .. args]).PathToLoader;
            else if (args.Skip(flag + 1).Any(a => a.StartsWith(RuntimeDiscovery.Option, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Use -ugevrOpenXR once.");
            if (requested == "openvr" && options.Has("runtime"))
                throw new ArgumentException("An explicit OpenXR loader conflicts with --runtime openvr.");
            requested = "openxr";
        }

        if (launch.ContainsKey("il2cpp_bootstrap_enabled"))
        {
            bool dx12 = RequestsD3D12(args);
            var privateRoot = Path.Combine(payload, PlayerInspection.NativeDirectory);
            var data = Path.Combine(payload, Path.GetFileNameWithoutExtension(launch["executable"]) + "_Data");
            if (!options.Has("runtime") && explicitLoader == null && requested == "auto" &&
                Environment.GetEnvironmentVariable("UGEVR_VR_RUNTIME") is { Length: > 0 } preference)
                requested = RuntimeDiscovery.Validate(preference);
            var machine = launch["player_architecture"];
            bool plugin = File.Exists(Path.Combine(payload, RuntimeDiscovery.D3D12)) ||
                File.Exists(Path.Combine(payload, PluginPath(launch["executable"], machine)));
            if (dx12 && !plugin) throw new FileNotFoundException("Missing Unity D3D12 plugin.");
            bool usePlugin = dx12 || (plugin && !File.Exists(Path.Combine(privateRoot, RuntimeDiscovery.Host)) &&
                !args.Contains("-force-d3d11", StringComparer.OrdinalIgnoreCase));
            string? loader = RuntimeDiscovery.Resolve(requested, usePlugin ? payload : privateRoot, usePlugin, explicitLoader, data, machine == "x86");
            if (loader != null) launch["il2cpp_openxr_loader"] = loader;
            launch["requested_runtime"] = loader == null ? "openvr" : "openxr";
            launch["requested_runtime_preference"] = requested;
            launch["native_plugin"] = dx12 ? RuntimeDiscovery.D3D12 : loader == null ? "openvr_api.dll" : RuntimeDiscovery.Host;
            return;
        }

        // Portal geometry is consumed at startup on both runtimes.
        // The standalone reporter has no OpenVR command channel or preset acknowledgement.
        bool openVrOnly = options.Has("provider-exe") || options.Has("game-preset") || options.Has("render-preset") ||
            options.Has("render-scale") || options.Boolean("snapshot-camera", false) ||
            RequiresOpenVrProfile(profile);
        if (openVrOnly && requested == "openxr")
            throw new ArgumentException("Standalone OpenXR cannot apply OpenVR launch settings, presets or providers.");
        var selected = Select(payload, openVrOnly ? "openvr" : requested, RequestsD3D12(args), injector, explicitLoader,
            launch["executable"], launch.GetValueOrDefault("player_architecture") == "x86", scheduler, ForcesOtherGraphics(args));
        if (selected.Refusal != null) throw new ArgumentException(selected.Refusal);
        if (selected.Runtime == "openvr" && args.Any(a => a.StartsWith("-ugevrDepth", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Matched depth requires OpenXR.");
        launch["requested_runtime"] = selected.Runtime;
        launch["requested_runtime_preference"] = requested;
        launch["native_plugin"] = selected.NativePlugin;
        if (selected.Injector != null) launch["injector_payload"] = selected.Injector;
    }

    internal static void Configure(ProcessStartInfo start, IReadOnlyDictionary<string, string> session)
    {
        var runtime = session.GetValueOrDefault("requested_runtime", "openvr");
        var env = start.Environment;
        env["UGEVR_RUNTIME"] = runtime;
        env.Remove("UGEVR_FRAME_STANDALONE");
        env.Remove("UGEVR_FRAME_RUNTIME");
        env.Remove("UGEVR_FRAME_OPENXR_ID");
        if (session.GetValueOrDefault("il2cpp_bootstrap_enabled") == "true")
        {
            env["UGEVR_SESSION_ID"] = session["run_id"];
            env["UGEVR_VR_RUNTIME"] = session.GetValueOrDefault("requested_runtime_preference", runtime);
            env.Remove("UGEVR_OPENXR_LOADER");
            if (session.TryGetValue("il2cpp_openxr_loader", out var loader)) env["UGEVR_OPENXR_LOADER"] = loader;
            return;
        }
        if (runtime == "openvr")
        {
            env["UGEVR_SESSION_ID"] = session["run_id"];
            return;
        }
        if (runtime != "openxr") throw new FormatException("Unknown launch runtime.");
        // Reuse the standalone OpenXR heartbeat without granting OpenVR command ownership.
        env.Remove("UGEVR_SESSION_ID");
        env["UGEVR_FRAME_STANDALONE"] = "1";
        env["UGEVR_FRAME_RUNTIME"] = "openxr";
        env["UGEVR_FRAME_OPENXR_ID"] = session["run_id"];
    }
}

// BepInEx scans every plugin DLL. Only the selected variant may enter the
// game directory. Keep the distribution immutable and let the existing
// deployment receipt own conflicts and restoration of the canonical target.
internal sealed class RuntimePayload : IDisposable
{
    readonly DirectoryInfo stage = Directory.CreateTempSubdirectory("UGEVR-runtime-");
    internal string Root => stage.FullName;

    internal static RuntimePayload? Prepare(string source, string? injector, string executable, string machine = "x64",
        bool stageGraphicsPlugin = true)
    {
        bool native = injector == null && File.Exists(Path.Combine(source, "UGEVR", "UgevrIl2CppPlayer.dll"));
        if (injector == null && !native) return null;
        bool legacy = injector == RuntimeSelection.LegacyInjector;
        bool variants = File.Exists(Path.Combine(source, RuntimeSelection.LegacyPath));
        if (legacy && !variants) throw new FileNotFoundException($"Missing {RuntimeSelection.LegacyInjector} payload.");
        if (!variants && (!stageGraphicsPlugin || !File.Exists(Path.Combine(source, RuntimeDiscovery.D3D12)))) return null;
        var payload = new RuntimePayload();
        try
        {
            var relative = Path.GetRelativePath(source, payload.Root);
            if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("The runtime staging directory must be outside the distribution.");
            Copy(new DirectoryInfo(source));
            return payload;
        }
        catch { payload.Dispose(); throw; }

        void Copy(DirectoryInfo directory)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Runtime deployment cannot cross a reparse point.");
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Runtime deployment cannot cross a reparse point.");
                if (entry is DirectoryInfo child) { Copy(child); continue; }
                var relative = Path.GetRelativePath(source, entry.FullName).Replace('\\', '/');
                const string canonical = RuntimeSelection.PluginDirectory + RuntimeSelection.DefaultInjector;
                if (relative.Equals(RuntimeSelection.LegacyPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (!legacy) continue;
                    relative = canonical;
                }
                else if (legacy && relative.Equals(canonical, StringComparison.OrdinalIgnoreCase)) continue;
                else if (stageGraphicsPlugin && relative.Equals(RuntimeDiscovery.D3D12, StringComparison.OrdinalIgnoreCase))
                    relative = RuntimeSelection.PluginPath(executable, machine);
                var target = Path.Combine(payload.Root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(entry.FullName, target);
            }
        }
    }

    public void Dispose() => stage.Delete(recursive: true);
}
