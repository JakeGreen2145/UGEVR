using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ugevr;
using Valve.VR;
using Output = Ugevr.OpenVrActionFeedback;

internal static class ActionStimulus
{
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

    static string WriteManifest(Isolation session)
    {
        string root = Path.Combine(Path.GetDirectoryName(session.Registry), "probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        const string binding = "unityvrtest.json";
        WriteNew(Path.Combine(root, binding), new {
            name = "UGEVR isolated hand outputs", controller_type = "unityvrtest",
            options = new { mirror_actions = false },
            bindings = new Dictionary<string, object> {
                [Set] = new { haptics = new[] {
                    new { output = Left, path = LeftSource + "/output/haptic" },
                    new { output = Right, path = RightSource + "/output/haptic" }
                } }
            }
        });
        string path = Path.Combine(root, "actions.json");
        WriteNew(path, new {
            action_sets = new[] { new { name = Set, usage = "leftright" } },
            actions = new[] { new { name = Left, type = "vibration" }, new { name = Right, type = "vibration" } },
            default_bindings = new[] { new { controller_type = "unityvrtest", binding_url = binding } }
        });
        return path;
    }

    static void Require(EVRInputError error, string operation, ulong? handle = null)
    {
        if (error != EVRInputError.None || handle == 0)
            throw new InvalidOperationException($"{operation} error={error}" + (handle == 0 ? " zero_handle" : ""));
    }

    public static bool Run(CVRSystem system, CVRInput input, Isolation session, Func<bool> isolated, TextWriter log)
    {
        if (!Stimulus.TryPair(system, log, out var pair)) return false;
        string step = "setup";
        string reason = "";
        bool stateUpdated = false;
        bool Valid()
        {
            try
            {
                if (!isolated()) reason = "session_changed";
                else
                {
                    var live = OpenVrLegacyPairReader.ReadSafely(system);
                    if (!live.Available || live.Left.Index != pair.Left.Index || live.Right.Index != pair.Right.Index ||
                        live.Left.Identity != pair.Left.Identity || live.Right.Identity != pair.Right.Identity)
                        reason = "pair_changed";
                    else if (!Stimulus.Matches(system, pair)) reason = "inventory_or_input";
                    // Check after the legacy pair reads, at both production admission gates.
                    else if (stateUpdated && input.IsUsingLegacyInput()) reason = "legacy_input_active";
                }
            }
            catch (Exception e) { reason = "validation_" + e.GetType().Name; }
            return reason.Length == 0;
        }

        try
        {
            if (input == null) throw new InvalidOperationException("input_unavailable");
            if (!Valid()) throw new InvalidOperationException(reason);
            string manifest = WriteManifest(session);
            log.WriteLine($"mode=actions policy=FiniteWithoutCancellation manifest={manifest}");
            if (!Valid()) throw new InvalidOperationException(reason);
            Require(input.SetActionManifestPath(manifest), "SetActionManifestPath");
            ulong set = 0;
            Require(input.GetActionSetHandle(Set, ref set), Set, set);
            Output.Route Route(string path, string source, LegacyHandSample hand)
            {
                ulong action = 0, device = 0;
                Require(input.GetActionHandle(path, ref action), path, action);
                Require(input.GetInputSourceHandle(source, ref device), source, device);
                return new(path, action, source, device, hand.Index, hand.Identity);
            }

            // Synthetic identifiers scoped to this one-shot process. No Unity device is acquired.
            var context = new GamepadFeedbackContext {
                DeviceId = Environment.ProcessId, Session = 1, Source = 1, Enabled = true, Focused = true
            };
            var selection = new Output.Selection(Output.Policy.FiniteWithoutCancellation, context, Set, set,
                Route(Left, LeftSource, pair.Left), Route(Right, RightSource, pair.Right));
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
