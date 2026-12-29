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
            (VrQualityPreset)99, float.NaN,
            key => key == UnifiedPerformancePreset.CanonicalDynResEnabledEnvironmentKey ? null : "invalid");
        check(invalid.Dynamic.Enabled && invalid.Dynamic.MinScale == .7f && invalid.Dynamic.MaxScale == 1 &&
            invalid.Preset == VrQualityPreset.Off && invalid.ResolveHz(72) == 72,
            "Invalid legacy values fall back safely when canonical UGEVR_DYNAMIC_RESOLUTION is absent");

        foreach (string malformed in new[] { "invalid", "   ", "\t" })
        {
            Func<string, string> canonicalMalformedEnv = key =>
                key == UnifiedPerformancePreset.CanonicalDynResEnabledEnvironmentKey ? malformed :
                key == SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution ? "1" : null;
            var hostMalformed = VrPerformanceConfig.Resolve(true, getEnv: canonicalMalformedEnv);
            var adapterMalformed = SrpStereoDynamicResolutionConfig.Resolve(true, getEnv: canonicalMalformedEnv);
            check(!hostMalformed.Dynamic.Enabled && !adapterMalformed.Enabled,
                "Malformed canonical UGEVR_DYNAMIC_RESOLUTION='" + malformed + "' fails closed in VrPerformanceConfig and SrpStereoDynamicResolutionConfig");
        }
        var mixed = VrPerformanceConfig.Resolve(true, 1.1f, 1.25f, VrQualityPreset.Quality,
            getEnv: key => key == SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution ? "0" : null);
        check(!mixed.Dynamic.Enabled && mixed.Preset == VrQualityPreset.Quality && mixed.Dynamic.MinScale == 1,
            "Quality and dynamic resolution switches are independent");

        CheckTiming(check);
        CheckOwnership(check);
        CheckBuiltIn(check);
        CheckExplicitEyes(check, null);
        CheckExplicitEyes(check, new UniversalRenderPipelineAsset());
        CheckExplicitEyes(check, new HDRenderPipelineAsset());
        CheckEyeLifetime(check);
        CheckResolve(check);
        CheckOpenXrPairs(check);
    }

    static void CheckOpenXrPairs(Action<bool, string> check)
    {
        var options = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
        var allocator = new EyeAllocator();
        using var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release);
        using var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool);
        var submission = allocator.Create(new EyeTargetSize(1200, 900, "1", 4096));
        var left = submission.Eyes[0];
        var right = submission.Eyes[1];
        left.sRGB = right.sRGB = false;
        long time = 1000000000;
        host.CompletedPair(0, displayTime: time);
        for (int i = 0; i < 65; ++i)
        {
            host.CompletedPair(10, displayTime: time += 8333333);
            pool.BeginPair(1200, 900, 4096)?.ResolveTo(left, right);
        }
        check(Math.Abs(host.Quality.TargetRefreshHz - 120) < .01 && pool.Size.Width == 1140,
            "OpenXR uses display interval for the budget and completed-pair duration for pressure");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            host.CompletedPair(i < 340 ? 20 : 4, displayTime: time += 8333333);
            pool.BeginPair(1200, 900, 4096)?.ResolveTo(left, right);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        check(bytes == 0, "1,000 OpenXR feedback, selection and resolve ticks allocated " + bytes + " B");
        check(pool.Current == null && host.Quality.StepDownCount >= 6 && host.Quality.StepUpCount >= 6 &&
            allocator.Created == 7 && Graphics.Destination == right, "pooled OpenXR recovery to the original lease");
        host.Dispose();
        pool.Dispose();
        check(pool.BeginPair(1200, 900, 4096) == null && allocator.Released == 6 &&
            left.created && right.created, "retired pool never reallocates or destroys the submission pair");
        Graphics.Source = Graphics.Destination = null;

        using var replacement = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release);
        using var configured = new VrPerformancePresetHost(VrPerformanceConfig.Resolve(true, targetHz: 72,
            getEnv: NoEnv), () => null, eyeScale: replacement);
        configured.CompletedPair(0, displayTime: time);
        configured.CompletedPair(10, displayTime: time + 8333333);
        check(configured.Quality.TargetRefreshHz == 72, "explicit budget overrides the OpenXR display interval");

        CheckOpenXrAutoRefreshDetection(check);
    }

    static void CheckOpenXrAutoRefreshDetection(Action<bool, string> check)
    {
        var options = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
        var allocator = new EyeAllocator();

        // Pair 1 with positive elapsedMs and OpenXR displayTime must wait for the bounded
        // confirmation window (AutoHzConfirmValidIntervals) instead of locking onto 90 Hz on pair 1.
        string startLog = null;
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null,
            msg => { if (msg.Contains("VR_PERFORMANCE start")) startLog = msg; }, eyeScale: pool))
        {
            long t = 1_000_000_000L;
            host.CompletedPair(13.9f, displayTime: t);
            check(!host.Quality.Enabled && startLog == null,
                "OpenXR pair 1 with positive elapsedMs defers start until a displayTime interval exists");
            for (int i = 1; i < VrPerformancePresetHost.AutoHzConfirmValidIntervals; ++i)
            {
                host.CompletedPair(13.9f, displayTime: t += 13_888_889L);
                check(!host.Quality.Enabled && startLog == null,
                    "OpenXR auto-Hz collects confirmation intervals before locking refresh rate");
            }
            host.CompletedPair(13.9f, displayTime: t += 13_888_889L);
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 72f) < 0.05f &&
                startLog != null && startLog.Contains("hz=72"),
                "OpenXR resolves 72 Hz Steam Frame refresh rate after confirmation window");
        }

        // Dropped startup frame on a 120 Hz panel (60 Hz first delta, then 120 Hz) and
        // 120 -> 60 -> 120 startup jitter must lock onto 120 Hz, never 60 Hz.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 1_500_000_000L;
            host.CompletedPair(0f, displayTime: t);
            host.CompletedPair(16.7f, displayTime: t += 16_666_667L); // 60 Hz (2x dropped 120 Hz frame)
            check(!host.Quality.Enabled, "Single 60 Hz startup delta on 120 Hz panel defers commitment");
            host.CompletedPair(8.3f, displayTime: t += 8_333_333L);  // 120 Hz
            host.CompletedPair(8.3f, displayTime: t += 8_333_333L);  // 120 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 120f) < 0.1f,
                "60 -> 120 -> 120 startup converges to 120 Hz instead of locking 60 Hz");
        }
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 1_600_000_000L;
            host.CompletedPair(0f, displayTime: t);
            host.CompletedPair(8.3f, displayTime: t += 8_333_333L);  // 120 Hz
            host.CompletedPair(16.7f, displayTime: t += 16_666_667L); // 60 Hz dropped frame
            host.CompletedPair(8.3f, displayTime: t += 8_333_333L);  // 120 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 120f) < 0.1f,
                "120 -> 60 -> 120 startup commits to 120 Hz");
        }

        // Dropped startup frame on a 144 Hz panel (72 Hz first delta, then 144 Hz) and
        // 144 -> 72 -> 144 startup jitter must lock onto 144 Hz, never 72 Hz.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 1_700_000_000L;
            host.CompletedPair(0f, displayTime: t);
            host.CompletedPair(13.9f, displayTime: t += 13_888_889L); // 72 Hz (2x dropped 144 Hz frame)
            check(!host.Quality.Enabled, "Single 72 Hz startup delta on 144 Hz panel defers commitment");
            host.CompletedPair(6.9f, displayTime: t += 6_944_444L);   // 144 Hz
            host.CompletedPair(6.9f, displayTime: t += 6_944_444L);   // 144 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 144f) < 0.1f,
                "72 -> 144 -> 144 startup converges to 144 Hz instead of locking 72 Hz");
        }
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 1_800_000_000L;
            host.CompletedPair(0f, displayTime: t);
            host.CompletedPair(6.9f, displayTime: t += 6_944_444L);   // 144 Hz
            host.CompletedPair(13.9f, displayTime: t += 13_888_889L); // 72 Hz dropped frame
            host.CompletedPair(6.9f, displayTime: t += 6_944_444L);   // 144 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 144f) < 0.1f,
                "144 -> 72 -> 144 startup commits to 144 Hz");
        }

        // Dropped/slow startup frames on 72 Hz (36 Hz, 24 Hz < 45 Hz invalid) must defer
        // until healthy 72 Hz intervals arrive instead of locking onto 90 Hz.
        startLog = null;
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null,
            msg => { if (msg.Contains("VR_PERFORMANCE start")) startLog = msg; }, eyeScale: pool))
        {
            long t = 2_000_000_000L;
            host.CompletedPair(0f, displayTime: t);
            host.CompletedPair(28f, displayTime: t += 27_777_778L); // 36 Hz (2x 72 Hz period)
            host.CompletedPair(42f, displayTime: t += 41_666_667L); // 24 Hz (3x 72 Hz period)
            check(!host.Quality.Enabled && startLog == null,
                "OpenXR startup dropped frames (<45 Hz) defer auto-Hz start");
            for (int i = 0; i < VrPerformancePresetHost.AutoHzConfirmValidIntervals; ++i)
                host.CompletedPair(13.9f, displayTime: t += 13_888_889L); // 72 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 72f) < 0.05f &&
                startLog != null && startLog.Contains("hz=72"),
                "OpenXR resolves 72 Hz after initial dropped startup frames");
        }

        // Initial 3x slow frame on 144 Hz (48 Hz) defers and locks onto 144 Hz after healthy intervals.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 3_000_000_000L;
            host.CompletedPair(0f, displayTime: t);
            host.CompletedPair(21f, displayTime: t += 20_833_333L); // 48 Hz (3x 144 Hz period)
            check(!host.Quality.Enabled, "OpenXR sub-59 Hz first delta defers to confirm true panel refresh");
            host.CompletedPair(6.9f, displayTime: t += 6_944_444L); // 144 Hz
            host.CompletedPair(6.9f, displayTime: t += 6_944_444L); // 144 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 144f) < 0.1f,
                "OpenXR recovers 144 Hz after an initial 48 Hz 3x-period frame");
        }

        // Backwards/restarted timestamp recovers cleanly on subsequent positive deltas.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 1_000_000_000L;
            host.CompletedPair(14f, displayTime: 9_000_000_000L);
            host.CompletedPair(14f, displayTime: t); // epoch jump backwards
            check(!host.Quality.Enabled, "Backwards OpenXR timestamp re-anchors without locking 90 Hz");
            for (int i = 0; i < VrPerformancePresetHost.AutoHzConfirmValidIntervals; ++i)
                host.CompletedPair(13.9f, displayTime: t += 13_888_889L); // 72 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 72f) < 0.05f,
                "OpenXR resolves 72 Hz cleanly after timestamp epoch reset");
        }

        // Broken/frozen displayTime falls back to 90 Hz after bounded wait limit.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            const long frozen = 5_000_000_000L;
            host.CompletedPair(0f, displayTime: frozen);
            for (int i = 0; i < VrPerformancePresetHost.MaxDisplayTimeAutoHzWaitPairs - 1; ++i)
                host.CompletedPair(14f, displayTime: frozen);
            check(!host.Quality.Enabled, "Frozen OpenXR displayTime waits up to bounded pair limit");
            host.CompletedPair(14f, displayTime: frozen);
            check(host.Quality.Enabled && host.Quality.TargetRefreshHz == 90f && host.Quality.ValidSamples == 1,
                "Frozen OpenXR displayTime falls back to 90 Hz at bounded wait limit");
        }

        // Genuine 50 Hz displayTime stream settles at 50 Hz at the bounded wait limit.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            long t = 6_000_000_000L;
            host.CompletedPair(0f, displayTime: t);
            for (int i = 0; i < VrPerformancePresetHost.MaxDisplayTimeAutoHzWaitPairs; ++i)
                host.CompletedPair(19f, displayTime: t += 20_000_000L); // 50 Hz
            check(host.Quality.Enabled && Math.Abs(host.Quality.TargetRefreshHz - 50f) < 0.05f,
                "Genuine 50 Hz OpenXR stream locks onto 50 Hz at wait limit instead of 90 Hz");
        }

        // OpenVR (runtimeHz > 0, displayTime == 0) and explicit TargetHz > 0 still start immediately on pair 1.
        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var openVr = new VrPerformancePresetHost(options, () => null, eyeScale: pool))
        {
            openVr.CompletedPair(12.5f, runtimeHz: 80f, displayTime: 0);
            check(openVr.Quality.Enabled && openVr.Quality.TargetRefreshHz == 80f && openVr.Quality.ValidSamples == 1,
                "OpenVR with runtimeHz > 0 and displayTime == 0 still starts immediately on pair 1");
        }

        using (var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release))
        using (var explicitTarget = new VrPerformancePresetHost(
            VrPerformanceConfig.Resolve(true, targetHz: 72f, getEnv: NoEnv), () => null, eyeScale: pool))
        {
            explicitTarget.CompletedPair(13.9f, runtimeHz: 0f, displayTime: 7_000_000_000L);
            check(explicitTarget.Quality.Enabled && explicitTarget.Quality.TargetRefreshHz == 72f &&
                explicitTarget.Quality.ValidSamples == 1,
                "Explicit TargetHz > 0 still starts immediately on pair 1 even with displayTime > 0");
        }
    }

    sealed class EyeAllocator
    {
        internal int Created, Released;
        internal bool Fail;

        internal EyeTargetSet Create(EyeTargetSize size)
        {
            if (Fail) throw new InvalidOperationException("Simulated allocation failure");
            ++Created;
            RenderTexture Texture() => new RenderTexture { width = size.Width, height = size.Height, sRGB = true };
            var set = new EyeTargetSet { Opaque = Texture() };
            for (int i = 0; i < 2; ++i) set.Eyes[i] = Texture();
            return set;
        }

        internal void Release(EyeTargetSet set)
        {
            if (!set.Eyes[0].created || !set.Eyes[1].created) throw new Exception("Double release");
            set.Eyes[0].created = set.Eyes[1].created = false;
            ++Released;
        }
    }

    static void CheckExplicitEyes(Action<bool, string> check, object pipeline)
    {
        var options = VrPerformanceConfig.Resolve(true, getEnv: NoEnv);
        var basis = new EyeTargetSize(3002, 2202, "0.5", 4096);
        var allocator = new EyeAllocator();
        using var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release);
        using var host = new VrPerformancePresetHost(options, () => pipeline, eyeScale: pool);
        pool.BeginPair(basis, 4096);
        for (int i = 0; i < 59; ++i) host.CompletedPair(25);
        check(pool.Current == null && !host.Dirty && host.Scale.ApplyCount == 0,
            "Short pressure streak leaves the configured pair alone");
        host.CompletedPair(25);
        check(pool.Current == null && host.Dirty && host.Scale.ApplyCount == 1,
            "A recommendation alone cannot switch either eye");
        pool.BeginPair(basis, 4096);
        var first = pool.Current;
        check(first != null && first.Eyes[0].width == 1426 && first.Eyes[1].width == 1426 &&
            first.Eyes[0].height == 1046 && first.Eyes[1].height == 1046 && pool.Size.Scale == "0.5",
            "Both eyes switch together to even dimensions derived from the launch scale");
        for (int i = 0; i < 59; ++i)
        {
            host.CompletedPair(25);
            pool.BeginPair(basis, 4096);
        }
        check(pool.Current == first && host.Scale.ApplyCount == 1, "No second resize inside the cooldown");
        int lowWidth = 0, lowHeight = 0;
        NoAllocations.OnCurrentThread(check, 1000, i =>
        {
            host.CompletedPair(i < 300 ? 25 : 4);
            pool.BeginPair(basis, 4096);
            if (i == 299) { lowWidth = pool.Size.Width; lowHeight = pool.Size.Height; }
        });
        check(allocator.Created == 6 && allocator.Released == 0,
            "Scale changes reuse the existing eye targets");
        check(lowWidth == 1052 && lowHeight == 772 && pool.Current == null && pool.Size == basis &&
            host.Quality.StepDownCount >= 6 && host.Quality.StepUpCount >= 6,
            "Sustained pressure reaches floor, headroom recovers original odd-sized pair exactly");
        for (int i = 0; i < 200; ++i) host.CompletedPair(11);
        long changes = host.Scale.ApplyCount;
        for (int i = 0; i < 200; ++i) host.CompletedPair(i % 2 == 0 ? 13 : 9);
        check(host.Scale.ApplyCount == changes, "Noise around the target budget does not oscillate");
        for (int i = 0; i < 120; ++i) host.CompletedPair(25);
        pool.BeginPair(basis, 4096);
        var prior = pool.Current;
        if (pipeline is UniversalRenderPipelineAsset urp)
            check(urp.Scale == 1.19f && urp.Writes == 0, "URP desktop asset untouched");
        if (pipeline is HDRenderPipelineAsset hd)
            check(hd.renderScale == 1.23f, "HDRP desktop asset untouched");
        pipeline = new UniversalRenderPipelineAsset();
        host.CompletedPair(25);
        check(prior != null && prior == pool.Current && !host.Dirty, "Pipeline change stages a safe restore");
        pool.BeginPair(basis, 4096);
        check(pool.Current == null && pool.Size == basis, "Pipeline change restores configured resolution");
        pool.Dispose();
        check(allocator.Created == allocator.Released && !prior.Eyes[0].created && !prior.Eyes[1].created,
            "Shutdown releases every private pair once");
    }

    static void CheckEyeLifetime(Action<bool, string> check)
    {
        var options = VrPerformanceConfig.Resolve(true, .73f, .91f, getEnv: NoEnv);
        var basis = new EyeTargetSize(4095, 3001, "1", 4096);
        var allocator = new EyeAllocator();
        using var pool = new DynamicEyeTargets(options.Dynamic, 16, allocator.Create, allocator.Release);
        using var host = new VrPerformancePresetHost(options, () => null, eyeScale: pool);
        host.CompletedPair(11);
        pool.BeginPair(basis, 4096);
        var old = pool.Current;
        check(allocator.Created == 1 && pool.Size.Width == 3726, "Large configuration allocates only its current step");
        for (int i = 0; i < 300; ++i) host.CompletedPair(30);
        allocator.Fail = true;
        bool failed = false;
        try { pool.BeginPair(basis, 4096); }
        catch (InvalidOperationException) { failed = true; }
        check(failed && pool.Current == old && old.Eyes[1].created, "Failed step never commits half a pair");
        allocator.Fail = false;
        pool.BeginPair(basis, 4096);
        check(pool.Size.Width == 2990 && !old.Eyes[0].created && allocator.Released == 1,
            "Custom minimum and transactional retirement of the old step");
        var replacement = new EyeTargetSize(4001, 3201, "1", 4096);
        pool.BeginPair(replacement, 4096);
        check(pool.Size.Width == 2922 && pool.Size.RecommendedHeight == 3201 && allocator.Released == 2,
            "A new recommendation rebases dimensions without compounding scale");
        host.Dispose();
        pool.BeginPair(replacement, 4096);
        check(pool.Current == null && pool.Size == replacement && allocator.Created == allocator.Released,
            "Disable restores the new exact base outside the dynamic ceiling");
        var off = VrPerformanceConfig.Resolve(getEnv: NoEnv);
        using var disabled = new VrPerformancePresetHost(off, () => null, eyeScale: pool);
        for (int i = 0; i < 500; ++i) disabled.CompletedPair(25);
        check(pool.TryReadScale(out float requested) && requested == 1 && !disabled.Dirty,
            "Disabled dynamic resolution never requests a smaller pair");

        var small = new EyeTargetSize(3000, 2000, "auto", 4096);
        var adaptive = VrPerformanceConfig.Resolve(true, maxScale: 1.1f, getEnv: NoEnv);
        var partial = new EyeAllocator();
        using var warmup = new DynamicEyeTargets(adaptive.Dynamic, 16, size =>
        {
            partial.Fail = partial.Created == 2;
            return partial.Create(size);
        }, partial.Release);
        failed = false;
        try { warmup.BeginPair(small, 4096); }
        catch (InvalidOperationException) { failed = true; }
        check(failed && warmup.Current == null && partial.Created == 2 && partial.Released == 2,
            "Failed pool warmup releases every successfully allocated set");

        using var supersample = new DynamicEyeTargets(adaptive.Dynamic, 16, allocator.Create, allocator.Release);
        using var up = new VrPerformancePresetHost(adaptive, () => null, eyeScale: supersample);
        for (int i = 0; i < 180; ++i) up.CompletedPair(5);
        supersample.BeginPair(small, 4096);
        check(supersample.Size.Width == 1540 && supersample.Size.Height == 1026 &&
            supersample.Size.Scale == "auto", "Supersampling multiplies the capped base and respects the upper bound");
        up.Dispose();
        supersample.BeginPair(small, 4096);
        check(supersample.Size == small && small.Height == 933, "Restoring auto preserves the original truncation");
    }

    static void CheckResolve(Action<bool, string> check)
    {
        var allocator = new EyeAllocator();
        var basis = allocator.Create(new EyeTargetSize(1400, 1200, "1", 4096));
        var render = allocator.Create(new EyeTargetSize(1400, 1200, "0.7", 4096));
        var previous = RenderTexture.active;
        bool write = GL.sRGBWrite;
        int calls = 0;
        try
        {
            GL.sRGBWrite = false;
            Graphics.OnBlit = (source, dest, scale, offset) =>
            {
                check(source == render.Eyes[calls] && dest == basis.Eyes[calls] && GL.sRGBWrite &&
                    scale.x == 1 && scale.y == 1 && offset.x == 0 && offset.y == 0,
                    "Full-frame resolve preserves eye index, color space and OpenVR UV convention");
                RenderTexture.active = dest;
                ++calls;
            };
            basis.ResolveTo(basis);
            check(calls == 0, "No blit at native size");
            render.ResolveTo(basis);
            check(calls == 2 && RenderTexture.active == previous && !GL.sRGBWrite, "Resolve restores render state");
            Graphics.OnBlit = (source, dest, scale, offset) =>
            {
                RenderTexture.active = dest;
                if (dest == basis.Eyes[1]) throw new InvalidOperationException();
            };
            bool failed = false;
            try { render.ResolveTo(basis); }
            catch (InvalidOperationException) { failed = true; }
            check(failed && RenderTexture.active == previous && !GL.sRGBWrite, "Right blit failure aborts submission and restores state");
        }
        finally
        {
            Graphics.OnBlit = null;
            Graphics.Source = Graphics.Destination = null;
            RenderTexture.active = previous;
            GL.sRGBWrite = write;
        }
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
        NoAllocations.OnCurrentThread(check, 1000, i =>
        {
            host.CompletedPair(tracker.RecordCompletedPairMs(tick += i < 300 ? 2000 : 400));
            if (i == 299) low = asset.Scale;
        });
        check(low == .7f && asset.Scale == 1 && host.Quality.StepDownCount > 0 &&
            host.Quality.StepUpCount > 0 && host.Quality.ValidSamples == 1220 && host.Scale.ApplyCount == asset.Writes,
            "Slow pairs reach configured floor and fast pairs recover to ceiling");

        using (var coordinator = SrpCoordinatorRuntimeHost.CreateForUnity(new SrpCoordinatorConfig(true, false, false, false,
            enableQualityPresetController: true, enableFoveationPolicyAdapter: true)))
        {
            coordinator.PerformancePresets = host;
            coordinator.TryRecordStereoFrameTimeMs(20, out var work);
            check(coordinator.TryReadDiagnostics(out var d) && d.PerformancePairSamples == 1220 &&
                d.RenderScaleChanges == asset.Writes && d.LastRecommendedRenderScale == asset.Scale &&
                SrpCoordinatorDiagnostics.FormatLine(d).Contains("performancePairs=1220"), "Live coordinator diagnostics");
            check(work.Headroom == SrpStereoHeadroomState.OverBudget &&
                coordinator.CurrentFoveationDecision.LastHeadroom == work.Headroom &&
                coordinator.QualityPresetController.ReadDiagnostics().ValidSamples == 1 &&
                host.Quality.ValidSamples == 1220, "Active work and completed-pair timing stay independent");
            check(d.LastHeadroomState == SrpStereoHeadroomState.Optimal && coordinator.LastHeadroomState == d.LastHeadroomState &&
                coordinator.LastRecommendedRenderScale == d.LastRecommendedRenderScale &&
                coordinator.LastRecommendedMaxMsaaSamples == d.LastRecommendedMaxMsaaSamples &&
                coordinator.LastQualityPreset == d.LastQualityPreset, "Live quality agrees with the cadence snapshot");
            host.Dispose();
            check(coordinator.TryReadDiagnostics(out d) && d.LastHeadroomState == work.Headroom &&
                coordinator.LastHeadroomState == work.Headroom, "Stopped scale control no longer masks the active policy");
        }
        check(!host.Dirty, "Coordinator shutdown restores scale");

        var hdrp = new HDRenderPipelineAsset();
        using (var xr = new VrPerformancePresetHost(dynamic, () => hdrp))
        {
            long t = 1000000000L;
            xr.CompletedPair(0, displayTime: t);
            for (int i = 0; i < VrPerformancePresetHost.AutoHzConfirmValidIntervals; ++i)
                xr.CompletedPair(8, displayTime: t += 8333333L);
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
            var combined = VrPerformanceConfig.Resolve(true, preset: VrQualityPreset.Performance, getEnv: NoEnv);
            var allocator = new EyeAllocator();
            using (var pool = new DynamicEyeTargets(combined.Dynamic, 16, allocator.Create, allocator.Release))
            using (var host = new VrPerformancePresetHost(combined, () => null, eyeScale: pool))
            {
                var size = new EyeTargetSize(1000, 1000, "1", 4096);
                for (int i = 0; i < 60; ++i) host.CompletedPair(25);
                pool.BeginPair(size, 4096);
                check(pool.Size.Width == 850 && QualitySettings.antiAliasing == 0 && host.Scale.SkippedCooldownCount == 1,
                    "Quality caps coexist with explicit eyes and cooldown blocks an early downstep");
                host.CompletedPair(25);
                pool.BeginPair(size, 4096);
                check(pool.Size.Width == 800, "Deferred step applies when cooldown expires");
            }
            check(High() && allocator.Created == allocator.Released, "Combined shutdown restores caps and releases eyes");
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
