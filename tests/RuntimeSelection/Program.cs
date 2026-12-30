using System.Diagnostics;
using Ugevr;
using UGEVR.Controller;
using Selection = UGEVR.Controller.RuntimeSelection;

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
static void Refuses<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

var clock = new InspectionClock();
var budget = new InspectionBudget(clock);
clock.Elapsed = TimeSpan.FromSeconds(10.6);
budget.Check(1024);
Require(budget.Bytes == 1024, "slow SMB inspection continues past ten seconds");
clock.Elapsed = TimeSpan.FromSeconds(45);
budget.Check();
clock.Elapsed += TimeSpan.FromTicks(1);
try { budget.Check(); throw new InvalidOperationException("Inspection must remain time bounded."); }
catch (InspectionRefusal error) when (error.Code == "time_budget_exceeded") { }

if (OperatingSystem.IsWindows())
{
    int networkSeconds = InspectionTiming.SecondsFor(@"\\server\share\Player.exe");
    Require(networkSeconds == 120 &&
        InspectionTiming.SecondsFor(@"\\?\UNC\server\share\Player.exe") == networkSeconds,
        "Windows share paths receive the network inspection budget");
    Require(InspectionTiming.SecondsFor(@"\\?\C:\Games\Player.exe") == 45,
        "extended local paths retain the local inspection budget");
    var remote = new InspectionBudget(clock, networkSeconds);
    clock.Elapsed += TimeSpan.FromSeconds(120);
    remote.Check(InspectionBudget.MaximumTotalBytes);
    try { remote.Check(1); throw new InvalidOperationException("Network byte limit was relaxed."); }
    catch (InspectionRefusal error) when (error.Code == "total_read_budget_exceeded") { }
    clock.Elapsed += TimeSpan.FromTicks(1);
    try { remote.Check(); throw new InvalidOperationException("Network time limit was relaxed."); }
    catch (InspectionRefusal error) when (error.Code == "time_budget_exceeded") { }
}

var temp = Directory.CreateTempSubdirectory("ugevr-selection-");
var oldManifest = Environment.GetEnvironmentVariable("XR_RUNTIME_JSON");
try
{
    string root = temp.FullName;
    string Put(string relative, string contents = "")
    {
        var file = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, contents);
        return file;
    }
    var manifest = Put("active.json", """{"file_format_version":"1.0.0","runtime":{"library_path":"runtime.dll"}}""");
    string? Registry(string key, string name)
    {
        Require(key == @"HKEY_LOCAL_MACHINE\SOFTWARE\Khronos\OpenXR\1" && name == "ActiveRuntime", "registry query");
        return manifest;
    }
    Require(RuntimeDiscovery.ActiveManifest(null, Registry) == manifest, "HKLM active runtime");
    Require(RuntimeDiscovery.ActiveManifest(manifest, (_, _) => throw new Exception()) == manifest, "environment precedence");
    Require(RuntimeDiscovery.ActiveManifest("relative.json", Registry) == null, "invalid override");
    Require(RuntimeDiscovery.ActiveManifest(null, (_, _) => throw new UnauthorizedAccessException()) == null, "registry access denied");
    var programs = Path.Combine(root, "programs");
    foreach (var subpath in new[] { @"Steam\steamapps\common\SteamVR\bin\win64", @"Oculus\Support\oculus-runtime",
        @"Virtual Desktop Streamer\OpenXR" })
    {
        string candidate = Put(Path.Combine(programs, subpath, "openxr_loader.dll"));
        Require(RuntimeDiscovery.FindLoader(root, "", programs, null) == candidate, "vendor loader " + subpath);
        File.Delete(candidate);
    }
    var system = Path.Combine(root, "system");
    var external = Put(Path.Combine(system, "openxr_loader.dll"));
    Require(RuntimeDiscovery.FindLoader(root, system, "", null) == external, "system loader");
    var loader = Put("openxr_loader.dll");
    Require(RuntimeDiscovery.FindLoader(root, system, "", null) == loader, "adjacent loader");
    Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", manifest);
    Require(Selection.Select(root, "auto", false, null).Runtime == "openvr", "missing host fallback");
    Refuses<FileNotFoundException>(() => Selection.Select(root, "openxr", false, null));
    Put(RuntimeDiscovery.Host);
    Put(RuntimeDiscovery.D3D12);
    Require(RuntimeDiscovery.Resolve("openxr", root, false, external) == external, "trusted loader override");
    Refuses<FileNotFoundException>(() => RuntimeDiscovery.Resolve("openxr", root, false, "openxr_loader.dll"));

    Dictionary<string, string> Plan(string? preference, string? profile = null, params string[] extra)
    {
        var args = new List<string>();
        if (preference != null) args.AddRange(["--runtime", preference]);
        foreach (var arg in extra) args.AddRange(["--game-arg", arg]);
        var receipt = new Dictionary<string, string> { ["run_id"] = Guid.NewGuid().ToString(), ["executable"] = "Fixture.exe" };
        var settings = profile == null ? null : new ProfileResolution(
            ProfileModel.Resolve(("personal", ProfileModel.Parse("[Rendering]\nRuntime = " + profile))), new Dictionary<string,string>(), 0, 1);
        Selection.Plan(new Options(args.ToArray()), receipt, root, Selection.DefaultInjector, settings);
        return receipt;
    }
    Require(Plan("auto")["requested_runtime"] == "openxr", "auto with manifest, loader and host");
    Require(Plan(null, "openvr")["native_plugin"] == RuntimeDiscovery.OpenVr, "profile selection");
    Require(Plan("openvr", "openxr")["requested_runtime"] == "openvr", "CLI precedence");
    Require(Plan("openxr", "openvr")["native_plugin"] == RuntimeDiscovery.Host, "explicit OpenXR");
    Require(Plan(null, "openvr", "-ugevrOpenXR", external)["requested_runtime"] == "openxr", "raw loader precedence");
    Require(Plan(null, "openvr", "-ugevrOpenXR")["requested_runtime"] == "openxr", "bare flag discovery");
    Refuses<ArgumentException>(() => Plan(null, null, "-ugevrOpenXR", "-ugevrOpenXR"));
    Refuses<FormatException>(() => Plan("invalid"));
    Refuses<FormatException>(() => Plan(null, "invalid"));
    Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", Path.Combine(root, "missing.json"));
    Require(Plan("auto")["requested_runtime"] == "openvr", "invalid active manifest");
    var start = new ProcessStartInfo();
    var xr = Plan(null, "openxr");
    start.Environment["UGEVR_SESSION_ID"] = "inherited";
    Selection.Configure(start, xr);
    Require(!start.Environment.ContainsKey("UGEVR_SESSION_ID") && start.Environment["UGEVR_FRAME_OPENXR_ID"] == xr["run_id"] &&
        start.Environment["UGEVR_RUNTIME"] == "openxr", "standalone reporting identity");
    Selection.Configure(start, Plan("openvr"));
    Require(!start.Environment.ContainsKey("UGEVR_FRAME_OPENXR_ID") && start.Environment.ContainsKey("UGEVR_SESSION_ID"), "OpenVR command ownership");

    foreach (var runtime in new[] { "openxr", "openvr" })
        Require(Plan(runtime, null, "-force-d3d12")["native_plugin"] == RuntimeDiscovery.D3D12, "D3D12 " + runtime);
    Refuses<ArgumentException>(() => Plan("auto", null, "-force-d3d12", "-force-d3d11"));
    Require(Selection.MonoInjector(true, "5.1.9") == null &&
        Selection.MonoInjector(true, "5.2.0") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.2.9") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.3.0") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.3.9") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.4.0") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.4.9") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.5.0") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "5.6.7") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "2017.1.0") == Selection.LegacyInjector &&
        Selection.MonoInjector(true, "2019.4.31") == Selection.DefaultInjector &&
        Selection.MonoInjector(false, "5.6.7") == null, "Mono injector family");
    foreach (var (version, expected) in new (string?, string?)[] {
        ("4.2.1", "UnityEarly"), ("4.7.2", "UnityEarly"), ("5.0.0", "UnityEarly"),
        ("5.0.1", null), ("5.0.2", "Unity50"), ("5.1.3", "Unity51"),
        ("4.1.0", null), ("5.2.0", null), ("5.1", null), (null, null) })
    {
        Require(Selection.ExperimentalMonoProfile(version) == expected, "offline profile " + version);
        if (expected != null) Require(Selection.MonoInjector(true, version) == null, "no experimental deployment");
    }
    var completeScheduler = new WrapperFacts(["execute_command_buffer", "issue_plugin_event_and_data"], [], ["UnityEngine.dll"]);
    Require(Selection.Select(root, "auto", false, Selection.LegacyInjector).Runtime == "openvr" &&
        Selection.Select(root, "openxr", false, Selection.LegacyInjector).Refusal != null &&
        Selection.Select(root, "openxr", false, Selection.LegacyInjector, scheduler: completeScheduler).Runtime == "openxr" &&
        Selection.Select(root, "openvr", true, Selection.LegacyInjector, scheduler: completeScheduler).Refusal != null,
        "Monolithic players require D3D11 and explicit scheduler evidence for OpenXR");
    if (OperatingSystem.IsWindows() && Environment.Is64BitOperatingSystem)
    {
        // PE fixtures only. Discovery must never load either DLL.
        string vendor = Put(@"programs\Steam\steamapps\common\SteamVR\bin\win32\openxr_loader.dll");
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "version.dll"), vendor, true);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), loader, true);
        Require(RuntimeDiscovery.FindLoader(root, system, programs, null, x86: true) == vendor,
            "x86 discovery skips incompatible and invalid loaders");
        Refuses<FileNotFoundException>(() => RuntimeDiscovery.Resolve("openxr", root, false, loader, x86: true));
        Put("UGEVR/UgevrIl2CppPlayer.dll");
        using var native = RuntimePayload.Prepare(root, null, "Fixture.exe", "x86")!;
        var data = Path.Combine(native.Root, "Fixture_Data");
        Require(File.Exists(Path.Combine(data, "Plugins/x86", RuntimeDiscovery.D3D12)) &&
            !Directory.Exists(Path.Combine(data, "Plugins/x86_64")), "stage only the Win32 plugin");
        Require(RuntimeDiscovery.Resolve("openxr", native.Root, true, vendor, data, x86: true) == vendor,
            "x86 D3D12 resolves its staged plugin and matching loader");
    }
    Put(Selection.LegacyPath, "legacy");
    const string canonical = Selection.PluginDirectory + Selection.DefaultInjector;
    Put(canonical, "normal");
    foreach (var injector in new[] { Selection.LegacyInjector, Selection.DefaultInjector })
    {
        using var payload = RuntimePayload.Prepare(root, injector, "Fixture.exe")!;
        Require(File.ReadAllText(Path.Combine(payload.Root, canonical)) == (injector == Selection.LegacyInjector ? "legacy" : "normal") &&
            !File.Exists(Path.Combine(payload.Root, Selection.LegacyPath)) && File.Exists(Path.Combine(root, Selection.LegacyPath)),
            "stage one injector without modifying the distribution");
        Require(File.Exists(Path.Combine(payload.Root, "Fixture_Data/Plugins/x86_64", RuntimeDiscovery.D3D12)), "D3D12 Unity plugin directory");
    }
    Console.WriteLine("PASS runtime discovery, loader precedence, CLI/profile, reporting, Unity 5 Mono and D3D12 payloads");
}
finally
{
    Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", oldManifest);
    temp.Delete(true);
}

sealed class InspectionClock : TimeProvider
{
    internal TimeSpan Elapsed;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Elapsed.Ticks;
}
