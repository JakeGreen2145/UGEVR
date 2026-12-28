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

Require(Host.FrameRuntime(new Options([])) == "openvr", "default Frame runtime");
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
        Path.Join(root, "compatdata"), sessionPath, session);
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
    if (OperatingSystem.IsLinux())
    {
        string compat = Directory.CreateDirectory(Path.Join(root, "compatdata")).FullName;
        string loader = Path.Join(root, "openxr_loader.dll");
        File.WriteAllText(loader, "test");
        var xrOptions = new Options(["--steam-root",root,"--vr-runtime","openxr","--openxr-loader",loader]);
        var xr = Host.ProtonStart(xrOptions, Path.Join(root, "Game Name.exe"), "383870", compat, root, xrSession);
        Require(xr.ArgumentList[^2] == "-ugevrOpenXR" && xr.ArgumentList[^1] == @"Z:" + loader.Replace('/', '\\') &&
            xr.Environment["UGEVR_FRAME_RUNTIME"] == "openxr" && xr.Environment["UGEVR_FRAME_OPENXR_ID"] == id &&
            !xr.Environment.ContainsKey("UGEVR_SESSION_ID") && !xr.Environment.ContainsKey("UGEVR_RENDER_SCALE"),
            "forward loader as one Wine path without OpenVR session or presets");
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
return 0;
