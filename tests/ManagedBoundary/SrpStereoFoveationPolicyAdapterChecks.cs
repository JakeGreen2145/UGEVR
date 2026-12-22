using System;
using UnityEngine;
using Ugevr;

static class SrpStereoFoveationPolicyAdapterChecks
{
    static SrpStereoQualityRecommendation MakeRec(SrpStereoHeadroomState headroom, bool enabled = true)
    {
        return new SrpStereoQualityRecommendation(
            enabled,
            SrpStereoQualityPreset.Balanced,
            headroom,
            1.0f,
            SrpPostFxSafetyMask.DefaultVrComfort,
            4,
            11.11f,
            headroom == SrpStereoHeadroomState.OverBudget ? 12.0f :
            headroom == SrpStereoHeadroomState.Pressured ? 9.5f : 6.0f);
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_FOVEATION_POLICY=1 enables it
        var defaultCfg = SrpStereoFoveationPolicyConfig.Resolve(false, getEnv: _ => null);
        check(!defaultCfg.Enabled && defaultCfg.InitialAggressiveness == SrpFoveationAggressiveness.Balanced,
            "SrpStereoFoveationPolicyConfig defaults to disabled Balanced");

        var envOnCfg = SrpStereoFoveationPolicyConfig.Resolve(
            false,
            initialAggressiveness: SrpFoveationAggressiveness.Balanced,
            escalateHysteresisFrames: 5,
            relaxHysteresisFrames: 10,
            getEnv: k => k == SrpStereoFoveationPolicyConfig.EnvEnableFoveationPolicy ? "1" : null);
        check(envOnCfg.Enabled && envOnCfg.EscalateHysteresisFrames == 5 && envOnCfg.RelaxHysteresisFrames == 10,
            "UGEVR_SRP_FOVEATION_POLICY=1 enables SrpStereoFoveationPolicyConfig");

        check(SrpStereoFoveationPolicyAdapter.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when disabled");
        var unityAdapter = SrpStereoFoveationPolicyAdapter.CreateForUnity(envOnCfg);
        check(unityAdapter != null && unityAdapter.Enabled && unityAdapter.ActiveTier == SrpFoveationTier.Subtle,
            "CreateForUnity returns enabled adapter starting at Balanced base tier Subtle");

        // 2. Disabled adapter allocates 0 B across 1,200 frames
        var disabledAdapter = new SrpStereoFoveationPolicyAdapter(SrpStereoFoveationPolicyConfig.Disabled);
        var overRec = MakeRec(SrpStereoHeadroomState.OverBudget);
        var pressRec = MakeRec(SrpStereoHeadroomState.Pressured);
        var optRec = MakeRec(SrpStereoHeadroomState.Optimal);

        SrpStereoFoveationDecision dec;
        long beforeDis = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (disabledAdapter.Evaluate(overRec, out dec) || dec.Enabled || dec.Tier != SrpFoveationTier.Disabled)
                throw new InvalidOperationException("Disabled foveation policy adapter must fail closed");
        }
        long afterDis = GC.GetAllocatedBytesForCurrentThread();
        check(afterDis == beforeDis && disabledAdapter.ReadDiagnostics().TotalEvaluations == 0,
            "Disabled SrpStereoFoveationPolicyAdapter allocates 0 B across 1,200 frames, got " + (afterDis - beforeDis));

        // 3. 1,200 steady-state frames: 0 B allocated
        var adapter = new SrpStereoFoveationPolicyAdapter(envOnCfg);
        check(adapter.Evaluate(pressRec, out dec) && dec.Enabled && dec.Tier == SrpFoveationTier.Subtle,
            "Warm first evaluation succeeds");
        long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (!adapter.Evaluate(pressRec, out dec) || dec.Tier != SrpFoveationTier.Subtle)
                throw new InvalidOperationException("Expected steady-state Pressured evaluation to hold Subtle");
        }
        long afterSteady = GC.GetAllocatedBytesForCurrentThread();
        check(afterSteady == beforeSteady && adapter.ReadDiagnostics().TotalEvaluations == 1201,
            "Expected 0 B allocated across 1,200 steady-state frames, got " + (afterSteady - beforeSteady));

        // 4. Off aggressiveness mode stays Disabled even under sustained OverBudget
        check(adapter.SetAggressiveness(SrpFoveationAggressiveness.Off) &&
              adapter.ActiveTier == SrpFoveationTier.Disabled,
            "Off aggressiveness sets tier to Disabled");
        for (int i = 0; i < 30; ++i)
            adapter.Evaluate(overRec, out dec);
        check(adapter.ActiveTier == SrpFoveationTier.Disabled && adapter.ReadDiagnostics().Escalations == 0,
            "Off aggressiveness stays Disabled under sustained OverBudget");

        // 5. Sustained OverBudget escalation hysteresis (Balanced: Subtle -> Balanced after 5 frames)
        adapter.Reset();
        for (int i = 0; i < 4; ++i)
            adapter.Evaluate(overRec, out dec);
        check(adapter.ActiveTier == SrpFoveationTier.Subtle && !dec.TierChanged && adapter.ReadDiagnostics().Escalations == 0,
            "OverBudget frames below hysteresis threshold do not prematurely escalate tier");

        adapter.Evaluate(overRec, out dec); // 5th frame -> escalates Subtle -> Balanced
        check(adapter.ActiveTier == SrpFoveationTier.Balanced &&
              dec.TierChanged &&
              dec.InnerRadiusNormalized < 0.60f &&
              adapter.ReadDiagnostics().Escalations == 1,
            "5th consecutive OverBudget frame escalates Balanced mode tier from Subtle to Balanced");

        // 6. OverBudget <-> Pressured crossings stay rock-steady (zero toggling)
        bool toggled = false;
        for (int i = 0; i < 60; ++i)
        {
            adapter.Evaluate((i & 1) == 0 ? pressRec : overRec, out dec);
            if (dec.Tier != SrpFoveationTier.Balanced || dec.TierChanged)
                toggled = true;
        }
        check(!toggled && adapter.ActiveTier == SrpFoveationTier.Balanced,
            "Alternating OverBudget <-> Pressured never toggles latched foveation tier");

        // 7. Sustained Optimal relaxation (Balanced -> Subtle after 10 frames, Subtle -> Disabled after 10 more)
        for (int i = 0; i < 9; ++i)
            adapter.Evaluate(optRec, out dec);
        check(adapter.ActiveTier == SrpFoveationTier.Balanced && adapter.ReadDiagnostics().Relaxations == 0,
            "Optimal frames below hysteresis threshold do not prematurely relax tier");

        adapter.Evaluate(optRec, out dec); // 10th Optimal frame -> Balanced -> Subtle
        check(adapter.ActiveTier == SrpFoveationTier.Subtle && dec.TierChanged && adapter.ReadDiagnostics().Relaxations == 1,
            "10th consecutive Optimal frame relaxes tier from Balanced to Subtle");

        for (int i = 0; i < 10; ++i)
            adapter.Evaluate(optRec, out dec); // 10 more Optimal frames -> Subtle -> Disabled
        check(adapter.ActiveTier == SrpFoveationTier.Disabled && adapter.ReadDiagnostics().Relaxations == 2,
            "Second sustained Optimal window relaxes tier from Subtle to Disabled");

        // 8. Invalid enum & disabled recommendation fail closed
        check(!adapter.SetAggressiveness((SrpFoveationAggressiveness)99) &&
              adapter.Aggressiveness == SrpFoveationAggressiveness.Balanced,
            "Undefined SrpFoveationAggressiveness enum rejected fail-closed");

        var disabledRec = MakeRec(SrpStereoHeadroomState.Disabled, enabled: false);
        var badHeadroomRec = MakeRec((SrpStereoHeadroomState)77, enabled: true);
        check(!adapter.Evaluate(disabledRec, out dec) &&
              !adapter.Evaluate(badHeadroomRec, out dec) &&
              adapter.ReadDiagnostics().RejectedEvaluations == 2,
            "Disabled and undefined-headroom recommendations are rejected fail-closed");

        // 9. FormatDiagnostic & Reset()
        string diagLine = adapter.ReadDiagnostics().FormatDiagnostic();
        check(diagLine.IndexOf("SRP_FOVEATION_POLICY enabled=true", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("escalations=1", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("relaxations=2", StringComparison.Ordinal) >= 0 &&
              diagLine.IndexOf("rejected=2", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic includes expected structured fields");

        adapter.Reset();
        var resetDiag = adapter.ReadDiagnostics();
        check(resetDiag.ActiveTier == SrpFoveationTier.Subtle &&
              resetDiag.TotalEvaluations == 0 &&
              resetDiag.RejectedEvaluations == 0 &&
              resetDiag.Escalations == 0 &&
              resetDiag.Relaxations == 0,
            "Reset() restores initial aggressiveness, base tier, and zeroes all counters");

        // 10. SrpCoordinatorRuntimeHost opt-in wiring, 0 B disabled & steady-state,
        //     automatic quality-preset -> foveation escalation/relaxation via TryRecordStereoFrameTimeMs(),
        //     post-Dispose() / post-TripFault() reset & fail-closed refusal, and diagnostics formatting.
        var hostDefaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(!hostDefaultCfg.EnableFoveationPolicyAdapter,
            "SrpCoordinatorConfig defaults EnableFoveationPolicyAdapter to false");

        var hostFovOnlyCfg = SrpCoordinatorConfig.Resolve(
            true,
            false,
            false,
            false,
            k => k == SrpCoordinatorConfig.EnvEnableFoveationPolicy ? "1" : null);
        check(hostFovOnlyCfg.EnableFoveationPolicyAdapter,
            "UGEVR_SRP_FOVEATION_POLICY=1 enables SrpCoordinatorConfig.EnableFoveationPolicyAdapter");

        var hostBothCfg = SrpCoordinatorConfig.Resolve(
            true,
            false,
            false,
            false,
            k => (k == SrpCoordinatorConfig.EnvEnableQualityPreset || k == SrpCoordinatorConfig.EnvEnableFoveationPolicy) ? "1" : null);
        check(hostBothCfg.EnableQualityPresetController && hostBothCfg.EnableFoveationPolicyAdapter,
            "Both UGEVR_SRP_QUALITY_PRESET=1 and UGEVR_SRP_FOVEATION_POLICY=1 resolve cleanly");

        using (var unityOff = SrpCoordinatorRuntimeHost.CreateForUnity(hostDefaultCfg))
        using (var unityOn = SrpCoordinatorRuntimeHost.CreateForUnity(hostFovOnlyCfg))
        {
            check(unityOff != null && unityOff.FoveationPolicyAdapter == null &&
                  unityOn != null && unityOn.FoveationPolicyAdapter != null && unityOn.FoveationPolicyAdapter.Enabled,
                "CreateForUnity leaves FoveationPolicyAdapter null when disabled and wires it when enabled");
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

        // 10a. Disabled host: FoveationPolicyAdapter == null, 0 B across 1,200 calls
        using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(hostDefaultCfg, targets))
        {
            SrpStereoFoveationDecision offDec;
            var sampleRec = overRec;
            check(hostOff.FoveationPolicyAdapter == null &&
                  !hostOff.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Aggressive) &&
                  !hostOff.TryEvaluateFoveationPolicy(ref sampleRec, out offDec) &&
                  hostOff.LastFoveationTier == SrpFoveationTier.Disabled &&
                  hostOff.LastFoveationAggressiveness == SrpFoveationAggressiveness.Off,
                "Disabled host refuses TrySetFoveationAggressiveness and TryEvaluateFoveationPolicy");

            long beforeHostOff = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1200; ++i)
            {
                if (hostOff.TryEvaluateFoveationPolicy(ref sampleRec, out offDec))
                    throw new InvalidOperationException("Disabled foveation host must return false");
            }
            long afterHostOff = GC.GetAllocatedBytesForCurrentThread();
            check(afterHostOff == beforeHostOff,
                "Disabled foveation host allocates 0 B across 1,200 calls, got " + (afterHostOff - beforeHostOff));
        }

        // 10b. Enabled host: 1,200 steady-state 0 B ticks + automatic quality -> foveation escalation/relaxation
        var fastQualityCfg = new SrpStereoQualityPresetConfig(
            enabled: true,
            initialPreset: SrpStereoQualityPreset.Balanced,
            targetRefreshHz: 90f,
            emaAlpha: 0.50f,
            stepDownHysteresisFrames: 10,
            stepUpHysteresisFrames: 20);
        var hostQualityCtrl = new SrpStereoQualityPresetController(fastQualityCfg);
        var hostFovAdapter = new SrpStereoFoveationPolicyAdapter(envOnCfg);

        using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(
            hostBothCfg, targets, qualityPresetController: hostQualityCtrl, foveationPolicyAdapter: hostFovAdapter))
        {
            SrpStereoQualityRecommendation qRec;
            // Warm steady-state Pressured (9.2 ms) -> 1,200 ticks allocate 0 B
            check(hostOn.TryRecordStereoFrameTimeMs(9.2f, out qRec), "Warm first frame-time record");
            long beforeHostSteady = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1200; ++i)
            {
                if (!hostOn.TryRecordStereoFrameTimeMs(9.2f, out qRec))
                    throw new InvalidOperationException("Expected steady-state frame-time record to succeed");
            }
            long afterHostSteady = GC.GetAllocatedBytesForCurrentThread();
            check(afterHostSteady == beforeHostSteady && hostFovAdapter.ReadDiagnostics().TotalEvaluations == 1201,
                "Expected 0 B allocated across 1,200 host quality+foveation ticks, got " + (afterHostSteady - beforeHostSteady));

            // Sustained OverBudget (12.0 ms) via TryRecordStereoFrameTimeMs() automatically escalates Subtle -> Balanced
            for (int i = 0; i < 8; ++i)
                hostOn.TryRecordStereoFrameTimeMs(12.0f, out qRec);
            check(hostOn.LastFoveationTier == SrpFoveationTier.Balanced &&
                  hostOn.LastFoveationAggressiveness == SrpFoveationAggressiveness.Balanced &&
                  hostFovAdapter.ReadDiagnostics().Escalations == 1,
                "TryRecordStereoFrameTimeMs() automatically escalates foveation tier from Subtle to Balanced under OverBudget");

            SrpCoordinatorDiagnostics hDiag;
            check(hostOn.TryReadDiagnostics(out hDiag) &&
                  hDiag.LastFoveationTier == SrpFoveationTier.Balanced &&
                  hDiag.LastFoveationAggressiveness == SrpFoveationAggressiveness.Balanced,
                "SrpCoordinatorDiagnostics reports LastFoveationTier and LastFoveationAggressiveness");

            string hLine = SrpCoordinatorDiagnostics.FormatLine(hDiag);
            check(hLine.IndexOf("lastFoveationTier=Balanced", StringComparison.Ordinal) >= 0 &&
                  hLine.IndexOf("lastFoveationAggressiveness=Balanced", StringComparison.Ordinal) >= 0,
                "FormatLine includes lastFoveationTier and lastFoveationAggressiveness");

            // Sustained Optimal (5.0 ms) via TryRecordStereoFrameTimeMs() automatically relaxes Balanced -> Subtle
            for (int i = 0; i < 15; ++i)
                hostOn.TryRecordStereoFrameTimeMs(5.0f, out qRec);
            check(hostOn.LastFoveationTier == SrpFoveationTier.Subtle &&
                  hostFovAdapter.ReadDiagnostics().Relaxations >= 1,
                "TryRecordStereoFrameTimeMs() automatically relaxes foveation tier back to Subtle under Optimal headroom");

            // TrySetFoveationAggressiveness switches mode and rejects undefined enum
            check(!hostOn.TrySetFoveationAggressiveness((SrpFoveationAggressiveness)99) &&
                  hostOn.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Aggressive) &&
                  hostOn.LastFoveationAggressiveness == SrpFoveationAggressiveness.Aggressive &&
                  hostOn.LastFoveationTier == SrpFoveationTier.Balanced,
                "Host TrySetFoveationAggressiveness updates mode and rejects undefined enum");
        }

        // 10c. Post-Dispose() resets adapter and refuses subsequent mutations fail-closed
        var dispAdapter = new SrpStereoFoveationPolicyAdapter(envOnCfg);
        var dispHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostFovOnlyCfg, targets, foveationPolicyAdapter: dispAdapter);
        var dispEvalRec = overRec;
        SrpStereoFoveationDecision dispDec;
        check(dispHost.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Aggressive) &&
              dispHost.TryEvaluateFoveationPolicy(ref dispEvalRec, out dispDec) &&
              dispAdapter.ReadDiagnostics().TotalEvaluations == 1,
            "Dispose foveation fixture populated adapter");
        dispHost.Dispose();
        check(dispAdapter.ReadDiagnostics().TotalEvaluations == 0 &&
              dispAdapter.Aggressiveness == SrpFoveationAggressiveness.Balanced &&
              dispHost.LastFoveationTier == SrpFoveationTier.Disabled &&
              dispHost.LastFoveationAggressiveness == SrpFoveationAggressiveness.Off &&
              !dispHost.TryEvaluateFoveationPolicy(ref dispEvalRec, out dispDec) &&
              !dispHost.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Conservative) &&
              dispAdapter.ReadDiagnostics().TotalEvaluations == 0,
            "Dispose() resets foveation adapter and refuses subsequent mutations fail-closed");

        // 10d. Post-TripFault() resets adapter and refuses subsequent mutations fail-closed
        var faultAdapter = new SrpStereoFoveationPolicyAdapter(envOnCfg);
        var faultCfg = new SrpCoordinatorConfig(true, false, false, true, enableFoveationPolicyAdapter: true);
        using (var faultHost = SrpCoordinatorRuntimeHost.CreateForTargets(faultCfg, targets, foveationPolicyAdapter: faultAdapter))
        {
            var faultEvalRec = overRec;
            SrpStereoFoveationDecision faultDec;
            check(faultHost.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Aggressive) &&
                  faultHost.TryEvaluateFoveationPolicy(ref faultEvalRec, out faultDec),
                "TripFault foveation fixture populated adapter");
            using (var fp = faultHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var fe = faultHost.BeginEye(0, cam, 1, 80f, 4, 0xCAFEUL, true, false, new ThrowingShadowSinkForFoveation());
                fe.Dispose();
            }
            check(faultHost.Faulted &&
                  faultAdapter.ReadDiagnostics().TotalEvaluations == 0 &&
                  faultAdapter.Aggressiveness == SrpFoveationAggressiveness.Balanced &&
                  faultHost.LastFoveationTier == SrpFoveationTier.Disabled &&
                  faultHost.LastFoveationAggressiveness == SrpFoveationAggressiveness.Off &&
                  !faultHost.TryEvaluateFoveationPolicy(ref faultEvalRec, out faultDec) &&
                  !faultHost.TrySetFoveationAggressiveness(SrpFoveationAggressiveness.Conservative) &&
                  faultAdapter.ReadDiagnostics().TotalEvaluations == 0,
                "TripFault() resets foveation adapter and refuses subsequent mutations fail-closed");
        }
    }

    sealed class ThrowingShadowSinkForFoveation : ISrpShadowCascadeSink
    {
        public void BeginUpdate() { }
        public void SetShadowDistance(float shadowDistance) { }
        public void SetCascadeCount(int cascadeCount) { }
        public void SetCascade(int index, StereoShadowCascade cascade) { }
        public void Restore() => throw new InvalidOperationException("Simulated shadow sink fault for foveation reset test");
    }
}
