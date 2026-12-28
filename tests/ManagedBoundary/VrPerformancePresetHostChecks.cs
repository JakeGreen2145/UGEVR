using System;
using UnityEngine;
using Ugevr;

static class VrPerformancePresetHostChecks
{
    sealed class UniversalRenderPipelineAsset
    {
        internal float Scale = 1.19f;
        internal bool ThrowAfterWrite;
        internal int Writes;
        public float renderScale
        {
            get => Scale;
            set
            {
                Scale = value;
                ++Writes;
                if (!ThrowAfterWrite) return;
                ThrowAfterWrite = false;
                throw new InvalidOperationException("Simulated SRP mutation failure");
            }
        }
    }

    sealed class HDRenderPipelineAsset { public float renderScale = 1.23f; }

    static string NoEnv(string key) => null;

    public static void Run(Action<bool, string> check)
    {
        var defaults = VrPerformanceConfig.Resolve(getEnv: NoEnv);
        check(!defaults.Enabled && defaults.Preset == VrQualityPreset.Off && defaults.Dynamic.MinScale == .7f &&
            defaults.Dynamic.MaxScale == 1 && defaults.TargetHz == 0 && defaults.ResolveHz(120) == 120 &&
            defaults.ResolveHz(float.NaN) == 90, "Performance defaults off, auto refresh with 90 Hz fallback");
        int probes = 0;
        using (var off = new VrPerformancePresetHost(defaults, () => { ++probes; return null; }))
        {
            off.CompletedPair(22);
            check(probes == 0 && !off.Dirty && off.Quality.ValidSamples == 0, "Off skips all performance work");
        }

        var forced = VrPerformanceConfig.Resolve(false, .1f, 2, targetHz: 144,
            getEnv: key => key == SrpStereoQualityPresetConfig.EnvEnableQualityPreset ? "yes" :
                key == SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution ? "1" : null);
        check(forced.Dynamic.Enabled && forced.Preset == VrQualityPreset.Balanced &&
            forced.Dynamic.MinScale == .5f && forced.Dynamic.MaxScale == 1.5f && forced.ResolveHz(72) == 144,
            "Environment opt-in, outer limits and explicit target");
        var disabled = VrPerformanceConfig.Resolve(true, 2, .1f, VrQualityPreset.Performance, 500, key => "false");
        check(!disabled.Enabled && disabled.Dynamic.MinScale == .5f && disabled.Dynamic.MaxScale == .5f &&
            disabled.ResolveHz(0) == 90, "Force-off and inverted bounds respect the ceiling");
        var invalid = VrPerformanceConfig.Resolve(true, float.NaN, float.PositiveInfinity,
            (VrQualityPreset)99, float.NaN, key => "invalid");
        check(invalid.Dynamic.Enabled && invalid.Dynamic.MinScale == .7f && invalid.Dynamic.MaxScale == 1 &&
            invalid.Preset == VrQualityPreset.Off && invalid.ResolveHz(72) == 72, "Invalid values fall back safely");
        var mixed = VrPerformanceConfig.Resolve(true, 1.1f, 1.25f, VrQualityPreset.Quality,
            getEnv: key => key == SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution ? "0" : null);
        check(!mixed.Dynamic.Enabled && mixed.Preset == VrQualityPreset.Quality && mixed.Dynamic.MinScale == 1,
            "Quality and dynamic resolution switches are independent");

        CheckTiming(check);
        CheckOwnership(check);
        CheckBuiltIn(check);
    }

    static void CheckTiming(Action<bool, string> check)
    {
        var dynamic = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
        var asset = new UniversalRenderPipelineAsset { Scale = 1f };
        var tracker = new FrameTimeTracker(tickFrequency: 90000);
        long tick = 1000;
        using var host = new VrPerformancePresetHost(dynamic, () => asset);
        host.CompletedPair(tracker.RecordCompletedPairMs(tick), 90);
        check(host.Quality.ValidSamples == 0 && asset.Writes == 0, "First pair anchors the clock");
        for (int i = 0; i < 200; ++i) host.CompletedPair(tracker.RecordCompletedPairMs(tick += 1000), 90);
        check(host.Quality.ValidSamples == 200 && asset.Writes == 0, "Paced pairs at budget hold scale");
        tracker.ResetVrPairClock();
        host.CompletedPair(tracker.RecordCompletedPairMs(tick += 900000));
        check(host.Quality.ValidSamples == 200, "No sample across clock reset");
        for (int i = 0; i < 20; ++i) host.CompletedPair(tracker.RecordCompletedPairMs(tick += 2000));
        check(asset.Writes == 0, "Brief pressure is absorbed by hysteresis");

        float low = 1;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            host.CompletedPair(tracker.RecordCompletedPairMs(tick += i < 300 ? 2000 : 400));
            if (i == 299) low = asset.Scale;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        check(allocated == 0, "1,000 timed feedback ticks allocated " + allocated + " B");
        check(low == .7f && asset.Scale == 1 && host.Quality.StepDownCount > 0 &&
            host.Quality.StepUpCount > 0 && host.Quality.ValidSamples == 1220 && host.Scale.ApplyCount == asset.Writes,
            "Slow pairs reach configured floor and fast pairs recover to ceiling");

        using (var coordinator = SrpCoordinatorRuntimeHost.CreateForUnity(new SrpCoordinatorConfig(true, false, false, false)))
        {
            coordinator.PerformancePresets = host;
            check(coordinator.TryReadDiagnostics(out var d) && d.PerformancePairSamples == 1220 &&
                d.RenderScaleChanges == asset.Writes && d.LastRecommendedRenderScale == asset.Scale &&
                SrpCoordinatorDiagnostics.FormatLine(d).Contains("performancePairs=1220"), "Live coordinator diagnostics");
        }
        check(!host.Dirty, "Coordinator shutdown restores scale");

        var hdrp = new HDRenderPipelineAsset();
        using (var xr = new VrPerformancePresetHost(dynamic, () => hdrp))
        {
            xr.CompletedPair(0, displayTime: 1000000000);
            xr.CompletedPair(8, displayTime: 1008333333);
            check(Math.Abs(xr.Quality.TargetRefreshHz - 120) < .01 && hdrp.renderScale == 1,
                "OpenXR display timestamps resolve auto Hz on supported HDRP assets");
        }
        check(hdrp.renderScale == 1.23f, "HDRP baseline restored exactly");
    }

    static void CheckOwnership(Action<bool, string> check)
    {
        var options = VrPerformanceConfig.Resolve(preset: VrQualityPreset.Performance, getEnv: NoEnv);
        var a = new UniversalRenderPipelineAsset();
        var b = new UniversalRenderPipelineAsset();
        object current = a;
        using (var host = new VrPerformancePresetHost(options, () => current))
        {
            for (int i = 0; i < 200; ++i) host.CompletedPair(30);
            check(a.Scale == .85f && a.Writes == 1 && host.Dirty, "Fixed preset stays fixed under pressure");
            current = b;
            for (int i = 0; i < 200; ++i) host.CompletedPair(30);
            check(a.Scale == 1.19f && b.Writes == 0 && !host.Dirty, "Swap restores A and never adopts B");
        }
        using (var host = new VrPerformancePresetHost(options, () => a))
        {
            host.CompletedPair(11);
            a.Scale = .81f;
            host.CompletedPair(11);
            check(a.Scale == .81f && !host.Dirty, "Unexpected SRP change relinquishes ownership and preserves game edit");
            a.Scale = .77f;
            host.CompletedPair(11);
        }
        check(a.Scale == .77f, "Relinquished SRP asset stays untouched");
        a.Scale = 1.0f;
        using (var host = new VrPerformancePresetHost(options, () => a, explicitEyeTargets: true))
        {
            host.CompletedPair(30);
            check(a.Scale == 1.0f && !host.Dirty, "Explicit eye target URP route refuses asset renderScale mutation");
        }
        var hdrp = new HDRenderPipelineAsset { renderScale = 1.23f };
        using (var host = new VrPerformancePresetHost(options, () => hdrp, explicitEyeTargets: true))
        {
            host.CompletedPair(30);
            check(hdrp.renderScale == 1.23f && !host.Dirty, "Explicit eye target HDRP route refuses asset renderScale mutation");
        }
        a.Scale = .77f;
        using (var host = new VrPerformancePresetHost(options, () => a))
        {
            host.CompletedPair(11);
            check(a.Scale == .77f && !host.Dirty, "Fixed preset never increases a lower scale");
        }
        a.Scale = .86f;
        using (var host = new VrPerformancePresetHost(options, () => a))
        {
            host.CompletedPair(11);
            check(a.Scale == .85f, "Deadband cannot leave a scale above the configured cap");
        }
        check(a.Scale == .86f, "Small change restores exactly");

        b.ThrowAfterWrite = true;
        using (var host = new VrPerformancePresetHost(options, () => b))
        {
            host.CompletedPair(10);
            check(b.Writes == 2 && b.Scale == 1.19f && !host.Dirty, "SRP mutate-then-throw rolled back immediately");
        }
        using (var host = new VrPerformancePresetHost(options, () => b))
        {
            host.CompletedPair(10);
            b.ThrowAfterWrite = true;
            host.Dispose();
            check(host.Dirty, "Failed restore retains custody");
            host.Dispose();
            check(!host.Dirty && b.Scale == 1.19f, "Failed restore is retryable");
        }
    }

    static void CheckBuiltIn(Action<bool, string> check)
    {
        int cascades = QualitySettings.shadowCascades, aa = QualitySettings.antiAliasing;
        var shadows = QualitySettings.shadows;
        bool particles = QualitySettings.softParticles, probes = QualitySettings.realtimeReflectionProbes;
        try
        {
            SetHigh();
            var dynamic = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
            using (var host = new VrPerformancePresetHost(dynamic, () => null))
            {
                host.CompletedPair(22);
                check(!host.Dirty && High(), "Dynamic resolution alone never mutates Built-in");
            }
            using (var quality = new BuiltInQualityPresetAdapter())
            {
                quality.Apply(VrQualityPreset.Quality);
                check(QualitySettings.antiAliasing == 4 && QualitySettings.shadowCascades == 4 &&
                    QualitySettings.softParticles, "Quality only caps MSAA at four");
            }
            check(High(), "Quality baseline restored");
            var balanced = VrPerformanceConfig.Resolve(preset: VrQualityPreset.Balanced, getEnv: NoEnv);
            object pipeline = null;
            using (var host = new VrPerformancePresetHost(balanced, () => pipeline))
            {
                host.CompletedPair(11);
                check(QualitySettings.shadowCascades == 2 && QualitySettings.antiAliasing == 2 &&
                    !QualitySettings.softParticles && QualitySettings.shadows == ShadowQuality.All &&
                    QualitySettings.realtimeReflectionProbes, "Balanced preserves shadow mode and probes");
                pipeline = new UniversalRenderPipelineAsset();
                host.CompletedPair(11);
                check(High() && !host.Dirty, "Switching away from Built-in restores every owned setting");
            }

            var options = VrPerformanceConfig.Resolve(preset: VrQualityPreset.Performance, getEnv: NoEnv);
            using (var host = new VrPerformancePresetHost(options, () => null))
            {
                host.CompletedPair(11);
                check(QualitySettings.shadowCascades == 2 && QualitySettings.antiAliasing == 0 &&
                    !QualitySettings.softParticles && QualitySettings.shadows == ShadowQuality.HardOnly &&
                    !QualitySettings.realtimeReflectionProbes, "Performance caps all five settings");
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; ++i) host.CompletedPair(11);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                check(allocated == 0 && host.PairSamples == 1001, "Built-in sampled 1,000 pairs with 0 B allocated");
                QualitySettings.shadowCascades = 0;
                QualitySettings.antiAliasing = 2;
                QualitySettings.shadows = ShadowQuality.Disable;
                QualitySettings.softParticles = true;
                host.CompletedPair(11);
                QualitySettings.softParticles = false;
                host.CompletedPair(11);
            }
            check(QualitySettings.shadowCascades == 0 && QualitySettings.antiAliasing == 2 &&
                QualitySettings.shadows == ShadowQuality.Disable && !QualitySettings.softParticles &&
                QualitySettings.realtimeReflectionProbes, "Per-field yield survives a value changing back, owned probes restored");
            QualitySettings.antiAliasing = 0;
            QualitySettings.realtimeReflectionProbes = false;
            using (var host = new VrPerformancePresetHost(options, () => null))
            {
                host.CompletedPair(11);
                check(!host.Dirty && QualitySettings.shadows == ShadowQuality.Disable &&
                    QualitySettings.shadowCascades == 0, "Performance never upgrades disabled effects");
            }

            SetHigh();
            QualitySettings.ThrowAfterProbesWrite = true;
            using (var host = new VrPerformancePresetHost(options, () => null))
            {
                host.CompletedPair(11);
                check(High() && !QualitySettings.ThrowAfterProbesWrite && !host.Dirty,
                    "Last setter mutating then throwing rolls back the whole transaction");
            }
            using (var host = new VrPerformancePresetHost(options, () => null)) host.CompletedPair(11);
            check(High(), "Performance restores exact baseline on disposal");
        }
        finally
        {
            QualitySettings.ThrowAfterProbesWrite = false;
            QualitySettings.shadowCascades = cascades;
            QualitySettings.antiAliasing = aa;
            QualitySettings.shadows = shadows;
            QualitySettings.softParticles = particles;
            QualitySettings.realtimeReflectionProbes = probes;
        }
    }

    static void SetHigh()
    {
        QualitySettings.shadowCascades = 4;
        QualitySettings.antiAliasing = 8;
        QualitySettings.shadows = ShadowQuality.All;
        QualitySettings.softParticles = QualitySettings.realtimeReflectionProbes = true;
    }

    static bool High() => QualitySettings.shadowCascades == 4 && QualitySettings.antiAliasing == 8 &&
        QualitySettings.shadows == ShadowQuality.All && QualitySettings.softParticles && QualitySettings.realtimeReflectionProbes;
}
