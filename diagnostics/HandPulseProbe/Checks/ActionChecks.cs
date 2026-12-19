using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Valve.VR;
using Error = Valve.VR.EVRInputError;

internal static class ActionChecks
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    static void VerifyManifest(string path, Isolation session)
    {
        Check(Path.IsPathFullyQualified(path) &&
              Directory.GetParent(path).Parent.FullName == Path.GetDirectoryName(session.Registry), "private path");
        var manifest = JsonElement.Parse(File.ReadAllBytes(path));
        var set = manifest.GetProperty("action_sets").EnumerateArray().Single();
        Check(set.GetProperty("name").GetString() == "/actions/ugevr_probe", "set");
        var binding = manifest.GetProperty("default_bindings").EnumerateArray().Single();
        Check(binding.GetProperty("controller_type").GetString() == "unityvrtest" &&
              binding.GetProperty("binding_url").GetString() == "unityvrtest.json", "only simulator");
        var json = JsonElement.Parse(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path), "unityvrtest.json")));
        Check(json.GetProperty("controller_type").GetString() == "unityvrtest" &&
              !json.GetProperty("options").GetProperty("mirror_actions").GetBoolean(), "no mirroring");
        var outputs = json.GetProperty("bindings").GetProperty("/actions/ugevr_probe").GetProperty("haptics");
        var actions = manifest.GetProperty("actions");
        Check(actions.GetArrayLength() == 2 && outputs.GetArrayLength() == 2, "two outputs");
        foreach (var (i, hand) in new[] { (0, "left"), (1, "right") })
        {
            string action = "/actions/ugevr_probe/out/" + hand;
            Check(actions[i].GetProperty("type").GetString() == "vibration" &&
                  actions[i].GetProperty("name").GetString() == action &&
                  outputs[i].GetProperty("output").GetString() == action &&
                  outputs[i].GetProperty("path").GetString() == $"/user/hand/{hand}/output/haptic", hand);
        }
    }

    internal static readonly Dictionary<string, string> BindingFaults = new() {
        ["changedSet"] = "SetHandle route=Set",
        ["changedAction"] = "ActionHandle route=Right",
        ["changedSource"] = "SourceHandle route=Left",
        ["originsError"] = "OriginQuery route=Left",
        ["missingRight"] = "MissingOrigin route=Right",
        ["infoError"] = "OriginInfo route=Right",
        ["wrongIndex"] = "OriginIndex route=Left"
    };

    public static void Run(CVRSystem system, Isolation session, Func<bool> isolated, StringWriter log,
                           string fault, Action attempted)
    {
        var manifests = new List<string>();
        var calls = new List<(ulong action, float start, float duration, float hz, float amplitude, ulong source)>();
        var times = new List<long>();
        int updates = 0, originsRead = 0;
        var table = new IVRInput();
        table.SetActionManifestPath = path => {
            manifests.Add(Marshal.PtrToStringUTF8(path));
            return fault == "manifest" ? Error.InvalidParam : Error.None;
        };
        table.GetActionSetHandle = (IntPtr path, ref ulong handle) => {
            handle = Marshal.PtrToStringUTF8(path) == "/actions/ugevr_probe" && fault != "set" ? 10ul : 0;
            if (updates > 0 && fault == "changedSet") handle++;
            return Error.None;
        };
        table.GetActionHandle = (IntPtr path, ref ulong handle) => {
            handle = Marshal.PtrToStringUTF8(path) switch {
                "/actions/ugevr_probe/out/left" => 11, "/actions/ugevr_probe/out/right" => 12, _ => 0
            };
            if (updates > 0 && fault == "changedAction" && handle == 12) handle++;
            return fault == "lookup" ? Error.NameNotFound : Error.None;
        };
        table.GetInputSourceHandle = (IntPtr path, ref ulong handle) => {
            handle = Marshal.PtrToStringUTF8(path) switch {
                "/user/hand/left" => 21, "/user/hand/right" => fault == "alias" ? 21ul : 22ul, _ => 0
            };
            if (updates > 0 && fault == "changedSource" && handle == 21) handle++;
            return Error.None;
        };
        table.UpdateActionState = (sets, size, count) => {
            updates++;
            return count == 1 && sets[0].ulActionSet == 10 && size == Marshal.SizeOf<VRActiveActionSet_t>() &&
                   fault != "update" ? Error.None : Error.InvalidParam;
        };
        table.IsUsingLegacyInput = () => fault == "legacyInput" ||
            (fault == "legacyAtOutput" && originsRead == 2) || (fault == "legacyLater" && updates == 2);
        table.GetActionOrigins = (set, action, origins, count) => {
            originsRead++;
            if (set != 10 || updates != calls.Count + 1) return Error.InvalidParam;
            origins[0] = fault == "lost" && calls.Count > 0 ? 0 : action + 20;
            if (fault == "originsError") return Error.InvalidParam;
            if (fault == "missingRight" && action == 12) origins[0] = 0;
            if (fault == "ambiguous") origins[1] = 33;
            return Error.None;
        };
        table.GetOriginTrackedDeviceInfo = (ulong origin, ref InputOriginInfo_t info, uint size) => {
            info.devicePath = fault == "wrongHand" ? 21 : origin - 10;
            if (fault == "infoError" && origin == 32) return Error.InvalidParam;
            info.trackedDeviceIndex = fault == "wrongIndex" ? 2u : (uint)(origin - 30);
            return Error.None;
        };
        table.TriggerHapticVibrationAction = (action, start, duration, hz, amplitude, source) => {
            times.Add(Stopwatch.GetTimestamp());
            calls.Add((action, start, duration, hz, amplitude, source));
            attempted();
            if (fault == "throw") throw new IOException();
            return fault == "reject" ? Error.WrongType : Error.None;
        };

        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<IVRInput>());
        try
        {
            Marshal.StructureToPtr(table, pointer, false);
            bool success = ActionStimulus.Run(system, new CVRInput(pointer), session, isolated, log);
            string trace = log.ToString();
            Check(success == (fault == "ok") && trace.Length > 0, fault + trace);
            bool setup = BindingFaults.ContainsKey(fault) || fault is "ok" or "manifest" or "set" or "lookup" or "alias" or "update" or "ambiguous"
                or "legacyInput" or "legacyAtOutput" or "legacyLater" or "wrongHand" or "reject" or "throw" or "config" or "changed" or "lost" or "lastGate" or "latePose" or "swapDuringPose";
            Check(manifests.Count == (setup ? 1 : 0), fault + " manifest count");
            if (setup) VerifyManifest(manifests.Single(), session);
            int expected = success ? 3 : fault is "reject" or "throw" or "config" or "changed" or "lost" or "legacyLater" ? 1 : 0;
            Check(calls.Count == expected, fault + trace);
            if (fault is "legacyInput" or "legacyAtOutput")
            {
                Check(updates == 1 && originsRead == (fault == "legacyInput" ? 0 : 2) &&
                      trace.Contains("result=Inactive") && trace.Contains("reason=legacy_input_active"), trace);
            }
            if (fault == "legacyLater")
                Check(originsRead == 2 && trace.Contains("seq=2") && trace.Contains("reason=legacy_input_active"), trace);
            if (success)
            {
                Check(calls.SequenceEqual(new (ulong,float,float,float,float,ulong)[] {
                    (11,0,.1f,80,.25f,21), (12,0,.1f,160,.75f,22), (11,0,.1f,80,.5f,21)
                }), "action ABI");
                Check(updates == 3 && trace.Split("result=Requested").Length == 4, "action requests");
                for (int i = 1; i < times.Count; i++)
                    Check(Stopwatch.GetElapsedTime(times[i-1], times[i]).TotalMilliseconds >= 150, "action spacing");
            }
            string detail = fault switch {
                "ambiguous" => "MultipleOrigins route=Left",
                "wrongHand" => "OriginSource route=Right",
                "lost" => "MissingOrigin route=Left",
                _ => BindingFaults.GetValueOrDefault(fault)
            };
            if (detail != null)
            {
                string error = fault is "originsError" or "infoError" ? "InvalidParam" : "None";
                Check(trace.Contains($"result=BindingChanged error={error} reason=binding_{detail}"), trace);
            }
            if (fault is "lastGate" or "latePose" or "swapDuringPose") Check(trace.Contains("result=Inactive") && trace.Contains("inventory_or_input"), trace);
            if (fault == "reject") Check(trace.Contains("result=Rejected error=WrongType"), trace);
            if (fault == "throw") Check(trace.Contains("result=Unconfirmed"), trace);
            if (fault == "lost") Check(trace.Contains("seq=2") && trace.Contains("result=BindingChanged"), trace);
            if (fault == "update") Check(trace.Contains("seq=1") && trace.Contains("UpdateActionState"), trace);
        }
        finally { GC.KeepAlive(table); Marshal.FreeHGlobal(pointer); }
    }
}
