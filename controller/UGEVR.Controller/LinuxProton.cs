using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace UGEVR.Controller;

internal enum LinuxGraphicsApi
{
    D3D11,
    D3D12
}

internal enum LinuxTranslationLayer
{
    None,
    Dxvk,
    Vkd3dProton
}

internal sealed record LinuxProtonEnvironment(
    Architecture HostArchitecture,
    bool IsLinuxHost,
    string UserProfile,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    IReadOnlyList<string>? VulkanIcdSearchDirectories = null)
{
    internal static LinuxProtonEnvironment Current(Architecture? hostOverride = null)
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
                vars[key] = value;
        }
        return new(
            hostOverride ?? RuntimeInformation.ProcessArchitecture,
            OperatingSystem.IsLinux(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            vars);
    }

    internal string? GetEnv(string key) =>
        EnvironmentVariables.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
}

internal sealed record ProtonCandidateInfo(
    string Path,
    string Name,
    string Family,
    int? MajorVersion,
    bool HasArm64Binaries,
    bool HasX64Binaries,
    bool HasDxvk,
    bool HasVkd3dProton,
    bool HasVkd3dProtonCore,
    bool HasVrClientBridge,
    bool HasWineOpenXr,
    bool HasDxvkX86 = false,
    bool HasVkd3dProtonX86 = false,
    bool HasVkd3dProtonCoreX86 = false,
    bool HasVrClientBridgeX86 = false,
    bool HasWineOpenXrX86 = false);

internal sealed record SteamRuntimeCandidateInfo(
    string Path,
    string Name,
    string Kind,
    bool IsArm64,
    bool HasPressureVessel);

internal sealed record CompatPrefixInfo(
    string CompatDataPath,
    string PrefixPath,
    bool Exists,
    string State,
    string Architecture,
    string? ProtonVersion,
    bool HasVrClientDll,
    bool HasWineOpenXrDll,
    bool HasDxgiDll,
    bool HasD3D11Dll,
    bool HasD3D12Dll);

internal sealed record OpenVrLinuxInfo(
    bool Available,
    string Source,
    string? OpenVrPathsFile,
    string? RuntimePath,
    bool CompositorFound,
    bool VrClientBridgeFound,
    string[] Issues);

internal sealed record OpenXrLinuxInfo(
    bool Available,
    string Source,
    string? RuntimeJsonPath,
    string? ResolvedRuntimeJsonPath,
    string Vendor,
    string? RuntimeName,
    string? LibraryPath,
    bool LibraryExists,
    bool WineOpenXrFound,
    string? LoaderPath,
    bool LoaderValid,
    string? LoaderArchitecture,
    string[] PressureVesselRoMounts,
    string[] Issues);

internal sealed record LinuxProtonLaunchOptions(
    string VrRuntime,
    LinuxGraphicsApi GraphicsApi,
    LinuxTranslationLayer TranslationLayer,
    bool? ProtonEnableNvapi,
    string? Vkd3dConfig,
    bool? FexTsoEnabled,
    string? OpenXrLoader,
    string? OpenXrRuntimeJson,
    string? CompatDataOverride);

internal static class LinuxProton
{
    internal const string Usage = """
        UGEVR linux-proton prepare --exe PATH --workspace NEW_DIR --steam-app-id ID [--distribution-root PAYLOAD]
        UGEVR linux-proton inspect [--workspace DIR] [--exe PATH] [--backend mono|il2cpp] [--player-arch x64|x86] [--steam-root DIR] [--runtime DIR] [--proton DIR] [--compat-data DIR] [--steam-app-id ID] [--vr-runtime openvr|openxr] [--openxr-loader PATH] [--openxr-runtime-json PATH] [--openvr-paths PATH] [--graphics-api d3d11|d3d12] [--proton-enable-nvapi true|false] [--vkd3d-config FLAGS] [--fex-tso-enabled true|false] [--host-arch x64|arm64] [--format yaml|json]
        UGEVR linux-proton launch-options (--steam-app-id ID | --compat-data DIR) [inspect options] [--format text|json]
        UGEVR linux-proton run --workspace DIR [--steam-root DIR] [--runtime DIR] [--proton DIR] [--compat-data DIR] [--vr-runtime openvr|openxr] [--openxr-loader PATH] [--openxr-runtime-json PATH] [--graphics-api d3d11|d3d12] [--render-scale 0.5] [--game-preset NAME] [--proton-enable-nvapi true|false] [--vkd3d-config FLAGS] [--fex-tso-enabled true|false]
        """;

    static readonly string[] DefaultVulkanIcdDirectories =
    [
        "/usr/share/vulkan/icd.d",
        "/etc/vulkan/icd.d",
        "/usr/local/share/vulkan/icd.d"
    ];

    static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    sealed record SteamLaunchPlan(
        string SteamRoot, string Proton, string Runtime, string CompatData,
        string? OpenXrRuntimeJson, string? OpenXrLoader,
        Dictionary<string, string?> Environment, string[] UnityArguments);

    internal static string ArchitectureName(Architecture arch) => arch switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm",
        _ => "unsupported"
    };

    internal static bool IsSupportedHostArchitecture(Architecture arch) =>
        arch is Architecture.X64 or Architecture.Arm64;

    internal static string HostProfileName(Architecture arch) => arch switch
    {
        Architecture.X64 => "linux-x64-desktop",
        Architecture.Arm64 => "linux-arm64-steam-frame",
        _ => "unsupported"
    };

    internal static Architecture ParseHostArchitecture(string value) => value.ToLowerInvariant() switch
    {
        "x64" or "x86_64" or "amd64" => Architecture.X64,
        "arm64" or "aarch64" => Architecture.Arm64,
        _ => throw new ArgumentException("Use --host-arch x64 or arm64.")
    };

    internal static LinuxGraphicsApi ParseGraphicsApi(Options options)
    {
        if (!options.Has("graphics-api")) return LinuxGraphicsApi.D3D11;
        return options.Required("graphics-api").ToLowerInvariant() switch
        {
            "d3d11" => LinuxGraphicsApi.D3D11,
            "d3d12" => LinuxGraphicsApi.D3D12,
            _ => throw new ArgumentException("Use --graphics-api d3d11 or d3d12.")
        };
    }

    internal static LinuxTranslationLayer TranslationLayerFor(LinuxGraphicsApi api) => api switch
    {
        LinuxGraphicsApi.D3D11 => LinuxTranslationLayer.Dxvk,
        LinuxGraphicsApi.D3D12 => LinuxTranslationLayer.Vkd3dProton,
        _ => throw new ArgumentException("Unsupported graphics API.")
    };

    internal static string GraphicsApiName(LinuxGraphicsApi api) => api switch
    {
        LinuxGraphicsApi.D3D11 => "d3d11",
        LinuxGraphicsApi.D3D12 => "d3d12",
        _ => "unknown"
    };

    internal static string TranslationLayerName(LinuxTranslationLayer layer) => layer switch
    {
        LinuxTranslationLayer.Dxvk => "dxvk",
        LinuxTranslationLayer.Vkd3dProton => "vkd3d-proton",
        _ => "none"
    };

    internal static string UnityGraphicsArgument(LinuxGraphicsApi api) => api switch
    {
        LinuxGraphicsApi.D3D11 => "-force-d3d11",
        LinuxGraphicsApi.D3D12 => "-force-d3d12",
        _ => throw new ArgumentException("Unsupported graphics API.")
    };

    internal static string ValidateVkd3dConfig(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("--vkd3d-config requires a comma-separated list of VKD3D-Proton options.");
        var tokens = value.Split(',');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>(tokens.Length);
        foreach (var raw in tokens)
        {
            if (raw.Length == 0 || raw.Length > 48)
                throw new ArgumentException("Invalid empty or overly long token in --vkd3d-config.");
            foreach (char c in raw)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                    throw new ArgumentException($"Unsafe character in --vkd3d-config token '{raw}'.");
            }
            if (!seen.Add(raw))
                throw new ArgumentException($"Duplicate token '{raw}' in --vkd3d-config.");
            normalized.Add(raw);
        }
        return string.Join(',', normalized);
    }

    internal static LinuxProtonLaunchOptions ParseLaunchOptions(Options options, Architecture hostArch, bool requireOpenXrLoader = true)
    {
        if (!IsSupportedHostArchitecture(hostArch))
            throw new InvalidOperationException($"Unsupported Linux/Proton host architecture: {ArchitectureName(hostArch)}. Expected x64 or arm64.");

        string vrRuntime = options.Has("vr-runtime") ? options.Required("vr-runtime") : "openvr";
        if (vrRuntime is not ("openvr" or "openxr"))
            throw new ArgumentException("Use --vr-runtime openvr or openxr. --runtime selects the Steam Linux Runtime directory.");

        if (requireOpenXrLoader && (vrRuntime == "openxr") != options.Has("openxr-loader"))
            throw new ArgumentException("Use --vr-runtime openxr together with --openxr-loader PATH.");
        if (!requireOpenXrLoader && vrRuntime == "openvr" && options.Has("openxr-loader"))
            throw new ArgumentException("Use --vr-runtime openxr together with --openxr-loader PATH.");

        if (vrRuntime == "openvr" && options.Has("openxr-runtime-json"))
            throw new ArgumentException("--openxr-runtime-json requires --vr-runtime openxr.");

        if (vrRuntime == "openxr" && (options.Has("game-preset") || options.Has("render-scale")))
            throw new ArgumentException("Frame OpenXR uses runtime-sized eyes and does not support OpenVR presets or render scale.");

        var graphicsApi = ParseGraphicsApi(options);
        var translationLayer = TranslationLayerFor(graphicsApi);

        if (graphicsApi == LinuxGraphicsApi.D3D12 && options.Has("game-preset"))
            throw new ArgumentException("Game presets require --graphics-api d3d11 (DXVK).");

        bool? nvapi = options.Has("proton-enable-nvapi") ? options.Boolean("proton-enable-nvapi") : null;
        if (nvapi == true && hostArch == Architecture.Arm64)
            throw new ArgumentException("--proton-enable-nvapi true is only supported on x64 hosts.");

        string? vkd3dConfig = null;
        if (options.Has("vkd3d-config"))
        {
            if (graphicsApi != LinuxGraphicsApi.D3D12)
                throw new ArgumentException("--vkd3d-config requires --graphics-api d3d12 (VKD3D-Proton).");
            vkd3dConfig = ValidateVkd3dConfig(options.Required("vkd3d-config"));
        }

        bool? fexTso = options.Has("fex-tso-enabled") ? options.Boolean("fex-tso-enabled") : null;
        if (fexTso.HasValue && hostArch != Architecture.Arm64)
            throw new ArgumentException("--fex-tso-enabled is only supported on ARM64 Steam Frame hosts.");

        string? loader = options.Has("openxr-loader") ? options.Required("openxr-loader") : null;
        string? runtimeJson = options.Has("openxr-runtime-json") ? options.Required("openxr-runtime-json") : null;
        string? compatData = options.Has("compat-data") ? options.Required("compat-data") : null;

        return new(vrRuntime, graphicsApi, translationLayer, nvapi, vkd3dConfig, fexTso, loader, runtimeJson, compatData);
    }

    internal static string ComposeWineDllOverrides(
        string? current,
        LinuxTranslationLayer layer = LinuxTranslationLayer.None,
        string? vrRuntime = null,
        bool isIl2Cpp = false,
        bool x86Player = false)
    {
        if (current != null && current.Any(char.IsControl))
            throw new ArgumentException("WINEDLLOVERRIDES cannot contain control characters.");

        string loaderDll = isIl2Cpp ? "version" : "winhttp";
        string[] managedTranslationDlls = layer switch
        {
            LinuxTranslationLayer.Dxvk => ["dxgi", "d3d11"],
            LinuxTranslationLayer.Vkd3dProton => ["dxgi", "d3d12", "d3d12core"],
            _ => []
        };
        string[] requiredVrDlls = vrRuntime switch
        {
            "openxr" => ["wineopenxr", "openxr_loader"],
            "openvr" => [x86Player ? "vrclient" : "vrclient_x64", "openvr_api"],
            _ => []
        };

        var groups = new List<string>();
        foreach (string group in (current ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = group.IndexOf('=');
            if (equals <= 0)
                throw new ArgumentException("Malformed WINEDLLOVERRIDES.");
            string modePart = group[(equals + 1)..];
            var modeKind = ParseWineOverrideMode(modePart);

            var rawNames = group[..equals].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (rawNames.Length == 0)
                throw new ArgumentException("Malformed WINEDLLOVERRIDES.");

            var keep = new List<string>(rawNames.Length);
            foreach (string rawName in rawNames)
            {
                string canonical = NormalizeDllName(rawName);
                if (canonical.Length == 0)
                    throw new ArgumentException("Malformed WINEDLLOVERRIDES DLL name.");

                if (canonical == loaderDll)
                    continue;

                if (Array.IndexOf(managedTranslationDlls, canonical) >= 0)
                {
                    if (modeKind != WineOverrideModeKind.NativeFirst)
                        throw new ArgumentException(
                            $"Conflicting WINEDLLOVERRIDES entry '{rawName}={modePart}' disables or overrides {TranslationLayerName(layer)} translation.");
                    continue;
                }

                if (Array.IndexOf(requiredVrDlls, canonical) >= 0)
                {
                    if (modeKind == WineOverrideModeKind.Disabled ||
                        (canonical == "openxr_loader" && modeKind == WineOverrideModeKind.BuiltinFirst))
                        throw new ArgumentException(
                            $"Conflicting WINEDLLOVERRIDES entry '{rawName}={modePart}' blocks required {vrRuntime} runtime bridge.");
                }

                keep.Add(rawName);
            }

            if (keep.Count != 0)
                groups.Add(string.Join(',', keep) + "=" + modePart);
        }

        foreach (string dll in managedTranslationDlls)
            groups.Add(dll + "=n");
        groups.Add(loaderDll + "=n,b");
        return string.Join(';', groups);
    }

    enum WineOverrideModeKind { Disabled, NativeFirst, BuiltinFirst }

    static WineOverrideModeKind ParseWineOverrideMode(string mode)
    {
        if (mode.Length == 0) return WineOverrideModeKind.Disabled;
        var parts = mode.Split(',');
        if (parts.Length > 2)
            throw new ArgumentException($"Unsupported WINEDLLOVERRIDES mode '{mode}'.");
        bool firstNative = false;
        bool firstBuiltin = false;
        for (int i = 0; i < parts.Length; ++i)
        {
            string token = parts[i].Trim().ToLowerInvariant();
            bool isNative = token is "n" or "native";
            bool isBuiltin = token is "b" or "builtin";
            if (!isNative && !isBuiltin)
                throw new ArgumentException($"Unsupported WINEDLLOVERRIDES mode '{mode}'.");
            if (i == 0)
            {
                firstNative = isNative;
                firstBuiltin = isBuiltin;
            }
            else if ((firstNative && isNative) || (firstBuiltin && isBuiltin))
            {
                throw new ArgumentException($"Duplicate token in WINEDLLOVERRIDES mode '{mode}'.");
            }
        }
        return firstNative ? WineOverrideModeKind.NativeFirst : WineOverrideModeKind.BuiltinFirst;
    }

    static string NormalizeDllName(string raw)
    {
        string trimmed = raw.Trim().TrimStart('*');
        if (trimmed.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        if (trimmed.Length == 0) return "";
        foreach (char c in trimmed)
        {
            if (char.IsControl(c) || c is ';' or '=' or '/' or '\\')
                throw new ArgumentException($"Unsafe DLL name '{raw}' in WINEDLLOVERRIDES.");
        }
        return trimmed.ToLowerInvariant();
    }

    internal static (string Path, string Source, bool Found) ResolveSteamRoot(Options options, LinuxProtonEnvironment env, bool probeStandardPaths = false)
    {
        if (options.Has("steam-root"))
        {
            string explicitRoot = Path.GetFullPath(options.Required("steam-root"));
            return (explicitRoot, "option", Directory.Exists(explicitRoot));
        }

        if (env.GetEnv("STEAM_COMPAT_CLIENT_INSTALL_PATH") is { } envRoot)
        {
            string full = Path.GetFullPath(envRoot);
            return (full, "env:STEAM_COMPAT_CLIENT_INSTALL_PATH", Directory.Exists(full));
        }

        string defaultRoot = Path.Join(env.UserProfile, ".local/share/Steam");
        if (!probeStandardPaths || Directory.Exists(defaultRoot))
            return (defaultRoot, "default", Directory.Exists(defaultRoot));

        foreach (string relative in new[]
        {
            ".steam/steam",
            ".steam/root",
            ".var/app/com.valvesoftware.Steam/.local/share/Steam"
        })
        {
            string candidate = Path.Join(env.UserProfile, relative);
            if (Directory.Exists(candidate))
                return (candidate, "standard:" + relative, true);
        }

        return (defaultRoot, "default", false);
    }

    internal static ProtonCandidateInfo InspectProtonDirectory(string dir)
    {
        string full = Path.GetFullPath(dir);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
        var (family, major) = ClassifyProton(full, name);

        bool hasArm64 = Directory.Exists(Path.Join(full, "files/bin-arm64"));
        bool hasX64 = AnyFileExists(full,
            "files/bin/wine64",
            "files/bin/wine",
            "dist/bin/wine64",
            "dist/bin/wine");

        bool hasDxvk = AnyFileExists(full,
            "files/lib64/wine/dxvk/d3d11.dll",
            "files/lib/wine/dxvk/d3d11.dll",
            "files/lib/wine/dxvk/x86_64-windows/d3d11.dll",
            "dist/lib64/wine/dxvk/d3d11.dll",
            "dist/lib/wine/dxvk/d3d11.dll") &&
            AnyFileExists(full,
            "files/lib64/wine/dxvk/dxgi.dll",
            "files/lib/wine/dxvk/dxgi.dll",
            "files/lib/wine/dxvk/x86_64-windows/dxgi.dll",
            "dist/lib64/wine/dxvk/dxgi.dll",
            "dist/lib/wine/dxvk/dxgi.dll");

        bool hasVkd3d = AnyFileExists(full,
            "files/lib64/wine/vkd3d-proton/d3d12.dll",
            "files/lib/wine/vkd3d-proton/d3d12.dll",
            "files/lib/wine/vkd3d-proton/x86_64-windows/d3d12.dll",
            "dist/lib64/wine/vkd3d-proton/d3d12.dll",
            "dist/lib/wine/vkd3d-proton/d3d12.dll");

        bool hasVkd3dCore = AnyFileExists(full,
            "files/lib64/wine/vkd3d-proton/d3d12core.dll",
            "files/lib/wine/vkd3d-proton/d3d12core.dll",
            "files/lib/wine/vkd3d-proton/x86_64-windows/d3d12core.dll",
            "dist/lib64/wine/vkd3d-proton/d3d12core.dll",
            "dist/lib/wine/vkd3d-proton/d3d12core.dll");

        bool hasVrClient = AnyFileExists(full,
            "files/lib64/wine/x86_64-windows/vrclient_x64.dll",
            "files/lib/wine/x86_64-windows/vrclient_x64.dll",
            "files/lib64/wine/fakedlls/vrclient_x64.dll",
            "dist/lib64/wine/x86_64-windows/vrclient_x64.dll",
            "dist/lib/wine/x86_64-windows/vrclient_x64.dll");

        bool hasWineOpenXr = AnyFileExists(full,
            "files/lib64/wine/x86_64-windows/wineopenxr.dll",
            "files/lib/wine/x86_64-windows/wineopenxr.dll",
            "files/lib64/wine/x86_64-unix/wineopenxr.so",
            "files/lib/wine/x86_64-unix/wineopenxr.so",
            "files/lib64/wine/aarch64-unix/wineopenxr.so",
            "files/lib/wine/aarch64-unix/wineopenxr.so",
            "dist/lib64/wine/x86_64-windows/wineopenxr.dll",
            "dist/lib64/wine/x86_64-unix/wineopenxr.so");

        bool hasDxvkX86 = AnyFileExists(full,
            "files/lib/wine/dxvk/d3d11.dll",
            "files/lib/wine/dxvk/i386-windows/d3d11.dll",
            "dist/lib/wine/dxvk/d3d11.dll") &&
            AnyFileExists(full,
            "files/lib/wine/dxvk/dxgi.dll",
            "files/lib/wine/dxvk/i386-windows/dxgi.dll",
            "dist/lib/wine/dxvk/dxgi.dll");

        bool hasVkd3dX86 = AnyFileExists(full,
            "files/lib/wine/vkd3d-proton/d3d12.dll",
            "files/lib/wine/vkd3d-proton/i386-windows/d3d12.dll",
            "dist/lib/wine/vkd3d-proton/d3d12.dll");

        bool hasVkd3dCoreX86 = AnyFileExists(full,
            "files/lib/wine/vkd3d-proton/d3d12core.dll",
            "files/lib/wine/vkd3d-proton/i386-windows/d3d12core.dll",
            "dist/lib/wine/vkd3d-proton/d3d12core.dll");

        bool hasVrClientX86 = AnyFileExists(full,
            "files/lib/wine/i386-windows/vrclient.dll",
            "files/lib/wine/fakedlls/vrclient.dll",
            "dist/lib/wine/i386-windows/vrclient.dll");

        bool hasWineOpenXrX86 = AnyFileExists(full,
            "files/lib/wine/i386-windows/wineopenxr.dll",
            "dist/lib/wine/i386-windows/wineopenxr.dll");

        return new(full, name, family, major, hasArm64, hasX64, hasDxvk, hasVkd3d, hasVkd3dCore, hasVrClient, hasWineOpenXr,
            hasDxvkX86, hasVkd3dX86, hasVkd3dCoreX86, hasVrClientX86, hasWineOpenXrX86);
    }

    static (string Family, int? Major) ClassifyProton(string fullPath, string name)
    {
        if (name.Contains("Experimental", StringComparison.OrdinalIgnoreCase))
            return ("experimental", null);

        int? major = ParseProtonMajor(name);
        if (!major.HasValue)
        {
            string versionFile = Path.Join(fullPath, "version");
            if (File.Exists(versionFile))
            {
                try
                {
                    string text = ReadBoundedText(versionFile, 256);
                    if (text.Contains("experimental", StringComparison.OrdinalIgnoreCase))
                        return ("experimental", null);
                    major = ParseProtonMajor(text);
                }
                catch (IOException) { }
            }
        }

        if (major.HasValue)
            return (major.Value >= 9 ? "proton-9+" : "proton-legacy", major);

        return ("custom", null);
    }

    static int? ParseProtonMajor(string text)
    {
        for (int i = 0; i < text.Length; ++i)
        {
            if (i + 6 < text.Length && text.AsSpan(i, 6).Equals("proton", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 6;
                while (j < text.Length && (text[j] is ' ' or '-' or '_')) ++j;
                int start = j;
                while (j < text.Length && char.IsAsciiDigit(text[j])) ++j;
                if (j > start && int.TryParse(text[start..j], NumberStyles.None, CultureInfo.InvariantCulture, out int major) && major > 0)
                    return major;
            }
        }
        return null;
    }

    internal static SteamRuntimeCandidateInfo InspectRuntimeDirectory(string dir)
    {
        string full = Path.GetFullPath(dir);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
        bool isArm64 = name.EndsWith("-arm64", StringComparison.OrdinalIgnoreCase);
        string kind = ClassifyRuntimeKind(name);
        bool hasEntryPoint = File.Exists(Path.Join(full, "_v2-entry-point"));
        return new(full, name, kind, isArm64, hasEntryPoint);
    }

    static string ClassifyRuntimeKind(string name)
    {
        if (name.Contains("sniper", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_3", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_4", StringComparison.OrdinalIgnoreCase))
            return "sniper";
        if (name.Contains("soldier", StringComparison.OrdinalIgnoreCase))
            return "soldier";
        if (name.Contains("scout", StringComparison.OrdinalIgnoreCase))
            return "scout";
        return "unknown";
    }

    internal static ProtonCandidateInfo[] DiscoverProtonInstallations(string steamRoot, bool includeCompatibilityTools = false)
    {
        var results = new List<ProtonCandidateInfo>();
        string common = Path.Join(steamRoot, "steamapps/common");
        if (Directory.Exists(common))
        {
            foreach (string dir in Directory.EnumerateDirectories(common, "Proton*").Order(StringComparer.Ordinal))
            {
                if (File.Exists(Path.Join(dir, "proton")))
                    results.Add(InspectProtonDirectory(dir));
            }
        }
        if (includeCompatibilityTools)
        {
            string compatTools = Path.Join(steamRoot, "compatibilitytools.d");
            if (Directory.Exists(compatTools))
            {
                foreach (string dir in Directory.EnumerateDirectories(compatTools).Order(StringComparer.Ordinal))
                {
                    if (File.Exists(Path.Join(dir, "proton")))
                        results.Add(InspectProtonDirectory(dir));
                }
            }
        }
        return results.ToArray();
    }

    internal static SteamRuntimeCandidateInfo[] DiscoverSteamRuntimes(string steamRoot)
    {
        var results = new List<SteamRuntimeCandidateInfo>();
        string common = Path.Join(steamRoot, "steamapps/common");
        if (Directory.Exists(common))
        {
            foreach (string dir in Directory.EnumerateDirectories(common, "SteamLinuxRuntime*").Order(StringComparer.Ordinal))
            {
                if (File.Exists(Path.Join(dir, "_v2-entry-point")))
                    results.Add(InspectRuntimeDirectory(dir));
            }
        }
        return results.ToArray();
    }

    internal static ProtonCandidateInfo SelectProton(
        Options options,
        string steamRoot,
        Architecture hostArch,
        bool strictX64 = false)
    {
        if (options.Has("proton"))
        {
            string explicitPath = Path.GetFullPath(options.Required("proton"));
            if (!File.Exists(Path.Join(explicitPath, "proton")))
                throw new IOException($"Missing proton under {explicitPath}.");
            var info = InspectProtonDirectory(explicitPath);
            if (hostArch == Architecture.Arm64 && !info.HasArm64Binaries)
                throw new IOException($"Selected Proton at {explicitPath} lacks ARM64 binaries (files/bin-arm64).");
            return info;
        }

        var candidates = DiscoverProtonInstallations(steamRoot);
        if (hostArch == Architecture.Arm64)
        {
            // Never silently launch an x86_64 Proton installation on ARM64.
            candidates = candidates.Where(c => c.HasArm64Binaries).ToArray();
        }
        else if (hostArch == Architecture.X64)
        {
            var x64Candidates = candidates.Where(c => c.HasX64Binaries || !c.HasArm64Binaries).ToArray();
            if (strictX64 || x64Candidates.Length > 0)
                candidates = x64Candidates;
        }

        if (candidates.Length == 0)
            throw new IOException($"No compatible Proton installation found for {ArchitectureName(hostArch)}. Select one with --proton DIR (expected proton).");
        if (candidates.Length > 1)
            throw new IOException($"Ambiguous Proton installations ({string.Join(", ", candidates.Select(c => c.Name))}). Select one explicitly with --proton DIR.");
        return candidates[0];
    }

    // Proton names its runtime by Steam app ID. Only disambiguate already discovered
    // candidates, so a manifest cannot supply a new executable path.
    static SteamRuntimeCandidateInfo[] PreferDesktopRuntime(
        SteamRuntimeCandidateInfo[] candidates, string steamRoot, ProtonCandidateInfo? proton)
    {
        if (candidates.Length < 2) return candidates;
        if (proton != null)
        {
            try
            {
                string? appId = ManifestValue(Path.Join(proton.Path, "toolmanifest.vdf"), "require_tool_appid");
                if (uint.TryParse(appId, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                {
                    string? name = ManifestValue(Path.Join(steamRoot, "steamapps", $"appmanifest_{id}.acf"), "installdir");
                    var matches = candidates.Where(c => c.Name == name).ToArray();
                    if (matches.Length == 1) return matches;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var sniper = candidates.Where(c => c.Kind == "sniper").ToArray();
        return sniper.Length == 1 && candidates.All(c => c.Kind is "sniper" or "soldier" or "scout")
            ? sniper : candidates;

        static string? ManifestValue(string path, string key)
        {
            foreach (string line in File.ReadLines(path))
            {
                string[] fields = line.Split('"');
                if (fields.Length >= 5 && fields[1].Equals(key, StringComparison.OrdinalIgnoreCase))
                    return fields[3];
            }
            return null;
        }
    }

    internal static SteamRuntimeCandidateInfo SelectSteamRuntime(
        Options options,
        string steamRoot,
        Architecture hostArch,
        bool strictX64 = false, ProtonCandidateInfo? proton = null)
    {
        if (options.Has("runtime"))
        {
            string explicitPath = Path.GetFullPath(options.Required("runtime"));
            if (!File.Exists(Path.Join(explicitPath, "_v2-entry-point")))
                throw new IOException($"Missing _v2-entry-point under {explicitPath}.");
            var info = InspectRuntimeDirectory(explicitPath);
            if (hostArch == Architecture.Arm64 && !info.IsArm64)
                throw new IOException($"Selected Steam Linux Runtime at {explicitPath} is not an ARM64 runtime (-arm64).");
            if (strictX64 && hostArch == Architecture.X64 && info.IsArm64)
                throw new IOException($"Selected Steam Linux Runtime at {explicitPath} targets ARM64 on an x64 host.");
            return info;
        }

        var candidates = DiscoverSteamRuntimes(steamRoot);
        if (hostArch == Architecture.Arm64)
        {
            // Frame also installs the x86 sniper runtime for older games.
            // Never silently launch an x86 runtime when ARM64 discovery fails.
            candidates = candidates.Where(c => c.IsArm64).ToArray();
        }
        else if (hostArch == Architecture.X64)
        {
            var nonArm64 = candidates.Where(c => !c.IsArm64).ToArray();
            if (strictX64 || nonArm64.Length > 0)
                candidates = nonArm64;

            candidates = PreferDesktopRuntime(candidates, steamRoot, proton);
        }

        if (candidates.Length == 0)
            throw new IOException($"No compatible Steam Linux Runtime found for {ArchitectureName(hostArch)}. Select one with --runtime DIR (expected _v2-entry-point).");
        if (candidates.Length > 1)
            throw new IOException($"Ambiguous Steam Linux Runtime installations ({string.Join(", ", candidates.Select(c => c.Name))}). Select one explicitly with --runtime DIR.");
        return candidates[0];
    }

    internal static CompatPrefixInfo InspectCompatPrefix(string compatDataPath)
    {
        string compat = Path.TrimEndingDirectorySeparator(Path.GetFullPath(compatDataPath));
        string prefix = Path.Join(compat, "pfx");

        try
        {
            ProfileStore.CheckPath(prefix);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return new(compat, prefix, Path.Exists(prefix), "reparse_point_refused", "unknown", null, false, false, false, false, false);
        }

        if (File.Exists(compat) || File.Exists(prefix))
            return new(compat, prefix, File.Exists(prefix), "invalid_file", "unknown", null, false, false, false, false, false);

        string? protonVersion = null;
        string versionFile = Path.Join(compat, "version");
        if (File.Exists(versionFile))
        {
            try { protonVersion = ReadBoundedText(versionFile, 256).Trim(); }
            catch (IOException) { }
        }

        if (!Directory.Exists(prefix))
            return new(compat, prefix, false, "uninitialized", "unknown", protonVersion, false, false, false, false, false);

        string arch = DetectPrefixArchitecture(prefix);
        string sys32 = Path.Join(prefix, "drive_c/windows/system32");
        bool hasVrClient = File.Exists(Path.Join(sys32, "vrclient_x64.dll"));
        bool hasWineOpenXr = File.Exists(Path.Join(sys32, "wineopenxr.dll"));
        bool hasDxgi = File.Exists(Path.Join(sys32, "dxgi.dll"));
        bool hasD3D11 = File.Exists(Path.Join(sys32, "d3d11.dll"));
        bool hasD3D12 = File.Exists(Path.Join(sys32, "d3d12.dll"));

        string state = arch == "win32" ? "incompatible_win32" : "valid_win64";
        return new(compat, prefix, true, state, arch, protonVersion, hasVrClient, hasWineOpenXr, hasDxgi, hasD3D11, hasD3D12);
    }

    static string DetectPrefixArchitecture(string prefix)
    {
        string systemReg = Path.Join(prefix, "system.reg");
        if (File.Exists(systemReg))
        {
            try
            {
                string header = ReadBoundedText(systemReg, 4096);
                foreach (string rawLine in header.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (line.Equals("#arch=win64", StringComparison.OrdinalIgnoreCase))
                        return "win64";
                    if (line.Equals("#arch=win32", StringComparison.OrdinalIgnoreCase))
                        return "win32";
                }
            }
            catch (IOException) { }
        }

        if (Directory.Exists(Path.Join(prefix, "drive_c/windows/syswow64")))
            return "win64";

        return "unknown";
    }

    internal static OpenVrLinuxInfo InspectOpenVrRuntime(
        Options options,
        string steamRoot,
        ProtonCandidateInfo? proton,
        LinuxProtonEnvironment env,
        bool x86Player = false)
    {
        var issues = new List<string>();
        string? vrPathsFile = null;
        string source = "not_found";
        string? runtimePath = null;

        if (options.Has("openvr-paths"))
        {
            vrPathsFile = Path.GetFullPath(options.Required("openvr-paths"));
            source = "option:openvr-paths";
        }
        else
        {
            string xdgConfig = env.GetEnv("XDG_CONFIG_HOME") ?? Path.Join(env.UserProfile, ".config");
            string defaultVrPaths = Path.Join(xdgConfig, "openvr/openvrpaths.vrpath");
            if (File.Exists(defaultVrPaths))
            {
                vrPathsFile = defaultVrPaths;
                source = "openvrpaths.vrpath";
            }
        }

        if (vrPathsFile != null)
        {
            if (!File.Exists(vrPathsFile))
            {
                issues.Add("openvrpaths_file_missing");
            }
            else
            {
                try
                {
                    using var doc = JsonDocument.Parse(ReadBoundedText(vrPathsFile, 65536));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("runtime", out var runtimes) &&
                        runtimes.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in runtimes.EnumerateArray())
                        {
                            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } path)
                            {
                                runtimePath = path;
                                break;
                            }
                        }
                    }
                    if (string.IsNullOrWhiteSpace(runtimePath))
                        issues.Add("openvrpaths_missing_runtime_entry");
                }
                catch (Exception e) when (e is JsonException or IOException)
                {
                    issues.Add("openvrpaths_invalid_json");
                }
            }
        }

        if (runtimePath == null)
        {
            string steamVrCommon = Path.Join(steamRoot, "steamapps/common/SteamVR");
            if (Directory.Exists(steamVrCommon))
            {
                runtimePath = steamVrCommon;
                source = "steam_common_fallback";
            }
        }

        bool runtimeDirExists = runtimePath != null && Directory.Exists(runtimePath);
        bool compositorFound = runtimeDirExists && AnyFileExists(runtimePath!,
            "bin/linux64/vrcompositor",
            "bin/linuxarm64/vrcompositor",
            "bin/vrstartup.sh");
        bool vrClientInRuntime = runtimeDirExists && (x86Player
            ? AnyFileExists(runtimePath!, "bin/win32/vrclient.dll", "bin/vrclient.dll")
            : AnyFileExists(runtimePath!, "bin/win64/vrclient_x64.dll", "bin/vrclient_x64.dll"));
        bool vrClientBridgeFound = (x86Player
            ? (proton?.HasVrClientBridgeX86 == true)
            : (proton?.HasVrClientBridge == true)) || vrClientInRuntime;

        if (!runtimeDirExists)
            issues.Add("openvr_runtime_not_found");
        else if (!compositorFound)
            issues.Add("openvr_linux_compositor_missing");

        if (!vrClientBridgeFound)
            issues.Add("openvr_vrclient_bridge_missing");

        bool available = runtimeDirExists && compositorFound && vrClientBridgeFound;
        return new(available, source, vrPathsFile, runtimePath, compositorFound, vrClientBridgeFound, issues.Distinct(StringComparer.Ordinal).ToArray());
    }

    internal static OpenXrLinuxInfo InspectOpenXrRuntime(
        Options options,
        ProtonCandidateInfo? proton,
        LinuxProtonEnvironment env,
        bool x86Player = false)
    {
        var issues = new List<string>();
        string source = "not_found";
        string? jsonPath = null;

        if (options.Has("openxr-runtime-json"))
        {
            jsonPath = Path.GetFullPath(options.Required("openxr-runtime-json"));
            source = "option:openxr-runtime-json";
        }
        else if (env.GetEnv("XR_RUNTIME_JSON") is { } envJson)
        {
            jsonPath = envJson;
            source = "env:XR_RUNTIME_JSON";
        }
        else
        {
            string xdgConfig = env.GetEnv("XDG_CONFIG_HOME") ?? Path.Join(env.UserProfile, ".config");
            foreach (var (candidate, candidateSource) in new[]
            {
                (Path.Join(xdgConfig, "openxr/1/active_runtime.json"), "xdg_config:active_runtime.json"),
                ("/etc/xdg/openxr/1/active_runtime.json", "etc_xdg:active_runtime.json")
            })
            {
                if (File.Exists(candidate))
                {
                    jsonPath = candidate;
                    source = candidateSource;
                    break;
                }
            }
        }

        string? resolvedJson = null;
        string vendor = "unknown";
        string? runtimeName = null;
        string? libraryPath = null;
        bool libraryExists = false;
        var roMounts = new List<string>();

        if (jsonPath == null)
        {
            issues.Add("openxr_runtime_json_not_found");
        }
        else if (!File.Exists(jsonPath))
        {
            issues.Add("openxr_runtime_json_not_found");
        }
        else
        {
            resolvedJson = ResolveLinkTargetPath(jsonPath);
            if (!File.Exists(resolvedJson))
            {
                issues.Add("openxr_runtime_json_dangling_link");
            }
            else
            {
                TryAddUniqueMountCandidate(roMounts, Path.GetDirectoryName(jsonPath));
                TryAddUniqueMountCandidate(roMounts, Path.GetDirectoryName(resolvedJson));

                try
                {
                    using var doc = JsonDocument.Parse(ReadBoundedText(resolvedJson, 65536));
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        !root.TryGetProperty("runtime", out var runtimeObj) ||
                        runtimeObj.ValueKind != JsonValueKind.Object ||
                        !runtimeObj.TryGetProperty("library_path", out var libProp) ||
                        libProp.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(libProp.GetString()))
                    {
                        issues.Add("openxr_runtime_json_invalid");
                    }
                    else
                    {
                        if (runtimeObj.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                            runtimeName = nameProp.GetString();

                        string rawLibrary = libProp.GetString()!;
                        string baseDir = Path.GetDirectoryName(resolvedJson)!;
                        libraryPath = Path.IsPathRooted(rawLibrary)
                            ? rawLibrary
                            : Path.GetFullPath(Path.Combine(baseDir, rawLibrary));
                        libraryExists = File.Exists(libraryPath);
                        if (!libraryExists)
                            issues.Add("openxr_library_missing");

                        TryAddUniqueMountCandidate(roMounts, Path.GetDirectoryName(libraryPath));
                        vendor = ClassifyOpenXrVendor(resolvedJson, runtimeName, libraryPath);
                    }
                }
                catch (Exception e) when (e is JsonException or IOException)
                {
                    issues.Add("openxr_runtime_json_invalid");
                }
            }
        }

        bool wineOpenXrFound = x86Player
            ? (proton?.HasWineOpenXrX86 == true)
            : (proton?.HasWineOpenXr == true);
        if (!wineOpenXrFound)
            issues.Add(x86Player ? "openxr_wineopenxr_x86_missing" : "openxr_wineopenxr_missing");

        string? loaderPath = options.Has("openxr-loader") ? Path.GetFullPath(options.Required("openxr-loader")) : null;
        bool loaderValid = false;
        string? loaderArch = null;
        if (loaderPath == null)
        {
            issues.Add("openxr_loader_missing");
        }
        else
        {
            loaderValid = ValidateOpenXrLoaderForInspect(loaderPath, x86Player ? "x86" : "x64", out loaderArch, out var loaderIssue);
            if (!loaderValid && loaderIssue != null)
                issues.Add(loaderIssue);
        }

        bool available = resolvedJson != null && libraryExists && wineOpenXrFound && loaderValid && issues.Count == 0;
        return new(
            available,
            source,
            jsonPath,
            resolvedJson,
            vendor,
            runtimeName,
            libraryPath,
            libraryExists,
            wineOpenXrFound,
            loaderPath,
            loaderValid,
            loaderArch,
            roMounts.ToArray(),
            issues.Distinct(StringComparer.Ordinal).ToArray());
    }

    static bool ValidateOpenXrLoaderForInspect(string loaderPath, string expectedArch, out string? arch, out string? issue)
    {
        arch = null;
        issue = null;
        try
        {
            for (string? part = loaderPath; part is not null; part = Path.GetDirectoryName(part))
            {
                if (Path.Exists(part) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                {
                    issue = "openxr_loader_reparse_refused";
                    return false;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            issue = "openxr_loader_inaccessible";
            return false;
        }

        if (!File.Exists(loaderPath))
        {
            issue = "openxr_loader_missing";
            return false;
        }

        if (!Path.GetFileName(loaderPath).Equals("openxr_loader.dll", StringComparison.OrdinalIgnoreCase))
        {
            issue = "openxr_loader_invalid_filename";
            return false;
        }

        try
        {
            using var stream = new FileStream(loaderPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var pe = new PlayerFileReader(stream, new InspectionBudget()).Pe();
            arch = pe.Machine;
            if (pe.ImageKind != "dll")
            {
                issue = "openxr_loader_not_dll";
                return false;
            }
            if (pe.Machine != expectedArch)
            {
                issue = expectedArch == "x86" ? "openxr_loader_not_x86" : "openxr_loader_not_x64";
                return false;
            }
            return true;
        }
        catch (Exception e) when (e is InspectionRefusal or BadImageFormatException or IOException or EndOfStreamException)
        {
            arch = "unverified_non_pe";
            issue = "openxr_loader_invalid_pe";
            return false;
        }
    }

    internal static string ClassifyOpenXrVendor(string? jsonPath, string? runtimeName, string? libraryPath)
    {
        string combined = string.Join(' ', jsonPath ?? "", runtimeName ?? "", libraryPath ?? "");
        if (combined.Contains("steamvr", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("steamxr", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("libxr_steam", StringComparison.OrdinalIgnoreCase))
            return "steamvr";
        if (combined.Contains("wivrn", StringComparison.OrdinalIgnoreCase))
            return "wivrn";
        if (combined.Contains("monado", StringComparison.OrdinalIgnoreCase))
            return "monado";
        return "other";
    }

    internal static string[] DiscoverVulkanIcdFiles(LinuxProtonEnvironment env)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddFile(string path)
        {
            if (File.Exists(path) && seen.Add(path))
                files.Add(path);
        }

        foreach (string envKey in new[] { "VK_DRIVER_FILES", "VK_ICD_FILENAMES" })
        {
            if (env.GetEnv(envKey) is { } list)
            {
                foreach (string entry in list.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                    AddFile(entry);
            }
        }

        if (files.Count > 0)
            return files.ToArray();

        IEnumerable<string> dirs = env.VulkanIcdSearchDirectories ??
            DefaultVulkanIcdDirectories.Concat([Path.Join(env.UserProfile, ".local/share/vulkan/icd.d")]);

        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
                    AddFile(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        return files.ToArray();
    }

    internal static void AppendColonPath(IDictionary<string, string?> env, string key, string directory)
    {
        ValidateMountDirectory(directory);
        env.TryGetValue(key, out var existing);
        if (string.IsNullOrEmpty(existing))
        {
            env[key] = directory;
            return;
        }
        if (existing == directory ||
            existing.StartsWith(directory + ":", StringComparison.Ordinal) ||
            existing.EndsWith(":" + directory, StringComparison.Ordinal) ||
            existing.Contains(":" + directory + ":", StringComparison.Ordinal))
            return;
        env[key] = existing + ":" + directory;
    }

    internal static void ValidateMountDirectory(string directory)
    {
        if (string.IsNullOrEmpty(directory))
            throw new ArgumentException("Expected a non-root Steam runtime mount without separators.");
        string root = Path.GetPathRoot(directory) ?? "";
        if (directory.Length <= root.Length || directory.AsSpan(root.Length).Contains(':') || directory.Any(char.IsControl))
            throw new ArgumentException("Expected a non-root Steam runtime mount without separators.");
    }

    static void TryAddUniqueMountCandidate(List<string> mounts, string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return;
        string trimmed = Path.TrimEndingDirectorySeparator(directory);
        string root = Path.GetPathRoot(trimmed) ?? "";
        if (trimmed.Length <= root.Length || trimmed.AsSpan(root.Length).Contains(':') || trimmed.Any(char.IsControl))
            return;
        if (!mounts.Contains(trimmed, StringComparer.Ordinal))
            mounts.Add(trimmed);
    }

    internal static void AppendOpenXrRuntimeMounts(ProcessStartInfo start, string xrRuntimeJson)
    {
        if (string.IsNullOrWhiteSpace(xrRuntimeJson) || xrRuntimeJson.Any(char.IsControl))
            throw new ArgumentException("Invalid XR_RUNTIME_JSON path.");

        if (xrRuntimeJson.StartsWith('/'))
        {
            int slash = xrRuntimeJson.LastIndexOf('/');
            string parent = slash <= 0 ? "/" : xrRuntimeJson[..slash];
            AppendColonPath(start.Environment, "PRESSURE_VESSEL_FILESYSTEMS_RO", parent);
        }
        else if (Path.GetDirectoryName(Path.GetFullPath(xrRuntimeJson)) is { Length: > 0 } hostParent)
        {
            AppendColonPath(start.Environment, "PRESSURE_VESSEL_FILESYSTEMS_RO", hostParent);
        }

        if (File.Exists(xrRuntimeJson))
        {
            string resolved = ResolveLinkTargetPath(xrRuntimeJson);
            if (Path.GetDirectoryName(resolved) is { Length: > 0 } resolvedParent)
                AppendColonPath(start.Environment, "PRESSURE_VESSEL_FILESYSTEMS_RO", resolvedParent);

            try
            {
                using var doc = JsonDocument.Parse(ReadBoundedText(resolved, 65536));
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("runtime", out var runtimeObj) &&
                    runtimeObj.ValueKind == JsonValueKind.Object &&
                    runtimeObj.TryGetProperty("library_path", out var libProp) &&
                    libProp.ValueKind == JsonValueKind.String &&
                    libProp.GetString() is { Length: > 0 } rawLib)
                {
                    string baseDir = Path.GetDirectoryName(resolved)!;
                    string fullLib = Path.IsPathRooted(rawLib) ? rawLib : Path.GetFullPath(Path.Combine(baseDir, rawLib));
                    if (Path.GetDirectoryName(fullLib) is { Length: > 0 } libDir)
                        AppendColonPath(start.Environment, "PRESSURE_VESSEL_FILESYSTEMS_RO", libDir);
                }
            }
            catch (Exception e) when (e is JsonException or IOException) { }
        }
    }

    internal static (object Report, int ExitCode) Inspect(
        Options options,
        LinuxProtonEnvironment? environment = null,
        string commandName = "linux-proton inspect") =>
        InspectCore(options, environment ?? LinuxProtonEnvironment.Current(), commandName, false, out _);

    static (object Report, int ExitCode) InspectCore(
        Options options, LinuxProtonEnvironment env, string commandName,
        bool steamLaunch, out SteamLaunchPlan? plan)
    {
        options.Allow(
            "workspace", "exe", "backend", "player-arch", "steam-root", "runtime", "proton", "compat-data", "steam-app-id",
            "vr-runtime", "openxr-loader", "openxr-runtime-json", "openvr-paths",
            "graphics-api", "proton-enable-nvapi", "vkd3d-config", "fex-tso-enabled",
            "host-arch", "format");

        plan = null;
        Architecture hostArch = options.Has("host-arch")
            ? ParseHostArchitecture(options.Required("host-arch"))
            : env.HostArchitecture;

        var blocking = new List<string>();
        var warnings = new List<string>();
        var nextSteps = new List<string>();

        bool hostSupported = IsSupportedHostArchitecture(hostArch);
        if (!hostSupported)
        {
            blocking.Add("unsupported_host_architecture");
            nextSteps.Add("Run UGEVR Linux/Proton on an x64 desktop Linux or ARM64 Steam Frame host.");
        }

        string vrRuntime = options.Has("vr-runtime") ? options.Required("vr-runtime") : "openvr";
        if (vrRuntime is not ("openvr" or "openxr"))
            throw new ArgumentException("Use --vr-runtime openvr or openxr.");
        if (vrRuntime == "openvr" && (options.Has("openxr-loader") || options.Has("openxr-runtime-json")))
            throw new ArgumentException("--openxr-loader and --openxr-runtime-json require --vr-runtime openxr.");

        var graphicsApi = ParseGraphicsApi(options);
        var translationLayer = TranslationLayerFor(graphicsApi);

        bool? nvapi = options.Has("proton-enable-nvapi") ? options.Boolean("proton-enable-nvapi") : null;
        if (nvapi == true && hostArch == Architecture.Arm64)
        {
            blocking.Add("incompatible_nvapi_arch");
            nextSteps.Add("Remove --proton-enable-nvapi true on ARM64 Steam Frame.");
        }

        string? vkd3dConfig = null;
        if (options.Has("vkd3d-config"))
        {
            vkd3dConfig = ValidateVkd3dConfig(options.Required("vkd3d-config"));
            if (graphicsApi != LinuxGraphicsApi.D3D12)
            {
                blocking.Add("incompatible_vkd3d_config");
                nextSteps.Add("Remove --vkd3d-config or select --graphics-api d3d12 for VKD3D-Proton.");
            }
        }

        bool? fexTso = options.Has("fex-tso-enabled") ? options.Boolean("fex-tso-enabled") : null;
        if (fexTso.HasValue && hostArch != Architecture.Arm64)
        {
            blocking.Add("incompatible_fex_arch");
            nextSteps.Add("Remove --fex-tso-enabled on x64 hosts; FEX TSO controls apply only to ARM64 Steam Frame.");
        }

        var (steamRoot, steamSource, steamFound) = ResolveSteamRoot(options, env, probeStandardPaths: true);
        if (!steamFound)
        {
            blocking.Add("steam_root_missing");
            nextSteps.Add("Specify the Steam installation directory with --steam-root DIR.");
        }

        var allProtons = steamFound ? DiscoverProtonInstallations(steamRoot, includeCompatibilityTools: true) : [];
        ProtonCandidateInfo? selectedProton = null;
        string protonStatus = "missing";
        if (options.Has("proton"))
        {
            string explicitProton = Path.GetFullPath(options.Required("proton"));
            if (!File.Exists(Path.Join(explicitProton, "proton")))
            {
                blocking.Add("proton_not_found");
                nextSteps.Add($"Verify that {explicitProton} contains the Proton entry script.");
            }
            else
            {
                selectedProton = InspectProtonDirectory(explicitProton);
                if (hostArch == Architecture.Arm64 && !selectedProton.HasArm64Binaries)
                {
                    protonStatus = "architecture_mismatch";
                    blocking.Add("proton_architecture_mismatch");
                    nextSteps.Add("Select an ARM64 Proton build containing files/bin-arm64.");
                }
                else
                {
                    protonStatus = "selected_explicit";
                }
            }
        }
        else if (steamFound)
        {
            var filtered = allProtons;
            if (hostArch == Architecture.Arm64)
                filtered = filtered.Where(c => c.HasArm64Binaries).ToArray();
            else if (hostArch == Architecture.X64)
            {
                var x64 = filtered.Where(c => c.HasX64Binaries || !c.HasArm64Binaries).ToArray();
                if (x64.Length > 0) filtered = x64;
                else if (filtered.Length > 0)
                {
                    protonStatus = "architecture_mismatch";
                    blocking.Add("proton_architecture_mismatch");
                    nextSteps.Add("Install x64 Proton (Proton - Experimental or Proton 9 and newer) or pass --proton DIR.");
                    filtered = [];
                }
            }

            if (filtered.Length == 1)
            {
                selectedProton = filtered[0];
                protonStatus = "selected_auto";
            }
            else if (filtered.Length > 1)
            {
                protonStatus = "ambiguous";
                blocking.Add("proton_ambiguous");
                nextSteps.Add("Multiple Proton versions found; choose one explicitly with --proton DIR.");
            }
            else if (protonStatus != "architecture_mismatch")
            {
                protonStatus = "missing";
                blocking.Add("proton_not_found");
                nextSteps.Add("Install Proton - Experimental or Proton 9 and newer (ARM64 Proton on Steam Frame) or pass --proton DIR.");
            }
        }

        if (steamLaunch && hostArch == Architecture.X64 && selectedProton is { HasArm64Binaries: true, HasX64Binaries: false })
        {
            blocking.Add("proton_architecture_mismatch");
            nextSteps.Add("Select an x64 Proton installation.");
        }

        if (selectedProton is { Family: "proton-legacy" })
            warnings.Add("proton_legacy_version");

        var allRuntimes = steamFound ? DiscoverSteamRuntimes(steamRoot) : [];
        SteamRuntimeCandidateInfo? selectedRuntime = null;
        string runtimeStatus = "missing";
        if (options.Has("runtime"))
        {
            string explicitRuntime = Path.GetFullPath(options.Required("runtime"));
            if (!File.Exists(Path.Join(explicitRuntime, "_v2-entry-point")))
            {
                blocking.Add("runtime_not_found");
                nextSteps.Add($"Verify that {explicitRuntime} contains _v2-entry-point.");
            }
            else
            {
                selectedRuntime = InspectRuntimeDirectory(explicitRuntime);
                if (hostArch == Architecture.Arm64 && !selectedRuntime.IsArm64)
                {
                    runtimeStatus = "architecture_mismatch";
                    blocking.Add("runtime_architecture_mismatch");
                    nextSteps.Add("Select an ARM64 Steam Linux Runtime (-arm64) on Steam Frame.");
                }
                else if (hostArch == Architecture.X64 && selectedRuntime.IsArm64)
                {
                    runtimeStatus = "architecture_mismatch";
                    blocking.Add("runtime_architecture_mismatch");
                    nextSteps.Add("Select an x64 Steam Linux Runtime (Sniper) on desktop Linux.");
                }
                else
                {
                    runtimeStatus = "selected_explicit";
                }
            }
        }
        else if (steamFound)
        {
            var filtered = allRuntimes;
            if (hostArch == Architecture.Arm64)
            {
                filtered = filtered.Where(c => c.IsArm64).ToArray();
            }
            else if (hostArch == Architecture.X64)
            {
                var x64 = filtered.Where(c => !c.IsArm64).ToArray();
                if (x64.Length > 0)
                {
                    filtered = PreferDesktopRuntime(x64, steamRoot, selectedProton);
                }
                else if (filtered.Length > 0)
                {
                    runtimeStatus = "architecture_mismatch";
                    blocking.Add("runtime_architecture_mismatch");
                    nextSteps.Add("Install SteamLinuxRuntime_sniper (x64) or pass --runtime DIR.");
                    filtered = [];
                }
            }

            if (filtered.Length == 1)
            {
                selectedRuntime = filtered[0];
                runtimeStatus = "selected_auto";
            }
            else if (filtered.Length > 1)
            {
                runtimeStatus = "ambiguous";
                blocking.Add("runtime_ambiguous");
                nextSteps.Add("Multiple Steam Linux Runtime directories found; choose one explicitly with --runtime DIR.");
            }
            else if (runtimeStatus != "architecture_mismatch")
            {
                runtimeStatus = "missing";
                blocking.Add("runtime_not_found");
                nextSteps.Add("Install Steam Linux Runtime (Sniper for x64, -arm64 for Steam Frame) or pass --runtime DIR.");
            }
        }

        if (steamLaunch && hostArch == Architecture.X64 && selectedRuntime is { Kind: not "sniper" })
        {
            blocking.Add("runtime_requires_sniper");
            nextSteps.Add("Select SteamLinuxRuntime_sniper on desktop Linux.");
        }

        // Compatibility prefix check
        string? workspace = options.Has("workspace") ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Required("workspace"))) : null;
        string? appId = options.Has("steam-app-id") ? options.Required("steam-app-id") : null;
        Dictionary<string, string>? receipt = null;
        if (workspace != null)
        {
            string receiptPath = Path.Join(workspace, "frame.yaml");
            if (File.Exists(receiptPath))
            {
                receipt = FlatYaml.Read(receiptPath);
                appId ??= receipt.GetValueOrDefault("steam_app_id");
            }
        }

        if (steamLaunch && appId != null &&
            (!uint.TryParse(appId, NumberStyles.None, CultureInfo.InvariantCulture, out uint steamAppId) ||
             steamAppId == 0 || appId != steamAppId.ToString(CultureInfo.InvariantCulture)))
            throw new ArgumentException("Use a positive decimal --steam-app-id.");

        CompatPrefixInfo? prefixInfo = null;
        string? compatPath = options.Has("compat-data")
            ? Path.GetFullPath(options.Required("compat-data"))
            : workspace != null
                ? Path.Join(workspace, "compatdata")
                : appId != null
                    ? Path.Join(steamRoot, "steamapps/compatdata", appId)
                    : null;

        if (steamLaunch && compatPath == null)
        {
            blocking.Add("compat_data_required");
            nextSteps.Add("Pass --steam-app-id ID or --compat-data DIR for the Steam game's Proton prefix.");
        }
        if (compatPath != null)
        {
            prefixInfo = InspectCompatPrefix(compatPath);
            if (prefixInfo.State == "incompatible_win32")
            {
                blocking.Add("incompatible_32bit_prefix");
                nextSteps.Add("Recreate the Proton prefix as 64-bit (win64); 32-bit Wine prefixes are unsupported.");
            }
            else if (prefixInfo.State is "reparse_point_refused" or "invalid_file")
            {
                blocking.Add("prefix_invalid");
                nextSteps.Add("Use a real, non-symlinked directory for compatdata/pfx.");
            }
        }

        // Optional player binary inspection & backend/architecture resolution
        string? explicitBackend = null;
        if (options.Has("backend"))
        {
            explicitBackend = options.Required("backend").ToLowerInvariant();
            if (explicitBackend is not ("mono" or "il2cpp"))
                throw new ArgumentException("Use --backend mono or il2cpp.");
        }
        string? explicitPlayerArch = null;
        if (options.Has("player-arch"))
        {
            explicitPlayerArch = options.Required("player-arch").ToLowerInvariant();
            if (explicitPlayerArch is not ("x64" or "x86"))
                throw new ArgumentException("Use --player-arch x64 or x86.");
        }

        string? exePath = options.Has("exe")
            ? Path.GetFullPath(options.Required("exe"))
            : workspace != null && receipt != null && receipt.TryGetValue("executable", out var receiptExe)
                ? Path.Join(workspace, "game", receiptExe)
                : null;

        bool playerInspected = false;
        string? playerArch = explicitPlayerArch ?? receipt?.GetValueOrDefault("player_architecture");
        string? playerBackend = explicitBackend ?? receipt?.GetValueOrDefault("backend");
        string? playerAdapterRoute = null;
        bool? playerSupported = null;
        bool? openXrHostPresent = null;
        bool isIl2Cpp = string.Equals(playerBackend, "il2cpp", StringComparison.OrdinalIgnoreCase);
        bool isX86Player = string.Equals(playerArch, "x86", StringComparison.OrdinalIgnoreCase);

        if (exePath != null)
        {
            playerInspected = true;
            if (!File.Exists(exePath))
            {
                playerSupported = false;
                blocking.Add("player_executable_missing");
                nextSteps.Add($"Verify that player executable exists at {exePath}.");
            }
            else
            {
                var inspection = new PlayerInspection(exePath);
                inspection.Run();
                var adapter = inspection.Adapter;
                playerAdapterRoute = adapter?.Route;

                try
                {
                    using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var pe = new PlayerFileReader(stream, new InspectionBudget()).Pe();
                    playerArch = pe.Machine;
                }
                catch (Exception e) when (e is InspectionRefusal or BadImageFormatException or IOException or EndOfStreamException)
                {
                    playerArch = "unreadable";
                }

                if (playerAdapterRoute == AdapterLaunch.Il2CppCandidate && playerArch is "x64" or "x86")
                {
                    playerBackend = "il2cpp";
                    isIl2Cpp = true;
                    isX86Player = playerArch == "x86";
                    if (explicitBackend == "mono")
                    {
                        playerSupported = false;
                        blocking.Add("player_backend_mismatch");
                        nextSteps.Add("Selected player is an IL2CPP build; omit --backend or pass --backend il2cpp.");
                    }
                    else if (explicitPlayerArch != null && explicitPlayerArch != playerArch)
                    {
                        playerSupported = false;
                        blocking.Add("player_architecture_mismatch");
                        nextSteps.Add($"Selected player is {playerArch}; pass --player-arch {playerArch} or omit --player-arch.");
                    }
                    else
                    {
                        playerSupported = true;
                    }
                }
                else if (playerArch == "x86" && playerAdapterRoute != AdapterLaunch.MonoCandidate)
                {
                    playerSupported = false;
                    blocking.Add("unsupported_32bit_player");
                    nextSteps.Add("Select a recognized x86 Unity Mono or IL2CPP player. Inspect its backend and loader files.");
                }
                else if (playerAdapterRoute == AdapterLaunch.MonoCandidate)
                {
                    playerBackend = "mono";
                    isIl2Cpp = false;
                    isX86Player = playerArch == "x86";
                    if (explicitBackend == "il2cpp")
                    {
                        playerSupported = false;
                        blocking.Add("player_backend_mismatch");
                        nextSteps.Add("Selected player is a Mono build; omit --backend or pass --backend mono.");
                    }
                    else if (explicitPlayerArch != null && explicitPlayerArch != playerArch)
                    {
                        playerSupported = false;
                        blocking.Add("player_architecture_mismatch");
                        nextSteps.Add($"Selected player is {playerArch}; pass --player-arch {playerArch} or omit --player-arch.");
                    }
                    else
                    {
                        playerSupported = true;
                    }
                }
                else
                {
                    playerSupported = false;
                    blocking.Add("player_adapter_refused");
                    if (adapter?.NextStep != null)
                        nextSteps.Add(adapter.NextStep);
                }

                if (RuntimeSelection.LegacyRefusal(inspection.InjectorPayload, vrRuntime,
                    graphicsApi == LinuxGraphicsApi.D3D12, adapter?.OpenxrScheduler) is { } refusal)
                {
                    playerSupported = false;
                    blocking.Add("monolithic_mono_runtime_unsupported");
                    nextSteps.Add(refusal);
                }
                if (workspace != null && vrRuntime == "openxr")
                {
                    string hostDll = isIl2Cpp
                        ? Path.Join(workspace, "game", PlayerInspection.NativeDirectory, "UGEVR.OpenXR.dll")
                        : Path.Join(workspace, "game", "UGEVR.OpenXR.dll");
                    openXrHostPresent = File.Exists(hostDll) && receipt?.ContainsKey("openxr_sha256") == true;
                    if (openXrHostPresent == false)
                    {
                        blocking.Add("openxr_host_missing");
                        nextSteps.Add(isIl2Cpp
                            ? "Prepare a fresh workspace from an IL2CPP payload containing UGEVR/UGEVR.OpenXR.dll."
                            : "Prepare a fresh workspace from a distribution built with -IncludeOpenXRHost.");
                    }
                }
            }
        }
        else if (explicitPlayerArch == "x86" && explicitBackend == null)
        {
            playerBackend = "il2cpp";
            isIl2Cpp = true;
            isX86Player = true;
        }

        if (isX86Player && !isIl2Cpp && (graphicsApi != LinuxGraphicsApi.D3D11 || vrRuntime != "openvr"))
        {
            blocking.Add("mono_x86_requires_openvr_d3d11");
            nextSteps.Add("Select OpenVR and D3D11 for x86 Mono.");
        }

        // Graphics translation layer & Vulkan ICD check
        var vulkanIcds = DiscoverVulkanIcdFiles(env);
        bool vulkanAvailable = vulkanIcds.Length > 0;
        if (!vulkanAvailable)
        {
            blocking.Add("missing_vulkan_icd");
            nextSteps.Add("Install a Vulkan ICD driver (or configure VK_DRIVER_FILES / VK_ICD_FILENAMES) for DXVK / VKD3D-Proton.");
        }

        bool translationDllsFound = translationLayer switch
        {
            LinuxTranslationLayer.Dxvk => isX86Player
                ? (selectedProton?.HasDxvkX86 == true)
                : (selectedProton?.HasDxvk == true),
            LinuxTranslationLayer.Vkd3dProton => isX86Player
                ? (selectedProton is { HasVkd3dProtonX86: true, HasVkd3dProtonCoreX86: true })
                : (selectedProton is { HasVkd3dProton: true, HasVkd3dProtonCore: true }),
            _ => false
        };
        if (selectedProton != null && !translationDllsFound)
        {
            blocking.Add(translationLayer == LinuxTranslationLayer.Dxvk
                ? "missing_dxvk_libraries"
                : "missing_vkd3d_proton_libraries");
            string archLabel = isX86Player ? "32-bit (x86) " : "";
            nextSteps.Add(translationLayer == LinuxTranslationLayer.Dxvk
                ? $"Selected Proton installation is missing {archLabel}DXVK (d3d11.dll / dxgi.dll)."
                : $"Selected Proton installation is missing {archLabel}VKD3D-Proton (d3d12.dll / d3d12core.dll).");
        }

        string? composedOverrides = null;
        bool overridesValid = true;
        string? overrideError = null;
        try
        {
            composedOverrides = ComposeWineDllOverrides(env.GetEnv("WINEDLLOVERRIDES"), translationLayer, vrRuntime, isIl2Cpp, isX86Player);
        }
        catch (ArgumentException e)
        {
            overridesValid = false;
            overrideError = e.Message;
            blocking.Add("unsafe_winedlloverrides");
            nextSteps.Add("Fix or clear conflicting WINEDLLOVERRIDES entries: " + e.Message);
        }

        // VR runtime inspection (never silently fall back from OpenXR to OpenVR)
        var openVrInfo = InspectOpenVrRuntime(options, steamRoot, selectedProton, env, isX86Player);
        var openXrInfo = InspectOpenXrRuntime(options, selectedProton, env, isX86Player);
        if (vrRuntime == "openvr")
        {
            foreach (string issue in openVrInfo.Issues)
                blocking.Add(issue);
            if (!openVrInfo.Available)
                nextSteps.Add(isX86Player
                    ? "Ensure SteamVR for Linux is installed and openvrpaths.vrpath points to a valid runtime with 32-bit vrclient.dll (Proton i386-windows/vrclient.dll)."
                    : "Ensure SteamVR for Linux is installed and openvrpaths.vrpath points to a valid runtime with vrclient_x64.dll.");
        }
        else
        {
            foreach (string issue in openXrInfo.Issues)
                blocking.Add(issue);
            if (!openXrInfo.Available)
                nextSteps.Add(isX86Player
                    ? "32-bit (x86) OpenXR requires 32-bit Proton wineopenxr.dll and a trusted x86 openxr_loader.dll. Standard Proton ships 64-bit wineopenxr only; use --vr-runtime openvr for 32-bit players."
                    : "Provide a valid Linux OpenXR runtime (XR_RUNTIME_JSON for SteamVR/Monado/WiVRn), Proton wineopenxr support, and a trusted x64 openxr_loader.dll. Silent OpenVR fallback is disabled.");
        }

        if (steamLaunch && blocking.Count == 0)
        {
            plan = CreateSteamLaunchPlan(env, steamRoot, selectedProton!.Path, selectedRuntime!.Path,
                prefixInfo!.CompatDataPath, vrRuntime, openXrInfo, composedOverrides!, graphicsApi, nvapi,
                vkd3dConfig, fexTso, isIl2Cpp, isX86Player, hostArch, translationLayer);
        }

        var distinctBlocking = blocking.Distinct(StringComparer.Ordinal).ToArray();
        var distinctWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray();
        var distinctNextSteps = nextSteps.Distinct(StringComparer.Ordinal).ToArray();
        bool ready = distinctBlocking.Length == 0;

        var report = new
        {
            SchemaVersion = 1,
            Command = commandName,
            Ready = ready,
            RuntimeVerified = false,
            WritesPerformed = false,
            Host = new
            {
                Os = env.IsLinuxHost ? "linux" : "non_linux",
                Architecture = ArchitectureName(hostArch),
                Profile = HostProfileName(hostArch),
                Supported = hostSupported
            },
            Requested = new
            {
                VrRuntime = vrRuntime,
                GraphicsApi = GraphicsApiName(graphicsApi),
                TranslationLayer = TranslationLayerName(translationLayer),
                ProtonEnableNvapi = nvapi,
                Vkd3dConfig = vkd3dConfig,
                FexTsoEnabled = fexTso
            },
            Steam = new
            {
                Root = steamRoot,
                Source = steamSource,
                Found = steamFound
            },
            Proton = new
            {
                Selected = selectedProton?.Path,
                Name = selectedProton?.Name,
                Status = protonStatus,
                Family = selectedProton?.Family,
                MajorVersion = selectedProton?.MajorVersion,
                HasArm64Binaries = selectedProton?.HasArm64Binaries ?? false,
                HasX64Binaries = selectedProton?.HasX64Binaries ?? false,
                HasDxvk = selectedProton?.HasDxvk ?? false,
                HasVkd3dProton = selectedProton?.HasVkd3dProton ?? false,
                HasVkd3dProtonCore = selectedProton?.HasVkd3dProtonCore ?? false,
                HasVrclientBridge = selectedProton?.HasVrClientBridge ?? false,
                HasWineopenxr = selectedProton?.HasWineOpenXr ?? false,
                HasDxvkX86 = selectedProton?.HasDxvkX86 ?? false,
                HasVkd3dProtonX86 = selectedProton?.HasVkd3dProtonX86 ?? false,
                HasVkd3dProtonCoreX86 = selectedProton?.HasVkd3dProtonCoreX86 ?? false,
                HasVrclientBridgeX86 = selectedProton?.HasVrClientBridgeX86 ?? false,
                HasWineopenxrX86 = selectedProton?.HasWineOpenXrX86 ?? false,
                Candidates = allProtons.Select(c => c.Name).ToArray()
            },
            SteamLinuxRuntime = new
            {
                Selected = selectedRuntime?.Path,
                Name = selectedRuntime?.Name,
                Status = runtimeStatus,
                Kind = selectedRuntime?.Kind,
                IsArm64 = selectedRuntime?.IsArm64 ?? false,
                HasPressureVessel = selectedRuntime?.HasPressureVessel ?? false,
                Candidates = allRuntimes.Select(c => c.Name).ToArray()
            },
            Prefix = prefixInfo == null
                ? null
                : new
                {
                    CompatDataPath = prefixInfo.CompatDataPath,
                    PrefixPath = prefixInfo.PrefixPath,
                    Exists = prefixInfo.Exists,
                    State = prefixInfo.State,
                    Architecture = prefixInfo.Architecture,
                    ProtonVersion = prefixInfo.ProtonVersion
                },
            Graphics = new
            {
                Api = GraphicsApiName(graphicsApi),
                TranslationLayer = TranslationLayerName(translationLayer),
                UnityArgument = UnityGraphicsArgument(graphicsApi),
                WinedlloverridesPreview = composedOverrides,
                OverridesValid = overridesValid,
                OverrideError = overrideError,
                VulkanIcdAvailable = vulkanAvailable,
                VulkanIcdCount = vulkanIcds.Length,
                VulkanIcdFiles = vulkanIcds,
                TranslationDllsFound = translationDllsFound
            },
            VrRuntime = new
            {
                Requested = vrRuntime,
                SilentOpenvrFallbackAllowed = false,
                Openvr = new
                {
                    Available = openVrInfo.Available,
                    Source = openVrInfo.Source,
                    OpenvrPathsFile = openVrInfo.OpenVrPathsFile,
                    RuntimePath = openVrInfo.RuntimePath,
                    CompositorFound = openVrInfo.CompositorFound,
                    VrclientBridgeFound = openVrInfo.VrClientBridgeFound,
                    Issues = openVrInfo.Issues
                },
                Openxr = new
                {
                    Available = openXrInfo.Available,
                    Source = openXrInfo.Source,
                    RuntimeJson = openXrInfo.RuntimeJsonPath,
                    ResolvedRuntimeJson = openXrInfo.ResolvedRuntimeJsonPath,
                    Vendor = openXrInfo.Vendor,
                    RuntimeName = openXrInfo.RuntimeName,
                    LibraryPath = openXrInfo.LibraryPath,
                    LibraryExists = openXrInfo.LibraryExists,
                    WineopenxrFound = openXrInfo.WineOpenXrFound,
                    LoaderPath = openXrInfo.LoaderPath,
                    LoaderValid = openXrInfo.LoaderValid,
                    LoaderArchitecture = openXrInfo.LoaderArchitecture,
                    PressureVesselRoMounts = openXrInfo.PressureVesselRoMounts,
                    Issues = openXrInfo.Issues
                }
            },
            Player = new
            {
                Inspected = playerInspected,
                Executable = exePath,
                Backend = playerBackend,
                Architecture = playerArch,
                AdapterRoute = playerAdapterRoute,
                Supported = playerSupported,
                OpenxrHostPresent = openXrHostPresent
            },
            BlockingIssues = distinctBlocking,
            Warnings = distinctWarnings,
            NextSteps = distinctNextSteps
        };

        return (report, ready ? 0 : 2);
    }

    static SteamLaunchPlan CreateSteamLaunchPlan(
        LinuxProtonEnvironment env, string steamRoot, string proton, string runtime, string compatData,
        string vrRuntime, OpenXrLinuxInfo openXr, string overrides, LinuxGraphicsApi graphicsApi,
        bool? nvapi, string? vkd3dConfig, bool? fexTso, bool isIl2Cpp, bool isX86Player, Architecture hostArch,
        LinuxTranslationLayer translationLayer)
    {
        var variables = new Dictionary<string, string?>
        {
            ["WINEPREFIX"] = null,
            ["DOORSTOP_DISABLE"] = null,
            ["PROTON_USE_WINED3D"] = null,
            ["PROTON_ENABLE_NVAPI"] = nvapi == true ? "1" : null,
            ["VKD3D_CONFIG"] = vkd3dConfig,
            ["STEAM_FEX_TSOENABLED"] = fexTso is bool tso ? (tso ? "1" : "0") : null,
            ["WINEDLLOVERRIDES"] = overrides,
            ["STEAM_COMPAT_DATA_PATH"] = compatData
        };
        // Proton's i386 OpenVR bridge can abort on GetHiddenAreaMesh.
        if (isX86Player && !isIl2Cpp)
            variables["UGEVR_HIDDEN_AREA_MESH"] = "0";
        if (isIl2Cpp)
        {
            variables["UGEVR_IL2CPP_STEREO"] = "1";
            variables["UGEVR_FRAME_STANDALONE"] = "1";
            variables["UGEVR_FRAME_RUNTIME"] = vrRuntime;
            variables["UGEVR_VR_RUNTIME"] = vrRuntime;
            variables["UGEVR_LINUX_HOST_ARCH"] = ArchitectureName(hostArch);
            variables["UGEVR_LINUX_GRAPHICS_API"] = GraphicsApiName(graphicsApi);
            variables["UGEVR_LINUX_TRANSLATION_LAYER"] = TranslationLayerName(translationLayer);
        }
        var unityArguments = new List<string> { UnityGraphicsArgument(graphicsApi) };
        string? xrJson = null;
        string? loader = null;
        if (vrRuntime == "openxr")
        {
            xrJson = Path.GetFullPath(openXr.RuntimeJsonPath!);
            loader = openXr.LoaderPath!;
            const string mounts = "STEAM_COMPAT_MOUNTS";
            const string readOnly = "PRESSURE_VESSEL_FILESYSTEMS_RO";
            variables["XR_RUNTIME_JSON"] = xrJson;
            variables[mounts] = env.GetEnv(mounts);
            variables[readOnly] = env.GetEnv(readOnly);
            AppendColonPath(variables, mounts, Path.GetDirectoryName(loader)!);
            foreach (string path in new[] { xrJson, openXr.ResolvedRuntimeJsonPath!, openXr.LibraryPath! })
                AppendColonPath(variables, readOnly, Path.GetDirectoryName(path)!);
            string wineLoader = OperatingSystem.IsWindows() ? loader : "Z:" + loader.Replace('/', '\\');
            if (isIl2Cpp)
            {
                variables["UGEVR_OPENXR_LOADER"] = wineLoader;
            }
            else
            {
                unityArguments.Add("-ugevrOpenXR");
                unityArguments.Add(wineLoader);
            }
        }
        return new(steamRoot, proton, runtime, compatData, xrJson, loader, variables, unityArguments.ToArray());
    }

    static string SteamShellQuote(string value)
    {
        // Steam expands its placeholder before the shell sees any quoting.
        if (value.Any(char.IsControl) || value.Contains("%command%", StringComparison.Ordinal))
            throw new ArgumentException("Steam Launch Options cannot contain control characters or a literal %command% in a path or value.");
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }

    static string FormatSteamLaunchOptions(Options options, SteamLaunchPlan plan)
    {
        string wrapper = Path.Join(AppContext.BaseDirectory, "bin", "ugevr-proton-launch.sh");
        if (File.Exists(wrapper))
        {
            var args = new List<string>
            {
                SteamShellQuote(wrapper),
                "--steam-root", SteamShellQuote(plan.SteamRoot),
                "--proton", SteamShellQuote(plan.Proton),
                "--runtime", SteamShellQuote(plan.Runtime),
                "--compat-data", SteamShellQuote(plan.CompatData)
            };
            foreach (string key in new[] { "workspace", "exe", "openvr-paths" })
                if (options.Has(key))
                    args.AddRange(["--" + key, SteamShellQuote(Path.GetFullPath(options.Required(key)))]);
            foreach (string key in new[] { "backend", "player-arch", "graphics-api", "vr-runtime", "host-arch", "fex-tso-enabled", "proton-enable-nvapi", "vkd3d-config" })
                if (options.Has(key))
                    args.AddRange(["--" + key, SteamShellQuote(options.Required(key))]);
            if (plan.OpenXrRuntimeJson != null)
                args.AddRange(["--openxr-runtime-json", SteamShellQuote(plan.OpenXrRuntimeJson),
                    "--openxr-loader", SteamShellQuote(plan.OpenXrLoader!)]);
            return string.Join(' ', args) + " -- %command%";
        }

        var words = new List<string> { "env" };
        foreach (var (key, value) in plan.Environment)
            if (value == null)
                words.AddRange(["-u", key]);
        foreach (var (key, value) in plan.Environment)
            if (value != null)
                words.Add(key + "=" + SteamShellQuote(value));
        words.Add("%command%");
        words.AddRange(plan.UnityArguments.Select(SteamShellQuote));
        return string.Join(' ', words);
    }

    internal static (object Report, int ExitCode, string? LaunchOptions) BuildSteamLaunchOptions(
        Options options,
        LinuxProtonEnvironment? environment = null)
    {
        var (report, exit) = InspectCore(options, environment ?? LinuxProtonEnvironment.Current(), "linux-proton launch-options", true, out var plan);
        string? line = plan == null ? null : FormatSteamLaunchOptions(options, plan);
        return (report, exit, line);
    }

    internal static int RunLaunchOptionsCli(string[] args)
    {
        const string command = "linux-proton launch-options";
        var options = new Options(args);
        string format = options.Has("format") ? options.Required("format").ToLowerInvariant() : "text";
        if (format is not ("text" or "json"))
            throw new ArgumentException("Use --format text or json.");

        try
        {
            var (report, exit) = InspectCore(options, LinuxProtonEnvironment.Current(), command, true, out var plan);
            string? line = plan == null ? null : FormatSteamLaunchOptions(options, plan);
            if (format == "json")
                Console.WriteLine(JsonSerializer.Serialize(new { Ready = exit == 0, LaunchOptions = line, Preflight = report }, ReportJsonOptions));
            else if (line != null)
                Console.WriteLine(line);
            else
                WriteSteamLaunchFailure(report);
            return exit;
        }
        catch (ArgumentException e)
        {
            if (format == "json")
                Console.WriteLine(JsonSerializer.Serialize(new { Ready = false, LaunchOptions = (string?)null, Error = e.Message }, ReportJsonOptions));
            else
                Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    static void WriteSteamLaunchFailure(object report)
    {
        var json = JsonSerializer.SerializeToElement(report, ReportJsonOptions);
        Console.Error.WriteLine("Steam launch preflight failed.");
        foreach (var step in json.GetProperty("next_steps").EnumerateArray())
            Console.Error.WriteLine(step.GetString());
    }

    internal static async Task<int> RunSteamLaunchCli(string[] args, CancellationToken cancellation)
    {
        int separator = 0;
        while (separator < args.Length && args[separator] != "--")
            separator += 2;
        if (separator >= args.Length - 1)
            throw new ArgumentException("Pass Steam's command after --.");
        if (!OperatingSystem.IsLinux())
            throw new InvalidOperationException("Run Steam Launch Options on Linux or SteamOS.");

        var options = new Options(args[..separator]);
        var env = LinuxProtonEnvironment.Current();
        if (options.Has("host-arch") && ParseHostArchitecture(options.Required("host-arch")) != env.HostArchitecture)
            throw new ArgumentException("Generate Steam Launch Options for this host architecture.");
        var (report, exit) = InspectCore(options, env, "linux-proton steam-launch", true, out var plan);
        if (plan == null)
        {
            WriteSteamLaunchFailure(report);
            return exit;
        }

        if (env.GetEnv("STEAM_COMPAT_DATA_PATH") is { } steamPrefix &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(steamPrefix)) != plan.CompatData)
        {
            Console.Error.WriteLine("Steam selected a different compatdata directory. Regenerate Launch Options with --compat-data pointing to this game's Steam prefix.");
            return 2;
        }

        var start = new ProcessStartInfo(args[separator + 1]) { UseShellExecute = false };
        foreach (string argument in args[(separator + 2)..].Concat(plan.UnityArguments))
            start.ArgumentList.Add(argument);
        foreach (var (key, value) in plan.Environment)
            if (value == null)
                start.Environment.Remove(key);
            else
                start.Environment[key] = value;

        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start Steam's command.");
        await child.WaitForExitAsync(cancellation);
        return child.ExitCode;
    }

    internal static int RunInspectCli(string[] args, string commandName)
    {
        var options = new Options(args);
        string format = options.Has("format") ? options.Required("format").ToLowerInvariant() : "yaml";
        if (format is not ("yaml" or "json"))
            throw new ArgumentException("Use --format yaml or json.");

        var (report, exit) = Inspect(options, commandName: commandName);
        string json = JsonSerializer.Serialize(report, ReportJsonOptions);
        if (format == "json")
        {
            Console.WriteLine(json);
        }
        else
        {
            using var doc = JsonDocument.Parse(json);
            var sb = new StringBuilder();
            WriteYaml(doc.RootElement, sb, 0);
            Console.WriteLine(sb.ToString().TrimEnd('\n'));
        }
        return exit;
    }

    static void WriteYaml(JsonElement element, StringBuilder output, int indent)
    {
        static bool IsScalar(JsonElement value) =>
            value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) ||
            (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0) ||
            (value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().MoveNext());

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                output.Append(' ', indent).Append(property.Name).Append(':');
                if (IsScalar(property.Value))
                    output.Append(' ').Append(property.Value.GetRawText()).Append('\n');
                else
                {
                    output.Append('\n');
                    WriteYaml(property.Value, output, indent + 2);
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                output.Append(' ', indent).Append('-');
                if (IsScalar(item))
                    output.Append(' ').Append(item.GetRawText()).Append('\n');
                else
                {
                    output.Append('\n');
                    WriteYaml(item, output, indent + 2);
                }
            }
        }
    }

    static bool AnyFileExists(string root, params string[] relativePaths)
    {
        foreach (string relative in relativePaths)
        {
            if (File.Exists(Path.Join(root, relative)))
                return true;
        }
        return false;
    }

    static string ResolveLinkTargetPath(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return target.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Path.GetFullPath(path);
    }

    static string ReadBoundedText(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int toRead = (int)Math.Min(stream.Length, maxBytes);
        byte[] buffer = new byte[toRead];
        int total = 0;
        while (total < toRead)
        {
            int read = stream.Read(buffer, total, toRead - total);
            if (read == 0) break;
            total += read;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }
}
