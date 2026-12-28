namespace UGEVR.Controller;

// Loader identity is separate from backend evidence. No target assembly is loaded.
internal sealed record LoaderProduct(string State, string? Product, string[] Missing, string[] Mismatched);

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
    const string MonoProduct = "BepInEx_win_x64_5.4.23.5";
    internal const string Il2CppProduct = "BepInEx_UnityIL2CPP_win_x64_6.0.0-be.794+54792c7";
    internal const string Il2CppPluginDirectoryPrefix = "BepInEx/plugins/UnityVRInjector/";
    internal const string Il2CppStereoRuntimeDllName = "UgevrIl2CppStereoRuntime.dll";
    internal const string RenderBridgeDllName = "UnityVRRenderBridge.dll";
    internal static readonly string[] Il2CppNativeRuntimeFileNames =
    [
        Il2CppStereoRuntimeDllName,
        "UgevrIl2CppCanvasInput.dll",
        "UgevrIl2CppCameraRig.dll",
        "UgevrIl2CppSceneDiscovery.dll",
        "UgevrIl2CppDepthTexture.dll",
        "UgevrIl2CppAudioListener.dll",
        "UgevrIl2CppTimePhysics.dll",
    ];
    internal static readonly string[] ShippedXrPluginRelativePaths =
    [
        "Plugins/x86_64/UnityOpenXR.dll",
        "Plugins/x86_64/openxr_loader.dll",
        "Plugins/x86_64/openvr_api.dll",
        "Plugins/UnityOpenXR.dll",
        "Plugins/openxr_loader.dll",
        "Plugins/openvr_api.dll",
    ];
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
        if (HasStartupFiles(directory)) return true;
        var probe = new PlayerInspection(Path.Combine(directory, "winhttp.dll"));
        return probe.Entries(directory).Any(PlayerFile) || !probe.discoveryComplete;
    }

    string IntendedProduct(EngineAdapterFacts adapter)
    {
        if (adapter.Launch.Pin == null) return "unavailable";
        if (adapter.Route == AdapterLaunch.Il2CppCandidate)
            return product.State is "absent" or "diagnostic_pins_only" ? Il2CppProduct : "unavailable";
        return product.State is "mono_pinned" or "absent" ? MonoProduct : "unavailable";
    }

    LoaderProduct ReadProduct()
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
            if (!v5 && f.State != "absent" && f.Path.StartsWith("BepInEx/core/BepInEx.", StringComparison.OrdinalIgnoreCase))
                v5 = true;
        }

        var foreignList = new List<string>();
        for (int i = 0; i < ForeignLoaderPaths.Length; ++i)
        {
            var f = Read(ForeignLoaderPaths[i]);
            if (f.State != "absent") foreignList.Add(f.Path);
        }
        var foreign = foreignList.Count == 0 ? [] : foreignList.ToArray();

        // BepInEx 6 pre.1 uses Unhollower and bundled Mono. Its generated
        // assemblies cannot establish Il2CppInterop or game-owned Mono APIs.
        List<string> legacy = [];
        foreach (string path in Il2CppPreflight.UnhollowerPaths)
            if (Inspect(path, "unhollower_candidate", "bytes").State != "absent") legacy.Add(path);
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
            if (!rel.Equals(Injector, StringComparison.OrdinalIgnoreCase))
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
                if (f.State != "observed" || f.Sha256 != MonoLoader[f.Path])
                    mismatchList.Add(f.Path);
            }
        }
        if (!plugin && extra.Length == 0 && allAbsent)
            return new("absent", null, [], []);
        if (extra.Length != 0) mismatchList.AddRange(extra);
        string[] missing = missingList.Count == 0 ? [] : missingList.ToArray();
        string[] mismatch = mismatchList.Count == 0 ? [] : mismatchList.ToArray();
        return new(missing.Length == 0 && mismatch.Length == 0 ? "mono_pinned" : "partial_or_unknown",
                   MonoProduct, missing, mismatch);
    }

    static void RequirePayload(string directory, bool distribution)
    {
        var probe = new PlayerInspection(Path.Combine(directory, "winhttp.dll"));
        LoaderProduct loader;
        try
        {
            if (distribution && probe.Entries(directory).Any(PlayerFile))
                throw new InvalidOperationException("Loader preflight refused player backend files in the distribution.");
            loader = probe.ReadProduct();
            if (loader.State == "mono_pinned" &&
                probe.Inspect(Injector, "injector", "pe") is { State: "observed", Pe.Managed.AssemblyName: "UnityVRInjector" })
                return;
        }
        catch (InspectionRefusal error)
        {
            throw new InvalidOperationException($"Loader preflight refused ({error.Code}). Inspect a complete local distribution.");
        }
        throw new InvalidOperationException($"Loader preflight refused ({loader.State}). Supply the complete pinned x64 Mono distribution with its injector.");
    }

    // Validates a pinned x64 IL2CPP loader + native direct-icall stereo runtime payload.
    // Returns the sorted list of verified x64 IL2CPP native runtime DLL filenames present
    // under BepInEx/plugins/UnityVRInjector/ (always containing UgevrIl2CppStereoRuntime.dll).
    internal static string[] RequireIl2CppPayload(string directory, bool distribution)
    {
        var probe = new PlayerInspection(Path.Combine(directory, "winhttp.dll"));
        try
        {
            if (distribution && probe.Entries(directory).Any(PlayerFile))
                throw new InvalidOperationException("IL2CPP loader preflight refused player backend files in the distribution.");

            var loader = probe.ReadProduct();
            if (loader.State != "diagnostic_pins_only")
            {
                string detail = loader.Missing.Length > 0
                    ? "missing: " + string.Join(", ", loader.Missing)
                    : loader.Mismatched.Length > 0
                        ? "mismatched: " + string.Join(", ", loader.Mismatched)
                        : "unverified loader files";
                throw new InvalidOperationException(
                    $"IL2CPP loader preflight refused ({loader.State}: {detail}). Supply the complete pinned x64 {Il2CppProduct} distribution.");
            }

            // Reject unexpected plugins or patchers outside BepInEx/plugins/UnityVRInjector.
            var pluginEntries = probe.Entries(Path.Combine(directory, "BepInEx", "plugins"));
            var patcherEntries = probe.Entries(Path.Combine(directory, "BepInEx", "patchers"));
            var injectorEntries = probe.Entries(Path.Combine(directory, "BepInEx", "plugins", "UnityVRInjector"));
            if (!probe.discoveryComplete)
                throw new InvalidOperationException("IL2CPP loader preflight refused (incomplete): unable to enumerate plugin directories.");

            if (patcherEntries.Length > 0)
                throw new InvalidOperationException($"IL2CPP loader preflight refused unexpected patcher: {probe.Relative(patcherEntries[0])}.");
            for (int i = 0; i < pluginEntries.Length; ++i)
            {
                string rel = probe.Relative(pluginEntries[i]);
                if (!rel.Equals("BepInEx/plugins/UnityVRInjector", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"IL2CPP loader preflight refused unexpected plugin entry: {rel}.");
            }

            var allowedPluginFiles = new HashSet<string>(Il2CppNativeRuntimeFileNames, StringComparer.OrdinalIgnoreCase)
            {
                RenderBridgeDllName,
                "openvr_api.dll",
                "UnityVRInjector.dll",
            };
            for (int i = 0; i < injectorEntries.Length; ++i)
            {
                string name = Path.GetFileName(injectorEntries[i]);
                if (!allowedPluginFiles.Contains(name))
                    throw new InvalidOperationException($"IL2CPP loader preflight refused unexpected plugin file: {probe.Relative(injectorEntries[i])}.");
            }

            var verifiedNative = new List<string>(Il2CppNativeRuntimeFileNames.Length);
            for (int i = 0; i < Il2CppNativeRuntimeFileNames.Length; ++i)
            {
                string dllName = Il2CppNativeRuntimeFileNames[i];
                var artifact = probe.Inspect(Il2CppPluginDirectoryPrefix + dllName, "il2cpp_native_runtime_candidate", "pe");
                if (artifact.State == "absent")
                {
                    if (dllName.Equals(Il2CppStereoRuntimeDllName, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            $"IL2CPP loader preflight refused (missing_native_runtime): x64 {Il2CppStereoRuntimeDllName} is required under {Il2CppPluginDirectoryPrefix}.");
                    continue;
                }
                if (artifact.State != "observed" || artifact.Pe is not { Managed: null, ImageKind: "dll", Machine: "x64" })
                    throw new InvalidOperationException(
                        $"IL2CPP loader preflight refused (invalid_native_runtime): {artifact.Path} must be a readable x64 native DLL.");
                verifiedNative.Add(dllName);
            }

            var bridge = probe.Inspect(Il2CppPluginDirectoryPrefix + RenderBridgeDllName, "il2cpp_native_runtime_candidate", "pe");
            if (bridge.State != "absent" &&
                (bridge.State != "observed" || bridge.Pe is not { Managed: null, ImageKind: "dll", Machine: "x64" }))
            {
                throw new InvalidOperationException(
                    $"IL2CPP loader preflight refused (invalid_native_runtime): {bridge.Path} must be a readable x64 native DLL.");
            }

            verifiedNative.Sort(StringComparer.Ordinal);
            return verifiedNative.ToArray();
        }
        catch (InspectionRefusal error)
        {
            throw new InvalidOperationException($"IL2CPP loader preflight refused ({error.Code}). Inspect a complete local distribution.");
        }
    }
}
