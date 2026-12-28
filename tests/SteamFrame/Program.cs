using System.Diagnostics;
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

string root = Directory.CreateTempSubdirectory("Frame game ").FullName;
try
{
    string testExe = Environment.ProcessPath!;
    string common = Path.Join(root, "steamapps/common");
    string proton = Directory.CreateDirectory(Path.Join(common, "Proton Test")).FullName;
    string runtime = Directory.CreateDirectory(Path.Join(common, "SteamLinuxRuntime_test")).FullName;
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
        Path.Join(root, "compatdata"), sessionPath, session);
    var start = Build();
    Require(Path.GetFullPath(start.FileName) == Path.GetFullPath(entry) &&
        Path.GetFullPath(start.ArgumentList[2]) == Path.GetFullPath(Path.Join(proton, "proton"))
        && start.ArgumentList[4] == Path.Join(root, "Game Name.exe"), "preserve spaces without shell expansion");
    Require(start.Environment["UGEVR_FRAME_STANDALONE"] == "1" &&
        start.Environment["UGEVR_RENDER_SCALE"] == "0.5" && !start.Environment.ContainsKey("UGEVR_GAME_PRESET"),
        "apply render scale without implicit input");
    session["requested_suppress_redundant_desktop_render"] = "false";
    Require(Build().Environment["UGEVR_SUPPRESS_REDUNDANT_DESKTOP_RENDER"] == "false",
        "forward explicit desktop render settings");
    session.Remove("requested_suppress_redundant_desktop_render");
    if (OperatingSystem.IsLinux())
    {
        string compat = Directory.CreateDirectory(Path.Join(root, "compatdata")).FullName;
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
    Directory.CreateDirectory(Path.Join(common, "Proton Other"));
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
return 0;
