using Ugevr;
using Ugevr.Il2Cpp;

namespace UGEVR.Controller;

// Loader identity is separate from backend evidence. No target assembly is loaded.
internal sealed record LoaderProduct(string State, string? Product, string[] Missing, string[] Mismatched);

// Desktop review uses the same build pin and engine binding as session startup.
public static class DesktopPayload
{
    public static void ValidateMono(string executable, string build, string adapterPin, string? distribution)
    {
        if (!AdapterLaunch.ValidFingerprint(adapterPin))
            throw new InvalidOperationException("Review the player before selecting a payload.");
        var plan = PlayerInspection.CheckLaunch(executable, build, adapterPin, distribution, Path.GetDirectoryName(executable));
        if (plan.Adapter.Launch.IsIl2Cpp || plan.Loader == "development_helper")
            throw new InvalidOperationException("A complete Mono player and payload are required.");
    }
}

internal sealed partial class PlayerInspection
{
    // Windows x64 release 5.4.23.5, archive SHA-256 82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4.
    // Match the bootstrap, its original configuration and every core DLL.
    static readonly Dictionary<string, string> MonoLoader = new(StringComparer.OrdinalIgnoreCase)
    {
        [".doorstop_version"] = "75a2f501000d4fe28f74bc7ee66dae5581959d28b6c44f0c1b0c05cd5ba261e6",
        ["doorstop_config.ini"] = "4d5c6dfa0f771c6a5b1b0c559aca0bd0ece7d08b08fff894708dc3b73ce73cfc",
        ["winhttp.dll"] = "8c6cdbc38836dee87e3368f5de1994d7c0ccebf29e4ce7aba3c0981f9375412c",
        ["BepInEx/core/0Harmony.dll"] = "1a21cc03424fc82c3dd1346905d16494536b9595ae4162228d99fb7c285c1031",
        ["BepInEx/core/0Harmony20.dll"] = "c755a5ab2712915a32f9a850d580a8c1b70ff1653bc76600f2767aa8ffccc663",
        ["BepInEx/core/BepInEx.dll"] = "8255b28902886085c578b9e427d3073c97002db85176d2090cdeda90ef14ce70",
        ["BepInEx/core/BepInEx.Harmony.dll"] = "00c8f2ac48593e4d45ce4eb26ce4e68b18113c5c489b38b8bf0850f65830d601",
        ["BepInEx/core/BepInEx.Preloader.dll"] = "55d3895351a9d16b63b6f35f1c01b44ac650979e853d0bd3a442b92a082af64f",
        ["BepInEx/core/HarmonyXInterop.dll"] = "7ce1342d3afa0334b59a3e38c0aed15e162b9abe9d46f95f34be44af47f3b493",
        ["BepInEx/core/Mono.Cecil.dll"] = "7ae470288fff4a402899c254d0a76cefef55877f5c54f96e83c797cc5bb6e2f6",
        ["BepInEx/core/Mono.Cecil.Mdb.dll"] = "5896d1898f616701fff18f3b2c71e6b844d2390ef9f41e1c5fccce8cb27c698e",
        ["BepInEx/core/Mono.Cecil.Pdb.dll"] = "174db44a067f58561510af746f3caeb032037762c57a31c8d9ee32db25174984",
        ["BepInEx/core/Mono.Cecil.Rocks.dll"] = "54ac539fb5ddc8b44c0e9acd0fcb7324f89d1a072edf8ebc1b06dd691e3d3927",
        ["BepInEx/core/MonoMod.RuntimeDetour.dll"] = "40e49bb314391cd7bddc2644f8553eeba92c194b940836b103df16955c464e0c",
        ["BepInEx/core/MonoMod.Utils.dll"] = "9d1495f147ac93c4f81f84538c1a326e8f8a6aefc78d6289d798f3ce1162c5e9",
    };
    // BepInEx_win_x86_5.4.23.5.zip shares all managed files and configuration with x64.
    const string MonoX86BootstrapHash = "cc643b54484f694a8e0e6641cac79d74141009afc9e24d826f6fd7fd48fd182a";

    static readonly string[] StartupFileNames =
    [
        "BepInEx", "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "MelonLoader", "dotnet/coreclr.dll"
    ];
    static readonly string[] ForeignLoaderPaths =
    [
        "MelonLoader/MelonLoader.dll", "version.dll", "winmm.dll", "dxgi.dll", "d3d11.dll"
    ];
    static readonly string[] DisallowedPayloadNames =
    [
        "UnityPlayer.dll", "GameAssembly.dll", "Mono", "MonoBleedingEdge"
    ];
    const string Injector = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll";
    internal const string Il2CppPluginDirectoryPrefix = "BepInEx/plugins/UnityVRInjector/";
    internal const string Il2CppStereoRuntimeDllName = Il2CppModules.StereoDllFileName;
    internal const string NativeDirectory = "UGEVR";
    internal static readonly Dictionary<string, string> NativePayload = new(StringComparer.OrdinalIgnoreCase)
    {
        [NativeDirectory + "/UGEVR.OpenXR.dll"] = "UgevrXr11Create",
        ["UgevrUnityD3D12.dll"] = "UgevrD3D12Status",
        ["version.dll"] = "UgevrIl2CppProxy",
        [NativeDirectory + "/UgevrIl2CppPlayer.dll"] = "UgevrIl2CppTick",
        [NativeDirectory + "/" + Il2CppStereoRuntimeDllName] = "UgevrIl2Cpp_RenderStereoFrame",
        [NativeDirectory + "/openvr_api.dll"] = "VR_InitInternal",
    };
    internal static readonly string[] Il2CppNativeRuntimeFileNames =
        Array.ConvertAll(Il2CppModules.Modules, module => module.File);
    static IEnumerable<string> ShippedXrPluginRelativePaths(string machine)
    {
        foreach (var directory in new[] { "Plugins/" + RuntimeSelection.PluginArchitecture(machine), "Plugins" })
            foreach (var name in new[] { "UnityOpenXR.dll", "openxr_loader.dll", "openvr_api.dll" })
                yield return directory + "/" + name;
    }
    LoaderProduct product = new("incomplete", null, [], []);

    internal static bool HasStartupFiles(string root)
    {
        for (int i = 0; i < StartupFileNames.Length; ++i)
            if (Path.Exists(Path.Combine(root, StartupFileNames[i]))) return true;
        return false;
    }

    static bool PlayerFile(string path)
    {
        string name = Path.GetFileName(path);
        return name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase) ||
            DisallowedPayloadNames.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    // A backend-only payload must not take the non-player helper shortcut.
    internal static bool RequiresPayloadCheck(string directory)
    {
        if (HasStartupFiles(directory) || Path.Exists(Path.Combine(directory, "version.dll"))) return true;
        var probe = new PlayerInspection(Path.Combine(directory, "winhttp.dll"));
        return probe.Entries(directory).Any(PlayerFile) || !probe.discoveryComplete;
    }

    LoaderProduct ReadProduct(bool directPlayer = false, string machine = "x64")
    {
        var core = Entries(Path.Combine(root, "BepInEx", "core"));
        var extraList = new List<string>();
        for (int i = 0; i < core.Length; ++i)
        {
            string rel = Relative(core[i]);
            if (rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !MonoLoader.ContainsKey(rel))
                extraList.Add(rel);
        }
        var extra = extraList.Count == 0 ? [] : extraList.ToArray();

        var byPath = new Dictionary<string, ArtifactFacts>(artifacts.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < artifacts.Count; ++i)
            byPath.TryAdd(artifacts[i].Path, artifacts[i]);

        ArtifactFacts Read(string path)
        {
            if (byPath.TryGetValue(path, out var existing)) return existing;
            var inspected = Inspect(path, "loader_product", "bytes");
            byPath.TryAdd(inspected.Path, inspected);
            return inspected;
        }

        var files = new ArtifactFacts[MonoLoader.Count];
        int fileIndex = 0;
        bool v5 = false;
        foreach (var key in MonoLoader.Keys)
        {
            var f = Read(key);
            files[fileIndex++] = f;
            if (f.State != "absent" && (f.Path is "BepInEx/core/BepInEx.dll" or "BepInEx/core/BepInEx.Preloader.dll" ||
                !directPlayer && f.Path.StartsWith("BepInEx/core/BepInEx.", StringComparison.OrdinalIgnoreCase)))
                v5 = true;
        }

        var foreignList = new List<string>();
        for (int i = 0; i < ForeignLoaderPaths.Length; ++i)
        {
            var f = Read(ForeignLoaderPaths[i]);
            if (directPlayer && f.Path == "version.dll" && IsNativeComponent(f, machine)) continue;
            if (f.State != "absent") foreignList.Add(f.Path);
        }
        var foreign = foreignList.Count == 0 ? [] : foreignList.ToArray();

        // BepInEx 6 pre.1 uses Unhollower and bundled Mono. Its generated
        // assemblies cannot establish Il2CppInterop or game-owned Mono APIs.
        List<string> legacy = [];
        foreach (string path in Il2CppPreflight.UnhollowerPaths)
            if (Inspect(path, "unhollower_candidate", directPlayer ? "pe" : "bytes").State != "absent") legacy.Add(path);
        bool interop = Read("BepInEx/interop/Il2Cppmscorlib.dll").State != "absent"
            || Read("BepInEx/interop/UnityEngine.CoreModule.dll").State != "absent"
            || Read("dotnet/coreclr.dll").State != "absent";
        bool v6 = legacy.Count != 0;
        for (int i = 0; i < extra.Length; ++i)
        {
            string p = extra[i];
            if (p.EndsWith("/BepInEx.Core.dll", StringComparison.OrdinalIgnoreCase)) v6 = true;
            if (p.Contains("/Il2CppInterop.", StringComparison.OrdinalIgnoreCase)
                || p.EndsWith("/BepInEx.Unity.IL2CPP.dll", StringComparison.OrdinalIgnoreCase))
            {
                interop = true;
                break;
            }
        }
        v6 |= interop;
        bool plugin = Read(Injector).State != "absent";
        if (!discoveryComplete) return new("incomplete", null, [], []);
        if (foreign.Length != 0 || (v6 && (v5 || plugin))) return new("mixed_or_foreign", null, [], foreign);
        if (directPlayer && !plugin && !v5 && !(legacy.Count != 0 && interop))
        {
            // A separate version proxy leaves Doorstop, its config and managed plugins untouched.
            bool hosted = Read(Il2CppPreflight.Host).Pe?.Managed?.AssemblyName == "BepInEx.Unity.IL2CPP" ||
                          artifacts.Any(a => a.Path == Il2CppPreflight.LegacyHost && a.Pe?.Managed?.AssemblyName == "BepInEx.IL2CPP");
            bool clean = !v6 && extra.Length == 0 && files.All(f => f.State == "absent");
            var bootstrap = Read("winhttp.dll");
            var clr = Read("dotnet/coreclr.dll");
            if ((clean || hosted) && (bootstrap.State == "absent" || bootstrap.NativeDll?.Machine == machine) &&
                (clr.State == "absent" || clr.NativeDll?.Machine == machine))
                return new(IsNativeComponent(Read("version.dll"), machine) ? AdapterLaunch.Il2CppNative : AdapterLaunch.Il2CppCandidate,
                           AdapterLaunch.Il2CppProduct(machine), [], []);
        }
        if (legacy.Count != 0)
            return new(interop ? "mixed_or_foreign" : "partial_or_unknown", null, [], legacy.ToArray());
        if (v6)
        {
            var probe = Il2CppPreflight.Describe(artifacts);
            if (probe == null) return new("partial_or_unknown", null, [], extra);
            return new(probe.MissingLoaderFiles.Length == 0 && probe.UnverifiedLoaderFiles.Length == 0
                ? "diagnostic_pins_only" : "partial_or_unknown", probe.DiagnosticLoader,
                probe.MissingLoaderFiles, probe.UnverifiedLoaderFiles);
        }
        var pluginEntries = Entries(Path.Combine(root, "BepInEx", "plugins"));
        var patcherEntries = Entries(Path.Combine(root, "BepInEx", "patchers"));
        var injectorDirEntries = Entries(Path.Combine(root, "BepInEx", "plugins", "UnityVRInjector"));
        if (!discoveryComplete) return new("incomplete", null, [], []);
        var unknownList = new List<string>(8);
        for (int i = 0; i < pluginEntries.Length && unknownList.Count < 8; ++i)
        {
            string rel = Relative(pluginEntries[i]);
            if (!rel.Equals("BepInEx/plugins/UnityVRInjector", StringComparison.OrdinalIgnoreCase))
                unknownList.Add(rel);
        }
        for (int i = 0; i < patcherEntries.Length && unknownList.Count < 8; ++i)
            unknownList.Add(Relative(patcherEntries[i]));
        for (int i = 0; i < injectorDirEntries.Length && unknownList.Count < 8; ++i)
        {
            string rel = Relative(injectorDirEntries[i]);
            if (!rel.Equals(Injector, StringComparison.OrdinalIgnoreCase) &&
                !(AllowInjectorVariants && rel.Equals(RuntimeSelection.LegacyPath, StringComparison.OrdinalIgnoreCase)))
                unknownList.Add(rel);
        }
        if (unknownList.Count != 0) return new("mixed_or_foreign", null, [], unknownList.ToArray());

        bool allAbsent = true;
        var missingList = new List<string>();
        var mismatchList = new List<string>();
        for (int i = 0; i < files.Length; ++i)
        {
            var f = files[i];
            if (f.State == "absent")
            {
                missingList.Add(f.Path);
            }
            else
            {
                allAbsent = false;
                string expectedHash = machine == "x86" && f.Path == "winhttp.dll" ? MonoX86BootstrapHash : MonoLoader[f.Path];
                if (f.State != "observed" || f.Sha256 != expectedHash)
                    mismatchList.Add(f.Path);
            }
        }
        if (!plugin && extra.Length == 0 && allAbsent)
            return new("absent", null, [], []);
        if (extra.Length != 0) mismatchList.AddRange(extra);
        string[] missing = missingList.Count == 0 ? [] : missingList.ToArray();
        string[] mismatch = mismatchList.Count == 0 ? [] : mismatchList.ToArray();
        return new(missing.Length == 0 && mismatch.Length == 0 ? AdapterLaunch.MonoPinned : "partial_or_unknown",
                   AdapterLaunch.MonoProduct(machine), missing, mismatch);
    }

    // Only the distribution probe may see two injector variants. The deployed
    // loader must still see exactly one canonical plugin.
    bool AllowInjectorVariants { get; init; }

    static bool IsNativeComponent(ArtifactFacts artifact, string machine, string? payloadPath = null) =>
        artifact.NativeDll is { } dll && dll.Machine == machine &&
        NativePayload.TryGetValue(payloadPath ?? artifact.Path, out var marker) && dll.RetainedExportNames.Contains(marker);

    internal static bool HasMonoX86Payload(string directory)
    {
        try
        {
            var launch = new AdapterLaunch(AdapterLaunch.MonoCandidate, null, null, null, "x86");
            RequirePayload(launch, directory, true, RuntimeSelection.DefaultInjector, "");
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    void RequireMonoBridge(string machine)
    {
        foreach (string native in new[] { RuntimeDiscovery.OpenVr, "openvr_api.dll" })
            if (Inspect(native, "mono_native_runtime_candidate").NativeDll?.Machine != machine)
                throw new InvalidOperationException($"Expected {machine} Mono native DLL: {native}.");
    }

    internal static void RequireDesktopGraphics(LaunchPlan plan, string executable, string? distribution,
        string runtime, bool d3d12)
    {
        var launch = plan.Adapter.Launch;
        var directory = distribution ?? Path.GetDirectoryName(executable)!;
        var probe = new PlayerInspection(Path.Join(directory, Path.GetFileName(executable)));
        string machine = launch.PlayerArchitecture!;
        void Require(string path)
        {
            if (probe.Inspect(path, "desktop_native_runtime_candidate").NativeDll?.Machine != machine)
                throw new InvalidOperationException($"Expected {machine} native runtime DLL: {path}.");
        }
        // CheckLaunch already checked both bridge files for x86 and monolithic Mono.
        if (!launch.IsIl2Cpp && !launch.IsX86 && plan.InjectorPayload != RuntimeSelection.LegacyInjector)
            probe.RequireMonoBridge(machine);
        if (runtime == "openxr")
            Require(launch.IsIl2Cpp ? NativeDirectory + "/" + RuntimeDiscovery.Host : RuntimeDiscovery.Host);
        if (d3d12)
            Require(distribution == null ? RuntimeSelection.PluginPath(executable, machine) : RuntimeDiscovery.D3D12);
    }

    static string[] RequirePayload(AdapterLaunch launch, string directory, bool distribution, string? injector, string executable,
        string? engineHash = null)
    {
        var probe = new PlayerInspection(Path.Combine(directory, launch.IsIl2Cpp ? "version.dll" : "winhttp.dll"))
            { AllowInjectorVariants = distribution && !launch.IsIl2Cpp };
        try
        {
            if (distribution && probe.Entries(directory).Any(PlayerFile))
                throw new InvalidOperationException($"{launch.LoaderPrefix} preflight refused player backend files in the distribution.");
            if (!launch.IsIl2Cpp)
            {
                var loader = probe.ReadProduct(machine: launch.PlayerArchitecture!);
                if (launch.IsX86) probe.RequireMonoBridge("x86");
                bool legacy = injector == RuntimeSelection.LegacyInjector;
                var selected = legacy && distribution ? RuntimeSelection.LegacyPath : Injector;
                if (loader.State == AdapterLaunch.MonoPinned)
                {
                    var plugin = probe.Inspect(selected, "injector", "pe").Pe?.Managed;
                    if (legacy)
                    {
                        if (plugin is not { AssemblyName: "UnityVRInjector.V5", UnityEngineSha256: { } reference } ||
                            !reference.Equals(engineHash, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Loader preflight refused. Supply {RuntimeSelection.LegacyInjector} built against the selected UnityEngine.dll.");
                        if (!launch.IsX86) probe.RequireMonoBridge(launch.PlayerArchitecture!);
                        return [];
                    }
                    if (plugin?.AssemblyName == "UnityVRInjector") return [];
                }
                throw new InvalidOperationException($"Loader preflight refused ({loader.State}). Supply the complete pinned {launch.PlayerArchitecture} Mono distribution with its injector.");
            }

            if (distribution)
            {
                // Deploy-Session copies the entire selected tree. Never mix a Mono payload into it.
                foreach (var path in probe.Entries(directory).Concat(probe.Entries(Path.Combine(directory, NativeDirectory))))
                {
                    string relative = probe.Relative(path);
                    if (relative != NativeDirectory && !NativePayload.ContainsKey(relative))
                        throw new InvalidOperationException($"IL2CPP loader preflight refused unexpected payload entry: {relative}.");
                }
                if (!probe.discoveryComplete)
                    throw new InvalidOperationException("IL2CPP loader preflight refused incomplete payload inventory.");
            }
            foreach (string path in NativePayload.Keys)
            {
                var artifact = probe.Inspect(path, "il2cpp_native_runtime_candidate");
                if (!distribution && path == RuntimeDiscovery.D3D12)
                {
                    // A prepared player can also have an adjacent plugin. Check both locations.
                    if (artifact.State != "absent") RequireComponent(path, artifact);
                    artifact = probe.Inspect(RuntimeSelection.PluginPath(executable, launch.PlayerArchitecture!),
                        "il2cpp_native_runtime_candidate");
                }
                if (artifact.State == "absent" && path is "UGEVR/UGEVR.OpenXR.dll" or "UgevrUnityD3D12.dll") continue;
                if (artifact.State == "absent")
                    throw new InvalidOperationException($"IL2CPP loader preflight refused (missing_native_runtime): {path} is required.");
                RequireComponent(path, artifact);
            }
            return [Il2CppStereoRuntimeDllName];

            void RequireComponent(string path, ArtifactFacts artifact)
            {
                if (!IsNativeComponent(artifact, launch.PlayerArchitecture!, path))
                    throw new InvalidOperationException($"IL2CPP loader preflight refused (invalid_native_runtime): expected {launch.PlayerArchitecture} native {artifact.Path} with {NativePayload[path]}.");
            }
        }
        catch (InspectionRefusal error)
        {
            throw new InvalidOperationException($"{launch.LoaderPrefix} preflight refused ({error.Code}). Inspect a complete local distribution.");
        }
    }
}
