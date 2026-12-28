using System;

namespace Ugevr
{
    internal enum InputAdmission { Off, Enabled, NoBridge, NoActions, GripInUse }
    internal enum SessionFeature { Pacing, Desktop, HiddenArea, Coordinator, Culling, Shadows, SingleContext, Vrs,
        AdaptiveVrs, ExtendedVrs, DepthMotion, SpaceWarp, DynamicResolution, Quality, Portal,
        Input, Poses, Haptics, Profiles, Comfort, WeaponMount, Height, Pointer, FrameHud, HdrpProfile, HdrpSinglePass, HdrpMultiPass, Count }

    // Admission outcomes, not per-frame telemetry. Cache only stable identifiers
    // for heartbeat publication. No paths or exception text cross this boundary.
    internal sealed partial class ResolvedSession
    {
        readonly string[] outcomes = new string[(int)SessionFeature.Count];
        readonly Action<string> log;
        readonly Func<string, string> read;
        internal readonly SessionRoute Route;
        internal readonly string LaunchId, Directory;
        string summary;
        internal bool HiddenArea { get; private set; }

        internal void BindHiddenArea(bool requested)
        {
            HiddenArea = Record(SessionFeature.HiddenArea, requested, true, null);
        }

        internal ResolvedSession(SessionRoute route, Action<string> log, string launchId = null, string directory = null, Func<string, string> read = null)
        {
            Route = route;
            LaunchId = launchId;
            Directory = directory;
            this.log = log;
            this.read = read;
        }

        // Re-evaluate only when the performance owner starts or is replaced.
        internal VrPerformanceConfig Performance(bool dynamicResolution, float min, float max, VrQualityPreset preset, float hz)
        {
            var options = VrPerformanceConfig.Resolve(dynamicResolution, min, max, preset, hz, read);
            Record(SessionFeature.DynamicResolution, options.Dynamic.Enabled, true, null);
            Record(SessionFeature.Quality, options.Preset != VrQualityPreset.Off, true, null);
            return options;
        }

        internal bool Pacing(bool steady, bool automatic)
        {
            bool requested = Route.RequestPacing;
            bool enabled = RuntimePacing.Enabled(requested, steady, automatic);
            return Record(SessionFeature.Pacing, requested || automatic, enabled, "steady_pose_required");
        }

        internal void Failure(bool startup, Exception error)
        {
            if (log != null) log("SESSION_FAILURE route=" + Route.Name +
                " operation=" + (startup ? "startup" : "runtime") +
                " error=" + error.GetType().Name + " action=" + (startup ? "refuse" : "stop"));
        }

        internal bool Record(SessionFeature feature, bool requested, bool available, string reason)
        {
            string outcome = !requested ? "off" : available ? "enabled" : reason;
            int index = (int)feature;
            bool enabled = requested && available;
            if (outcomes[index] == outcome) return enabled;
            outcomes[index] = outcome;
            summary = null;
            if (log != null) log("SESSION_FEATURE route=" + Route.Name + " feature=" + feature +
                " requested=" + (requested ? "1" : "0") + " effective=" + (requested && available ? "1" : "0") +
                " reason=" + outcome);
            return enabled;
        }

        internal string Summary()
        {
            if (summary != null) return summary;
            var text = new System.Text.StringBuilder(Route.Name);
            for (int i = 0; i < outcomes.Length; i++)
                if (outcomes[i] != null) text.Append(' ').Append((SessionFeature)i).Append('=').Append(outcomes[i]);
            return summary = text.ToString();
        }
    }
}
