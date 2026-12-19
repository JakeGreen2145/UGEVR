using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Valve.VR;
using Role = Valve.VR.ETrackedControllerRole;
using Kind = Valve.VR.ETrackedDeviceClass;
using Property = Valve.VR.ETrackedDeviceProperty;

static void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
}

ActionChecks.CheckBindingAbi();
var repo = Directory.CreateTempSubdirectory("pulse-check-");
try
{
    var root = Path.Combine(repo.FullName, "evidence", "openvr-" + Guid.NewGuid().ToString("N"));
    var config = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
    var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
    var registry = Path.Combine(root, "openvrpaths.vrpath");
    var settings = Path.Combine(config, "steamvr.vrsettings");
    var driver = Path.Combine(repo.FullName, "diagnostics", "test-hmd-driver", "driver");
    var env = new Dictionary<string, string> {
        ["VR_OVERRIDE"] = root, ["VR_CONFIG_PATH"] = config, ["VR_LOG_PATH"] = logs, ["VR_PATHREG_OVERRIDE"] = registry
    };
    string paths = JsonSerializer.Serialize(new {
        jsonid = "vrpathreg", version = 1, runtime = new[] { root }, log = new[] { logs },
        config = new[] { config }, external_drivers = new[] { driver }
    });
    string valid = JsonSerializer.Serialize(new {
        steamvr = new { forcedDriver = "unityvrtest", requireHmd = true, neverKillProcesses = true },
        driver_unityvrtest = new { enable = true, simulateHands = true, recordHandHaptics = true },
        driver_null = new { enable = false }
    });
    File.WriteAllText(registry, paths);
    File.WriteAllText(settings, valid);
    Isolation Read() => Isolation.ReadSession(repo.FullName, key => env.GetValueOrDefault(key));
    var session = Read();
    string serverLog = Path.Combine(logs, "vrserver.txt");
    using (var writer = new StreamWriter(new FileStream(serverLog, FileMode.CreateNew, FileAccess.Write, FileShare.Read)))
    {
        writer.WriteLine($"vrserver startup with PID=123, config={config}-other, runtime={root}, arch=win64");
        writer.Flush();
        Check(!session.MatchesServerLog(123), "wrong configuration with active writer");
        writer.BaseStream.SetLength(0);
        writer.BaseStream.Position = 0;
        writer.WriteLine($"vrserver startup with PID=123, config={config}, runtime={root}, arch=win64");
        writer.Flush();
        Check(!session.MatchesServerLog(12), "wrong PID with active writer");
        Check(session.MatchesServerLog(123), "matching startup with active writer");
        writer.WriteLine($"vrserver startup with PID=123, config={config}, runtime={root}, arch=win64");
        writer.Flush();
        Check(!session.MatchesServerLog(123), "refuse repeated startup even with the same PID");
    }
    using (File.Open(serverLog, FileMode.Open, FileAccess.Write, FileShare.None))
    {
        try { session.MatchesServerLog(123); throw new Exception("Read an exclusively locked log"); }
        catch (IOException) { }
    }
    void Refuse(string fault)
    {
        try { Read(); }
        catch (Exception e) when (e is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { return; }
        throw new Exception("Accepted " + fault);
    }
    foreach (string key in env.Keys.ToArray())
    {
        string value = env[key];
        env.Remove(key);
        Refuse(key);
        env[key] = value;
    }
    foreach (string invalid in new[] {
        valid.Replace("unityvrtest\"", "other\""),
        valid.Replace("\"simulateHands\":true", "\"simulateHands\":false"),
        valid.Replace("\"recordHandHaptics\":true", "\"recordHandHaptics\":\"true\""),
        valid.Replace("\"recordHandHaptics\":true", "\"profileSlot\":1,\"recordHandHaptics\":true"),
        valid.Replace("\"recordHandHaptics\":true", "\"recordHandHaptics\":false,\"recordHandHaptics\":true"),
        valid.Replace("recordHandHaptics", "missing"), "{" })
    {
        File.WriteAllText(settings, invalid);
        Refuse(invalid);
    }
    File.WriteAllText(settings, valid);
    foreach (string invalid in new[] { paths.Replace("test-hmd-driver", "other"), paths.Replace("config\"", "wrong\""),
                                       paths.Replace("\"runtime\":[", "\"runtime\":[\"extra\",") })
    {
        File.WriteAllText(registry, invalid);
        Refuse(invalid);
    }
    File.WriteAllText(registry, paths);

    string[] inventoryFaults = { "ok", "hmd", "serial", "role", "duplicate", "physical", "unknown", "stale",
                                     "profile", "driver", "unavailable", "pose", "headPose", "property", "late", "changed", "config", "throw" };
    foreach (bool actions in new[] { false, true })
    foreach (string fault in actions ? inventoryFaults.Concat(new[] {
        "inspectControlOk", "inspectControlMissingOutput", "inspectControlMissingButton",
        "inspectControlAlias", "inspectControlWrong", "inspectEmpty", "inspectDelayed", "inspectMissing", "inspectWrong", "inspectAlias", "inspectChange", "inspectTimeout",
        "inspectLegacy", "inspectBindingError", "inspectSwap", "inspectLate", "inspectMulti",
        "nonfinite", "leftDisconnected", "axisError", "axisKind", "invalidIndex", "headIndex", "latePose", "swapDuringPose",
        "legacyInput", "legacyAtOutput", "legacyLater", "manifest", "set", "lookup", "alias", "update", "ambiguous", "wrongHand", "reject", "lost", "lastGate"
    }).Concat(ActionChecks.BindingFaults.Keys) : inventoryFaults)
    {
        File.WriteAllText(settings, valid);
        var calls = new List<(uint index, uint axis, ushort width)>();
        var times = new List<long>();
        int gates = 0, actionCalls = 0, legacyReads = 0;
        bool swapped = false;
        var table = new IVRSystem();
        table.GetTrackedDeviceIndexForControllerRole = role => role == Role.LeftHand || fault == "duplicate" ? 1u :
            fault == "invalidIndex" ? uint.MaxValue : fault == "headIndex" ? 0u : 2u;
        table.GetControllerRoleForTrackedDeviceIndex = i => i == 1 || fault == "role" ? Role.LeftHand : Role.RightHand;
        table.GetTrackedDeviceClass = i => i == 0 ? Kind.HMD : i <= 2 ? Kind.Controller :
            i == 63 && (fault is "physical" or "stale" || fault == "late" && gates == 2 || fault is ("lastGate" or "inspectLate") && gates == 5) ? Kind.GenericTracker : Kind.Invalid;
        table.IsTrackedDeviceConnected = i => i < 3 || i == 63 && fault is "physical" or "unknown";
        table.IsInputAvailable = () => fault != "unavailable";
        table.GetDeviceToAbsoluteTrackingPose = (origin, prediction, poses, count) => {
            poses[0].bDeviceIsConnected = true;
            poses[0].bPoseIsValid = fault != "headPose";
            if (actions && count > 2)
            {
                swapped = fault == "swapDuringPose" && gates == 5;
                poses[1].bDeviceIsConnected = fault != "leftDisconnected";
                poses[1].bPoseIsValid = true;
                poses[2].bDeviceIsConnected = true;
                poses[2].bPoseIsValid = fault != "pose" && !(fault == "latePose" && gates == 5);
                if (fault == "nonfinite") poses[2].mDeviceToAbsoluteTracking.m11 = float.NaN;
            }
        };
        table.GetControllerStateWithPose = (ETrackingUniverseOrigin origin, uint i, ref VRControllerState_t state,
                                            uint size, ref TrackedDevicePose_t pose) => {
            legacyReads++;
            pose.bDeviceIsConnected = true;
            pose.bPoseIsValid = fault != "pose";
            return true;
        };
        table.GetInt32TrackedDeviceProperty = (uint i, Property key, ref ETrackedPropertyError error) => {
            error = fault == "axisError" && i == 2 ? ETrackedPropertyError.TrackedProp_UnknownProperty :
                ETrackedPropertyError.TrackedProp_Success;
            return fault == "axisKind" && i == 1 ? 0 : (int)EVRControllerAxisType.k_eControllerAxis_Joystick;
        };
        table.GetStringTrackedDeviceProperty = (uint i, Property key, StringBuilder text, uint size, ref ETrackedPropertyError error) => {
            error = fault == "property" && i == 0 ? ETrackedPropertyError.TrackedProp_UnknownProperty : ETrackedPropertyError.TrackedProp_Success;
            text.Append(key switch {
                Property.Prop_TrackingSystemName_String => fault == "driver" ? "other" : "unityvrtest",
                Property.Prop_ModelNumber_String => "DIAGNOSTIC SIMULATED HMD",
                Property.Prop_InputProfilePath_String => fault == "profile" ? "default" : "{unityvrtest}/input/haptic_profile.json",
                Property.Prop_SerialNumber_String when i == 0 => fault == "hmd" ? "other" : "unityvr-diagnostic-simulated-hmd-001",
                Property.Prop_SerialNumber_String when i == 1 => swapped || fault == "serial" || fault == "changed" && calls.Count + actionCalls > 0 ? "other" : "unityvr-diagnostic-left",
                Property.Prop_SerialNumber_String => "unityvr-diagnostic-right",
                _ => ""
            });
            return (uint)text.Length + 1;
        };
        table.TriggerHapticPulse = (i, axis, width) => {
            calls.Add((i, axis, width));
            times.Add(Stopwatch.GetTimestamp());
            if (fault == "config") File.WriteAllText(settings, valid.Replace("recordHandHaptics", "disabled"));
            if (fault == "throw") throw new IOException("uncertain output");
        };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<IVRSystem>());
        try
        {
            Marshal.StructureToPtr(table, pointer, false);
            using var log = new StringWriter();
            bool Isolated() { gates++; return Read() == session; }
            if (actions)
            {
                ActionChecks.Run(new CVRSystem(pointer), session, Isolated, log, fault, () => {
                    actionCalls++;
                    if (fault == "config") File.WriteAllText(settings, valid.Replace("recordHandHaptics", "disabled"));
                });
                Check(legacyReads == 0 && calls.Count == 0, "legacy input or fallback " + fault);
                continue;
            }
            bool success = Stimulus.Run(new CVRSystem(pointer), Isolated, log);
            Check(success == (fault == "ok"), fault);
            int count = success ? 3 : fault is "changed" or "config" or "throw" ? 1 : 0;
            Check(calls.Count == count && log.ToString().Length > 0, fault + " attempt count");
            if (success)
            {
                Check(calls.SequenceEqual(new (uint, uint, ushort)[] { (1,0,1000), (2,0,3000), (1,0,2000) }), "pattern");
                Check(gates == 6 && log.ToString().Split("result=Requested").Length == 4, "revalidation and results");
                for (int i = 1; i < times.Count; i++)
                    Check(Stopwatch.GetElapsedTime(times[i-1], times[i]).TotalMilliseconds >= 150, "spacing");
            }
            if (fault == "throw") Check(log.ToString().Contains("result=Unconfirmed"), "ambiguous request");
        }
        finally { GC.KeepAlive(table); Marshal.FreeHGlobal(pointer); }
    }
    Console.WriteLine("PASS isolated settings, scripted inventory, timing, output and refusal checks");
}
finally { repo.Delete(true); }
