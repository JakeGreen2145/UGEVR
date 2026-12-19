using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed record Isolation(string Registry, string Runtime, string Config, string Logs)
{
    static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    static JsonElement Read(string file)
    {
        return JsonElement.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    static void CheckPath(string actual, string expected)
    {
        Require(string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase), $"Expected {expected}");
    }

    public bool MatchesServerLog(int pid)
    {
        var path = Path.Combine(Logs, "vrserver.txt");
        Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "Redirected server log");
        // The live vrserver owns a write handle. Request read access only,
        // while allowing its existing writer to continue appending.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        string startup = $"startup with PID={pid}, config={Config},";
        bool matched = false;
        while (reader.ReadLine() is string line)
        {
            if (!line.Contains("startup with PID=", StringComparison.Ordinal)) continue;
            if (matched || !line.Contains(startup, StringComparison.Ordinal)) return false;
            matched = true;
        }
        return matched;
    }

    public static Isolation ReadSession(string repo, Func<string, string> env)
    {
        string registry = env("VR_PATHREG_OVERRIDE") ?? throw new InvalidDataException("Missing isolated registry");
        string root = Path.GetDirectoryName(registry);
        Require(Regex.IsMatch(Path.GetFileName(root), @"\Aopenvr-[0-9a-f]{32}\z"), "Invalid session directory");
        string evidence = Path.Combine(repo, "evidence");
        CheckPath(registry, Path.Combine(evidence, Path.GetFileName(root), "openvrpaths.vrpath"));
        string config = Path.Combine(root, "config"), logs = Path.Combine(root, "logs");
        string settings = Path.Combine(config, "steamvr.vrsettings");
        string runtime = env("VR_OVERRIDE");
        Require(!string.IsNullOrEmpty(runtime) && Path.IsPathFullyQualified(runtime), "Missing absolute runtime");
        CheckPath(runtime, Path.GetFullPath(runtime));
        CheckPath(env("VR_CONFIG_PATH"), config);
        CheckPath(env("VR_LOG_PATH"), logs);
        foreach (string path in new[] { evidence, root, registry, config, settings, logs })
            Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "Redirected simulator path");

        var paths = Read(registry);
        Require(paths.GetProperty("jsonid").GetString() == "vrpathreg" && paths.GetProperty("version").GetInt32() == 1,
                "Invalid path registry");
        string Only(string name) => paths.GetProperty(name).EnumerateArray().Single().GetString();
        CheckPath(Only("external_drivers"), Path.Combine(repo, "diagnostics", "test-hmd-driver", "driver"));
        CheckPath(Only("config"), config);
        CheckPath(Only("log"), logs);
        CheckPath(Only("runtime"), runtime);

        var json = Read(settings);
        var steam = json.GetProperty("steamvr");
        var driver = json.GetProperty("driver_unityvrtest");
        Require(steam.GetProperty("forcedDriver").GetString() == "unityvrtest" &&
                steam.GetProperty("requireHmd").GetBoolean() && steam.GetProperty("neverKillProcesses").GetBoolean() &&
                !json.GetProperty("driver_null").GetProperty("enable").GetBoolean() &&
                driver.GetProperty("enable").GetBoolean() && driver.GetProperty("simulateHands").GetBoolean() &&
                driver.GetProperty("recordHandHaptics").GetBoolean() &&
                (!driver.TryGetProperty("profileSlot", out var slot) || slot.GetInt32() == 0),
                "Expected enabled simulator with recorded hands and no named profile");
        return new(registry, runtime, config, logs);
    }
}
