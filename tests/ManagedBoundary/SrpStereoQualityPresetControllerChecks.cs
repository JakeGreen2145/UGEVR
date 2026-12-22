using System;
using UnityEngine;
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

        // 10. Scale-floor MSAA reduction is latched by hysteresis: crossing OverBudget <-> Pressured
        //     repeatedly keeps MaxMsaaSamples stable at 2 until sustained Optimal recovery restores 4.
        var floorCfg = new SrpStereoQualityPresetConfig(
            enabled: true,
            initialPreset: SrpStereoQualityPreset.Balanced,
            targetRefreshHz: 90f,
            minRenderScale: 0.90f,
            maxRenderScale: 1.00f,
            scaleStep: 0.05f,
            emaAlpha: 0.50f,
            stepDownHysteresisFrames: 5,
            stepUpHysteresisFrames: 10);
        var floorCtrl = new SrpStereoQualityPresetController(floorCfg);

        // Step scale 1.00 -> 0.95 (5 frames) -> 0.90 floor (5 frames); MSAA still 4 until next sustained over-budget window
        for (int i = 0; i < 10; ++i)
            floorCtrl.RecordFrameTimeMs(12.0f);
        check(Math.Abs(floorCtrl.GetRecommendation().RenderScale - 0.90f) < 1e-5f &&
              floorCtrl.GetRecommendation().MaxMsaaSamples == 4,
            "Reaching scale floor does not immediately drop MSAA cap before another hysteresis window");

        // 5 more consecutive over-budget frames at scale floor -> MSAA cap latches from 4 -> 2
        for (int i = 0; i < 5; ++i)
            floorCtrl.RecordFrameTimeMs(12.0f);
        check(floorCtrl.GetRecommendation().MaxMsaaSamples == 2,
            "Sustained over-budget at scale floor latches MaxMsaaSamples from 4 down to 2");

        // Repeatedly cross OverBudget (>10.22 ms) <-> Pressured (8.0..10.22 ms): MSAA cap MUST stay 2 on every frame!
        int seenPressured = 0;
        int seenOverBudget = 0;
        bool msaaToggled = false;
        for (int cycle = 0; cycle < 15; ++cycle)
        {
            // Push EMA into Pressured (~9.2 ms)
            for (int k = 0; k < 2; ++k)
            {
                floorCtrl.RecordFrameTimeMs(8.8f);
                var rec = floorCtrl.GetRecommendation();
                if (rec.Headroom == SrpStereoHeadroomState.Pressured) ++seenPressured;
                if (rec.MaxMsaaSamples != 2) msaaToggled = true;
            }
            // Push EMA back into OverBudget (~10.8 ms)
            for (int k = 0; k < 2; ++k)
            {
                floorCtrl.RecordFrameTimeMs(11.6f);
                var rec = floorCtrl.GetRecommendation();
                if (rec.Headroom == SrpStereoHeadroomState.OverBudget) ++seenOverBudget;
                if (rec.MaxMsaaSamples != 2) msaaToggled = true;
            }
        }
        check(seenPressured > 0 && seenOverBudget > 0 && !msaaToggled && floorCtrl.GetRecommendation().MaxMsaaSamples == 2,
            "Crossing OverBudget <-> Pressured repeatedly at scale floor keeps MaxMsaaSamples latched at 2 (pressured=" +
            seenPressured + " overBudget=" + seenOverBudget + ")");

        // Sustained Optimal recovery restores MaxMsaaSamples back to 4
        for (int i = 0; i < 20; ++i)
            floorCtrl.RecordFrameTimeMs(5.0f);
        check(floorCtrl.GetRecommendation().Headroom == SrpStereoHeadroomState.Optimal &&
              floorCtrl.GetRecommendation().MaxMsaaSamples == 4,
            "Sustained Optimal headroom recovers MaxMsaaSamples back from 2 to 4");

        // 11. SrpCoordinatorRuntimeHost opt-in wiring, 0 B disabled & steady-state,
        //     preset switch, post-Dispose()/TripFault() fail-closed reset & refusal,
        //     and SrpCoordinatorDiagnostics + FormatLine formatting.
        var hostDefaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(!hostDefaultCfg.EnableQualityPresetController,
            "SrpCoordinatorConfig defaults EnableQualityPresetController to false");

        var hostEnvOnCfg = SrpCoordinatorConfig.Resolve(
            true,
            false,
            false,
            false,
            k => k == SrpCoordinatorConfig.EnvEnableQualityPreset ? "1" : null);
        check(hostEnvOnCfg.EnableQualityPresetController,
            "UGEVR_SRP_QUALITY_PRESET=1 enables SrpCoordinatorConfig.EnableQualityPresetController");

        using (var unityOff = SrpCoordinatorRuntimeHost.CreateForUnity(hostDefaultCfg))
        using (var unityOn = SrpCoordinatorRuntimeHost.CreateForUnity(hostEnvOnCfg))
        {
            check(unityOff != null && unityOff.QualityPresetController == null &&
                  unityOn != null && unityOn.QualityPresetController != null && unityOn.QualityPresetController.Enabled,
                "CreateForUnity leaves QualityPresetController null when disabled and wires it when enabled");
        }

        var targets = new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            CameraType = typeof(Camera)
        };
        var cam = new Camera { enabled = true };
        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0.0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(0.032, 1.6, 0.0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

        // 11a. Disabled host: QualityPresetController == null, 0 B across 1,200 calls
        using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(hostDefaultCfg, targets))
        {
            SrpStereoQualityRecommendation offRec;
            check(hostOff.QualityPresetController == null &&
                  !hostOff.TrySetQualityPreset(SrpStereoQualityPreset.Performance) &&
                  !hostOff.TryRecordStereoFrameTimeMs(9.0f, out offRec) &&
                  hostOff.LastHeadroomState == SrpStereoHeadroomState.Disabled,
                "Disabled host refuses TrySetQualityPreset and TryRecordStereoFrameTimeMs");

            long beforeHostOff = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1200; ++i)
            {
                if (hostOff.TryRecordStereoFrameTimeMs(9.0f, out offRec))
                    throw new InvalidOperationException("Disabled quality-preset host must return false");
            }
            long afterHostOff = GC.GetAllocatedBytesForCurrentThread();
            check(afterHostOff == beforeHostOff,
                "Disabled quality-preset host allocates 0 B across 1,200 calls, got " + (afterHostOff - beforeHostOff));
        }

        // 11b. Enabled host: 1,200 steady-state 0 B frame-time records, preset switch, diagnostics + FormatLine
        var hostCtrl = new SrpStereoQualityPresetController(envOnCfg);
        using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(
            hostEnvOnCfg, targets, qualityPresetController: hostCtrl))
        {
            SrpStereoQualityRecommendation rec;
            check(hostOn.TryRecordStereoFrameTimeMs(7.0f, out rec) &&
                  rec.Enabled &&
                  rec.Headroom == SrpStereoHeadroomState.Optimal,
                "Enabled host records stereo frame time cleanly");

            long beforeHostSteady = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1200; ++i)
            {
                if (!hostOn.TryRecordStereoFrameTimeMs(7.0f, out rec) || !rec.Enabled)
                    throw new InvalidOperationException("Expected steady-state frame-time record to succeed");
            }
            long afterHostSteady = GC.GetAllocatedBytesForCurrentThread();
            check(afterHostSteady == beforeHostSteady && hostCtrl.ReadDiagnostics().ValidSamples == 1201,
                "Expected 0 B allocated across 1,200 host TryRecordStereoFrameTimeMs calls, got " + (afterHostSteady - beforeHostSteady));

            check(!hostOn.TrySetQualityPreset((SrpStereoQualityPreset)99) &&
                  hostOn.TrySetQualityPreset(SrpStereoQualityPreset.Performance) &&
                  hostOn.LastQualityPreset == SrpStereoQualityPreset.Performance &&
                  Math.Abs(hostOn.LastRecommendedRenderScale - 0.85f) < 1e-5f &&
                  hostOn.LastRecommendedMaxMsaaSamples == 2,
                "Host TrySetQualityPreset switches to Performance and rejects undefined enum");

            SrpCoordinatorDiagnostics hDiag;
            check(hostOn.TryReadDiagnostics(out hDiag) &&
                  hDiag.LastQualityPreset == SrpStereoQualityPreset.Performance &&
                  hDiag.LastHeadroomState == SrpStereoHeadroomState.Optimal &&
                  Math.Abs(hDiag.LastRecommendedRenderScale - 0.85f) < 1e-5f &&
                  hDiag.LastRecommendedMaxMsaaSamples == 2,
                "SrpCoordinatorDiagnostics reports exact quality preset & recommendation fields");

            string hLine = SrpCoordinatorDiagnostics.FormatLine(hDiag);
            check(hLine.IndexOf("lastQualityPreset=Performance", StringComparison.Ordinal) >= 0 &&
                  hLine.IndexOf("lastHeadroomState=Optimal", StringComparison.Ordinal) >= 0 &&
                  hLine.IndexOf("lastRecRenderScale=0.85", StringComparison.Ordinal) >= 0 &&
                  hLine.IndexOf("lastRecMaxMsaa=2", StringComparison.Ordinal) >= 0,
                "FormatLine includes lastQualityPreset, lastHeadroomState, lastRecRenderScale, and lastRecMaxMsaa");
        }

        // 11c. Post-Dispose() resets controller and refuses subsequent mutations fail-closed
        var dispCtrl = new SrpStereoQualityPresetController(envOnCfg);
        var dispHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets, qualityPresetController: dispCtrl);
        SrpStereoQualityRecommendation dispRec;
        check(dispHost.TrySetQualityPreset(SrpStereoQualityPreset.Performance) &&
              dispHost.TryRecordStereoFrameTimeMs(12.0f, out dispRec) &&
              dispCtrl.ReadDiagnostics().ValidSamples == 1,
            "Dispose fixture populated quality preset controller");
        dispHost.Dispose();
        check(dispCtrl.ReadDiagnostics().ValidSamples == 0 &&
              dispCtrl.ActivePreset == SrpStereoQualityPreset.Balanced &&
              dispHost.LastHeadroomState == SrpStereoHeadroomState.Disabled &&
              !dispHost.TryRecordStereoFrameTimeMs(12.0f, out dispRec) &&
              !dispHost.TrySetQualityPreset(SrpStereoQualityPreset.Conservative) &&
              dispCtrl.ReadDiagnostics().ValidSamples == 0 &&
              dispCtrl.ActivePreset == SrpStereoQualityPreset.Balanced,
            "Dispose() resets quality preset controller and refuses subsequent mutations fail-closed");

        // 11d. Post-TripFault() resets controller and refuses subsequent mutations fail-closed
        var faultCtrl = new SrpStereoQualityPresetController(envOnCfg);
        var faultCfg = new SrpCoordinatorConfig(true, false, false, true, enableQualityPresetController: true);
        using (var faultHost = SrpCoordinatorRuntimeHost.CreateForTargets(faultCfg, targets, qualityPresetController: faultCtrl))
        {
            SrpStereoQualityRecommendation faultRec;
            check(faultHost.TrySetQualityPreset(SrpStereoQualityPreset.Performance) &&
                  faultHost.TryRecordStereoFrameTimeMs(12.0f, out faultRec),
                "TripFault fixture populated quality preset controller");
            using (var fp = faultHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var fe = faultHost.BeginEye(0, cam, 1, 80f, 4, 0xCAFEUL, true, false, new ThrowingShadowSinkForQualityPreset());
                fe.Dispose();
            }
            check(faultHost.Faulted &&
                  faultCtrl.ReadDiagnostics().ValidSamples == 0 &&
                  faultCtrl.ActivePreset == SrpStereoQualityPreset.Balanced &&
                  faultHost.LastHeadroomState == SrpStereoHeadroomState.Disabled &&
                  !faultHost.TryRecordStereoFrameTimeMs(12.0f, out faultRec) &&
                  !faultHost.TrySetQualityPreset(SrpStereoQualityPreset.Conservative) &&
                  faultCtrl.ReadDiagnostics().ValidSamples == 0,
                "TripFault() resets quality preset controller and refuses subsequent mutations fail-closed");
        }
    }

    sealed class ThrowingShadowSinkForQualityPreset : ISrpShadowCascadeSink
    {
        public void BeginUpdate() { }
        public void SetShadowDistance(float shadowDistance) { }
        public void SetCascadeCount(int cascadeCount) { }
        public void SetCascade(int index, StereoShadowCascade cascade) { }
        public void Restore() => throw new InvalidOperationException("Simulated shadow sink fault for quality-preset reset test");
    }
}
