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
    bool Supported)
{
    internal string? MonoVersionFamily { get; init; }
}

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

    public static string DefaultRenderPreset(string vrRuntime, SteamOsPlayerSummary player) =>
        DefaultRenderPreset(vrRuntime, player.Backend == "il2cpp", player.MonoVersionFamily);

    internal static string DefaultRenderPreset(string vrRuntime, bool isIl2Cpp, string? monoVersionFamily)
    {
        if (vrRuntime != "openvr" || isIl2Cpp) return "";
        // The copy preset requires Graphics.CopyTexture, which Unity 5.2 and 5.3 lack.
        return RuntimeSelection.MonoBuildProfile(monoVersionFamily) is "Unity52" or "Unity53"
            ? "" : Ugevr.RenderPreset.CopyEyeFov;
    }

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
        return new(full, route, backend, arch, adapter?.InputsSha256,
            !supported && backend != null ? adapter?.Launch.Refusal : adapter?.NextStep, supported)
        {
            MonoVersionFamily = adapter?.MonoVersionFamily
        };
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

    static PlayerInspection.LaunchPlan CheckPayload(SteamOsPlayerSummary player, string? distribution,
        string vrRuntime, string graphicsApi, string executableHash)
    {
        if (!player.Supported || !AdapterLaunch.ValidFingerprint(player.InputsSha256))
            throw new InvalidOperationException(player.NextStep ?? "Inspect a supported player before deployment.");
        if (vrRuntime is not ("openvr" or "openxr"))
            throw new ArgumentException("Use --vr-runtime openvr or openxr.");
        var graphics = LinuxProton.ParseGraphicsApi(new Options(["--graphics-api", graphicsApi]));
        var plan = PlayerInspection.CheckLaunch(player.Executable, executableHash, player.InputsSha256, distribution,
            Path.GetDirectoryName(player.Executable), il2cppOptIn: player.Backend == "il2cpp");
        if (plan.Loader == "development_helper" || plan.Adapter.Route != player.Route ||
            plan.Adapter.PlayerArchitecture != player.Architecture)
            throw new InvalidOperationException("A matching player and complete runtime payload are required.");
        if (RuntimeSelection.LegacyRefusal(plan.InjectorPayload, vrRuntime,
            graphics == LinuxGraphicsApi.D3D12, plan.Adapter.OpenxrScheduler) is { } refusal)
            throw new InvalidOperationException(refusal);
        if (plan.Adapter.Launch is { IsIl2Cpp: false, IsX86: true } &&
            (graphics != LinuxGraphicsApi.D3D11 || vrRuntime != "openvr"))
            throw new InvalidOperationException("Select OpenVR and D3D11 for x86 Mono.");
        PlayerInspection.RequireDesktopGraphics(plan.Adapter.Launch, player.Executable, distribution,
            vrRuntime, graphics == LinuxGraphicsApi.D3D12);
        return plan;
    }

    // A null distribution validates a previously installed canonical payload.
    public static void ValidatePayload(SteamOsPlayerSummary player, string? distributionRoot, string vrRuntime, string graphicsApi) =>
        CheckPayload(player, distributionRoot, vrRuntime, graphicsApi, Program.HashFileSha256Lower(player.Executable));

    public static void DeployPayload(string gameRoot, string sessionDirectory, string distributionRoot,
        string? executableName = null, string? playerArchitecture = null)
    {
        if (string.IsNullOrWhiteSpace(executableName) || executableName != Path.GetFileName(executableName))
            throw new ArgumentException("Deployment requires the selected player filename.");
        var player = InspectPlayer(Path.Combine(gameRoot, executableName));
        if (playerArchitecture != null && playerArchitecture != player.Architecture)
            throw new InvalidOperationException("Player architecture changed before deployment.");
        DeployPayload(player, sessionDirectory, distributionRoot, "openvr", "d3d11");
    }

    public static void DeployPayload(SteamOsPlayerSummary player, string sessionDirectory,
        string distributionRoot, string vrRuntime, string graphicsApi)
    {
        string gameRoot = Path.GetDirectoryName(player.Executable)!;
        string source = Path.GetFullPath(distributionRoot);
        string executableHash = Program.HashFileSha256Lower(player.Executable);
        var plan = CheckPayload(player, source, vrRuntime, graphicsApi, executableHash);
        using var staged = RuntimePayload.Prepare(source, plan.InjectorPayload, player.Executable, player.Architecture!);
        NativeSessionDeployment.Deploy(gameRoot, sessionDirectory, staged?.Root ?? source, []);
        try
        {
            // The loader changes the fingerprint. Compare the original backend
            // inventory and verify the canonical injector in its final location.
            var deployed = PlayerInspection.CheckLaunch(player.Executable, executableHash, null, null, gameRoot);
            PlayerInspection.RequireDesktopGraphics(deployed.Adapter.Launch, player.Executable, null,
                vrRuntime, graphicsApi.Equals("d3d12", StringComparison.OrdinalIgnoreCase));
            if (deployed.Loader != plan.Loader || !plan.Backend.SequenceEqual(deployed.Backend) ||
                !plan.Modules.SequenceEqual(deployed.Modules))
                throw new IOException("Player backend or loader changed during deployment.");
        }
        catch
        {
            NativeSessionDeployment.Restore(gameRoot, sessionDirectory);
            throw;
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
}
