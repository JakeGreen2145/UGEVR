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
    const string Injector = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll";
    const string MonoProduct = "BepInEx_win_x64_5.4.23.5";
    LoaderProduct product = new("incomplete", null, [], []);

    internal static bool HasStartupFiles(string root) =>
        new[] { "BepInEx", "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "MelonLoader", "dotnet/coreclr.dll" }
            .Any(name => Path.Exists(Path.Combine(root, name)));

    string IntendedProduct(EngineAdapterFacts adapter) => adapter.Route switch
    {
        "mono_candidate" when product.State is "mono_pinned" or "absent" => MonoProduct,
        "il2cpp_host_unavailable" when product.State is "diagnostic_pins_only" or "absent"
            => adapter.Il2Cpp!.DiagnosticLoader,
        _ => "unavailable"
    };

    LoaderProduct ReadProduct()
    {
        var core = Entries(Path.Combine(root, "BepInEx", "core"));
        var extra = core.Select(Relative).Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && !MonoLoader.ContainsKey(p)).ToArray();
        ArtifactFacts Read(string path) => artifacts.FirstOrDefault(a => a.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
            ?? Inspect(path, "loader_product", "bytes");
        var files = MonoLoader.Keys.Select(Read).ToArray();
        var foreign = new[] { "MelonLoader/MelonLoader.dll", "version.dll", "winmm.dll", "dxgi.dll", "d3d11.dll" }
            .Select(Read).Where(f => f.State != "absent").Select(f => f.Path).ToArray();
        bool v5 = files.Any(f => f.State != "absent" && f.Path.StartsWith("BepInEx/core/BepInEx.", StringComparison.OrdinalIgnoreCase));
        bool v6 = extra.Any(p => p.EndsWith("/BepInEx.Core.dll", StringComparison.OrdinalIgnoreCase)
            || p.Contains("/Il2CppInterop.", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith("/BepInEx.Unity.IL2CPP.dll", StringComparison.OrdinalIgnoreCase))
            || Read("BepInEx/interop/UnityEngine.CoreModule.dll").State != "absent"
            || Read("dotnet/coreclr.dll").State != "absent";
        bool plugin = Read(Injector).State != "absent";
        if (!discoveryComplete) return new("incomplete", null, [], []);
        if (foreign.Length != 0 || (v6 && (v5 || plugin))) return new("mixed_or_foreign", null, [], foreign);
        if (v6)
        {
            var probe = Il2CppPreflight.Describe(artifacts);
            if (probe == null) return new("partial_or_unknown", null, [], extra);
            return new(probe.MissingLoaderFiles.Length == 0 && probe.UnverifiedLoaderFiles.Length == 0
                ? "diagnostic_pins_only" : "partial_or_unknown", probe.DiagnosticLoader,
                probe.MissingLoaderFiles, probe.UnverifiedLoaderFiles);
        }
        var plugins = Entries(Path.Combine(root, "BepInEx", "plugins")).Select(Relative)
            .Where(p => !p.Equals("BepInEx/plugins/UnityVRInjector", StringComparison.OrdinalIgnoreCase));
        var unknown = plugins.Concat(Entries(Path.Combine(root, "BepInEx", "patchers")).Select(Relative))
            .Concat(Entries(Path.Combine(root, "BepInEx", "plugins", "UnityVRInjector")).Select(Relative)
                .Where(p => !p.Equals(Injector, StringComparison.OrdinalIgnoreCase))).Take(8).ToArray();
        if (!discoveryComplete) return new("incomplete", null, [], []);
        if (unknown.Length != 0) return new("mixed_or_foreign", null, [], unknown);
        if (!plugin && extra.Length == 0 && files.All(f => f.State == "absent"))
            return new("absent", null, [], []);
        string[] missing = files.Where(f => f.State == "absent").Select(f => f.Path).ToArray();
        string[] mismatch = files.Where(f => f.State != "absent" &&
            (f.State != "observed" || f.Sha256 != MonoLoader[f.Path])).Select(f => f.Path).Concat(extra).ToArray();
        return new(missing.Length == 0 && mismatch.Length == 0 ? "mono_pinned" : "partial_or_unknown",
                   MonoProduct, missing, mismatch);
    }

    static void RequirePayload(string directory, bool distribution)
    {
        var probe = new PlayerInspection(Path.Combine(directory, "winhttp.dll"));
        LoaderProduct loader;
        try
        {
            if (distribution && probe.Entries(directory).Select(Path.GetFileName).Any(name =>
                name != null && (name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase) ||
                new[] { "UnityPlayer.dll", "GameAssembly.dll", "Mono", "MonoBleedingEdge" }
                    .Contains(name, StringComparer.OrdinalIgnoreCase))))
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
}
