using System.Diagnostics;
using Ugevr;

namespace UGEVR.Controller;

internal sealed record RuntimeSelection(string Runtime, string NativePlugin, string? Injector)
{
    internal const string Setting = "Rendering.Runtime";
    internal const string LegacyInjector = "UnityVRInjector.V5.dll";
    internal const string DefaultInjector = "UnityVRInjector.dll";
    internal const string PluginDirectory = "BepInEx/plugins/UnityVRInjector/";
    internal const string LegacyPath = PluginDirectory + LegacyInjector;

    internal static string? MonoInjector(bool mono, string? versionFamily) =>
        !mono ? null : versionFamily?.StartsWith("5.", StringComparison.Ordinal) == true ? LegacyInjector : DefaultInjector;

    internal static EngineAdapterFacts CheckLegacyWrappers(EngineAdapterFacts adapter, List<ArtifactFacts> artifacts)
    {
        // Unity 5 predates CoreModule. Require the same exact public methods in
        // one monolithic assembly, preserving all other inspection refusals.
        if (adapter.Route != "mono_wrapper_gap" || adapter.MonoWrappers.Sources.Length != 0) return adapter;
        var engines = artifacts.Where(a => a.Role == "managed_inventory" && a.Pe?.Managed?.AssemblyName == "UnityEngine").ToArray();
        if (engines.Length != 1) return adapter;
        var methods = engines[0].Pe!.Managed!.EngineMethods;
        var required = adapter.MonoWrappers.Missing;
        if (!required.All(methods.Contains)) return adapter;
        return adapter with
        {
            Route = AdapterLaunch.MonoCandidate,
            MonoWrappers = new(required, [], [engines[0].Path]),
            NextStep = "Validate the Unity 5 Mono injector and stereo output on this exact build."
        };
    }

    internal static bool RequestsD3D12(IEnumerable<string> arguments)
    {
        var flags = arguments.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!flags.Contains("-force-d3d12")) return false;
        if (flags.Contains("-force-d3d11") || flags.Contains("-force-vulkan") || flags.Contains("-force-glcore"))
            throw new ArgumentException("Choose only one graphics API.");
        return true;
    }

    internal static RuntimeSelection Select(string root, string requested, bool d3d12, string? injector,
        string? explicitLoader = null, string? executable = null)
    {
        string? dataPath = executable == null ? null : Path.Combine(root, Path.GetFileNameWithoutExtension(executable) + "_Data");
        string? loader = RuntimeDiscovery.Resolve(requested, root, d3d12, explicitLoader, dataPath);
        return new(loader == null ? "openvr" : "openxr", RuntimeDiscovery.Plugin(d3d12, loader != null), injector);
    }

    internal static void Plan(Options options, Dictionary<string, string> launch, string payload,
        string? injector, ProfileResolution? profile)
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

        // The standalone reporter has no OpenVR command channel or preset acknowledgement.
        bool openVrOnly = options.Has("provider-exe") || options.Has("game-preset") || options.Has("render-preset") ||
            options.Has("render-scale") || options.Boolean("snapshot-camera", false) || launch.ContainsKey("il2cpp_bootstrap_enabled") ||
            profile?.Values.Any(p => p.Key != Setting && p.Value.Source != "built_in" &&
                p.Value.Value != ProfileModel.Settings[p.Key].DefaultValue) == true;
        if (openVrOnly && requested == "openxr")
            throw new ArgumentException("Standalone OpenXR cannot apply OpenVR launch settings, presets, providers or IL2CPP.");
        var selected = Select(payload, openVrOnly ? "openvr" : requested, RequestsD3D12(args), injector, explicitLoader, launch["executable"]);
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

    internal static RuntimePayload? Prepare(string source, string? injector, string executable)
    {
        if (injector == null) return null;
        bool legacy = injector == RuntimeSelection.LegacyInjector;
        bool variants = File.Exists(Path.Combine(source, RuntimeSelection.LegacyPath));
        if (legacy && !variants) throw new FileNotFoundException("Missing Unity 5 Mono injector payload.");
        if (!variants && !File.Exists(Path.Combine(source, RuntimeDiscovery.D3D12))) return null;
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
                else if (relative.Equals(RuntimeDiscovery.D3D12, StringComparison.OrdinalIgnoreCase))
                    relative = Path.GetFileNameWithoutExtension(executable) + "_Data/Plugins/x86_64/" + RuntimeDiscovery.D3D12;
                var target = Path.Combine(payload.Root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(entry.FullName, target);
            }
        }
    }

    public void Dispose() => stage.Delete(recursive: true);
}
