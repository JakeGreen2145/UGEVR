using System;
using Ugevr;

static class SrpStereoQualityPresetControllerChecks
{
    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_QUALITY_PRESET=1 enables it
        var defaultCfg = SrpStereoQualityPresetConfig.Resolve(false, getEnv: _ => null);
        check(!defaultCfg.Enabled &&
              defaultCfg.InitialPreset == SrpStereoQualityPreset.Balanced &&
              Math.Abs(defaultCfg.TargetRefreshHz - 90f) < 1e-5f,
            "SrpStereoQualityPresetConfig defaults to disabled Balanced @ 90 Hz");

        var envOnCfg = SrpStereoQualityPresetConfig.Resolve(
            false,
            initialPreset: SrpStereoQualityPreset.Balanced,
            targetRefreshHz: 90f,
            stepDownHysteresisFrames: 10,
            stepUpHysteresisFrames: 20,
            getEnv: k => k == SrpStereoQualityPresetConfig.EnvEnableQualityPreset ? "1" : null);
        check(envOnCfg.Enabled && envOnCfg.StepDownHysteresisFrames == 10 && envOnCfg.StepUpHysteresisFrames == 20,
            "UGEVR_SRP_QUALITY_PRESET=1 enables SrpStereoQualityPresetConfig");

        check(SrpStereoQualityPresetController.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when disabled");
        var unityCtrl = SrpStereoQualityPresetController.CreateForUnity(envOnCfg);
        check(unityCtrl != null && unityCtrl.Enabled,
            "CreateForUnity returns enabled controller when UGEVR_SRP_QUALITY_PRESET=1");

        // 2. Disabled controller allocates 0 B across 1,200 frames
        var disabledCtrl = new SrpStereoQualityPresetController(SrpStereoQualityPresetConfig.Disabled);
        long beforeDis = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (disabledCtrl.RecordFrameTimeMs(12.0f))
                throw new InvalidOperationException("Disabled quality controller must return false");
            var rec = disabledCtrl.GetRecommendation();
            if (rec.Enabled || rec.Headroom != SrpStereoHeadroomState.Disabled)
                throw new InvalidOperationException("Disabled quality controller must report Disabled");
        }
        long afterDis = GC.GetAllocatedBytesForCurrentThread();
        check(afterDis == beforeDis && disabledCtrl.ReadDiagnostics().ValidSamples == 0,
            "Disabled SrpStereoQualityPresetController allocates 0 B across 1,200 frames, got " + (afterDis - beforeDis));

        // 3. 1,200 steady-state frames: 0 B allocated
        var ctrl = new SrpStereoQualityPresetController(envOnCfg);
        check(ctrl.RecordFrameTimeMs(9.0f), "Warm first sample");
        long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (!ctrl.RecordFrameTimeMs(9.0f))
                throw new InvalidOperationException("Steady-state sample rejected");
            var rec = ctrl.GetRecommendation();
            if (!rec.Enabled)
                throw new InvalidOperationException("Expected enabled recommendation");
        }
        long afterSteady = GC.GetAllocatedBytesForCurrentThread();
        check(afterSteady == beforeSteady && ctrl.ReadDiagnostics().ValidSamples == 1201,
            "Expected 0 B allocated across 1,200 steady-state frames, got " + (afterSteady - beforeSteady));

        // 4. Sustained over-budget step-down hysteresis (90 Hz => 11.11 ms budget, >92% = >10.22 ms)
        ctrl.Reset();
        float initialScale = ctrl.GetRecommendation().RenderScale;
        check(Math.Abs(initialScale - 1.0f) < 1e-5f, "Reset restores Balanced base scale 1.0");
        for (int i = 0; i < 9; ++i)
            ctrl.RecordFrameTimeMs(12.0f);
        check(Math.Abs(ctrl.GetRecommendation().RenderScale - 1.0f) < 1e-5f &&
              ctrl.GetRecommendation().Headroom == SrpStereoHeadroomState.OverBudget &&
              ctrl.ReadDiagnostics().StepDownCount == 0,
            "Over-budget frames below hysteresis threshold do not prematurely step down");

        ctrl.RecordFrameTimeMs(12.0f); // 10th consecutive over-budget frame -> step down!
        check(Math.Abs(ctrl.GetRecommendation().RenderScale - 0.95f) < 1e-5f &&
              ctrl.ReadDiagnostics().StepDownCount == 1,
            "10th consecutive over-budget frame steps RenderScale down from 1.0 to 0.95");

        // 5. Sustained headroom step-up recovery (<=72% of 11.11 ms = <=8.0 ms)
        // Feed enough low frames for EMA to settle below 8.0 ms and satisfy 20-frame hysteresis
        for (int i = 0; i < 40; ++i)
            ctrl.RecordFrameTimeMs(5.0f);
        check(ctrl.GetRecommendation().Headroom == SrpStereoHeadroomState.Optimal &&
              ctrl.GetRecommendation().RenderScale >= 1.0f - 1e-5f &&
              ctrl.ReadDiagnostics().StepUpCount >= 1,
            "Sustained optimal headroom steps RenderScale back up smoothly");

        // 6. Oscillating frame times around deadband (Pressured) never oscillate RenderScale
        ctrl.Reset();
        for (int i = 0; i < 200; ++i)
            ctrl.RecordFrameTimeMs((i & 1) == 0 ? 8.5f : 9.8f); // oscillates around ~9.15 ms (Pressured deadband)
        check(ctrl.GetRecommendation().Headroom == SrpStereoHeadroomState.Pressured &&
              Math.Abs(ctrl.GetRecommendation().RenderScale - 1.0f) < 1e-5f &&
              ctrl.ReadDiagnostics().StepDownCount == 0 &&
              ctrl.ReadDiagnostics().StepUpCount == 0,
            "Oscillating frame times in deadband stay Pressured with zero scale oscillation");

        // 7. NaN / Inf / <=0 frame-time rejection without corrupting EMA state
        float emaBeforeBad = ctrl.ReadDiagnostics().EmaFrameTimeMs;
        long validBeforeBad = ctrl.ReadDiagnostics().ValidSamples;
        check(!ctrl.RecordFrameTimeMs(float.NaN) &&
              !ctrl.RecordFrameTimeMs(float.PositiveInfinity) &&
              !ctrl.RecordFrameTimeMs(float.NegativeInfinity) &&
              !ctrl.RecordFrameTimeMs(0f) &&
              !ctrl.RecordFrameTimeMs(-5f),
            "NaN, Infinity, zero, and negative frame times are rejected");
        var diagAfterBad = ctrl.ReadDiagnostics();
        check(Math.Abs(diagAfterBad.EmaFrameTimeMs - emaBeforeBad) < 1e-6f &&
              diagAfterBad.ValidSamples == validBeforeBad &&
              diagAfterBad.RejectedSamples == 5,
            "Rejected frame times leave EMA untouched and increment RejectedSamples");

        // 8. Preset switching & undefined enum rejection
        check(!ctrl.SetPreset((SrpStereoQualityPreset)99) &&
              ctrl.ActivePreset == SrpStereoQualityPreset.Balanced,
            "Undefined SrpStereoQualityPreset enum value is rejected fail-closed");

        check(ctrl.SetPreset(SrpStereoQualityPreset.Performance),
            "Switching to Performance preset succeeds");
        var perfRec = ctrl.GetRecommendation();
        var expectedPerfMask = SrpPostFxSafetyMask.DefaultVrComfort | SrpPostFxSafetyMask.FilmGrain | SrpPostFxSafetyMask.Bloom;
        check(perfRec.Preset == SrpStereoQualityPreset.Performance &&
              Math.Abs(perfRec.RenderScale - 0.85f) < 1e-5f &&
              perfRec.MaxMsaaSamples == 2 &&
              perfRec.PostFxMask == expectedPerfMask,
            "Performance preset recommends 0.85 scale, 2x MSAA max, and full PostFx comfort+perf mask");

        check(ctrl.SetPreset(SrpStereoQualityPreset.Conservative),
            "Switching to Conservative preset succeeds");
        var consRec = ctrl.GetRecommendation();
        check(consRec.Preset == SrpStereoQualityPreset.Conservative &&
              Math.Abs(consRec.RenderScale - 1.0f) < 1e-5f &&
              consRec.MaxMsaaSamples == 4 &&
              consRec.PostFxMask == SrpPostFxSafetyMask.DefaultVrComfort &&
              ctrl.ReadDiagnostics().PresetChanges == 2,
            "Conservative preset recommends 1.0 scale, 4x MSAA max, DefaultVrComfort mask, and counts 2 preset changes");

        // 9. FormatDiagnostic & Reset()
        string diagLine = ctrl.ReadDiagnostics().FormatDiagnostic();
        check(diagLine.IndexOf("SRP_QUALITY_PRESET enabled=true", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("preset=Conservative", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("rejected=5", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("presetChanges=2", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic includes expected structured fields");

        ctrl.Reset();
        var resetDiag = ctrl.ReadDiagnostics();
        check(resetDiag.ActivePreset == SrpStereoQualityPreset.Balanced &&
              resetDiag.ValidSamples == 0 &&
              resetDiag.RejectedSamples == 0 &&
              resetDiag.PresetChanges == 0 &&
              Math.Abs(resetDiag.EmaFrameTimeMs) < 1e-6f &&
              Math.Abs(resetDiag.CurrentRenderScale - 1.0f) < 1e-5f,
            "Reset() restores initial preset, scale, and zeroes all counters");
    }
}
