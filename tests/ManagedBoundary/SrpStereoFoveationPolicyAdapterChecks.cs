using System;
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
    }
}
