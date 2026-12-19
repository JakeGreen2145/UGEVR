using System.Runtime.InteropServices;
using System.Text.Json;
using Valve.VR;
using Output = Ugevr.OpenVrActionFeedback;
using Error = Valve.VR.EVRInputError;

internal static class BindingObservation
{
    // Elapsed time since SetActionManifestPath returned. Sample zero precedes any update.
    static readonly int[] Targets = [0, 0, 50, 250, 1000, 2000];

    internal static bool Run(CVRInput input, Output.Selection selection, Output.Route[] buttons, Action validate, TextWriter log,
                             Func<long> elapsed, Action<int> sleep)
    {
        var active = new[] { new VRActiveActionSet_t { ulActionSet = selection.Set } };
        Output.Route[] routes = [selection.Left, selection.Right, .. buttons];
        if (selection.Left.Source == selection.Right.Source ||
            routes.Select(r => r.Action).Distinct().Count() != routes.Length ||
            (buttons.Length != 0 && (buttons.Length != 2 || buttons[0].Source != selection.Left.Source ||
                                     buttons[1].Source != selection.Right.Source)))
            throw new InvalidOperationException("aliased_handles");
        void CheckTime()
        {
            if (elapsed() > 3000) throw new TimeoutException("observation_deadline");
        }
        bool ready = false;
        for (int update = 0; update < Targets.Length; update++)
        {
            long wait = Targets[update] - elapsed();
            if (wait > 0) sleep((int)wait);
            CheckTime();
            validate();
            ulong set = 0;
            if (input.GetActionSetHandle(selection.SetPath, ref set) != Error.None || set != selection.Set)
                throw new InvalidOperationException("set_changed");
            if (update > 0)
            {
                var error = input.UpdateActionState(active, (uint)Marshal.SizeOf<VRActiveActionSet_t>());
                if (error != Error.None) throw new InvalidOperationException($"update={update} error={error}");
            }
            bool legacy = input.IsUsingLegacyInput();
            if (legacy) throw new InvalidOperationException($"update={update} legacy_input_active");
            ready = true;
            for (int i = 0; i < routes.Length; i++)
            {
                var route = routes[i];
                bool control = i >= 2;
                CheckTime();
                ulong action = 0, source = 0;
                if (input.GetActionHandle(route.ActionPath, ref action) != Error.None || action != route.Action ||
                    input.GetInputSourceHandle(route.SourcePath, ref source) != Error.None || source != route.Source)
                    throw new InvalidOperationException("route_changed");

                var rows = new InputBindingInfo_t[2];
                uint count = 0;
                var binding = input.GetActionBindingInfo(action, rows, (uint)Marshal.SizeOf<InputBindingInfo_t>(), ref count);
                var origins = new ulong[OpenVR.k_unMaxActionOriginCount];
                var query = input.GetActionOrigins(set, action, origins);
                int populated = origins.Count(id => id != 0);
                var info = new InputOriginInfo_t();
                Error? detail = null;
                if (query == Error.None && populated == 1 && origins[0] != 0)
                    detail = input.GetOriginTrackedDeviceInfo(origins[0], ref info, (uint)Marshal.SizeOf<InputOriginInfo_t>());
                string device = rows[0].rchDevicePathName, path = rows[0].rchInputPathName;
                bool empty = count == 1 && device.Length == 0 && path.Length == 0;
                bool bound = binding == Error.None && count == 1 && device == route.SourcePath && path == (control ? "/input/a" : "/output/haptic");
                bool identified = detail == Error.None && info.devicePath == source && info.trackedDeviceIndex == route.Index;
                log.WriteLine(JsonSerializer.Serialize(new {
                    update, elapsed_ms = elapsed(), legacy, control, route.ActionPath, action, source, expectedIndex = route.Index,
                    binding = binding.ToString(), count, device, path, empty, bound,
                    rows[0].rchModeName, rows[0].rchSlotName, rows[0].rchInputSourceType, query = query.ToString(), populated,
                    origin = origins[0], detail = detail?.ToString(), info.devicePath, info.trackedDeviceIndex, identified
                }));
                log.Flush();
                if (count > 1 || (count == 1 && binding == Error.None && !empty && !bound) ||
                    populated > 1 || (populated == 1 && !identified))
                    throw new InvalidOperationException("ambiguous_or_mismatched_route");
                ready &= bound && identified;
            }
            validate();
            CheckTime();
        }
        log.WriteLine($"observation_complete ready={ready}");
        return ready;
    }
}
