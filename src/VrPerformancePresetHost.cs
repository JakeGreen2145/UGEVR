using System;
using System.Globalization;

namespace Ugevr
{
    public enum VrQualityPreset { Off, Quality, Balanced, Performance }

    internal readonly struct VrPerformanceConfig
    {
        internal readonly SrpStereoDynamicResolutionConfig Dynamic;
        internal readonly VrQualityPreset Preset;
        internal readonly float TargetHz;
        internal bool Enabled => Dynamic.Enabled || Preset != VrQualityPreset.Off;

        VrPerformanceConfig(SrpStereoDynamicResolutionConfig dynamic, VrQualityPreset preset, float targetHz)
        {
            Dynamic = dynamic;
            Preset = preset;
            TargetHz = targetHz;
        }

        static bool DynamicEnabled(bool configured, Func<string, string> getEnv, bool failClosedOnInvalid = false)
        {
            string canonical = RuntimeSettings.Read(UnifiedPerformancePreset.CanonicalDynResEnabledEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(canonical))
                return RuntimeSettings.ParseFlag(canonical) == true;
            string raw = RuntimeSettings.Read(SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, getEnv);
            if (!string.IsNullOrEmpty(raw))
                return failClosedOnInvalid
                    ? RuntimeSettings.ParseFlag(raw) == true
                    : (RuntimeSettings.ParseFlag(raw) ?? configured);
            string alias = RuntimeSettings.Read(UnifiedPerformancePreset.DynResEnabledEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(alias))
                return failClosedOnInvalid
                    ? RuntimeSettings.ParseFlag(alias) == true
                    : (RuntimeSettings.ParseFlag(alias) ?? configured);
            return configured;
        }

        internal VrPerformanceConfig WithDynamic(bool configured, Func<string, string> getEnv)
        {
            bool enabled = DynamicEnabled(configured, getEnv, failClosedOnInvalid: true);
            return enabled == Dynamic.Enabled ? this : new VrPerformanceConfig(
                new SrpStereoDynamicResolutionConfig(enabled, Dynamic.MinScale, Dynamic.MaxScale,
                    Dynamic.ChangeDeadband, Dynamic.CooldownFrames), Preset, TargetHz);
        }

        internal static VrPerformanceConfig Resolve(bool dynamicResolution = false, float minScale = .7f,
            float maxScale = 1f, VrQualityPreset preset = VrQualityPreset.Off, float targetHz = 0,
            Func<string, string> getEnv = null)
        {
            float min = SrpStereoDynamicResolutionConfig.IsFinite(minScale)
                ? Math.Max(.5f, Math.Min(1f, minScale)) : .7f;
            float max = SrpStereoDynamicResolutionConfig.IsFinite(maxScale)
                ? Math.Max(.5f, Math.Min(1.5f, maxScale)) : 1f;
            var dynamic = new SrpStereoDynamicResolutionConfig(DynamicEnabled(dynamicResolution, getEnv),
                Math.Min(min, max), max);
            if (preset < VrQualityPreset.Off || preset > VrQualityPreset.Performance) preset = VrQualityPreset.Off;
            bool enabled = SrpStereoQualityPresetConfig.Resolve(preset != VrQualityPreset.Off, getEnv: getEnv).Enabled;
            if (!enabled) preset = VrQualityPreset.Off;
            else if (preset == VrQualityPreset.Off) preset = VrQualityPreset.Balanced;
            return new VrPerformanceConfig(dynamic, preset, ValidHz(targetHz) ? targetHz : 0);
        }

        internal static bool ValidHz(float hz)
        {
            return hz >= 45f && hz <= 240f;
        }

        internal float ResolveHz(float runtimeHz) => TargetHz > 0 ? TargetHz :
            ValidHz(runtimeHz) ? runtimeHz : SrpStereoQualityPresetConfig.DefaultTargetRefreshHz;
    }

    // Main thread, outside both eye scopes. Bind exactly one pipeline per VR
    // session. A swap restores the old asset and never enrolls its replacement.
    internal sealed class VrPerformancePresetHost : IDisposable
    {
        internal const int MaxDisplayTimeAutoHzWaitPairs = 12;
        internal const int AutoHzConfirmValidIntervals = 3;
        const float ImmediateAutoHzFloor = 59f;

        readonly VrPerformanceConfig config;
        readonly Func<object> pipeline;
        readonly Action<string> log;
        readonly bool explicitEyeTargets;
        readonly ISrpRenderScaleSink eyeScale;
        WeakReference asset;
        BuiltInQualityPresetAdapter builtIn;
        ISrpRenderScaleSink sink;
        SrpStereoDynamicResolutionAdapter scale;
        SrpStereoQualityPresetController controller;
        long previousDisplayTime;
        float detectedDisplayHz;
        int validDisplayIntervals;
        int displayTimeAutoHzWaitPairs;
        bool started, stopped;

        internal long PairSamples { get; private set; }
        internal bool Stopped => stopped;
        internal bool Dirty => (builtIn != null && builtIn.Dirty) || (scale != null && scale.Dirty);
        internal SrpStereoQualityPresetDiagnostics Quality => controller != null ? controller.ReadDiagnostics() : default;
        internal SrpStereoDynamicResolutionDiagnostics Scale => scale != null ? scale.ReadDiagnostics() : default;
        internal SrpStereoQualityRecommendation Recommendation => controller != null ? controller.GetRecommendation() : default;

        internal VrPerformancePresetHost(VrPerformanceConfig config, Func<object> pipeline, Action<string> log = null,
            bool explicitEyeTargets = false, ISrpRenderScaleSink eyeScale = null)
        {
            this.config = config;
            this.pipeline = pipeline;
            this.log = log;
            this.explicitEyeTargets = explicitEyeTargets || eyeScale != null;
            this.eyeScale = eyeScale;
        }

        // OpenXR exposes predicted display timestamps in ns through both managed
        // handoffs. Use the runtime interval only for auto-Hz, never as work time.
        internal void CompletedPair(float elapsedMs, float runtimeHz = 0, long displayTime = 0)
        {
            if (!config.Enabled || stopped) return;
            try
            {
                if (!started)
                {
                    bool hasDisplayTime = displayTime > 0;
                    long prior = previousDisplayTime;
                    previousDisplayTime = hasDisplayTime ? displayTime : 0;

                    if (prior > 0 && hasDisplayTime && displayTime > prior)
                    {
                        float candidateHz = (float)(1e9 / (displayTime - prior));
                        if (VrPerformanceConfig.ValidHz(candidateHz))
                        {
                            ++validDisplayIntervals;
                            if (candidateHz > detectedDisplayHz)
                                detectedDisplayHz = candidateHz;
                        }
                    }

                    if (!(elapsedMs > 0) || float.IsInfinity(elapsedMs)) return;

                    bool hasExplicitHz = config.TargetHz > 0 || VrPerformanceConfig.ValidHz(runtimeHz);
                    if (!hasExplicitHz && (hasDisplayTime || prior > 0))
                    {
                        if (validDisplayIntervals >= AutoHzConfirmValidIntervals &&
                            detectedDisplayHz >= ImmediateAutoHzFloor &&
                            VrPerformanceConfig.ValidHz(detectedDisplayHz))
                        {
                            runtimeHz = detectedDisplayHz;
                        }
                        else
                        {
                            ++displayTimeAutoHzWaitPairs;
                            if (displayTimeAutoHzWaitPairs < MaxDisplayTimeAutoHzWaitPairs) return;
                            if (VrPerformanceConfig.ValidHz(detectedDisplayHz))
                                runtimeHz = detectedDisplayHz;
                        }
                    }

                    if (!Start(config.ResolveHz(runtimeHz))) return;
                }

                object original = asset?.Target;
                if ((asset != null && original == null) || !ReferenceEquals(original, pipeline()))
                {
                    Stop("pipeline_changed");
                    return;
                }

                builtIn?.Observe();
                if (controller == null)
                {
                    if (elapsedMs > 0 && !float.IsInfinity(elapsedMs)) ++PairSamples;
                    return;
                }

                // Check even during deadband/cooldown. On an unexpected external edit,
                // relinquish ownership so the game's new value is preserved rather than overwritten.
                if (scale.HasBaseline && (!sink.TryReadScale(out float live) || live != scale.AppliedScale))
                {
                    scale.RelinquishOwnership();
                    Stop("scale_changed");
                    return;
                }
                if (!controller.RecordFrameTimeMs(elapsedMs)) return;
                ++PairSamples;
                var recommendation = controller.GetRecommendation();
                long failures = Scale.FailureCount;
                if (!scale.ApplyRecommendation(ref recommendation) && Scale.FailureCount != failures)
                    Stop("scale_write_failed");
            }
            catch (Exception error)
            {
                Stop(error.GetType().Name);
            }
        }

        bool Start(float hz)
        {
            started = true;
            if (pipeline == null) { Stop("pipeline_unavailable"); return false; }
            object current = pipeline();
            var kind = SrpPipelineClassifier.ClassifyAsset(current);
            if (kind == RenderPipelineKind.BuiltIn)
            {
                if (config.Preset != VrQualityPreset.Off)
                {
                    builtIn = new BuiltInQualityPresetAdapter();
                    builtIn.Apply(config.Preset);
                }
                if (eyeScale == null || !config.Dynamic.Enabled)
                {
                    if (builtIn == null) { Stop("builtin_no_scale"); return false; }
                    Log("start pipeline=BuiltIn");
                    return true;
                }
            }
            else if (kind == RenderPipelineKind.Universal || kind == RenderPipelineKind.HighDefinition)
                asset = new WeakReference(current);
            else
            {
                Stop("unsupported_pipeline");
                return false;
            }
            // Explicit targets never fall through to the desktop pipeline asset.
            if (explicitEyeTargets)
            {
                if (eyeScale == null || !config.Dynamic.Enabled) { Stop("explicit_eye_scale_unavailable"); return false; }
                sink = eyeScale;
            }
            else sink = new SrpRenderScaleSink(() => asset.Target);
            if (!sink.TryReadScale(out float initial)) { Stop("scale_unavailable"); return false; }

            var preset = config.Preset == VrQualityPreset.Performance ? SrpStereoQualityPreset.Performance :
                config.Preset == VrQualityPreset.Quality ? SrpStereoQualityPreset.Conservative : SrpStereoQualityPreset.Balanced;
            var bounds = config.Dynamic;
            // Require a full sustained interval after each eye-size change. Even a
            // short last step to a custom endpoint must reach the configured bound.
            if (explicitEyeTargets)
                bounds = new SrpStereoDynamicResolutionConfig(true, bounds.MinScale, bounds.MaxScale,
                    changeDeadband: 0, cooldownFrames: 60);
            if (!bounds.Enabled)
            {
                // Fixed presets only cap the game's scale. Do not raise an
                // already lower scale or change an out-of-range low baseline.
                float cap = preset == SrpStereoQualityPreset.Performance ? .85f :
                    preset == SrpStereoQualityPreset.Balanced ? .95f : 1f;
                if (initial < SrpStereoDynamicResolutionConfig.AbsoluteMinScale) { Stop("already_capped"); return false; }
                cap = Math.Min(initial, cap);
                bounds = new SrpStereoDynamicResolutionConfig(true, cap, cap);
            }
            // Completed-pair cadence includes runtime pacing. A frame delivered
            // exactly on the refresh boundary must not trigger a downstep.
            controller = new SrpStereoQualityPresetController(new SrpStereoQualityPresetConfig(
                true, preset, hz, bounds.MinScale, bounds.MaxScale,
                stepDownHysteresisFrames: explicitEyeTargets ? 60 : SrpStereoQualityPresetConfig.DefaultStepDownHysteresisFrames,
                overBudgetThresholdRatio: 1.08f, optimalThresholdRatio: .95f));
            scale = SrpStereoDynamicResolutionAdapter.CreateForSink(bounds, sink);
            Log("start pipeline=" + kind + " hz=" + hz.ToString("0.##", CultureInfo.InvariantCulture) +
                " min=" + bounds.MinScale.ToString("0.###", CultureInfo.InvariantCulture) +
                " max=" + bounds.MaxScale.ToString("0.###", CultureInfo.InvariantCulture));
            return true;
        }

        void Log(string status)
        {
            if (log == null) return;
            try { log("VR_PERFORMANCE " + status + " preset=" + config.Preset + " dynamic=" + config.Dynamic.Enabled); }
            catch (Exception) { }
        }

        void Stop(string reason)
        {
            bool first = !stopped;
            stopped = true;
            builtIn?.Dispose();
            scale?.Dispose();
            if (first && log != null)
                Log("stop reason=" + reason + " samples=" + PairSamples + " scaleChanges=" + Scale.ApplyCount +
                    " restorePending=" + Dirty);
        }

        public void Dispose() => Stop("shutdown");
    }
}
