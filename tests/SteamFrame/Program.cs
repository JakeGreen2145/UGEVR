using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using UGEVR.Controller;
using Host = UGEVR.Controller.Program;

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

static void Refuses(Action action, string message)
{
    try { action(); }
    catch (Exception e) when (e is ArgumentException or IOException or FormatException or InvalidOperationException)
    {
        Console.WriteLine("PASS " + message);
        return;
    }
    throw new Exception(message);
}

static Dictionary<string, string> Status(string run) => new()
{
    ["run_id"] = run, ["process_id"] = "42", ["schema_version"] = "1",
    ["engine_ready"] = "true", ["runtime_ready"] = "true", ["rendering_active"] = "true",
    ["runtime"] = "openvr", ["render_scale"] = "0.5", ["render_preset"] = "slice-copy-tilt-fov-v1",
    ["recommended_width"] = "2644", ["recommended_height"] = "2644",
    ["eye_width"] = "1322", ["eye_height"] = "1322", ["submitted_pairs"] = "23"
};

if (args.Length != 0)
{
    if (args[0] == "empty") return 0;
    if (args[0] == "error") return 17;
    var directory = Environment.GetEnvironmentVariable("TEST_SESSION")!;
    if (OperatingSystem.IsLinux())
    {
        Require(args is ["waitforexitandrun", _, "-force-d3d11", "-ugevrRuntimePacing", "-logFile", _]
            && args[1] == Path.Join(directory, "Game Name.exe"), "runtime forwards Proton arguments unchanged");
        Require(Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY") == @"Z:" + directory.Replace('/', '\\'),
            "Wine can locate the session");
        Require(Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH") == Path.Join(directory, "compatdata")
            && Environment.GetEnvironmentVariable("SteamAppId") == "383870", "isolated prefix and app identity");
    }
    FlatYaml.Write(Path.Join(directory, "injector-status.yaml"), Status(Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")!));
    return 0;
}

Require(Host.FrameRuntime(new Options([])) == "openvr", "default Frame runtime");
foreach (var (runtime, backend, version, preset) in new (string, string, string?, string)[]
{
    ("openvr", "mono", "5.2.0", ""),
    ("openvr", "mono", "5.3.8", ""),
    ("openvr", "mono", "5.4.0", "slice-copy-tilt-fov-v1"),
    ("openvr", "mono", null, "slice-copy-tilt-fov-v1"),
    ("openxr", "mono", "2021.3.0", ""),
    ("openvr", "il2cpp", null, "")
})
{
    var player = new SteamOsPlayerSummary("Game.exe", null, backend, "x86", null, null, true)
    {
        MonoVersionFamily = version
    };
    Require(SteamOsBridge.DefaultRenderPreset(runtime, player) == preset &&
        SteamOsBridge.DefaultRenderPreset(runtime, backend == "il2cpp", version) == preset,
        $"Frame and desktop default render preset for {runtime} {backend} {version ?? "unknown version"}");
}
Require(Host.FrameRuntime(new Options(["--vr-runtime","openxr","--openxr-loader","test"])) == "openxr",
    "explicit OpenXR selection");
foreach (string[] invalid in new string[][] {
    ["--vr-runtime","unknown"], ["--vr-runtime","openxr"], ["--openxr-loader","test"],
    ["--vr-runtime","openxr","--openxr-loader","test","--game-preset","test"],
    ["--vr-runtime","openxr","--openxr-loader","test","--render-scale","0.5"] })
    Refuses(() => Host.FrameRuntime(new Options(invalid)), "refuse incompatible runtime options");

Require(Host.ProtonOverrides(null) == "winhttp=n,b", "Doorstop override");
Require(Host.ProtonOverrides("a,b=b;WINHTTP,c=n;*winhttp.dll=;d=") == "a,b=b;c=n;d=;winhttp=n,b",
    "preserve unrelated overrides and replace conflicting groups");
Refuses(() => Host.ProtonOverrides("malformed"), "refuse broken Wine options");

string snapdragonCpuInfo = """
    processor	: 0
    CPU part	: 0xd80

    processor	: 1
    CPU part	: 0xd80

    processor	: 2
    CPU part	: 0xd81

    processor	: 3
    CPU part	: 0xd81

    processor	: 4
    CPU part	: 0xd81

    processor	: 5
    CPU part	: 0xd81

    processor	: 6
    CPU part	: 0xd81

    processor	: 7
    CPU part	: 0xd82
    """;
var (sdMain, sdWorker) = Host.DetectFrameAffinityMasks(snapdragonCpuInfo, id => id switch { <= 1 => 2265600, <= 4 => 3148800, <= 6 => 2956800, _ => 3052800 });
Require(sdMain == (1UL << 7) && sdWorker == 0x7CUL, "detect Snapdragon prime core and big worker cores");

string homogeneousCpuInfo = """
    processor	: 0
    CPU part	: 0xd0b

    processor	: 1
    CPU part	: 0xd0b

    processor	: 2
    CPU part	: 0xd0b

    processor	: 3
    CPU part	: 0xd0b
    """;
var (homMain, homWorker) = Host.DetectFrameAffinityMasks(homogeneousCpuInfo, _ => 2400000);
Require(homMain == 0 && homWorker == 0, "skip affinity override on homogeneous CPUs");
Require(Host.IsWineGameArgv0("Z:\\home\\steamos\\game\\Escape Simulator 2.exe\0-force-d3d11\0", "Escape Simulator 2.exe"),
    "match Wine game argv0");
Require(!Host.IsWineGameArgv0("/usr/bin/srt-bwrap\0--verb=waitforexitandrun\0Escape Simulator 2.exe\0", "Escape Simulator 2.exe"),
    "ignore wrapper argv0");

string id = Guid.NewGuid().ToString("D");
Dictionary<string, string> session = new()
{
    ["run_id"] = id, ["requested_render_scale"] = "0.5", ["requested_render_preset"] = "slice-copy-tilt-fov-v1"
};
ulong Check(Dictionary<string, string> status) => Host.FramePairs(status, session, DateTime.UtcNow);
Require(Check(Status(id)) == 23, "active heartbeat with matching optics");
Require(Host.FramePairs(Status(id), session, DateTime.UtcNow.AddMinutes(-1)) == 0, "ignore stale heartbeat");
foreach (var (key, value) in new[] { ("run_id", "other"), ("process_id", "7"), ("eye_width", "2"),
    ("render_scale", "1"), ("runtime", "openxr"), ("initialization_error", "OpenVR failed"), ("submitted_pairs", "-1") })
{
    var bad = Status(id);
    bad[key] = value;
    Refuses(() => Check(bad), "reject unexpected " + key);
}
foreach (string flag in new[] { "engine_ready", "runtime_ready", "rendering_active" })
{
    var inactive = Status(id);
    inactive[flag] = "false";
    Require(Check(inactive) == 0, "ignore inactive " + flag);
}

var forward = new ProcessStartInfo();
forward.Environment.Clear();
forward.Environment["STEAM_COMPAT_MOUNTS"] = "/home/game";
forward.Environment["XR_RUNTIME_JSON"] = "/home/steam/runtime.json";
Host.ApplyFrameOpenXr(forward, "/home/Trusted Loader/openxr_loader.dll", id);
Require(forward.ArgumentList.SequenceEqual(["-ugevrOpenXR", @"Z:\home\Trusted Loader\openxr_loader.dll"]) &&
    forward.Environment["STEAM_COMPAT_MOUNTS"] == "/home/game:/home/Trusted Loader" &&
    forward.Environment["XR_RUNTIME_JSON"] == "/home/steam/runtime.json" &&
    forward.Environment["UGEVR_FRAME_OPENXR_ID"] == id && !forward.Environment.ContainsKey("UGEVR_SESSION_ID"),
    "forward trusted Windows loader, preserve Linux runtime and separate reporting identity");
Refuses(() => Host.ApplyFrameOpenXr(forward, "/home/invalid:mount/openxr_loader.dll", id), "reject ambiguous mounts");
Refuses(() => Host.ApplyFrameOpenXr(forward, "/openxr_loader.dll", id), "reject root loader mount");
var dredge = new Dictionary<string,string>(session)
{
    ["steam_app_id"] = "1562430", ["player_architecture"] = "x86",
    ["executable_sha256"] = "64707769579ec19306dd3e0882ff518f781777b5c748c848165f089ff11e544e"
};
var quit = Status(id);
quit["application_quit"] = "true";
quit["engine_callback_state"] = "stopped";
quit["engine_ready"] = quit["runtime_ready"] = quit["rendering_active"] = "false";
quit["last_error"] = quit["initialization_error"] = "";
quit["left_submit_error"] = quit["right_submit_error"] = "0";
Require(Host.DredgeQuit(dredge, quit), "recognized DREDGE Unity quit after rendering");
foreach (var (key, value) in new[] { ("application_quit", "false"), ("engine_callback_state", "running"),
    ("last_error", "renderer failed"), ("left_submit_error", "1"), ("right_submit_error", "1"), ("submitted_pairs", "0") })
    Require(!Host.DredgeQuit(dredge, new(quit) { [key] = value }), "preserve DREDGE failure with " + key);
Require(!Host.DredgeQuit(new(dredge) { ["executable_sha256"] = "other" }, quit) &&
    !Host.DredgeQuit(new(dredge) { ["steam_app_id"] = "1" }, quit), "preserve exit for other games and builds");

var xrSession = new Dictionary<string, string> {
    ["run_id"] = id, ["requested_runtime"] = "openxr", ["requested_render_scale"] = "1", ["requested_render_preset"] = ""
};
var xrStatus = Status(id);
xrStatus["runtime"] = "openxr";
xrStatus.Remove("render_preset");
xrStatus["eye_width"] = xrStatus["eye_height"] = "2644";
xrStatus["render_scale"] = "1";
Require(Host.FramePairs(xrStatus, xrSession, DateTime.UtcNow) == 23, "accept native-size OpenXR heartbeat");
Refuses(() => Host.FramePairs(Status(id), xrSession, DateTime.UtcNow), "reject silent OpenVR fallback");

string root = Directory.CreateTempSubdirectory("Frame game ").FullName;
try
{
    string testExe = Environment.ProcessPath!;
    string common = Path.Join(root, "steamapps/common");
    string proton = Directory.CreateDirectory(Path.Join(common, "Proton Test")).FullName;
    Directory.CreateDirectory(Path.Join(proton, "files/bin-arm64"));
    string runtime = Directory.CreateDirectory(Path.Join(common, "SteamLinuxRuntime_test-arm64")).FullName;
    string entry = Path.Join(runtime, "_v2-entry-point");
    File.WriteAllText(entry, "#!/bin/sh\nset -eu\n[ \"$1\" = --verb=waitforexitandrun ] && [ \"$2\" = -- ] || exit 10\nshift 2\nexec \"$@\"\n");
    File.WriteAllText(Path.Join(proton, "proton"), "#!/bin/sh\nexec \"$TEST_EXE\" \"$@\"\n");
    if (OperatingSystem.IsLinux())
    {
        foreach (string file in new[] { entry, Path.Join(proton, "proton") })
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    var o = new Options(["--steam-root", root]);
    string sessionPath = OperatingSystem.IsLinux() ? root : "/home/steamos/Frame game";
    ProcessStartInfo Build() => Host.ProtonStart(o, Path.Join(root, "Game Name.exe"), "383870",
        Path.Join(root, "compatdata"), sessionPath, session, Architecture.Arm64);
    var start = Build();
    Require(Path.GetFullPath(start.FileName) == Path.GetFullPath(entry) &&
        Path.GetFullPath(start.ArgumentList[2]) == Path.GetFullPath(Path.Join(proton, "proton"))
        && start.ArgumentList[4] == Path.Join(root, "Game Name.exe"), "preserve spaces without shell expansion");
    Require(start.Environment["UGEVR_FRAME_RUNTIME"] == "openvr" && start.Environment["UGEVR_SESSION_ID"] == id &&
        !start.Environment.ContainsKey("UGEVR_FRAME_OPENXR_ID"), "separate OpenVR controller identity");
    Require(start.Environment["UGEVR_FRAME_STANDALONE"] == "1" &&
        start.Environment["UGEVR_RENDER_SCALE"] == "0.5" && !start.Environment.ContainsKey("UGEVR_GAME_PRESET"),
        "apply render scale without implicit input");
    session["requested_suppress_redundant_desktop_render"] = "false";
    Require(Build().Environment["UGEVR_SUPPRESS_REDUNDANT_DESKTOP_RENDER"] == "false",
        "forward explicit desktop render settings");
    session.Remove("requested_suppress_redundant_desktop_render");
    var portalStore = new ProfileStore(Path.Join(root, "profiles"), "steam:383870");
    var portalFields = new Dictionary<string, string>(session);
    ProcessStartInfo PortalStart()
    {
        Host.ApplyDesktopProfile(portalFields, portalStore, entry);
        return Host.ProtonStart(o, Path.Join(root, "Game Name.exe"), "383870",
            Path.Join(root, "compatdata"), sessionPath, portalFields, Architecture.Arm64);
    }
    Require(!PortalStart().Environment.ContainsKey("UGEVR_PORTAL_MODE"), "untouched profile preserves plugin defaults");
    portalFields["il2cpp_bootstrap_enabled"] = "true";
    portalFields["requested_render_scale"] = "";
    Require(PortalStart().Environment["UGEVR_RENDER_SCALE"] == "auto", "regular IL2CPP keeps automatic sizing");
    portalFields.Remove("il2cpp_bootstrap_enabled");
    portalFields["requested_render_scale"] = "0.5";
    portalStore.SelectLaunchProfile("stereo-portal");
    Require(!RuntimeSelection.RequiresOpenVrProfile(portalStore.Resolve(null, null)),
        "Windows Mono portal geometry alone permits OpenXR");
    Require(PortalStart().Environment["UGEVR_RENDER_SCALE"] == "0.5", "explicit launch scale overrides portal defaults");
    portalFields.Remove("requested_render_scale");
    var portalStart = PortalStart();
    Require(portalStart.ArgumentList is [.., "-vrmode", "none"], "portal owns VR instead of Unity legacy XR");
    var portalEnv = portalStart.Environment;
    Require(portalEnv["UGEVR_RENDER_SCALE"] == "1", "use native eye size for a portal without a scale override");
    Require(portalEnv["UGEVR_PORTAL_MODE"] == "1" && portalEnv["UGEVR_PORTAL_WIDTH_METERS"] == "1.8" &&
        portalEnv["UGEVR_PORTAL_HEIGHT_METERS"] == "1.0125" && portalEnv["UGEVR_PORTAL_DISTANCE_METERS"] == "2" &&
        portalEnv["UGEVR_PORTAL_LOCK_MODE"] == "world-locked", "forward stereo portal geometry to Proton");
    portalFields["il2cpp_bootstrap_enabled"] = "true";
    portalFields["requested_render_scale"] = "";
    Require(PortalStart().Environment["UGEVR_RENDER_SCALE"] == "1", "IL2CPP portal defaults to native eye size");
    portalFields["requested_render_scale"] = "auto";
    Require(PortalStart().Environment["UGEVR_RENDER_SCALE"] == "auto", "explicit IL2CPP auto scale overrides portal sizing");
    portalFields.Remove("il2cpp_bootstrap_enabled");
    portalStore.Edit("personal", 1, "Rendering.OverlayFollow", "fixed", false);
    portalStore.Edit("personal", 2, "Rendering.RenderScale", "0.8", false);
    portalFields.Remove("requested_render_scale");
    Require(PortalStart().Environment["UGEVR_RENDER_SCALE"] == "0.8", "use the saved portal render scale");
    Require(RuntimeSelection.RequiresOpenVrProfile(portalStore.Resolve(null, null)),
        "OpenVR-only profile fields still restrict runtime selection");
    portalStore.Edit("personal", 3, "Rendering.DynamicResolution", "false", false);
    Require(PortalStart().Environment["UGEVR_DYNAMIC_RESOLUTION"] == "false", "honor saved dynamic resolution override");
    portalFields["il2cpp_bootstrap_enabled"] = "true";
    portalFields.Remove("requested_render_scale");
    var nativePortal = PortalStart().Environment;
    Require(nativePortal["UGEVR_RENDER_SCALE"] == "0.8", "use saved IL2CPP portal render scale");
    Require(nativePortal["UGEVR_IL2CPP_STEREO"] == "1" && nativePortal["UGEVR_PORTAL_MODE"] == "1" &&
        nativePortal["UGEVR_Rendering_OverlayFollow"] == "fixed", "forward portal and menu placement to IL2CPP");
    portalStore.SelectLaunchProfile("0");
    Require(!PortalStart().ArgumentList.Contains("-vrmode"), "normal mode preserves native XR launch behavior");
    Require(PortalStart().Environment["UGEVR_PORTAL_MODE"] == "0", "forward explicit portal disable to Proton");
    if (OperatingSystem.IsLinux())
    {
        string compat = Directory.CreateDirectory(Path.Join(root, "compatdata")).FullName;
        string loader = Path.Join(root, "openxr_loader.dll");
        File.WriteAllText(loader, "test");
        var xrOptions = new Options(["--steam-root",root,"--vr-runtime","openxr","--openxr-loader",loader]);
        var xr = Host.ProtonStart(xrOptions, Path.Join(root, "Game Name.exe"), "383870", compat, root, xrSession, Architecture.Arm64);
        Require(xr.ArgumentList[^2] == "-ugevrOpenXR" && xr.ArgumentList[^1] == @"Z:" + loader.Replace('/', '\\') &&
            xr.Environment["UGEVR_FRAME_RUNTIME"] == "openxr" && xr.Environment["UGEVR_FRAME_OPENXR_ID"] == id &&
            !xr.Environment.ContainsKey("UGEVR_SESSION_ID") && !xr.Environment.ContainsKey("UGEVR_RENDER_SCALE"),
            "forward loader as one Wine path without OpenVR session or presets");
        portalStore.SelectLaunchProfile("stereo-portal");
        foreach (bool native in new[] { false, true })
        {
            var fields = new Dictionary<string, string>(xrSession) { ["il2cpp_bootstrap_enabled"] = native ? "true" : "false" };
            Host.ApplyDesktopProfile(fields, portalStore, entry);
            var env = Host.ProtonStart(xrOptions, Path.Join(root, "Game Name.exe"), "383870", compat, root, fields, Architecture.Arm64).Environment;
            Require(env["UGEVR_PORTAL_MODE"] == "1" && env["UGEVR_PORTAL_WIDTH_METERS"] == "1.8" &&
                env["UGEVR_Rendering_OverlayFollow"] == "fixed" && !env.ContainsKey("UGEVR_RENDER_SCALE") &&
                env.ContainsKey("UGEVR_IL2CPP_STEREO") == native, "apply OpenXR presentation without OpenVR tuning");
        }
        string prefix = Path.Join(compat, "pfx");
        var external = Directory.CreateTempSubdirectory("Other game ");
        try
        {
            Directory.CreateSymbolicLink(prefix, external.FullName);
            Refuses(() => Build(), "reject a Proton prefix linked outside the workspace");
            File.Delete(prefix);
            Directory.CreateSymbolicLink(prefix, Path.Join(external.FullName, "missing"));
            Refuses(() => Build(), "reject a dangling prefix link");
            File.Delete(prefix);
            File.WriteAllText(prefix, "");
            Refuses(() => Build(), "reject a regular file at the prefix root");
            File.Delete(prefix);

            Directory.CreateDirectory(Path.Join(prefix, "dosdevices"));
            Directory.CreateSymbolicLink(Path.Join(prefix, "dosdevices", "z:"), external.FullName);
            Require(Build().Environment["STEAM_COMPAT_DATA_PATH"] == compat,
                "allow Wine drive links inside a real prefix");
        }
        finally { external.Delete(); }
    }
    Directory.CreateDirectory(Path.Join(common, "Proton Other/files/bin-arm64"));
    File.Copy(Path.Join(proton, "proton"), Path.Join(common, "Proton Other/proton"));
    Refuses(() => Build(), "refuse ambiguous Proton versions");
    Require(await Host.MonitorFrame(new ProcessStartInfo(testExe, "empty"), root, session) == 3, "exit alone is no proof");
    Require(await Host.MonitorFrame(new ProcessStartInfo(testExe, "error"), root, session) == 17, "propagate runtime failure");
    if (!OperatingSystem.IsLinux()) start = new ProcessStartInfo(testExe, "report");
    start.Environment["UGEVR_SESSION_ID"] = id;
    start.Environment["TEST_EXE"] = testExe;
    start.Environment["TEST_SESSION"] = root;
    Require(await Host.MonitorFrame(start, root, session) == 0, "short-lived player heartbeat");
}
finally { Directory.Delete(root, true); }

// --- Linux + Steam Proton (x86_64 desktop Linux & ARM64 Steam Frame) breadth checks ---

static byte[] MinimalPeImage(bool x64, bool isDll)
{
    // Construct a minimal, structurally valid PE32/PE32+ image for PlayerFileReader.Pe().
    byte[] bytes = new byte[512];
    bytes[0] = (byte)'M';
    bytes[1] = (byte)'Z';
    const int peOffset = 0x80;
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), peOffset);
    bytes[peOffset] = (byte)'P';
    bytes[peOffset + 1] = (byte)'E';
    ushort machine = x64 ? (ushort)0x8664 : (ushort)0x014c;
    ushort optionalSize = x64 ? (ushort)240 : (ushort)224;
    ushort characteristics = isDll ? (ushort)0x2002 : (ushort)0x0002;
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 4), machine);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 6), 1); // 1 section
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 20), optionalSize);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 22), characteristics);

    int opt = peOffset + 24;
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(opt), x64 ? (ushort)0x020b : (ushort)0x010b);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 32), 0x1000); // SectionAlignment
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 36), 0x0200); // FileAlignment
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 56), 0x2000); // SizeOfImage
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 60), 0x0200); // SizeOfHeaders
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + (x64 ? 108 : 92)), 16); // NumberOfRvaAndSizes

    int sec = opt + optionalSize;
    ".text"u8.CopyTo(bytes.AsSpan(sec));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 8), 0x200);  // VirtualSize
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 12), 0x1000); // VirtualAddress
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 16), 0x200);  // SizeOfRawData
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 20), 0x000);  // PointerToRawData
    return bytes;
}

static JsonElement SerializeReport(object report)
{
    var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    });
    return JsonDocument.Parse(json).RootElement;
}

static bool HasIssue(JsonElement report, string code) =>
    report.GetProperty("blocking_issues").EnumerateArray().Any(e => e.GetString() == code);

// 1. Host architecture helpers & parsing
Require(LinuxProton.ArchitectureName(Architecture.X64) == "x64" &&
    LinuxProton.HostProfileName(Architecture.X64) == "linux-x64-desktop" &&
    LinuxProton.IsSupportedHostArchitecture(Architecture.X64), "x64 desktop Linux host profile");
Require(LinuxProton.ArchitectureName(Architecture.Arm64) == "arm64" &&
    LinuxProton.HostProfileName(Architecture.Arm64) == "linux-arm64-steam-frame" &&
    LinuxProton.IsSupportedHostArchitecture(Architecture.Arm64), "arm64 Steam Frame host profile");
Require(!LinuxProton.IsSupportedHostArchitecture(Architecture.X86) &&
    LinuxProton.ArchitectureName(Architecture.X86) == "x86", "reject 32-bit x86 host architecture");
Require(LinuxProton.ParseHostArchitecture("x86_64") == Architecture.X64 &&
    LinuxProton.ParseHostArchitecture("aarch64") == Architecture.Arm64, "parse canonical architecture aliases");
Refuses(() => LinuxProton.ParseHostArchitecture("x86"), "refuse unsupported --host-arch");

// 2. DXVK vs VKD3D-Proton WINEDLLOVERRIDES composition & unsafe override refusal
Require(LinuxProton.ComposeWineDllOverrides("custom=b;WINHTTP,extra=n;dxgi=n", LinuxTranslationLayer.Dxvk, "openvr") ==
    "custom=b;extra=n;dxgi=n;d3d11=n;winhttp=n,b",
    "DXVK override composition preserves unrelated overrides and deduplicates dxgi/winhttp");
Require(LinuxProton.ComposeWineDllOverrides("custom=b;d3d12=n", LinuxTranslationLayer.Vkd3dProton, "openxr") ==
    "custom=b;dxgi=n;d3d12=n;d3d12core=n;winhttp=n,b",
    "VKD3D-Proton override composition sets dxgi/d3d12/d3d12core native and preserves Doorstop");

foreach (var (badOverride, layer, vrRuntime, label) in new (string, LinuxTranslationLayer, string, string)[]
{
    ("d3d11=b", LinuxTranslationLayer.Dxvk, "openvr", "refuse builtin d3d11 under DXVK"),
    ("d3d11=", LinuxTranslationLayer.Dxvk, "openvr", "refuse disabled d3d11 under DXVK"),
    ("d3d11=b,n", LinuxTranslationLayer.Dxvk, "openvr", "refuse builtin-first d3d11 under DXVK"),
    ("dxgi=b", LinuxTranslationLayer.Dxvk, "openvr", "refuse builtin dxgi under DXVK"),
    ("d3d12=b", LinuxTranslationLayer.Vkd3dProton, "openvr", "refuse builtin d3d12 under VKD3D-Proton"),
    ("d3d12core=", LinuxTranslationLayer.Vkd3dProton, "openvr", "refuse disabled d3d12core under VKD3D-Proton"),
    ("dxgi=", LinuxTranslationLayer.Vkd3dProton, "openvr", "refuse disabled dxgi under VKD3D-Proton"),
    ("wineopenxr=", LinuxTranslationLayer.Dxvk, "openxr", "refuse disabled wineopenxr under OpenXR"),
    ("openxr_loader=b", LinuxTranslationLayer.Dxvk, "openxr", "refuse builtin openxr_loader under OpenXR"),
    ("vrclient_x64=", LinuxTranslationLayer.Dxvk, "openvr", "refuse disabled vrclient_x64 under OpenVR"),
    ("foo=invalid", LinuxTranslationLayer.Dxvk, "openvr", "refuse invalid Wine override mode"),
    ("foo=n,n", LinuxTranslationLayer.Dxvk, "openvr", "refuse duplicate Wine override mode tokens"),
    ("foo=n\nbar=b", LinuxTranslationLayer.Dxvk, "openvr", "refuse control characters in WINEDLLOVERRIDES")
})
    Refuses(() => LinuxProton.ComposeWineDllOverrides(badOverride, layer, vrRuntime), label);

// 3. VKD3D_CONFIG validation & launch option cross-checks
Require(LinuxProton.ValidateVkd3dConfig("dxr,no_upload_hvv,force_static_cbv") == "dxr,no_upload_hvv,force_static_cbv",
    "accept valid comma-separated VKD3D_CONFIG flags");
foreach (string badVkd3d in new[] { "", "dxr,,no_upload_hvv", "dxr;rm", "dxr,dxr", "dxr=1", "dxr no_upload_hvv" })
    Refuses(() => LinuxProton.ValidateVkd3dConfig(badVkd3d), "refuse invalid VKD3D_CONFIG: " + badVkd3d);

Refuses(() => LinuxProton.ParseLaunchOptions(new Options(["--graphics-api", "d3d11", "--vkd3d-config", "dxr"]), Architecture.X64),
    "refuse --vkd3d-config under D3D11/DXVK");
Refuses(() => LinuxProton.ParseLaunchOptions(new Options(["--graphics-api", "d3d12", "--game-preset", "firewatch-v1"]), Architecture.X64),
    "refuse --game-preset under D3D12/VKD3D-Proton");
Refuses(() => LinuxProton.ParseLaunchOptions(new Options(["--proton-enable-nvapi", "true"]), Architecture.Arm64),
    "refuse --proton-enable-nvapi true on ARM64 Steam Frame");
Refuses(() => LinuxProton.ParseLaunchOptions(new Options(["--fex-tso-enabled", "false"]), Architecture.X64),
    "refuse --fex-tso-enabled on x64 desktop Linux");
Refuses(() => LinuxProton.ParseLaunchOptions(new Options(["--vr-runtime", "openvr", "--openxr-runtime-json", "/tmp/xr.json"]), Architecture.X64),
    "refuse --openxr-runtime-json with OpenVR");

// 4. OpenXR PRESSURE_VESSEL_FILESYSTEMS_RO forwarding & mount validation
var pvStart = new ProcessStartInfo();
pvStart.Environment.Clear();
pvStart.Environment["STEAM_COMPAT_MOUNTS"] = "/home/game";
pvStart.Environment["PRESSURE_VESSEL_FILESYSTEMS_RO"] = "/opt/existing";
pvStart.Environment["XR_RUNTIME_JSON"] = "/opt/monado/openxr_monado.json";
Host.ApplyFrameOpenXr(pvStart, "/home/xr/openxr_loader.dll", id);
Require(pvStart.Environment["PRESSURE_VESSEL_FILESYSTEMS_RO"] == "/opt/existing:/opt/monado" &&
    pvStart.Environment["XR_RUNTIME_JSON"] == "/opt/monado/openxr_monado.json" &&
    !pvStart.Environment.ContainsKey("UGEVR_SESSION_ID") &&
    pvStart.Environment["UGEVR_FRAME_OPENXR_ID"] == id,
    "ApplyFrameOpenXr preserves and appends PRESSURE_VESSEL_FILESYSTEMS_RO without OpenVR fallback");

var pvBadRoot = new ProcessStartInfo();
pvBadRoot.Environment.Clear();
pvBadRoot.Environment["XR_RUNTIME_JSON"] = "/runtime.json";
Refuses(() => Host.ApplyFrameOpenXr(pvBadRoot, "/home/xr/openxr_loader.dll", id),
    "refuse root-level XR_RUNTIME_JSON mount");

// 5. Full Linux + Proton fixture tests (x64 desktop Linux, ARM64 Steam Frame, OpenVR, Monado/WiVRn/SteamVR OpenXR, prefixes, 32-bit players, CLI inspect)
string lpRoot = Directory.CreateTempSubdirectory("LinuxProtonTest ").FullName;
try
{
    string steamRoot = Directory.CreateDirectory(Path.Join(lpRoot, "steam")).FullName;
    string common = Directory.CreateDirectory(Path.Join(steamRoot, "steamapps/common")).FullName;
    string icdDir = Directory.CreateDirectory(Path.Join(lpRoot, "vulkan/icd.d")).FullName;
    File.WriteAllText(Path.Join(icdDir, "mesa_icd.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":"/usr/lib/libvulkan_radeon.so"}}""");

    // Create x64 Proton 9.0 with full DXVK, VKD3D-Proton, vrclient_x64.dll, wineopenxr
    string protonX64 = Directory.CreateDirectory(Path.Join(common, "Proton 9.0")).FullName;
    File.WriteAllText(Path.Join(protonX64, "proton"), "#!/bin/sh\n");
    Directory.CreateDirectory(Path.Join(protonX64, "files/bin"));
    File.WriteAllText(Path.Join(protonX64, "files/bin/wine64"), "");
    Directory.CreateDirectory(Path.Join(protonX64, "files/lib64/wine/dxvk"));
    File.WriteAllText(Path.Join(protonX64, "files/lib64/wine/dxvk/d3d11.dll"), "");
    File.WriteAllText(Path.Join(protonX64, "files/lib64/wine/dxvk/dxgi.dll"), "");
    Directory.CreateDirectory(Path.Join(protonX64, "files/lib64/wine/vkd3d-proton"));
    File.WriteAllText(Path.Join(protonX64, "files/lib64/wine/vkd3d-proton/d3d12.dll"), "");
    File.WriteAllText(Path.Join(protonX64, "files/lib64/wine/vkd3d-proton/d3d12core.dll"), "");
    Directory.CreateDirectory(Path.Join(protonX64, "files/lib64/wine/x86_64-windows"));
    File.WriteAllText(Path.Join(protonX64, "files/lib64/wine/x86_64-windows/vrclient_x64.dll"), "");
    File.WriteAllText(Path.Join(protonX64, "files/lib64/wine/x86_64-windows/wineopenxr.dll"), "");

    // Create ARM64 Proton 11.0 (Steam Frame) alongside x64 Proton
    string protonArm64 = Directory.CreateDirectory(Path.Join(common, "Proton 11.0 (ARM64)")).FullName;
    File.WriteAllText(Path.Join(protonArm64, "proton"), "#!/bin/sh\n");
    Directory.CreateDirectory(Path.Join(protonArm64, "files/bin-arm64"));
    Directory.CreateDirectory(Path.Join(protonArm64, "files/lib/wine/dxvk"));
    File.WriteAllText(Path.Join(protonArm64, "files/lib/wine/dxvk/d3d11.dll"), "");
    File.WriteAllText(Path.Join(protonArm64, "files/lib/wine/dxvk/dxgi.dll"), "");
    Directory.CreateDirectory(Path.Join(protonArm64, "files/lib/wine/x86_64-windows"));
    File.WriteAllText(Path.Join(protonArm64, "files/lib/wine/x86_64-windows/vrclient_x64.dll"), "");
    Directory.CreateDirectory(Path.Join(protonArm64, "files/lib/wine/aarch64-unix"));
    File.WriteAllText(Path.Join(protonArm64, "files/lib/wine/aarch64-unix/wineopenxr.so"), "");

    // Create Steam Linux Runtimes: Sniper (x64), Soldier (legacy x64), and Frame ARM64
    string runtimeSniper = Directory.CreateDirectory(Path.Join(common, "SteamLinuxRuntime_sniper")).FullName;
    File.WriteAllText(Path.Join(runtimeSniper, "_v2-entry-point"), "#!/bin/sh\n");
    string runtimeSoldier = Directory.CreateDirectory(Path.Join(common, "SteamLinuxRuntime_soldier")).FullName;
    File.WriteAllText(Path.Join(runtimeSoldier, "_v2-entry-point"), "#!/bin/sh\n");
    string runtimeArm64 = Directory.CreateDirectory(Path.Join(common, "SteamLinuxRuntime_4-arm64")).FullName;
    File.WriteAllText(Path.Join(runtimeArm64, "_v2-entry-point"), "#!/bin/sh\n");

    // Create SteamVR Linux runtime + openvrpaths.vrpath
    string steamVrDir = Directory.CreateDirectory(Path.Join(common, "SteamVR")).FullName;
    Directory.CreateDirectory(Path.Join(steamVrDir, "bin/linux64"));
    File.WriteAllText(Path.Join(steamVrDir, "bin/linux64/vrcompositor"), "");
    string vrPathsFile = Path.Join(lpRoot, "openvrpaths.vrpath");
    File.WriteAllText(vrPathsFile, JsonSerializer.Serialize(new { runtime = new[] { steamVrDir } }));

    // Create OpenXR manifests for Monado (relative lib), WiVRn, and SteamVR OpenXR
    string monadoDir = Directory.CreateDirectory(Path.Join(lpRoot, "xr/monado")).FullName;
    File.WriteAllText(Path.Join(monadoDir, "libopenxr_monado.so"), "");
    string monadoJson = Path.Join(monadoDir, "openxr_monado.json");
    File.WriteAllText(monadoJson, """{"file_format_version":"1.0.0","runtime":{"name":"Monado","library_path":"./libopenxr_monado.so"}}""");

    string wivrnDir = Directory.CreateDirectory(Path.Join(lpRoot, "xr/wivrn")).FullName;
    string wivrnLib = Path.Join(wivrnDir, "libopenxr_wivrn.so");
    File.WriteAllText(wivrnLib, "");
    string wivrnJson = Path.Join(wivrnDir, "openxr_wivrn.json");
    File.WriteAllText(wivrnJson, JsonSerializer.Serialize(new
    {
        file_format_version = "1.0.0",
        runtime = new { name = "WiVRn", library_path = wivrnLib }
    }));

    string steamXrLib = Path.Join(steamVrDir, "bin/linux64/libxr_steam.so");
    File.WriteAllText(steamXrLib, "");
    string steamXrJson = Path.Join(steamVrDir, "steamxr_linux64.json");
    File.WriteAllText(steamXrJson, JsonSerializer.Serialize(new
    {
        file_format_version = "1.0.0",
        runtime = new { name = "SteamVR", library_path = steamXrLib }
    }));

    // Create real x64 and x86 PE openxr_loader.dll fixtures
    string loaderDir = Directory.CreateDirectory(Path.Join(lpRoot, "loaders/x64")).FullName;
    string loaderX64 = Path.Join(loaderDir, "openxr_loader.dll");
    File.WriteAllBytes(loaderX64, MinimalPeImage(x64: true, isDll: true));

    string loaderX86Dir = Directory.CreateDirectory(Path.Join(lpRoot, "loaders/x86")).FullName;
    string loaderX86 = Path.Join(loaderX86Dir, "openxr_loader.dll");
    File.WriteAllBytes(loaderX86, MinimalPeImage(x64: false, isDll: true));

    // Create 64-bit and 32-bit Proton prefixes
    string compatWin64 = Directory.CreateDirectory(Path.Join(lpRoot, "compat64")).FullName;
    Directory.CreateDirectory(Path.Join(compatWin64, "pfx"));
    File.WriteAllText(Path.Join(compatWin64, "pfx/system.reg"), "WINE REGISTRY Version 2\n#arch=win64\n");
    File.WriteAllText(Path.Join(compatWin64, "version"), "9.0-4\n");

    string compatWin32 = Directory.CreateDirectory(Path.Join(lpRoot, "compat32")).FullName;
    Directory.CreateDirectory(Path.Join(compatWin32, "pfx"));
    File.WriteAllText(Path.Join(compatWin32, "pfx/system.reg"), "WINE REGISTRY Version 2\n#arch=win32\n");

    // Create 32-bit x86 player PE fixture
    string player32Path = Path.Join(lpRoot, "OldGame32.exe");
    File.WriteAllBytes(player32Path, MinimalPeImage(x64: false, isDll: false));

    var x64Env = new LinuxProtonEnvironment(
        Architecture.X64,
        IsLinuxHost: true,
        UserProfile: lpRoot,
        EnvironmentVariables: new Dictionary<string, string>
        {
            ["WINEDLLOVERRIDES"] = "custom=b",
            ["PROTON_USE_WINED3D"] = "1",
            ["PROTON_ENABLE_NVAPI"] = "1",
            ["STEAM_FEX_TSOENABLED"] = "0"
        },
        VulkanIcdSearchDirectories: [icdDir]);

    var arm64Env = new LinuxProtonEnvironment(
        Architecture.Arm64,
        IsLinuxHost: true,
        UserProfile: lpRoot,
        EnvironmentVariables: new Dictionary<string, string>
        {
            ["WINEDLLOVERRIDES"] = "custom=b"
        },
        VulkanIcdSearchDirectories: [icdDir]);

    // 5a. Cross-arch tool selection (x64 selects Proton 9.0 + Sniper over Soldier/ARM64; ARM64 selects Proton 11.0 ARM64 + Runtime ARM64)
    var x64Start = Host.ProtonStart(
        new Options(["--steam-root", steamRoot, "--graphics-api", "d3d12", "--vkd3d-config", "dxr,no_upload_hvv", "--proton-enable-nvapi", "true"]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin64, "/home/user/session", session,
        hostArchitecture: Architecture.X64, environment: x64Env);
    Require(Path.GetFullPath(x64Start.FileName) == Path.GetFullPath(Path.Join(runtimeSniper, "_v2-entry-point")) &&
        Path.GetFullPath(x64Start.ArgumentList[2]) == Path.GetFullPath(Path.Join(protonX64, "proton")) &&
        x64Start.ArgumentList[5] == "-force-d3d12" &&
        x64Start.Environment["WINEDLLOVERRIDES"] == "custom=b;dxgi=n;d3d12=n;d3d12core=n;winhttp=n,b" &&
        x64Start.Environment["VKD3D_CONFIG"] == "dxr,no_upload_hvv" &&
        x64Start.Environment["PROTON_ENABLE_NVAPI"] == "1" &&
        !x64Start.Environment.ContainsKey("PROTON_USE_WINED3D") &&
        !x64Start.Environment.ContainsKey("STEAM_FEX_TSOENABLED") &&
        !x64Start.Environment.ContainsKey("FEX_TSOENABLED") &&
        !x64Start.Environment.ContainsKey("DXVK_CONFIG") &&
        x64Start.Environment["UGEVR_FRAME_STANDALONE"] == "1" &&
        x64Start.Environment["UGEVR_LINUX_HOST_ARCH"] == "x64" &&
        x64Start.Environment["UGEVR_LINUX_TRANSLATION_LAYER"] == "vkd3d-proton",
        "x64 desktop Linux D3D12/VKD3D-Proton launch selects Sniper + x64 Proton and strips ambient pollution");

    string runtime4 = Directory.CreateDirectory(Path.Join(common, "SteamLinuxRuntime_4")).FullName;
    File.WriteAllText(Path.Join(runtime4, "_v2-entry-point"), "#!/bin/sh\n");
    var desktopProton = LinuxProton.InspectProtonDirectory(protonX64);
    Refuses(() => LinuxProton.SelectSteamRuntime(new Options([]), steamRoot, Architecture.X64, true, desktopProton),
        "do not guess between Sniper and Runtime 4 without a Proton dependency");
    string toolManifest = Path.Join(protonX64, "toolmanifest.vdf");
    File.WriteAllText(toolManifest, "\"require_tool_appid\" \"4183110\"\n");
    File.WriteAllText(Path.Join(steamRoot, "steamapps/appmanifest_4183110.acf"), "\"installdir\"\t\"SteamLinuxRuntime_4\"\n");
    Require(LinuxProton.SelectSteamRuntime(new Options([]), steamRoot, Architecture.X64, true, desktopProton).Path == runtime4,
        "select Runtime 4 from Proton's Steam dependency when Sniper is also installed");
    Require(LinuxProton.SelectSteamRuntime(new Options(["--runtime", runtimeSniper]), steamRoot, Architecture.X64, true, desktopProton).Path == runtimeSniper,
        "explicit runtime overrides Proton's Steam dependency");
    File.Delete(toolManifest);
    Directory.Delete(runtime4, true);

    var arm64Start = Host.ProtonStart(
        new Options(["--steam-root", steamRoot, "--fex-tso-enabled", "false"]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin64, "/home/steamos/session", session,
        hostArchitecture: Architecture.Arm64, environment: arm64Env);
    Require(Path.GetFullPath(arm64Start.FileName) == Path.GetFullPath(Path.Join(runtimeArm64, "_v2-entry-point")) &&
        Path.GetFullPath(arm64Start.ArgumentList[2]) == Path.GetFullPath(Path.Join(protonArm64, "proton")) &&
        arm64Start.ArgumentList[5] == "-force-d3d11" &&
        arm64Start.Environment["WINEDLLOVERRIDES"] == "custom=b;dxgi=n;d3d11=n;winhttp=n,b" &&
        arm64Start.Environment["STEAM_FEX_TSOENABLED"] == "0" &&
        arm64Start.Environment["FEX_TSOENABLED"] == "0" &&
        arm64Start.Environment.ContainsKey("DXVK_CONFIG") &&
        !arm64Start.Environment.ContainsKey("PROTON_ENABLE_NVAPI") &&
        arm64Start.Environment["UGEVR_FRAME_STANDALONE"] == "1" &&
        arm64Start.Environment["UGEVR_LINUX_HOST_ARCH"] == "arm64" &&
        arm64Start.Environment["UGEVR_LINUX_TRANSLATION_LAYER"] == "dxvk",
        "ARM64 Steam Frame D3D11/DXVK launch selects ARM64 Proton/runtime and forwards explicit STEAM_FEX_TSOENABLED");

    var arm64StrictTso = Host.ProtonStart(
        new Options(["--steam-root", steamRoot, "--fex-tso-enabled", "true"]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin64, "/home/steamos/session", session,
        hostArchitecture: Architecture.Arm64, environment: arm64Env);
    Require(arm64StrictTso.Environment["STEAM_FEX_TSOENABLED"] == "1" &&
        !arm64StrictTso.Environment.ContainsKey("FEX_TSOENABLED") &&
        !arm64StrictTso.Environment.ContainsKey("FEX_VECTORTSOENABLED") &&
        !arm64StrictTso.Environment.ContainsKey("FEX_HALFBARRIERTSOENABLED") &&
        !arm64StrictTso.Environment.ContainsKey("FEX_MEMCPYSETTSOENABLED"),
        "ARM64 explicit --fex-tso-enabled true does not inject conflicting FEX_*TSOENABLED=0 overrides");

    var arm64AmbientStrictEnv = arm64Env with
    {
        EnvironmentVariables = new Dictionary<string, string>
        {
            ["WINEDLLOVERRIDES"] = "custom=b",
            ["STEAM_FEX_TSOENABLED"] = "1"
        }
    };
    var arm64AmbientStrict = Host.ProtonStart(
        new Options(["--steam-root", steamRoot]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin64, "/home/steamos/session", session,
        hostArchitecture: Architecture.Arm64, environment: arm64AmbientStrictEnv);
    Require(arm64AmbientStrict.Environment["STEAM_FEX_TSOENABLED"] == "1" &&
        !arm64AmbientStrict.Environment.ContainsKey("FEX_TSOENABLED") &&
        !arm64AmbientStrict.Environment.ContainsKey("FEX_VECTORTSOENABLED"),
        "ARM64 caller-provided STEAM_FEX_TSOENABLED=1 is preserved without injecting FEX_*TSOENABLED=0");

    // Process session identity matching prevents pinning unrelated copies of the same executable.
    string gameCmd = "Z:\\home\\steamos\\workspace-a\\Game.exe\0-force-d3d11\0";
    string matchingEnv = "PATH=/usr/bin\0UGEVR_SESSION_ID=run-123\0HOME=/home/steamos\0";
    string foreignEnv = "PATH=/usr/bin\0UGEVR_SESSION_ID=run-999\0HOME=/home/steamos\0";
    string openXrEnv = "PATH=/usr/bin\0UGEVR_FRAME_OPENXR_ID=xr-456\0";
    Require(Host.ProcessMatchesSession(gameCmd, matchingEnv, "Game.exe", "UGEVR_SESSION_ID", "run-123"),
        "ProcessMatchesSession accepts matching OpenVR session ID");
    Require(!Host.ProcessMatchesSession(gameCmd, foreignEnv, "Game.exe", "UGEVR_SESSION_ID", "run-123"),
        "ProcessMatchesSession rejects unrelated process with different session ID");
    Require(!Host.ProcessMatchesSession(gameCmd, "PATH=/usr/bin\0", "Game.exe", "UGEVR_SESSION_ID", "run-123"),
        "ProcessMatchesSession rejects process missing session ID");
    Require(Host.ProcessMatchesSession(gameCmd, openXrEnv, "Game.exe", "UGEVR_FRAME_OPENXR_ID", "xr-456"),
        "ProcessMatchesSession accepts matching OpenXR session ID");

    // Missing DISPLAY fallback is strictly scoped to ARM64 Steam Frame; desktop x64 keeps explicit multi-Xwayland only.
    Require(Host.ResolveDisplayOverride(Architecture.X64, null, false, true) == null,
        "x64 unset DISPLAY does not force :1 even when X1 socket exists");
    Require(Host.ResolveDisplayOverride(Architecture.X64, null, true, true) == ":1",
        "x64 multi-Xwayland with unset DISPLAY selects :1 when X1 socket exists");
    Require(Host.ResolveDisplayOverride(Architecture.X64, ":0", true, true) == ":1",
        "x64 multi-Xwayland on :0 still shifts to :1 when X1 socket exists");
    Require(Host.ResolveDisplayOverride(Architecture.Arm64, null, false, true) == ":1",
        "ARM64 unset DISPLAY falls back to :1 when X1 socket exists");
    Require(Host.ResolveDisplayOverride(Architecture.Arm64, ":0", false, true) == null,
        "ARM64 explicit DISPLAY=:0 without multi-Xwayland is preserved");
    Require(Host.ResolveDisplayOverride(Architecture.Arm64, null, false, false) == null,
        "ARM64 unset DISPLAY stays unset when X1 socket is absent");

    // Caller-provided dynamic resolution / performance preset opt-outs survive ProtonStart while identity overrides stay stripped.
    var perfOverrideEnv = arm64Env with
    {
        EnvironmentVariables = new Dictionary<string, string>
        {
            ["WINEDLLOVERRIDES"] = "custom=b",
            ["UGEVR_SRP_DYNAMIC_RESOLUTION"] = "0",
            ["UGEVR_PERFORMANCE_PRESET"] = "Custom",
            ["UGEVR_OPENXR_SPACE_WARP"] = "1",
            ["UGEVR_FOVEATED_MODE"] = "Balanced",
            ["UGEVR_D3D12_VRS"] = "1",
            ["UGEVR_GAME_PRESET"] = "spoofed"
        }
    };
    var perfOverrideStart = Host.ProtonStart(
        new Options(["--steam-root", steamRoot]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin64, "/home/steamos/session", session,
        hostArchitecture: Architecture.Arm64, environment: perfOverrideEnv);
    Require(perfOverrideStart.Environment["UGEVR_SRP_DYNAMIC_RESOLUTION"] == "0" &&
        perfOverrideStart.Environment["UGEVR_PERFORMANCE_PRESET"] == "Custom" &&
        perfOverrideStart.Environment["UGEVR_OPENXR_SPACE_WARP"] == "1" &&
        perfOverrideStart.Environment["UGEVR_FOVEATED_MODE"] == "Balanced" &&
        perfOverrideStart.Environment["UGEVR_D3D12_VRS"] == "1" &&
        !perfOverrideStart.Environment.ContainsKey("UGEVR_GAME_PRESET"),
        "ProtonStart preserves explicit performance, SpaceWarp, and VRS env vars while stripping spoofed UGEVR_GAME_PRESET");

    // 5b. Refuse 32-bit prefix on launch
    Refuses(() => Host.ProtonStart(
        new Options(["--steam-root", steamRoot]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin32, "/home/user/session", session,
        hostArchitecture: Architecture.X64, environment: x64Env),
        "refuse 32-bit Wine/Proton prefix in ProtonStart");

    // 5c. Inspect x64 OpenVR ready
    var (openvrReportObj, openvrExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--compat-data", compatWin64, "--openvr-paths", vrPathsFile, "--host-arch", "x64"]),
        x64Env);
    var openvrReport = SerializeReport(openvrReportObj);
    Require(openvrExit == 0 &&
        openvrReport.GetProperty("ready").GetBoolean() &&
        openvrReport.GetProperty("proton").GetProperty("family").GetString() == "proton-9+" &&
        openvrReport.GetProperty("proton").GetProperty("major_version").GetInt32() == 9 &&
        openvrReport.GetProperty("steam_linux_runtime").GetProperty("kind").GetString() == "sniper" &&
        openvrReport.GetProperty("vr_runtime").GetProperty("openvr").GetProperty("available").GetBoolean() &&
        !openvrReport.GetProperty("vr_runtime").GetProperty("silent_openvr_fallback_allowed").GetBoolean(),
        "inspect reports ready x64 DXVK OpenVR configuration");

    // 5d. Inspect OpenXR across Monado, WiVRn, and SteamVR OpenXR manifests
    foreach (var (jsonFile, expectedVendor) in new[] { (monadoJson, "monado"), (wivrnJson, "wivrn"), (steamXrJson, "steamvr") })
    {
        var (xrRepObj, xrExit) = LinuxProton.Inspect(
            new Options(["--steam-root", steamRoot, "--compat-data", compatWin64, "--vr-runtime", "openxr",
                         "--openxr-runtime-json", jsonFile, "--openxr-loader", loaderX64, "--graphics-api", "d3d12",
                         "--vkd3d-config", "dxr", "--host-arch", "x64"]),
            x64Env);
        var xrRep = SerializeReport(xrRepObj);
        Require(xrExit == 0 &&
            xrRep.GetProperty("ready").GetBoolean() &&
            xrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("vendor").GetString() == expectedVendor &&
            xrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("library_exists").GetBoolean() &&
            xrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("wineopenxr_found").GetBoolean() &&
            xrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("loader_valid").GetBoolean() &&
            xrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("loader_architecture").GetString() == "x64",
            $"inspect resolves {expectedVendor} OpenXR manifest, wineopenxr, x64 loader, and VKD3D-Proton");
    }

    // 5e. Inspect ARM64 Steam Frame OpenVR ready
    var (armRepObj, armExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--compat-data", compatWin64, "--openvr-paths", vrPathsFile,
                     "--fex-tso-enabled", "false", "--host-arch", "arm64"]),
        arm64Env);
    var armRep = SerializeReport(armRepObj);
    Require(armExit == 0 &&
        armRep.GetProperty("ready").GetBoolean() &&
        armRep.GetProperty("host").GetProperty("profile").GetString() == "linux-arm64-steam-frame" &&
        armRep.GetProperty("proton").GetProperty("has_arm64_binaries").GetBoolean() &&
        armRep.GetProperty("steam_linux_runtime").GetProperty("is_arm64").GetBoolean(),
        "inspect reports ready ARM64 Steam Frame configuration");

    // 5f. Preflight detects missing Vulkan ICD, 32-bit prefix, 32-bit player, x86 OpenXR loader, and missing VKD3D-Proton on ARM64
    var noVulkanEnv = x64Env with { VulkanIcdSearchDirectories = [Path.Join(lpRoot, "empty-icd")] };
    var (failRepObj, failExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--compat-data", compatWin32, "--exe", player32Path,
                     "--vr-runtime", "openxr", "--openxr-runtime-json", monadoJson, "--openxr-loader", loaderX86,
                     "--host-arch", "x64"]),
        noVulkanEnv);
    var failRep = SerializeReport(failRepObj);
    Require(failExit == 2 &&
        !failRep.GetProperty("ready").GetBoolean() &&
        HasIssue(failRep, "missing_vulkan_icd") &&
        HasIssue(failRep, "incompatible_32bit_prefix") &&
        HasIssue(failRep, "unsupported_32bit_player") &&
        HasIssue(failRep, "openxr_loader_not_x64"),
        "inspect reports missing Vulkan ICD, 32-bit prefix, 32-bit player, and 32-bit OpenXR loader");

    var (armVkd3dObj, armVkd3dExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--compat-data", compatWin64, "--openvr-paths", vrPathsFile,
                     "--graphics-api", "d3d12", "--host-arch", "arm64"]),
        arm64Env);
    var armVkd3dRep = SerializeReport(armVkd3dObj);
    Require(armVkd3dExit == 2 && HasIssue(armVkd3dRep, "missing_vkd3d_proton_libraries"),
        "inspect detects missing VKD3D-Proton libraries on selected Proton build");

    // 5g. Inspect detects ambiguous Proton installations when Proton - Experimental is added beside Proton 9.0
    string protonExp = Directory.CreateDirectory(Path.Join(common, "Proton - Experimental")).FullName;
    File.WriteAllText(Path.Join(protonExp, "proton"), "#!/bin/sh\n");
    Directory.CreateDirectory(Path.Join(protonExp, "files/bin"));
    File.WriteAllText(Path.Join(protonExp, "files/bin/wine64"), "");
    var (ambigObj, ambigExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--openvr-paths", vrPathsFile, "--host-arch", "x64"]),
        x64Env);
    var ambigRep = SerializeReport(ambigObj);
    Require(ambigExit == 2 && HasIssue(ambigRep, "proton_ambiguous") &&
        ambigRep.GetProperty("proton").GetProperty("status").GetString() == "ambiguous",
        "inspect refuses ambiguous x64 Proton installations");

    // Explicit --proton selects Proton - Experimental cleanly and classifies its family
    var expInfo = LinuxProton.InspectProtonDirectory(protonExp);
    Require(expInfo.Family == "experimental", "classify Proton - Experimental family");

    // 5h. Refuse missing ARM64 runtime/Proton on ARM64 without silent x64 fallback
    string x64OnlySteam = Directory.CreateDirectory(Path.Join(lpRoot, "steam-x64-only")).FullName;
    string x64OnlyCommon = Directory.CreateDirectory(Path.Join(x64OnlySteam, "steamapps/common")).FullName;
    string x64OnlyProton = Directory.CreateDirectory(Path.Join(x64OnlyCommon, "Proton 9.0")).FullName;
    File.WriteAllText(Path.Join(x64OnlyProton, "proton"), "#!/bin/sh\n");
    Directory.CreateDirectory(Path.Join(x64OnlyProton, "files/bin"));
    File.WriteAllText(Path.Join(x64OnlyProton, "files/bin/wine64"), "");
    string x64OnlyRuntime = Directory.CreateDirectory(Path.Join(x64OnlyCommon, "SteamLinuxRuntime_sniper")).FullName;
    File.WriteAllText(Path.Join(x64OnlyRuntime, "_v2-entry-point"), "#!/bin/sh\n");
    Refuses(() => LinuxProton.SelectProton(new Options([]), x64OnlySteam, Architecture.Arm64),
        "refuse x64 Proton on ARM64 without silent fallback");
    Refuses(() => LinuxProton.SelectSteamRuntime(new Options([]), x64OnlySteam, Architecture.Arm64),
        "refuse x64 SteamLinuxRuntime on ARM64 without silent fallback");

    // 5i. CLI parity check (linux-proton help / frame help / inspect JSON & YAML exit codes)
    Require(await Host.Main(["linux-proton", "help"]) == 0, "linux-proton help CLI exits 0");
    Require(await Host.Main(["frame", "help"]) == 0, "frame help CLI exits 0");
    Require(await Host.Main(["linux-proton", "inspect", "--steam-root", x64OnlySteam, "--host-arch", "arm64", "--format", "json"]) == 2,
        "linux-proton inspect JSON CLI exits 2 on missing ARM64 prerequisites");
    Require(await Host.Main(["frame", "inspect", "--steam-root", x64OnlySteam, "--host-arch", "arm64", "--format", "yaml"]) == 2,
        "frame inspect YAML CLI exits 2 with CLI parity");

    // 5j. D3D12 Unity plugin staging moves payload DLL into Plugins/x86_64 and rejects case-insensitive conflicts
    string stageOk = Directory.CreateDirectory(Path.Join(lpRoot, "stage-ok")).FullName;
    Directory.CreateDirectory(Path.Join(stageOk, "Sample_Data"));
    string stagedRootDll = Path.Join(stageOk, "UgevrUnityD3D12.dll");
    File.WriteAllBytes(stagedRootDll, MinimalPeImage(x64: true, isDll: true));
    string? stagedHash = Host.StageFrameD3D12Plugin(stageOk, "Sample.exe");
    string stagedDest = Path.Join(stageOk, "Sample_Data", "Plugins", "x86_64", "UgevrUnityD3D12.dll");
    Require(!string.IsNullOrEmpty(stagedHash) && !File.Exists(stagedRootDll) && File.Exists(stagedDest),
        "StageFrameD3D12Plugin moves UgevrUnityD3D12.dll into <Game>_Data/Plugins/x86_64");

    string stageConflict = Directory.CreateDirectory(Path.Join(lpRoot, "stage-conflict")).FullName;
    string conflictPlugins = Directory.CreateDirectory(Path.Join(stageConflict, "Sample_Data", "Plugins", "x86_64")).FullName;
    File.WriteAllBytes(Path.Join(stageConflict, "UgevrUnityD3D12.dll"), MinimalPeImage(x64: true, isDll: true));
    File.WriteAllText(Path.Join(conflictPlugins, "ugevrunityd3d12.dll"), "existing-game-plugin");
    Refuses(() => Host.StageFrameD3D12Plugin(stageConflict, "Sample.exe"),
        "StageFrameD3D12Plugin refuses case-insensitive destination collision");

    string stageParentConflict = Directory.CreateDirectory(Path.Join(lpRoot, "stage-parent-conflict")).FullName;
    Directory.CreateDirectory(Path.Join(stageParentConflict, "Sample_Data", "plugins", "x86_64"));
    File.WriteAllBytes(Path.Join(stageParentConflict, "UgevrUnityD3D12.dll"), MinimalPeImage(x64: true, isDll: true));
    Refuses(() => Host.StageFrameD3D12Plugin(stageParentConflict, "Sample.exe"),
        "StageFrameD3D12Plugin refuses case-insensitive Plugins parent-directory collision");

    string stageArchConflict = Directory.CreateDirectory(Path.Join(lpRoot, "stage-arch-conflict")).FullName;
    Directory.CreateDirectory(Path.Join(stageArchConflict, "Sample_Data", "Plugins", "X86_64"));
    File.WriteAllBytes(Path.Join(stageArchConflict, "UgevrUnityD3D12.dll"), MinimalPeImage(x64: true, isDll: true));
    Refuses(() => Host.StageFrameD3D12Plugin(stageArchConflict, "Sample.exe"),
        "StageFrameD3D12Plugin refuses case-insensitive x86_64 parent-directory collision");

    string stageNoData = Directory.CreateDirectory(Path.Join(lpRoot, "stage-nodata")).FullName;
    string strayRootDll = Path.Join(stageNoData, "UgevrUnityD3D12.dll");
    File.WriteAllBytes(strayRootDll, MinimalPeImage(x64: true, isDll: true));
    Require(Host.StageFrameD3D12Plugin(stageNoData, "Sample.exe") == null && !File.Exists(strayRootDll),
        "StageFrameD3D12Plugin removes root copy when <Game>_Data is absent");

    // 5k. IL2CPP (x64 & x86) Proton breadth checks: WINEDLLOVERRIDES, 32-bit vrclient/DXVK/VKD3D, inspect, prepare, ProtonStart, D3D12 x86 staging
    Require(LinuxProton.ComposeWineDllOverrides("custom=b;VERSION,extra=n;dxgi=n", LinuxTranslationLayer.Dxvk, "openvr", isIl2Cpp: true, x86Player: true) ==
        "custom=b;extra=n;dxgi=n;d3d11=n;version=n,b",
        "IL2CPP DXVK override composition sets version=n,b and preserves unrelated overrides");
    Require(LinuxProton.ComposeWineDllOverrides("custom=b;d3d12=n", LinuxTranslationLayer.Vkd3dProton, "openxr", isIl2Cpp: true, x86Player: false) ==
        "custom=b;dxgi=n;d3d12=n;d3d12core=n;version=n,b",
        "IL2CPP VKD3D-Proton override composition sets version=n,b with VKD3D overrides");
    Refuses(() => LinuxProton.ComposeWineDllOverrides("vrclient=", LinuxTranslationLayer.Dxvk, "openvr", isIl2Cpp: true, x86Player: true),
        "refuse disabled 32-bit vrclient override for x86 IL2CPP OpenVR");

    static byte[] MinimalPeImageWithExports(bool x64, bool isDll, string[] exports)
    {
        byte[] bytes = new byte[0x1000];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        const int peOffset = 0x80;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), peOffset);
        bytes[peOffset] = (byte)'P';
        bytes[peOffset + 1] = (byte)'E';
        ushort machine = x64 ? (ushort)0x8664 : (ushort)0x014c;
        ushort optionalSize = x64 ? (ushort)240 : (ushort)224;
        ushort characteristics = isDll ? (ushort)0x2002 : (ushort)0x0002;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 4), machine);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 20), optionalSize);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 22), characteristics);

        int opt = peOffset + 24;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(opt), x64 ? (ushort)0x020b : (ushort)0x010b);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 32), 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 36), 0x0200);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 56), 0x2000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + 60), 0x0200);
        int dataDirStart = opt + (x64 ? 112 : 96);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(opt + (x64 ? 108 : 92)), 16);

        // Section .text at file offset 0x200, RVA 0x1000, size 0xE00
        int sec = opt + optionalSize;
        ".text"u8.CopyTo(bytes.AsSpan(sec));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 8), 0x0E00);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 12), 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 16), 0x0E00);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sec + 20), 0x0200);

        if (exports.Length > 0)
        {
            const int fileBase = 0x200;
            const uint rvaBase = 0x1000;
            uint dirRva = rvaBase;
            uint funcsRva = dirRva + 40;
            uint namesRva = funcsRva + (uint)(exports.Length * 4);
            uint ordsRva = namesRva + (uint)(exports.Length * 4);
            uint stringsRva = ordsRva + (uint)(exports.Length * 2);
            uint codeRva = rvaBase + 0xD00;

            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dataDirStart), dirRva);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dataDirStart + 4), 0x0C00);

            int dirOff = fileBase;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dirOff + 16), 1); // OrdinalBase
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dirOff + 20), (uint)exports.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dirOff + 24), (uint)exports.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dirOff + 28), funcsRva);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dirOff + 32), namesRva);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(dirOff + 36), ordsRva);

            uint cursor = stringsRva;
            for (int i = 0; i < exports.Length; ++i)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(fileBase + (int)(funcsRva - rvaBase) + i * 4), codeRva + (uint)i);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(fileBase + (int)(namesRva - rvaBase) + i * 4), cursor);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(fileBase + (int)(ordsRva - rvaBase) + i * 2), (ushort)i);
                byte[] utf8 = System.Text.Encoding.ASCII.GetBytes(exports[i]);
                utf8.CopyTo(bytes.AsSpan(fileBase + (int)(cursor - rvaBase)));
                cursor += (uint)(utf8.Length + 1);
            }
        }
        return bytes;
    }

    static string CreateSyntheticIl2CppGame(string rootDir, string name, bool x64)
    {
        string dir = Directory.CreateDirectory(rootDir).FullName;
        string exe = Path.Join(dir, name + ".exe");
        File.WriteAllBytes(exe, MinimalPeImageWithExports(x64, isDll: false, []));
        File.WriteAllBytes(Path.Join(dir, "UnityPlayer.dll"), MinimalPeImageWithExports(x64, isDll: true, []));
        File.WriteAllBytes(Path.Join(dir, "GameAssembly.dll"), MinimalPeImageWithExports(x64, isDll: true, [
            "il2cpp_domain_get", "il2cpp_runtime_invoke", "il2cpp_resolve_icall",
            "il2cpp_object_new", "il2cpp_gchandle_new", "il2cpp_gchandle_free"
        ]));
        string metaDir = Directory.CreateDirectory(Path.Join(dir, name + "_Data", "il2cpp_data", "Metadata")).FullName;
        byte[] metadata = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0), 0xFAB11BAF);
        BinaryPrimitives.WriteInt32LittleEndian(metadata.AsSpan(4), 31);
        File.WriteAllBytes(Path.Join(metaDir, "global-metadata.dat"), metadata);
        return exe;
    }

    // Add 32-bit DXVK, VKD3D-Proton, and vrclient.dll to x64 Proton 9.0 and ARM64 Proton 11.0
    Directory.CreateDirectory(Path.Join(protonX64, "files/lib/wine/dxvk"));
    File.WriteAllText(Path.Join(protonX64, "files/lib/wine/dxvk/d3d11.dll"), "");
    File.WriteAllText(Path.Join(protonX64, "files/lib/wine/dxvk/dxgi.dll"), "");
    Directory.CreateDirectory(Path.Join(protonX64, "files/lib/wine/vkd3d-proton"));
    File.WriteAllText(Path.Join(protonX64, "files/lib/wine/vkd3d-proton/d3d12.dll"), "");
    File.WriteAllText(Path.Join(protonX64, "files/lib/wine/vkd3d-proton/d3d12core.dll"), "");
    Directory.CreateDirectory(Path.Join(protonX64, "files/lib/wine/i386-windows"));
    File.WriteAllText(Path.Join(protonX64, "files/lib/wine/i386-windows/vrclient.dll"), "");
    Directory.CreateDirectory(Path.Join(protonArm64, "files/lib/wine/i386-windows"));
    File.WriteAllText(Path.Join(protonArm64, "files/lib/wine/i386-windows/vrclient.dll"), "");

    var p9Info = LinuxProton.InspectProtonDirectory(protonX64);
    Require(p9Info.HasDxvkX86 && p9Info.HasVkd3dProtonX86 && p9Info.HasVkd3dProtonCoreX86 &&
        p9Info.HasVrClientBridgeX86 && !p9Info.HasWineOpenXrX86,
        "InspectProtonDirectory detects 32-bit DXVK, VKD3D-Proton, and vrclient.dll alongside 64-bit");

    string il2cppX86Exe = CreateSyntheticIl2CppGame(Path.Join(lpRoot, "il2cpp-x86-game"), "SampleIl2Cpp32", x64: false);
    string il2cppX64Exe = CreateSyntheticIl2CppGame(Path.Join(lpRoot, "il2cpp-x64-game"), "ModernIl2Cpp", x64: true);

    var (x86Il2CppObj, x86Il2CppExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--proton", protonX64, "--compat-data", compatWin64,
                     "--openvr-paths", vrPathsFile, "--exe", il2cppX86Exe, "--host-arch", "x64"]),
        x64Env);
    var x86Il2CppRep = SerializeReport(x86Il2CppObj);
    Require(x86Il2CppExit == 0 &&
        x86Il2CppRep.GetProperty("ready").GetBoolean() &&
        x86Il2CppRep.GetProperty("player").GetProperty("backend").GetString() == "il2cpp" &&
        x86Il2CppRep.GetProperty("player").GetProperty("architecture").GetString() == "x86" &&
        x86Il2CppRep.GetProperty("player").GetProperty("supported").GetBoolean() &&
        x86Il2CppRep.GetProperty("graphics").GetProperty("winedlloverrides_preview").GetString() == "custom=b;dxgi=n;d3d11=n;version=n,b",
        "inspect accepts 32-bit x86 IL2CPP player on x64 Proton OpenVR with version=n,b");

    var (x86ArmObj, x86ArmExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--compat-data", compatWin64,
                     "--openvr-paths", vrPathsFile, "--exe", il2cppX86Exe, "--host-arch", "arm64"]),
        arm64Env);
    var x86ArmRep = SerializeReport(x86ArmObj);
    Require(x86ArmExit == 0 &&
        x86ArmRep.GetProperty("ready").GetBoolean() &&
        x86ArmRep.GetProperty("player").GetProperty("backend").GetString() == "il2cpp" &&
        x86ArmRep.GetProperty("player").GetProperty("architecture").GetString() == "x86",
        "inspect accepts 32-bit x86 IL2CPP player on ARM64 Steam Frame OpenVR");

    var (x86XrObj, x86XrExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--proton", protonX64, "--compat-data", compatWin64,
                     "--vr-runtime", "openxr", "--openxr-runtime-json", monadoJson, "--openxr-loader", loaderX86,
                     "--exe", il2cppX86Exe, "--host-arch", "x64"]),
        x64Env);
    var x86XrRep = SerializeReport(x86XrObj);
    Require(x86XrExit == 2 &&
        HasIssue(x86XrRep, "openxr_wineopenxr_x86_missing") &&
        x86XrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("loader_valid").GetBoolean() &&
        x86XrRep.GetProperty("vr_runtime").GetProperty("openxr").GetProperty("loader_architecture").GetString() == "x86",
        "inspect validates x86 OpenXR loader and flags missing 32-bit wineopenxr.dll");

    var (x64Il2CppXrObj, x64Il2CppXrExit) = LinuxProton.Inspect(
        new Options(["--steam-root", steamRoot, "--proton", protonX64, "--compat-data", compatWin64,
                     "--vr-runtime", "openxr", "--openxr-runtime-json", monadoJson, "--openxr-loader", loaderX64,
                     "--graphics-api", "d3d12", "--exe", il2cppX64Exe, "--host-arch", "x64"]),
        x64Env);
    var x64Il2CppXrRep = SerializeReport(x64Il2CppXrObj);
    Require(x64Il2CppXrExit == 0 &&
        x64Il2CppXrRep.GetProperty("ready").GetBoolean() &&
        x64Il2CppXrRep.GetProperty("player").GetProperty("backend").GetString() == "il2cpp" &&
        x64Il2CppXrRep.GetProperty("graphics").GetProperty("winedlloverrides_preview").GetString() == "custom=b;dxgi=n;d3d12=n;d3d12core=n;version=n,b",
        "inspect accepts 64-bit IL2CPP player on Proton VKD3D-Proton OpenXR with version=n,b");

    // ProtonStart for x86 IL2CPP OpenVR sets UGEVR_IL2CPP_STEREO=1, version=n,b, and omits -ugevrRuntimePacing / FEX_MONOHACKS
    var il2cppSession = new Dictionary<string, string>
    {
        ["run_id"] = id,
        ["requested_runtime"] = "openvr",
        ["requested_render_scale"] = "auto",
        ["requested_render_preset"] = "",
        ["il2cpp_bootstrap_enabled"] = "true",
        ["player_architecture"] = "x86"
    };
    var il2cppArmStart = Host.ProtonStart(
        new Options(["--steam-root", steamRoot]),
        il2cppX86Exe, "420001", compatWin64, "/home/steamos/il2cpp-session", il2cppSession,
        hostArchitecture: Architecture.Arm64, environment: arm64Env);
    Require(il2cppArmStart.Environment["WINEDLLOVERRIDES"] == "custom=b;dxgi=n;d3d11=n;version=n,b" &&
        il2cppArmStart.Environment["UGEVR_IL2CPP_STEREO"] == "1" &&
        il2cppArmStart.Environment["UGEVR_VR_RUNTIME"] == "openvr" &&
        !il2cppArmStart.Environment.ContainsKey("FEX_MONOHACKS") &&
        !il2cppArmStart.ArgumentList.Contains("-ugevrRuntimePacing"),
        "ProtonStart configures x86 IL2CPP OpenVR with version=n,b, UGEVR_IL2CPP_STEREO=1, and no Mono-only flags");

    var mono32Session = new Dictionary<string, string>(session) { ["player_architecture"] = "x86" };
    var mono32Start = Host.ProtonStart(new Options(["--steam-root", steamRoot, "--proton", protonX64, "--runtime", runtimeSniper]),
        Path.Join(lpRoot, "Game.exe"), "383870", compatWin64, "/home/user/session", mono32Session,
        hostArchitecture: Architecture.X64, environment: x64Env);
    Require(mono32Start.Environment["UGEVR_HIDDEN_AREA_MESH"] == "0" &&
        !il2cppArmStart.Environment.ContainsKey("UGEVR_HIDDEN_AREA_MESH") &&
        !x64Start.Environment.ContainsKey("UGEVR_HIDDEN_AREA_MESH"),
        "disable hidden-area mesh queries only for 32-bit Mono on Proton");

    // StageFrameD3D12Plugin stages x86 UgevrUnityD3D12.dll into <Game>_Data/Plugins/x86
    string stageX86 = Directory.CreateDirectory(Path.Join(lpRoot, "stage-x86")).FullName;
    Directory.CreateDirectory(Path.Join(stageX86, "SampleIl2Cpp32_Data"));
    string stagedX86RootDll = Path.Join(stageX86, "UgevrUnityD3D12.dll");
    File.WriteAllBytes(stagedX86RootDll, MinimalPeImage(x64: false, isDll: true));
    string? stagedX86Hash = Host.StageFrameD3D12Plugin(stageX86, "SampleIl2Cpp32.exe", "x86");
    string stagedX86Dest = Path.Join(stageX86, "SampleIl2Cpp32_Data", "Plugins", "x86", "UgevrUnityD3D12.dll");
    Require(!string.IsNullOrEmpty(stagedX86Hash) && !File.Exists(stagedX86RootDll) && File.Exists(stagedX86Dest),
        "StageFrameD3D12Plugin moves x86 UgevrUnityD3D12.dll into <Game>_Data/Plugins/x86");

    // PrepareFrame end-to-end with synthetic x86 IL2CPP game + synthetic x86 IL2CPP payload + D3D12 boot.config
    string x86PayloadRoot = Directory.CreateDirectory(Path.Join(lpRoot, "release-root", "payload-il2cpp-x86")).FullName;
    Directory.CreateDirectory(Path.Join(x86PayloadRoot, "UGEVR"));
    File.WriteAllBytes(Path.Join(x86PayloadRoot, "version.dll"), MinimalPeImageWithExports(false, true, ["UgevrIl2CppProxy"]));
    File.WriteAllBytes(Path.Join(x86PayloadRoot, "UGEVR", "UgevrIl2CppPlayer.dll"), MinimalPeImageWithExports(false, true, ["UgevrIl2CppTick"]));
    File.WriteAllBytes(Path.Join(x86PayloadRoot, "UGEVR", "UgevrIl2CppStereoRuntime.dll"), MinimalPeImageWithExports(false, true, ["UgevrIl2Cpp_Initialize", "UgevrIl2Cpp_RenderStereoFrame"]));
    File.WriteAllBytes(Path.Join(x86PayloadRoot, "UGEVR", "openvr_api.dll"), MinimalPeImageWithExports(false, true, ["VR_InitInternal"]));
    File.WriteAllBytes(Path.Join(x86PayloadRoot, "UgevrUnityD3D12.dll"), MinimalPeImageWithExports(false, true, ["UnityPluginLoad", "UgevrD3D12Status"]));
    string x86Workspace = Path.Join(lpRoot, "ws-il2cpp-x86");
    Host.PrepareFrame(x86Workspace, il2cppX86Exe, Path.Join(lpRoot, "release-root"), "420001");
    var x86Receipt = FlatYaml.Read(Path.Join(x86Workspace, "frame.yaml"));
    string x86BootConfig = File.ReadAllText(Path.Join(x86Workspace, "game", "SampleIl2Cpp32_Data", "boot.config"));
    Require(x86Receipt["backend"] == "il2cpp" &&
        x86Receipt["player_architecture"] == "x86" &&
        x86Receipt.ContainsKey("proxy_sha256") &&
        x86Receipt.ContainsKey("il2cpp_player_sha256") &&
        x86Receipt.ContainsKey("il2cpp_stereo_sha256") &&
        x86Receipt.ContainsKey("d3d12_plugin_sha256") &&
        File.Exists(Path.Join(x86Workspace, "game", "SampleIl2Cpp32_Data", "Plugins", "x86", "UgevrUnityD3D12.dll")) &&
        x86BootConfig.Contains("xrsdk-pre-init-library=UgevrUnityD3D12", StringComparison.Ordinal),
        "PrepareFrame auto-selects payload-il2cpp-x86, stages Plugins/x86 D3D12 plugin, writes boot.config and IL2CPP receipt");
    string desktopSession = Path.Join(lpRoot, "desktop-il2cpp-x86");
    string desktopRoot = Path.GetDirectoryName(il2cppX86Exe)!;
    var desktopPlayer = SteamOsBridge.InspectPlayer(il2cppX86Exe);
    SteamOsBridge.DeployPayload(desktopPlayer, desktopSession, x86PayloadRoot, "openvr", "d3d12");
    SteamOsBridge.ValidatePayload(SteamOsBridge.InspectPlayer(il2cppX86Exe), null, "openvr", "d3d12");
    Require(File.Exists(Path.Join(desktopRoot, "SampleIl2Cpp32_Data", "Plugins", "x86", "UgevrUnityD3D12.dll")),
        "Proton desktop validates the installed x86 IL2CPP player and stages the right plugin");
    SteamOsBridge.RestorePayload(desktopRoot, desktopSession);
    Require(!File.Exists(Path.Join(desktopRoot, "version.dll")), "Proton desktop restores the IL2CPP player");
}
finally { Directory.Delete(lpRoot, true); }
return 0;
