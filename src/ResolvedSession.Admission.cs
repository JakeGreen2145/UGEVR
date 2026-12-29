using System;

namespace Ugevr
{
    internal enum InputAdmission { Off, Enabled, NoBridge, NoActions, GripInUse }
    internal enum SessionFeature { Pacing, Desktop, HiddenArea, Coordinator, Culling, Shadows, SingleContext, Vrs,
        AdaptiveVrs, ExtendedVrs, DepthMotion, SpaceWarp, DynamicResolution, Quality, Portal,
        BuiltInShadows, SpatialUpscaler, SrpXrLayout, Input, Poses, Haptics, Profiles, Comfort, WeaponMount, Height, Pointer, FrameHud, HdrpProfile, HdrpSinglePass, HdrpMultiPass, HdrpMotionBlurSuppression, Count }

    // The live asset can change with quality level even when the camera adapter
    // is unchanged. A failed read must never enable Built-in-only work.
    internal struct PipelineCapabilities
    {
        internal readonly object Asset;
        internal readonly RenderPipelineKind Kind;
        internal readonly bool Available;

        internal PipelineCapabilities(object asset, RenderPipelineKind kind, bool available)
        {
            Asset = asset;
            Kind = kind;
            Available = available;
        }

        internal bool IsBuiltIn { get { return Available && Kind == RenderPipelineKind.BuiltIn; } }
        internal bool Supported
        {
            get { return Available && (IsBuiltIn || Kind == RenderPipelineKind.Universal || Kind == RenderPipelineKind.HighDefinition); }
        }
        internal string Refusal { get { return Available ? "unsupported_pipeline" : "pipeline_unavailable"; } }
    }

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
        internal PipelineCapabilities Pipeline { get; private set; }
        internal bool FrameArm64 { get; private set; }
        bool? hiddenAreaRequested;
        internal bool HiddenArea { get; private set; }

        internal void BindHiddenArea(bool requested)
        {
            string raw = ReadSetting("UGEVR_HIDDEN_AREA_MESH");
            if (!String.IsNullOrEmpty(raw))
                requested = raw == "1" || String.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(raw, "on", StringComparison.OrdinalIgnoreCase);
            hiddenAreaRequested = requested;
            HiddenArea = Record(SessionFeature.HiddenArea, requested, Pipeline.Supported, Pipeline.Refusal);
        }

        string ReadSetting(string key)
        {
            string raw = read == null ? Environment.GetEnvironmentVariable(key) : read(key);
            return raw == null ? null : raw.Trim();
        }

        internal float ResolveSharpness(float configured)
        {
            string raw = ReadSetting("UGEVR_DYNAMIC_RESOLUTION_SHARPNESS");
            float value;
            return Single.TryParse(raw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 1
                ? value : DynamicResolutionUpscalerConfig.ClampSharpness(configured);
        }

        internal void ReportBuiltInShadows(bool requested, bool active, string refusal)
        {
            Record(SessionFeature.BuiltInShadows, requested, active, refusal);
        }

        internal void ReportSpatialUpscaler(bool requested, bool active, string modeOrRefusal)
        {
            Record(SessionFeature.SpatialUpscaler, requested, active, modeOrRefusal, modeOrRefusal);
        }

        internal void ReportHiddenArea(string refusal)
        {
            if (HiddenArea) Record(SessionFeature.HiddenArea, true, refusal == null, refusal);
        }

        internal ResolvedSession(SessionRoute route, Action<string> log, string launchId = null, string directory = null, Func<string, string> read = null)
        {
            Route = route;
            LaunchId = launchId;
            Directory = directory;
            this.log = log;
            this.read = read;
        }

        internal VrPerformanceConfig AdmitPerformance(VrPerformanceConfig options)
        {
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

        internal bool Record(SessionFeature feature, bool requested, bool available, string reason, string mode = null)
        {
            string outcome = !requested ? "off" : available ? (mode ?? "enabled") : reason;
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
