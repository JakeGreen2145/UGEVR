using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ugevr;
using Valve.VR;
using Output = Ugevr.OpenVrActionFeedback;

internal static class ActionStimulus
{
    internal enum Mode { Inspect, Controls, Send }
    const string LeftButton = Set + "/in/left", RightButton = Set + "/in/right";
    const string Set = "/actions/ugevr_probe";
    const string Left = Set + "/out/left", Right = Set + "/out/right";
    const string LeftSource = "/user/hand/left", RightSource = "/user/hand/right";
    static readonly (FeedbackHand Hand, float Amplitude, int Hz)[] Pattern =
        [(FeedbackHand.Left, .25f, 80), (FeedbackHand.Right, .75f, 160), (FeedbackHand.Left, .5f, 80)];

    static void WriteNew(string path, object data)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, data);
    }

    static string WriteManifest(Isolation session, bool controls)
    {
        string root = Path.Combine(Path.GetDirectoryName(session.Registry), "probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        const string binding = "unityvrtest.json";
        var actions = new List<object> { new { name = Left, type = "vibration" }, new { name = Right, type = "vibration" } };
        var routes = new Dictionary<string, object> {
            ["haptics"] = new[] {
                new { output = Left, path = LeftSource + "/output/haptic" },
                new { output = Right, path = RightSource + "/output/haptic" }
            }
        };
        if (controls)
        {
            var sources = new List<object>();
            foreach (var (name, source) in new[] { (LeftButton, LeftSource), (RightButton, RightSource) })
            {
                actions.Add(new { name, type = "boolean" });
                sources.Add(new { path = source + "/input/a", mode = "button",
                    inputs = new { click = new { output = name } } });
            }
            routes["sources"] = sources;
        }
        WriteNew(Path.Combine(root, binding), new {
            name = "UGEVR isolated hand outputs", controller_type = "unityvrtest",
            options = new { mirror_actions = false },
            bindings = new Dictionary<string, object> { [Set] = routes }
        });
        string path = Path.Combine(root, "actions.json");
        WriteNew(path, new {
            action_sets = new[] { new { name = Set, usage = "leftright" } },
            actions,
            default_bindings = new[] { new { controller_type = "unityvrtest", binding_url = binding } }
        });
        return path;
    }

    static void Require(EVRInputError error, string operation, ulong? handle = null)
    {
        if (error != EVRInputError.None || handle == 0)
            throw new InvalidOperationException($"{operation} error={error}" + (handle == 0 ? " zero_handle" : ""));
    }

    public static bool Run(CVRSystem system, CVRInput input, Isolation session, Func<bool> isolated, TextWriter log,
                           Mode mode, Func<long> elapsed = null, Action<int> sleep = null)
    {
        // Pin role indices without requesting legacy controller input in this client.
        uint left = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
        uint right = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
        string step = "setup";
        string reason = "";
        bool stateUpdated = false;
        bool Valid()
        {
            try
            {
                if (!isolated()) reason = "session_changed";
                else if (!Stimulus.Matches(system, left, right, actions: true)) reason = "inventory_or_input";
                else if (stateUpdated && input.IsUsingLegacyInput()) reason = "legacy_input_active";
            }
            catch (Exception e) { reason = "validation_" + e.GetType().Name; }
            return reason.Length == 0;
        }

        try
        {
            if (input == null) throw new InvalidOperationException("input_unavailable");
            if (!Valid()) throw new InvalidOperationException(reason);
            bool observe = mode != Mode.Send;
            string manifest = WriteManifest(session, mode == Mode.Controls);
            log.WriteLine(observe ? $"mode={mode} policy=ReadOnly manifest={manifest}" :
                $"mode=actions policy=FiniteWithoutCancellation manifest={manifest}");
            if (!Valid()) throw new InvalidOperationException(reason);
            Require(input.SetActionManifestPath(manifest), "SetActionManifestPath");
            var registration = Stopwatch.StartNew();
            ulong set = 0;
            Require(input.GetActionSetHandle(Set, ref set), Set, set);
            Output.Route Route(string path, string source, uint index, string serial)
            {
                ulong action = 0, device = 0;
                Require(input.GetActionHandle(path, ref action), path, action);
                Require(input.GetInputSourceHandle(source, ref device), source, device);
                return new(path, action, source, device, index, serial);
            }

            // Synthetic identifiers scoped to this one-shot process. No Unity device is acquired.
            var context = new GamepadFeedbackContext {
                DeviceId = Environment.ProcessId, Session = 1, Source = 1, Enabled = true, Focused = true
            };
            var selection = new Output.Selection(Output.Policy.FiniteWithoutCancellation, context, Set, set,
                Route(Left, LeftSource, left, Stimulus.LeftSerial), Route(Right, RightSource, right, Stimulus.RightSerial));
            if (observe)
            {
                step = "inspect";
                Output.Route[] buttons = mode == Mode.Controls ? [
                    Route(LeftButton, LeftSource, left, Stimulus.LeftSerial),
                    Route(RightButton, RightSource, right, Stimulus.RightSerial)
                ] : [];
                return BindingObservation.Run(input, selection, buttons, () => {
                    if (!Valid()) throw new InvalidOperationException(reason);
                }, log, elapsed ?? (() => registration.ElapsedMilliseconds), sleep ?? Thread.Sleep);
            }
            var output = new Output(input, system, selection, _ => Valid(), () => context);
            var active = new[] { new VRActiveActionSet_t { ulActionSet = set } };
            var timer = new Stopwatch();
            int seq = 0;
            foreach (var (hand, amplitude, hz) in Pattern)
            {
                while (timer.IsRunning && timer.Elapsed < TimeSpan.FromMilliseconds(150)) Thread.Sleep(5);
                step = FormattableString.Invariant($"seq={++seq} hand={hand} amplitude={amplitude} frequency_hz={hz} duration_ms=100");
                if (!Valid()) throw new InvalidOperationException(reason);
                Require(input.UpdateActionState(active, (uint)Marshal.SizeOf<VRActiveActionSet_t>()), "UpdateActionState");
                stateUpdated = true;
                bool requested = output.Pulse(hand, amplitude, hz, 100);
                timer.Restart();
                if (output.Last == Output.Result.BindingChanged)
                    reason = $"binding_{output.FailedBinding} route={output.BindingHand?.ToString() ?? "Set"}";
                log.WriteLine($"{DateTime.UtcNow:O} {step} result={output.Last} error={output.Error ?? EVRInputError.None} reason={reason}");
                log.Flush();
                if (!requested) return false;
            }
            return true;
        }
        catch (Exception e)
        {
            log.WriteLine($"{DateTime.UtcNow:O} {step} result=Refused reason={e.GetType().Name} {e.Message}");
            log.Flush();
            return false;
        }
    }
}
