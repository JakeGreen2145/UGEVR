using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace UGEVR.Controller;

public sealed record SteamOsPlayerSummary(
    string Executable,
    string? Route,
    string? Backend,
    string? Architecture,
    string? InputsSha256,
    string? NextStep,
    bool Supported);

public sealed record SteamOsLaunchOptionsResult(
    bool Ready,
    string? LaunchOptions,
    string PreflightJson,
    int ExitCode);

public static class SteamOsBridge
{
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public static void ApplyDesktopProfile(Dictionary<string, string> session, ProfileStore store, string executable) =>
        Program.ApplyDesktopProfile(session, store, executable);

    public static SteamOsPlayerSummary InspectPlayer(string executablePath)
    {
        string full = Path.GetFullPath(executablePath);
        if (!File.Exists(full))
            return new(full, "missing", null, null, null, "Selected executable does not exist.", false);

        var inspection = new PlayerInspection(full);
        inspection.Run();
        var adapter = inspection.Adapter;
        string? route = adapter?.Route;
        string? arch = adapter?.PlayerArchitecture;
        if (string.IsNullOrEmpty(arch))
        {
            try
            {
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                arch = new PlayerFileReader(stream, new InspectionBudget()).Pe().Machine;
            }
            catch (Exception e) when (e is InspectionRefusal or BadImageFormatException or IOException or EndOfStreamException)
            {
                arch = "unreadable";
            }
        }

        string? backend = route == AdapterLaunch.Il2CppCandidate
            ? "il2cpp"
            : route == AdapterLaunch.MonoCandidate
                ? "mono"
                : null;
        bool supported = backend != null && arch is "x64" or "x86" && adapter?.Launch.Pin != null;
        return new(full, route, backend, arch, adapter?.InputsSha256, adapter?.NextStep, supported);
    }

    public static (string Json, int ExitCode) InspectLinuxProton(string[] args, Architecture? hostArchOverride = null)
    {
        var options = new Options(args);
        var env = LinuxProtonEnvironment.Current(hostArchOverride);
        var (report, exit) = LinuxProton.Inspect(options, env, "linux-proton inspect");
        return (JsonSerializer.Serialize(report, JsonOptions), exit);
    }

    public static SteamOsLaunchOptionsResult BuildLaunchOptions(string[] args, Architecture? hostArchOverride = null)
    {
        var options = new Options(args);
        var env = LinuxProtonEnvironment.Current(hostArchOverride);
        var (report, exit, line) = LinuxProton.BuildSteamLaunchOptions(options, env);
        string json = JsonSerializer.Serialize(report, JsonOptions);
        return new(exit == 0 && !string.IsNullOrEmpty(line), line, json, exit);
    }

    public static string? ResolveSteamRoot(string? explicitRoot = null)
    {
        var args = string.IsNullOrWhiteSpace(explicitRoot) ? Array.Empty<string>() : ["--steam-root", explicitRoot];
        var (path, _, found) = LinuxProton.ResolveSteamRoot(new Options(args), LinuxProtonEnvironment.Current(), probeStandardPaths: true);
        return found ? path : null;
    }

    public static bool HasMonoX86Payload(string directory) => PlayerInspection.HasMonoX86Payload(directory);

    public static void DeployPayload(
        string gameRoot,
        string sessionDirectory,
        string distributionRoot,
        string? executableName = null,
        string? playerArchitecture = null)
    {
        string source = Path.GetFullPath(distributionRoot);
        if (playerArchitecture == "x86" && File.Exists(Path.Join(source, "winhttp.dll")) && !HasMonoX86Payload(source))
            throw new IOException("Expected a complete x86 Mono payload with the pinned x86 loader and native DLLs.");
        string? staged = null;
        try
        {
            string d3d12AtRoot = Path.Combine(source, "UgevrUnityD3D12.dll");
            if (!string.IsNullOrWhiteSpace(executableName) && File.Exists(d3d12AtRoot))
            {
                staged = Path.Combine(Path.GetTempPath(), "ugevr-stage-" + Guid.NewGuid().ToString("N"));
                CopyDirectory(source, staged);
                string pluginArch = RuntimeSelection.PluginArchitecture(playerArchitecture ?? "x64");
                string dataDir = Path.GetFileNameWithoutExtension(executableName) + "_Data";
                string pluginDir = Path.Combine(staged, dataDir, "Plugins", pluginArch);
                Directory.CreateDirectory(pluginDir);
                File.Move(Path.Combine(staged, "UgevrUnityD3D12.dll"), Path.Combine(pluginDir, "UgevrUnityD3D12.dll"));
                source = staged;
            }
            NativeSessionDeployment.Deploy(gameRoot, sessionDirectory, source, []);
        }
        finally
        {
            if (staged != null && Directory.Exists(staged))
            {
                try { Directory.Delete(staged, true); }
                catch (IOException) { }
            }
        }
    }

    public static void RestorePayload(string gameRoot, string sessionDirectory) =>
        NativeSessionDeployment.Restore(gameRoot, sessionDirectory);

    public static ProcessStartInfo BuildProtonStart(
        string[] optionArgs,
        string exe,
        string appId,
        string compatData,
        string sessionDirectory,
        Dictionary<string, string> session,
        Architecture? hostArchitecture = null) =>
        Program.ProtonStart(new Options(optionArgs), exe, appId, compatData, sessionDirectory, session, hostArchitecture);

    public static ulong ReadHeartbeatPairs(string statusPath, Dictionary<string, string> session, out Dictionary<string, string>? rawStatus)
    {
        rawStatus = null;
        if (!File.Exists(statusPath)) return 0;
        var status = FlatYaml.ReadHeartbeat(statusPath, out var modified);
        rawStatus = status;
        return Program.FramePairs(status, session, modified);
    }

    static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Refusing linked payload entry: {entry.FullName}");
            string target = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo) CopyDirectory(entry.FullName, target);
            else File.Copy(entry.FullName, target);
        }
    }
}
