using System;
using Ugevr;

static class NativeInputControllerProfileChecks
{
    public static void Run(Action<bool, string> assert)
    {
        CheckDisabledZeroCostAndZeroAlloc(assert);
        CheckInteractionProfilePathClassification(assert);
        CheckAllKnownProfilesUnitQuatsAndBounds(assert);
        CheckHelperConfigFactories(assert);
        CheckUndefinedEnumAndUnknownFailClosed(assert);
        CheckSteadyStateZeroAllocLookups(assert);
    }

    private static void CheckDisabledZeroCostAndZeroAlloc(Action<bool, string> assert)
    {
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputControllerBindingsProfile.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputControllerBindingsProfile.OptInEnvironmentKey, null);
            assert(!NativeInputControllerBindingsProfile.IsEnvOptInEnabled(),
                "Controller profiles must be disabled by default");

            var profile = new NativeInputControllerBindingsProfile();
            assert(!profile.Enabled, "Default-constructed profile must report Enabled=false");

            NativeInputControllerProfileSpec spec;
            NativeInputWeaponMountConfig mountCfg;
            NativeInputPointerRayConfig ptrCfg;
            NativeInputLocomotionComfortConfig comfortCfg;

            // Warm up JIT
            assert(!profile.TryGetSpec(NativeInputControllerFamily.MetaTouch, out spec) && !spec.Valid,
                "Disabled TryGetSpec returns false");
            assert(!profile.TryResolveByPath("/interaction_profiles/oculus/touch_controller", out spec),
                "Disabled TryResolveByPath returns false");
            assert(!profile.TryCreateWeaponMountConfig(NativeInputControllerFamily.MetaTouch, NativeInputMountHand.Right, out mountCfg),
                "Disabled TryCreateWeaponMountConfig returns false");
            assert(!profile.TryCreatePointerRayConfig(NativeInputControllerFamily.MetaTouch, NativeInputMountHand.Right, out ptrCfg),
                "Disabled TryCreatePointerRayConfig returns false");
            assert(!profile.TryCreateComfortConfig(NativeInputControllerFamily.MetaTouch, NativeInputTurnMode.Snap, out comfortCfg),
                "Disabled TryCreateComfortConfig returns false");

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; ++i)
            {
                profile.TryGetSpec(NativeInputControllerFamily.MetaTouch, out spec);
                profile.TryResolveByPath("/interaction_profiles/valve/index_controller", out spec);
                profile.TryCreateWeaponMountConfig(NativeInputControllerFamily.ValveIndex, NativeInputMountHand.Right, out mountCfg);
                profile.TryCreatePointerRayConfig(NativeInputControllerFamily.ViveWand, NativeInputMountHand.Left, out ptrCfg);
                profile.TryCreateComfortConfig(NativeInputControllerFamily.GenericOpenXr, NativeInputTurnMode.Snap, out comfortCfg);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();
            assert(after - before == 0, "Disabled controller profile lookups must allocate 0 bytes");

            var diag = profile.ReadDiagnostics();
            assert(diag.LookupsRequested == 0 && diag.LookupsSucceeded == 0 &&
                diag.UnknownProfilesRejected == 0 && diag.InvalidArgsRejected == 0,
                "Disabled controller profile must perform zero diagnostic updates");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputControllerBindingsProfile.OptInEnvironmentKey, priorEnv);
        }
    }

    private static void CheckInteractionProfilePathClassification(Action<bool, string> assert)
    {
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/oculus/touch_controller")
            == NativeInputControllerFamily.MetaTouch, "Oculus Touch path must classify as MetaTouch");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/facebook/touch_controller_pro")
            == NativeInputControllerFamily.MetaTouch, "Meta Touch Pro path must classify as MetaTouch");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/meta/touch_controller_plus")
            == NativeInputControllerFamily.MetaTouch, "Meta Touch Plus path must classify as MetaTouch");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/valve/index_controller")
            == NativeInputControllerFamily.ValveIndex, "Valve Index path must classify as ValveIndex");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("knuckles")
            == NativeInputControllerFamily.ValveIndex, "OpenVR knuckles must classify as ValveIndex");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/htc/vive_controller")
            == NativeInputControllerFamily.ViveWand, "HTC Vive path must classify as ViveWand");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/microsoft/motion_controller")
            == NativeInputControllerFamily.WindowsMixedReality, "Microsoft WMR path must classify as WindowsMixedReality");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/hp/mixed_reality_controller")
            == NativeInputControllerFamily.WindowsMixedReality, "HP WMR OpenXR path must classify as WindowsMixedReality");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("hpmotioncontroller")
            == NativeInputControllerFamily.WindowsMixedReality, "HP WMR OpenVR alias must classify as WindowsMixedReality");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/khr/simple_controller")
            == NativeInputControllerFamily.GenericOpenXr, "KHR simple controller path must classify as GenericOpenXr");

        // Fail-closed on null, empty, unrecognized, and unknown paths containing known controller tokens
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath(null)
            == NativeInputControllerFamily.Unknown, "Null path must classify as Unknown");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("")
            == NativeInputControllerFamily.Unknown, "Empty path must classify as Unknown");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/vendor/unrecognized_device")
            == NativeInputControllerFamily.Unknown, "Unrecognized path must classify as Unknown");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/custom/index_controller_unrelated")
            == NativeInputControllerFamily.Unknown, "Unknown path containing index_controller token must fail closed");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/custom/oculus/touch_controller/extra")
            == NativeInputControllerFamily.Unknown, "Unknown path wrapping touch_controller token must fail closed");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/custom/vive_controller_clone")
            == NativeInputControllerFamily.Unknown, "Unknown path containing vive_controller token must fail closed");
        assert(NativeInputControllerBindingsProfile.ClassifyInteractionProfilePath("/interaction_profiles/custom/simple_controller_v2")
            == NativeInputControllerFamily.Unknown, "Unknown path containing simple_controller token must fail closed");

        var profile = new NativeInputControllerBindingsProfile(true);
        NativeInputControllerProfileSpec unknownSpec;
        assert(!profile.TryResolveByPath("/interaction_profiles/custom/index_controller_unrelated", out unknownSpec) && !unknownSpec.Valid,
            "TryResolveByPath must reject unknown path containing a known controller token");
    }

    private static void CheckAllKnownProfilesUnitQuatsAndBounds(Action<bool, string> assert)
    {
        var profile = new NativeInputControllerBindingsProfile(true);
        NativeInputControllerFamily[] known = new NativeInputControllerFamily[]
        {
            NativeInputControllerFamily.GenericOpenXr,
            NativeInputControllerFamily.MetaTouch,
            NativeInputControllerFamily.ValveIndex,
            NativeInputControllerFamily.ViveWand,
            NativeInputControllerFamily.WindowsMixedReality,
        };

        for (int i = 0; i < known.Length; ++i)
        {
            NativeInputControllerProfileSpec spec;
            assert(profile.TryGetSpec(known[i], out spec), "Known family lookup must succeed: " + known[i]);
            assert(spec.Valid && spec.Family == known[i], "Returned spec must match requested family: " + known[i]);
            assert(NativeInputControllerBindingsProfile.ValidateSpec(ref spec),
                "Known family spec must satisfy unit-quaternion and bounds invariants: " + known[i]);

            NativeInputQuat gripNorm;
            NativeInputQuat ptrNorm;
            assert(spec.GripLocalRotationOffset.TryValidateAndNormalizeUnit(out gripNorm),
                "Grip rotation offset must be a valid unit quaternion: " + known[i]);
            assert(spec.PointerLocalRotationOffset.TryValidateAndNormalizeUnit(out ptrNorm),
                "Pointer rotation offset must be a valid unit quaternion: " + known[i]);
        }

        // ValidateSpec rejects corrupted specs fail-closed
        NativeInputControllerProfileSpec badSpec;
        profile.TryGetSpec(NativeInputControllerFamily.MetaTouch, out badSpec);
        badSpec.GripLocalRotationOffset = new NativeInputQuat(0.0f, 0.0f, 0.0f, 0.0f);
        assert(!NativeInputControllerBindingsProfile.ValidateSpec(ref badSpec),
            "ValidateSpec must reject zero-norm quaternion");

        profile.TryGetSpec(NativeInputControllerFamily.MetaTouch, out badSpec);
        badSpec.TriggerReleaseThreshold = badSpec.TriggerPressThreshold;
        assert(!NativeInputControllerBindingsProfile.ValidateSpec(ref badSpec),
            "ValidateSpec must reject hysteresis inversion/collapse");
    }

    private static void CheckHelperConfigFactories(Action<bool, string> assert)
    {
        var profile = new NativeInputControllerBindingsProfile(true);

        NativeInputWeaponMountConfig mountCfg;
        assert(profile.TryCreateWeaponMountConfig("/interaction_profiles/valve/index_controller", NativeInputMountHand.Right, out mountCfg),
            "Weapon mount config factory succeeds for Valve Index path");
        assert(mountCfg.Hand == NativeInputMountHand.Right && mountCfg.LocalPositionOffset.IsFinite(),
            "Weapon mount config carries finite offset and requested hand");
        NativeInputQuat norm;
        assert(mountCfg.LocalRotationOffset.TryValidateAndNormalizeUnit(out norm),
            "Weapon mount config rotation is unit quaternion");

        NativeInputPointerRayConfig ptrCfg;
        assert(profile.TryCreatePointerRayConfig("/interaction_profiles/oculus/touch_controller", NativeInputMountHand.Left, out ptrCfg),
            "Pointer ray config factory succeeds for Meta Touch path");
        assert(ptrCfg.Hand == NativeInputMountHand.Left && ptrCfg.PressThreshold > ptrCfg.ReleaseThreshold &&
            ptrCfg.LocalOriginOffset.IsFinite() && ptrCfg.LocalRotationOffset.TryValidateAndNormalizeUnit(out norm),
            "Pointer ray config carries valid thresholds and unit quaternion");

        // Feed generated pointer ray config directly into NativeInputPointerRayRouter
        var router = new NativeInputPointerRayRouter(true, ptrCfg);
        var handPose = new NativeInputHandPose
        {
            IsTracked = true,
            PoseValid = true,
            Position = new NativeInputVec3(-0.2f, 1.1f, 0.3f),
            Rotation = NativeInputQuat.Identity,
            TimestampNs = 1000UL,
        };
        var ray = router.Step(ref handPose, 0.90f, 0.011f, true);
        assert(ray.Valid && ray.Hand == NativeInputMountHand.Left && ray.Pressed,
            "Generated pointer ray config drives NativeInputPointerRayRouter cleanly");

        NativeInputLocomotionComfortConfig comfortCfg;
        assert(profile.TryCreateComfortConfig("/interaction_profiles/htc/vive_controller", NativeInputTurnMode.Smooth, out comfortCfg),
            "Comfort config factory succeeds for Vive Wand path");
        assert(comfortCfg.TurnMode == NativeInputTurnMode.Smooth && comfortCfg.MoveDeadzone >= 0.20f &&
            comfortCfg.SnapEngageThreshold > comfortCfg.SnapReleaseThreshold,
            "Comfort config carries Vive deadzone and requested turn mode");
    }

    private static void CheckUndefinedEnumAndUnknownFailClosed(Action<bool, string> assert)
    {
        var profile = new NativeInputControllerBindingsProfile(true);
        NativeInputControllerProfileSpec spec;
        NativeInputWeaponMountConfig mountCfg;
        NativeInputPointerRayConfig ptrCfg;
        NativeInputLocomotionComfortConfig comfortCfg;

        assert(!profile.TryGetSpec(NativeInputControllerFamily.Unknown, out spec) && !spec.Valid,
            "Unknown family must fail closed");
        assert(!profile.TryGetSpec((NativeInputControllerFamily)999, out spec) && !spec.Valid,
            "Undefined family enum value must fail closed");
        assert(!profile.TryResolveByPath("/interaction_profiles/unknown/device", out spec) && !spec.Valid,
            "Unrecognized path must fail closed");

        assert(!profile.TryCreateWeaponMountConfig(NativeInputControllerFamily.MetaTouch, (NativeInputMountHand)77, out mountCfg),
            "Undefined hand enum must fail closed in TryCreateWeaponMountConfig");
        assert(!profile.TryCreatePointerRayConfig(NativeInputControllerFamily.MetaTouch, (NativeInputMountHand)(-1), out ptrCfg),
            "Negative hand enum must fail closed in TryCreatePointerRayConfig");
        assert(!profile.TryCreateComfortConfig(NativeInputControllerFamily.MetaTouch, (NativeInputTurnMode)42, out comfortCfg),
            "Undefined turn mode enum must fail closed in TryCreateComfortConfig");

        var diag = profile.ReadDiagnostics();
        assert(diag.UnknownProfilesRejected == 3 && diag.InvalidArgsRejected == 3,
            "Diagnostics must count rejected unknown profiles and invalid enum args");
    }

    private static void CheckSteadyStateZeroAllocLookups(Action<bool, string> assert)
    {
        var profile = new NativeInputControllerBindingsProfile(true);
        string[] paths = new string[]
        {
            "/interaction_profiles/oculus/touch_controller",
            "/interaction_profiles/valve/index_controller",
            "/interaction_profiles/htc/vive_controller",
            "/interaction_profiles/microsoft/motion_controller",
            "/interaction_profiles/khr/simple_controller",
        };

        NativeInputControllerProfileSpec spec;
        NativeInputWeaponMountConfig mountCfg;
        NativeInputPointerRayConfig ptrCfg;
        NativeInputLocomotionComfortConfig comfortCfg;

        // Warm up JIT
        profile.TryResolveByPath(paths[0], out spec);
        profile.TryCreateWeaponMountConfig(paths[1], NativeInputMountHand.Right, out mountCfg);
        profile.TryCreatePointerRayConfig(paths[2], NativeInputMountHand.Left, out ptrCfg);
        profile.TryCreateComfortConfig(paths[3], NativeInputTurnMode.Snap, out comfortCfg);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            string p = paths[i % paths.Length];
            if (!profile.TryResolveByPath(p, out spec) || !spec.Valid)
            {
                assert(false, "Steady-state profile lookup must succeed");
            }
            if (!profile.TryCreatePointerRayConfig(spec.Family, NativeInputMountHand.Right, out ptrCfg))
            {
                assert(false, "Steady-state pointer config factory must succeed");
            }
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        assert(after - before == 0, "1,200 steady-state controller profile lookups must allocate 0 bytes");
    }
}
