using System;

namespace Ugevr
{
    internal enum InputAdmission { Off, Enabled, NoBridge, NoActions }
    internal enum SessionFeature { Pacing, Coordinator, Culling, Shadows, Vrs, DepthMotion, Input, Poses, Haptics, Count }

    // Admission outcomes, not per-frame telemetry. Cache only stable identifiers
    // for heartbeat publication. No paths or exception text cross this boundary.
    internal sealed class SessionDecisions
    {
        readonly string[] outcomes = new string[(int)SessionFeature.Count];
        readonly Action<string> log;
        readonly string route;
        string summary;

        internal SessionDecisions(string route, Action<string> log)
        {
            this.route = route;
            this.log = log;
        }

        internal bool Pacing(bool requested, bool steady, bool automatic)
        {
            bool enabled = RuntimePacing.Enabled(requested, steady, automatic);
            Record(SessionFeature.Pacing, requested || automatic, enabled, "steady_pose_required");
            return enabled;
        }

        // Null means the dependency was not requested. False is a refused request.
        internal void Input(InputAdmission admission, bool? poses = null, bool? haptics = null)
        {
            bool requested = admission != InputAdmission.Off;
            bool active = admission == InputAdmission.Enabled;
            Record(SessionFeature.Input, requested, active,
                admission == InputAdmission.NoActions ? "missing_action_route" : "bridge_unavailable");
            Record(SessionFeature.Poses, requested && poses.HasValue, active && poses == true,
                active ? "missing_pose_feed" : "input_unavailable");
            Record(SessionFeature.Haptics, requested && haptics.HasValue, active && haptics == true,
                active ? "missing_haptics_output" : "input_unavailable");
        }

        internal void Failure(bool startup, Exception error)
        {
            if (log != null) log("SESSION_FAILURE route=" + route +
                " operation=" + (startup ? "startup" : "runtime") +
                " error=" + error.GetType().Name + " action=" + (startup ? "refuse" : "stop"));
        }

        internal void Record(SessionFeature feature, bool requested, bool available, string reason)
        {
            string outcome = !requested ? "off" : available ? "enabled" : reason;
            int index = (int)feature;
            if (outcomes[index] == outcome) return;
            outcomes[index] = outcome;
            summary = null;
            if (log != null) log("SESSION_FEATURE route=" + route + " feature=" + feature +
                " requested=" + (requested ? "1" : "0") + " effective=" + (requested && available ? "1" : "0") +
                " reason=" + outcome);
        }

        internal string Summary()
        {
            if (summary != null) return summary;
            var text = new System.Text.StringBuilder(route);
            for (int i = 0; i < outcomes.Length; i++)
                if (outcomes[i] != null) text.Append(' ').Append((SessionFeature)i).Append('=').Append(outcomes[i]);
            return summary = text.ToString();
        }
    }
}
