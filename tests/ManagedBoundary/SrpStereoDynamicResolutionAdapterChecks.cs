using System;
using Ugevr;

static class SrpStereoDynamicResolutionAdapterChecks
{
    sealed class MockRenderScaleSink : ISrpRenderScaleSink
    {
        public bool Available = true;
        public float Scale = 1.0f;
        public bool FailNextRead;
        public bool ThrowNextRead;
        public bool FailNextWrite;
        public bool ThrowNextWrite;
        public bool MutateBeforeThrow;
        public int ReadCalls;
        public int WriteCalls;

        public bool IsAvailable => Available;

        public bool TryReadScale(out float scale)
        {
            ++ReadCalls;
            if (ThrowNextRead)
            {
                ThrowNextRead = false;
                throw new InvalidOperationException("Simulated sink read throw");
            }
            if (FailNextRead)
            {
                FailNextRead = false;
                scale = 0f;
                return false;
            }
            scale = Scale;
            return true;
        }

        public bool TryWriteScale(float scale)
        {
            ++WriteCalls;
            if (ThrowNextWrite)
            {
                ThrowNextWrite = false;
                if (MutateBeforeThrow)
                {
                    MutateBeforeThrow = false;
                    Scale = scale;
                }
                throw new InvalidOperationException("Simulated sink write throw");
            }
            if (FailNextWrite)
            {
                FailNextWrite = false;
                return false;
            }
            Scale = scale;
            return true;
        }
    }

    sealed class FakeUrpPipelineAsset
    {
        public float renderScale { get; set; } = 1.0f;
    }

    sealed class RetryUrpPipelineAsset
    {
        float scale = 1.25f;
        public bool ThrowNextWrite = false;
        public bool IgnoreWrite = false;
        public float MaximumScale = float.MaxValue;
        public int SuccessfulWrites;

        public float renderScale
        {
            get => scale;
            set
            {
                if (ThrowNextWrite)
                {
                    ThrowNextWrite = false;
                    throw new InvalidOperationException("Simulated tracked asset restore failure");
                }
                if (IgnoreWrite) return;
                scale = Math.Min(value, MaximumScale);
                ++SuccessfulWrites;
            }
        }
    }

    sealed class FakeUnsupportedPipelineAsset
    {
        public int msaaSampleCount = 4;
    }

    static SrpStereoQualityRecommendation MakeRec(float renderScale, bool enabled = true)
    {
        return new SrpStereoQualityRecommendation(
            enabled,
            SrpStereoQualityPreset.Balanced,
            SrpStereoHeadroomState.Pressured,
            renderScale,
            SrpPostFxSafetyMask.None,
            4,
            11.11f,
            10.0f);
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_DYNAMIC_RESOLUTION=1 enables it
        var defaultCfg = SrpStereoDynamicResolutionConfig.Resolve(false, getEnv: _ => null);
        check(!defaultCfg.Enabled &&
              Math.Abs(defaultCfg.MinScale - 0.5f) < 1e-5f &&
              Math.Abs(defaultCfg.MaxScale - 1.5f) < 1e-5f &&
              Math.Abs(defaultCfg.ChangeDeadband - 0.02f) < 1e-5f &&
              defaultCfg.CooldownFrames == 15,
            "SrpStereoDynamicResolutionConfig defaults to disabled with [0.5, 1.5], deadband=0.02, cooldown=15");

        var envOnCfg = SrpStereoDynamicResolutionConfig.Resolve(
            false,
            minScale: 0.6f,
            maxScale: 1.2f,
            changeDeadband: 0.02f,
            cooldownFrames: 3,
            getEnv: k => k == SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution ? "1" : null);
        check(envOnCfg.Enabled &&
              Math.Abs(envOnCfg.MinScale - 0.6f) < 1e-5f &&
              Math.Abs(envOnCfg.MaxScale - 1.2f) < 1e-5f &&
              envOnCfg.CooldownFrames == 3,
            "UGEVR_SRP_DYNAMIC_RESOLUTION=1 enables config with bounded parameters");

        // Clamping out-of-range config bounds to [0.5, 1.5]
        var clampedCfg = new SrpStereoDynamicResolutionConfig(true, minScale: 0.1f, maxScale: 4.0f, changeDeadband: 0.02f, cooldownFrames: 2);
        check(Math.Abs(clampedCfg.MinScale - 0.5f) < 1e-5f &&
              Math.Abs(clampedCfg.MaxScale - 1.5f) < 1e-5f,
            "Config clamps MinScale/MaxScale strictly to [0.5, 1.5]");

        var sink = new MockRenderScaleSink();
        check(SrpStereoDynamicResolutionAdapter.CreateForUnity(defaultCfg) == null &&
              SrpStereoDynamicResolutionAdapter.CreateForSink(defaultCfg, sink) == null &&
              SrpStereoDynamicResolutionAdapter.CreateForSink(envOnCfg, null) == null,
            "Factory methods return null when disabled or sink is null");

        // 2. Disabled adapter allocates 0 B and makes 0 sink calls across 1,200 ticks
        var disabledAdapter = new SrpStereoDynamicResolutionAdapter(SrpStereoDynamicResolutionConfig.Disabled, sink);
        var rec085 = MakeRec(0.85f);
        long beforeDisabled = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (disabledAdapter.ApplyRecommendation(ref rec085))
                throw new InvalidOperationException("Disabled adapter must return false");
        }
        long afterDisabled = GC.GetAllocatedBytesForCurrentThread();
        check(afterDisabled == beforeDisabled && sink.ReadCalls == 0 && sink.WriteCalls == 0,
            "Disabled SrpStereoDynamicResolutionAdapter allocates 0 B and makes 0 sink calls across 1,200 ticks, got " + (afterDisabled - beforeDisabled));

        // 3. Steady-state 1,200 ticks: 0 B alloc, deadband suppression, zero redundant writes
        sink = new MockRenderScaleSink { Scale = 1.0f };
        using (var adapter = SrpStereoDynamicResolutionAdapter.CreateForSink(envOnCfg, sink))
        {
            var rec100 = MakeRec(1.0f);
            check(adapter.ApplyRecommendation(ref rec100) &&
                  adapter.HasBaseline &&
                  Math.Abs(adapter.BaselineScale - 1.0f) < 1e-5f &&
                  !adapter.Dirty &&
                  sink.ReadCalls == 1 &&
                  sink.WriteCalls == 0,
                "Recommendation matching baseline within deadband captures baseline without mutating sink");

            var rec099 = MakeRec(0.99f); // delta=0.01 < deadband=0.02
            long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1200; ++i)
            {
                if (!adapter.ApplyRecommendation(ref rec099))
                    throw new InvalidOperationException("Within-deadband steady-state tick must return true");
            }
            long afterSteady = GC.GetAllocatedBytesForCurrentThread();
            var steadyDiag = adapter.ReadDiagnostics();
            check(afterSteady == beforeSteady &&
                  sink.WriteCalls == 0 &&
                  steadyDiag.SkippedDeadbandCount == 1201 &&
                  steadyDiag.ApplyCount == 0,
                "1,200 steady-state within-deadband ticks allocate 0 B and make 0 sink writes, got " + (afterSteady - beforeSteady));

            // 4. Step-down applies immediately, then cooldown (3 frames) suppresses rapid thrashing
            check(adapter.ApplyRecommendation(ref rec085) &&
                  Math.Abs(sink.Scale - 0.85f) < 1e-5f &&
                  Math.Abs(adapter.AppliedScale - 0.85f) < 1e-5f &&
                  adapter.Dirty &&
                  sink.WriteCalls == 1,
                "Step-down outside deadband writes 0.85 to sink");

            var rec075 = MakeRec(0.75f);
            // Frames 1 and 2 after apply are blocked by CooldownFrames=3
            check(!adapter.ApplyRecommendation(ref rec075) &&
                  !adapter.ApplyRecommendation(ref rec075) &&
                  Math.Abs(sink.Scale - 0.85f) < 1e-5f &&
                  adapter.ReadDiagnostics().SkippedCooldownCount == 2 &&
                  sink.WriteCalls == 1,
                "Cooldown suppresses scale changes for first 2 frames after apply");

            // Frame 3 after apply: cooldown elapsed -> 0.75 applies!
            check(adapter.ApplyRecommendation(ref rec075) &&
                  Math.Abs(sink.Scale - 0.75f) < 1e-5f &&
                  Math.Abs(adapter.AppliedScale - 0.75f) < 1e-5f &&
                  sink.WriteCalls == 2,
                "After cooldown elapses, step-down to 0.75 applies cleanly");

            // Clamping extreme recommendations to [MinScale=0.6, MaxScale=1.2]
            for (int i = 0; i < 2; ++i) adapter.ApplyRecommendation(ref rec075); // advance cooldown via deadband
            var recTooLow = MakeRec(0.25f);
            check(adapter.ApplyRecommendation(ref recTooLow) &&
                  Math.Abs(sink.Scale - 0.6f) < 1e-5f,
                "Recommendation below MinScale clamps strictly to 0.6");

            for (int i = 0; i < 2; ++i) adapter.ApplyRecommendation(ref recTooLow);
            var recTooHigh = MakeRec(2.5f);
            check(adapter.ApplyRecommendation(ref recTooHigh) &&
                  Math.Abs(sink.Scale - 1.2f) < 1e-5f,
                "Recommendation above MaxScale clamps strictly to 1.2");

            // 5. Sink failure & throw retry + mutate-then-throw baseline retention
            for (int i = 0; i < 2; ++i) adapter.ApplyRecommendation(ref recTooHigh);
            var rec090 = MakeRec(0.90f);
            sink.FailNextWrite = true;
            check(!adapter.ApplyRecommendation(ref rec090) &&
                  Math.Abs(adapter.AppliedScale - 1.2f) < 1e-5f &&
                  adapter.ReadDiagnostics().FailureCount == 1,
                "Sink write returning false fails closed without updating AppliedScale");

            // Immediate retry succeeds without waiting for cooldown
            check(adapter.ApplyRecommendation(ref rec090) &&
                  Math.Abs(sink.Scale - 0.90f) < 1e-5f &&
                  Math.Abs(adapter.AppliedScale - 0.90f) < 1e-5f,
                "Immediate retry after sink failure applies 0.90 cleanly");

            for (int i = 0; i < 2; ++i) adapter.ApplyRecommendation(ref rec090);
            var rec080 = MakeRec(0.80f);
            sink.ThrowNextWrite = true;
            sink.MutateBeforeThrow = true;
            check(!adapter.ApplyRecommendation(ref rec080) &&
                  Math.Abs(sink.Scale - 0.80f) < 1e-5f &&
                  adapter.Dirty &&
                  adapter.ReadDiagnostics().FailureCount == 2,
                "Mutate-then-throw sink failure preserves Dirty=true and baseline for restore");

            // 6. Failed Restore() retains baseline & Dirty=true; subsequent Restore() retries and restores exact baseline
            sink.FailNextWrite = true;
            check(!adapter.Restore() &&
                  adapter.Dirty &&
                  !adapter.Restored &&
                  Math.Abs(adapter.BaselineScale - 1.0f) < 1e-5f,
                "Failed Restore() retains baseline and Dirty=true for retry");

            sink.ThrowNextWrite = true;
            check(!adapter.Restore() &&
                  adapter.Dirty &&
                  !adapter.Restored,
                "Throwing Restore() retains baseline and Dirty=true for retry");

            check(adapter.Restore() &&
                  !adapter.Dirty &&
                  adapter.Restored &&
                  Math.Abs(sink.Scale - 1.0f) < 1e-5f &&
                  Math.Abs(adapter.AppliedScale - 1.0f) < 1e-5f,
                "Retryable Restore() restores exact baseline scale 1.0");
        }

        // 7. Reject invalid inputs (NaN / Inf / <=0 / disabled recommendation) and unavailable sink
        sink = new MockRenderScaleSink { Scale = 1.0f };
        using (var adapter = SrpStereoDynamicResolutionAdapter.CreateForSink(envOnCfg, sink))
        {
            var nanRec = MakeRec(float.NaN);
            var infRec = MakeRec(float.PositiveInfinity);
            var zeroRec = MakeRec(0f);
            var disRec = MakeRec(0.8f, enabled: false);
            check(!adapter.ApplyRecommendation(ref nanRec) &&
                  !adapter.ApplyRecommendation(ref infRec) &&
                  !adapter.ApplyRecommendation(ref zeroRec) &&
                  !adapter.ApplyRecommendation(ref disRec) &&
                  sink.WriteCalls == 0 &&
                  adapter.ReadDiagnostics().FailureCount == 4,
                "Non-finite, <=0, and disabled recommendations fail closed with 0 writes");

            sink.Available = false;
            check(!adapter.ApplyRecommendation(ref rec085) &&
                  !adapter.HasBaseline &&
                  sink.ReadCalls == 0,
                "Unavailable sink fails closed before reading baseline");
        }

        // 8. Production SrpRenderScaleSink with fake URP asset (including >1.5 baseline exact restore & 0 B steady state)
        var fakeUrp = new FakeUrpPipelineAsset { renderScale = 1.75f };
        object activeAsset = fakeUrp;
        Func<object> assetProvider = () => activeAsset;
        var prodCfg = new SrpStereoDynamicResolutionConfig(true, minScale: 0.5f, maxScale: 1.5f, changeDeadband: 0.02f, cooldownFrames: 2);
        using (var prodAdapter = SrpStereoDynamicResolutionAdapter.CreateForUnity(prodCfg, assetProvider))
        {
            check(prodAdapter != null, "CreateForUnity created production dynamic resolution adapter");
            var rec080 = MakeRec(0.80f);
            check(prodAdapter.ApplyRecommendation(ref rec080) &&
                  Math.Abs(prodAdapter.BaselineScale - 1.75f) < 1e-5f &&
                  Math.Abs(fakeUrp.renderScale - 0.80f) < 1e-5f &&
                  prodAdapter.Dirty,
                "Production SrpRenderScaleSink captures 1.75 baseline and applies 0.80 to URP renderScale");

            // 1,200 steady-state ticks on production DynamicMethod sink -> 0 B alloc
            long beforeProd = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1200; ++i)
            {
                if (!prodAdapter.ApplyRecommendation(ref rec080))
                    throw new InvalidOperationException("Production steady-state tick failed at " + i);
            }
            long afterProd = GC.GetAllocatedBytesForCurrentThread();
            check(afterProd == beforeProd,
                "Production SrpRenderScaleSink allocates 0 B across 1,200 steady-state ticks, got " + (afterProd - beforeProd));

            // Dispose restores exact original 1.75 baseline (even though >1.5 max clamp)
            prodAdapter.Dispose();
            var diag = prodAdapter.ReadDiagnostics();
            check(prodAdapter.Disposed &&
                  !prodAdapter.Dirty &&
                  prodAdapter.Restored &&
                  Math.Abs(fakeUrp.renderScale - 1.75f) < 1e-5f &&
                  diag.FormatDiagnostic().Contains("SRP_DYNAMIC_RES enabled=true") &&
                  diag.FormatDiagnostic().Contains("restored=true"),
                "Dispose() restores exact original URP baseline renderScale (1.75) and formats diagnostics");

            // Post-dispose ApplyRecommendation fails closed with 0 B
            long beforePost = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; ++i)
            {
                if (prodAdapter.ApplyRecommendation(ref rec080))
                    throw new InvalidOperationException("Disposed adapter must return false");
            }
            long afterPost = GC.GetAllocatedBytesForCurrentThread();
            check(afterPost == beforePost,
                "Post-dispose ApplyRecommendation allocates 0 B, got " + (afterPost - beforePost));
        }

        // Unsupported pipeline asset fails closed cleanly
        activeAsset = new FakeUnsupportedPipelineAsset();
        var unsupportedSink = new SrpRenderScaleSink(assetProvider);
        float readVal;
        check(!unsupportedSink.IsAvailable &&
              !unsupportedSink.TryReadScale(out readVal) &&
              !unsupportedSink.TryWriteScale(0.8f),
            "Unsupported pipeline asset without renderScale fails closed cleanly");

        // 9. Two-asset pipeline-swap regressions:
        //    (a) Swap asset A -> asset B before Restore()/Dispose(): A is restored to A's baseline,
        //        B remains completely untouched, and Dirty clears cleanly.
        var assetA = new FakeUrpPipelineAsset { renderScale = 1.25f };
        var assetB = new FakeUrpPipelineAsset { renderScale = 1.00f };
        object swappedAsset = assetA;
        Func<object> swappedProvider = () => swappedAsset;
        var swapCfg = new SrpStereoDynamicResolutionConfig(true, minScale: 0.5f, maxScale: 1.5f, changeDeadband: 0.02f, cooldownFrames: 0);
        using (var swapAdapter = SrpStereoDynamicResolutionAdapter.CreateForUnity(swapCfg, swappedProvider))
        {
            var rec080 = MakeRec(0.80f);
            check(swapAdapter.ApplyRecommendation(ref rec080) &&
                  Math.Abs(assetA.renderScale - 0.80f) < 1e-5f &&
                  Math.Abs(assetB.renderScale - 1.00f) < 1e-5f &&
                  swapAdapter.Dirty,
                "Two-asset swap test modified asset A to 0.80");

            // Game swaps active URP pipeline from asset A to asset B before teardown
            swappedAsset = assetB;
            check(swapAdapter.Restore() &&
                  !swapAdapter.Dirty &&
                  swapAdapter.Restored &&
                  Math.Abs(assetA.renderScale - 1.25f) < 1e-5f &&
                  Math.Abs(assetB.renderScale - 1.00f) < 1e-5f,
                "Restore() after A->B pipeline swap restores asset A to 1.25 and leaves asset B completely untouched at 1.00");
        }

        var retryAsset = new RetryUrpPipelineAsset();
        var nextAsset = new FakeUrpPipelineAsset { renderScale = 1.10f };
        object retryActiveAsset = retryAsset;
        using (var adapter = SrpStereoDynamicResolutionAdapter.CreateForUnity(swapCfg, () => retryActiveAsset))
        {
            var rec080 = MakeRec(0.80f);
            check(adapter.ApplyRecommendation(ref rec080), "Apply to original tracked asset before restore retry");
            retryActiveAsset = nextAsset;
            retryAsset.ThrowNextWrite = true;
            check(!adapter.Restore() && adapter.HasBaseline && adapter.Dirty && !adapter.Restored &&
                  retryAsset.renderScale == 0.80f && nextAsset.renderScale == 1.10f,
                "Failed tracked restore retains original custody and leaves replacement untouched");
            retryAsset.IgnoreWrite = true;
            check(!adapter.Restore() && adapter.HasBaseline && adapter.Dirty &&
                  retryAsset.renderScale == 0.80f && nextAsset.renderScale == 1.10f,
                "Silent no-op leaves tracked restore retryable");
            retryAsset.IgnoreWrite = false;
            retryAsset.MaximumScale = 1.15f;
            check(!adapter.Restore() && adapter.BaselineScale == 1.25f && adapter.Dirty &&
                  retryAsset.renderScale == 1.15f && nextAsset.renderScale == 1.10f,
                "Clamped readback retains exact original baseline and ownership");
            retryAsset.MaximumScale = float.MaxValue;
            check(adapter.Restore() && !adapter.HasBaseline && !adapter.Dirty && !adapter.HasAppliedScale &&
                  retryAsset.renderScale == 1.25f && nextAsset.renderScale == 1.10f,
                "Successful retry restores original and clears tracked baseline");
            check(adapter.Restore() && retryAsset.SuccessfulWrites == 3 && nextAsset.renderScale == 1.10f,
                "Repeated restore writes neither asset");
            check(adapter.ApplyRecommendation(ref rec080) && adapter.BaselineScale == 1.10f &&
                  nextAsset.renderScale == 0.80f,
                "Reapply after restore captures and modifies the replacement asset");
            check(adapter.Restore() && retryAsset.renderScale == 1.25f && nextAsset.renderScale == 1.10f &&
                  !adapter.HasBaseline && !adapter.Dirty,
                "Replacement restores to its own baseline");
        }

        using (var adapter = SrpStereoDynamicResolutionAdapter.CreateForUnity(swapCfg, () => retryActiveAsset))
        {
            var unchanged = MakeRec(1.10f);
            check(adapter.ApplyRecommendation(ref unchanged) && adapter.HasBaseline && !adapter.Dirty &&
                  adapter.Restore() && !adapter.HasBaseline && !adapter.HasAppliedScale,
                "Restoring a clean tracked baseline releases custody without a write");
        }

        //    (b) Swap asset A -> asset B mid-stream before next ApplyRecommendation():
        //        restores asset A first, captures asset B's baseline, applies to B, and Dispose() restores B only.
        assetA.renderScale = 1.30f;
        assetB.renderScale = 1.10f;
        swappedAsset = assetA;
        using (var midSwapAdapter = SrpStereoDynamicResolutionAdapter.CreateForUnity(swapCfg, swappedProvider))
        {
            var rec080 = MakeRec(0.80f);
            var rec075 = MakeRec(0.75f);
            check(midSwapAdapter.ApplyRecommendation(ref rec080) &&
                  Math.Abs(assetA.renderScale - 0.80f) < 1e-5f,
                "Mid-stream swap test modified asset A to 0.80");

            swappedAsset = assetB;
            check(midSwapAdapter.ApplyRecommendation(ref rec075) &&
                  Math.Abs(assetA.renderScale - 1.30f) < 1e-5f &&
                  Math.Abs(assetB.renderScale - 0.75f) < 1e-5f &&
                  Math.Abs(midSwapAdapter.BaselineScale - 1.10f) < 1e-5f,
                "ApplyRecommendation() after A->B swap restores asset A to 1.30 and applies 0.75 to asset B with baseline 1.10");

            midSwapAdapter.Dispose();
            check(!midSwapAdapter.Dirty &&
                  midSwapAdapter.Restored &&
                  Math.Abs(assetA.renderScale - 1.30f) < 1e-5f &&
                  Math.Abs(assetB.renderScale - 1.10f) < 1e-5f,
                "Dispose() after mid-stream swap restores asset B to 1.10 while asset A remains at 1.30");
        }

        //    (c) Swap asset A -> null (Built-in / unavailable) before Dispose():
        //        asset A is still restored even though active pipeline asset is now null.
        assetA.renderScale = 1.20f;
        swappedAsset = assetA;
        using (var nullSwapAdapter = SrpStereoDynamicResolutionAdapter.CreateForUnity(swapCfg, swappedProvider))
        {
            var rec070 = MakeRec(0.70f);
            check(nullSwapAdapter.ApplyRecommendation(ref rec070) &&
                  Math.Abs(assetA.renderScale - 0.70f) < 1e-5f,
                "Null-swap test modified asset A to 0.70");

            swappedAsset = null;
            nullSwapAdapter.Dispose();
            check(!nullSwapAdapter.Dirty &&
                  nullSwapAdapter.Restored &&
                  Math.Abs(assetA.renderScale - 1.20f) < 1e-5f,
                "Dispose() after A->null pipeline swap still restores asset A to 1.20");
        }
    }
}
