using System;

namespace Ugevr
{
    public enum NativeInputControllerFamily
    {
        Unknown = 0,
        GenericOpenXr = 1,
        MetaTouch = 2,
        ValveIndex = 3,
        ViveWand = 4,
        WindowsMixedReality = 5,
    }

    public struct NativeInputControllerProfileSpec
    {
        public bool Valid;
        public NativeInputControllerFamily Family;
        public NativeInputVec3 GripLocalPositionOffset;
        public NativeInputQuat GripLocalRotationOffset;
        public NativeInputVec3 PointerLocalOriginOffset;
        public NativeInputQuat PointerLocalRotationOffset;
        public float TriggerPressThreshold;
        public float TriggerReleaseThreshold;
        public float MoveStickDeadzone;
        public float TurnStickDeadzone;
        public float SnapEngageThreshold;
        public float SnapReleaseThreshold;
    }

    public struct NativeInputControllerProfileDiagnostics
    {
        public ulong LookupsRequested;
        public ulong LookupsSucceeded;
        public ulong UnknownProfilesRejected;
        public ulong InvalidArgsRejected;
    }

    // Opt-in, fail-closed, zero-allocation net35 VR controller bindings & ergonomics profile catalog.
    // Disabled by default (UGEVR_NATIVE_INPUT_PROFILES=1): performs zero lookups and 0 B allocations
    // when disabled, and 0 B allocations on every active lookup and config factory call.
    public sealed class NativeInputControllerBindingsProfile
    {
        public const string OptInEnvironmentKey = "UGEVR_NATIVE_INPUT_PROFILES";

        private static readonly NativeInputControllerProfileSpec GenericOpenXrSpec = BuildSpec(
            NativeInputControllerFamily.GenericOpenXr,
            new NativeInputVec3(0.0f, 0.0f, 0.0f),
            0.0f,
            new NativeInputVec3(0.0f, 0.0f, 0.04f),
            0.0f,
            0.75f, 0.45f, 0.15f, 0.15f, 0.70f, 0.35f);

        private static readonly NativeInputControllerProfileSpec MetaTouchSpec = BuildSpec(
            NativeInputControllerFamily.MetaTouch,
            new NativeInputVec3(0.0f, -0.015f, 0.025f),
            -12.0f,
            new NativeInputVec3(0.0f, 0.01f, 0.055f),
            -15.0f,
            0.72f, 0.42f, 0.14f, 0.14f, 0.68f, 0.34f);

        private static readonly NativeInputControllerProfileSpec ValveIndexSpec = BuildSpec(
            NativeInputControllerFamily.ValveIndex,
            new NativeInputVec3(0.0f, -0.01f, 0.03f),
            -18.0f,
            new NativeInputVec3(0.0f, 0.005f, 0.06f),
            -20.0f,
            0.74f, 0.44f, 0.16f, 0.16f, 0.70f, 0.35f);

        private static readonly NativeInputControllerProfileSpec ViveWandSpec = BuildSpec(
            NativeInputControllerFamily.ViveWand,
            new NativeInputVec3(0.0f, -0.02f, 0.04f),
            -35.0f,
            new NativeInputVec3(0.0f, 0.01f, 0.08f),
            -38.0f,
            0.78f, 0.48f, 0.22f, 0.22f, 0.75f, 0.38f);

        private static readonly NativeInputControllerProfileSpec WindowsMixedRealitySpec = BuildSpec(
            NativeInputControllerFamily.WindowsMixedReality,
            new NativeInputVec3(0.0f, -0.015f, 0.03f),
            -22.0f,
            new NativeInputVec3(0.0f, 0.01f, 0.065f),
            -25.0f,
            0.76f, 0.46f, 0.18f, 0.18f, 0.72f, 0.36f);

        private readonly bool enabled;
        private NativeInputControllerProfileDiagnostics diagnostics;

        public NativeInputControllerBindingsProfile()
            : this(IsEnvOptInEnabled())
        {
        }

        public NativeInputControllerBindingsProfile(bool optInEnabled)
        {
            enabled = optInEnabled;
        }

        public static bool IsEnvOptInEnabled()
        {
            string value = Environment.GetEnvironmentVariable(OptInEnvironmentKey);
            return string.Equals(value, "1", StringComparison.Ordinal);
        }

        public bool Enabled { get { return enabled; } }

        public NativeInputControllerProfileDiagnostics ReadDiagnostics()
        {
            return diagnostics;
        }

        public static bool IsKnownFamily(NativeInputControllerFamily family)
        {
            return (uint)(family - 1) <= (uint)(NativeInputControllerFamily.WindowsMixedReality - 1);
        }

        // Zero-allocation O(1) length-indexed exact-allowlist interaction-profile path classifier
        // (canonical OpenXR paths and OpenVR controller-type aliases).
        // Returns Unknown fail-closed for null, empty, or any unlisted path.
        public static NativeInputControllerFamily ClassifyInteractionProfilePath(string interactionProfilePath)
        {
            if (string.IsNullOrEmpty(interactionProfilePath))
            {
                return NativeInputControllerFamily.Unknown;
            }

            switch (interactionProfilePath.Length)
            {
                case 8:
                    return EqualsIgnoreCase(interactionProfilePath, "knuckles")
                        ? NativeInputControllerFamily.ValveIndex
                        : NativeInputControllerFamily.Unknown;
                case 9:
                    return EqualsIgnoreCase(interactionProfilePath, "vive_wand")
                        ? NativeInputControllerFamily.ViveWand
                        : NativeInputControllerFamily.Unknown;
                case 12:
                    return EqualsIgnoreCase(interactionProfilePath, "oculus_touch")
                        ? NativeInputControllerFamily.MetaTouch
                        : NativeInputControllerFamily.Unknown;
                case 14:
                    return EqualsIgnoreCase(interactionProfilePath, "generic_openxr")
                        ? NativeInputControllerFamily.GenericOpenXr
                        : NativeInputControllerFamily.Unknown;
                case 15:
                    return EqualsIgnoreCase(interactionProfilePath, "vive_controller")
                        ? NativeInputControllerFamily.ViveWand
                        : NativeInputControllerFamily.Unknown;
                case 16:
                    return EqualsIgnoreCase(interactionProfilePath, "index_controller")
                        ? NativeInputControllerFamily.ValveIndex
                        : NativeInputControllerFamily.Unknown;
                case 17:
                    return EqualsIgnoreCase(interactionProfilePath, "simple_controller")
                        ? NativeInputControllerFamily.GenericOpenXr
                        : NativeInputControllerFamily.Unknown;
                case 18:
                    return EqualsIgnoreCase(interactionProfilePath, "hpmotioncontroller")
                        ? NativeInputControllerFamily.WindowsMixedReality
                        : NativeInputControllerFamily.Unknown;
                case 21:
                    return EqualsIgnoreCase(interactionProfilePath, "windows_mixed_reality")
                        ? NativeInputControllerFamily.WindowsMixedReality
                        : NativeInputControllerFamily.Unknown;
                case 41:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/htc/vive_controller")
                        ? NativeInputControllerFamily.ViveWand
                        : NativeInputControllerFamily.Unknown;
                case 43:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/khr/simple_controller")
                        ? NativeInputControllerFamily.GenericOpenXr
                        : NativeInputControllerFamily.Unknown;
                case 44:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/valve/index_controller")
                        ? NativeInputControllerFamily.ValveIndex
                        : NativeInputControllerFamily.Unknown;
                case 45:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/oculus/touch_controller")
                        ? NativeInputControllerFamily.MetaTouch
                        : NativeInputControllerFamily.Unknown;
                case 47:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/meta/touch_pro_controller")
                        ? NativeInputControllerFamily.MetaTouch
                        : NativeInputControllerFamily.Unknown;
                case 48:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/meta/touch_controller_plus")
                        ? NativeInputControllerFamily.MetaTouch
                        : NativeInputControllerFamily.Unknown;
                case 49:
                    if (EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/microsoft/motion_controller") ||
                        EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/hp/mixed_reality_controller"))
                    {
                        return NativeInputControllerFamily.WindowsMixedReality;
                    }
                    return NativeInputControllerFamily.Unknown;
                case 51:
                    return EqualsIgnoreCase(interactionProfilePath, "/interaction_profiles/facebook/touch_controller_pro")
                        ? NativeInputControllerFamily.MetaTouch
                        : NativeInputControllerFamily.Unknown;
                default:
                    return NativeInputControllerFamily.Unknown;
            }
        }

        public static bool ValidateSpec(ref NativeInputControllerProfileSpec spec)
        {
            if (!spec.Valid || !IsKnownFamily(spec.Family)) return false;
            if (!spec.GripLocalPositionOffset.IsFinite() || !spec.PointerLocalOriginOffset.IsFinite()) return false;

            NativeInputQuat gripNorm;
            NativeInputQuat ptrNorm;
            if (!spec.GripLocalRotationOffset.TryValidateAndNormalizeUnit(out gripNorm) ||
                !spec.PointerLocalRotationOffset.TryValidateAndNormalizeUnit(out ptrNorm))
            {
                return false;
            }

            if (!IsFiniteInRange(spec.TriggerPressThreshold, 0.05f, 1.0f) ||
                !IsFiniteInRange(spec.TriggerReleaseThreshold, 0.0f, spec.TriggerPressThreshold - 0.05f))
            {
                return false;
            }

            if (!IsFiniteInRange(spec.MoveStickDeadzone, 0.0f, 0.5f) ||
                !IsFiniteInRange(spec.TurnStickDeadzone, 0.0f, 0.5f))
            {
                return false;
            }

            if (!IsFiniteInRange(spec.SnapEngageThreshold, 0.1f, 1.0f) ||
                !IsFiniteInRange(spec.SnapReleaseThreshold, 0.0f, spec.SnapEngageThreshold - 0.05f))
            {
                return false;
            }

            return true;
        }

        public bool TryGetSpec(NativeInputControllerFamily family, out NativeInputControllerProfileSpec spec)
        {
            if (!enabled)
            {
                spec = default(NativeInputControllerProfileSpec);
                return false;
            }

            diagnostics.LookupsRequested++;
            switch (family)
            {
                case NativeInputControllerFamily.GenericOpenXr:
                    spec = GenericOpenXrSpec;
                    diagnostics.LookupsSucceeded++;
                    return true;
                case NativeInputControllerFamily.MetaTouch:
                    spec = MetaTouchSpec;
                    diagnostics.LookupsSucceeded++;
                    return true;
                case NativeInputControllerFamily.ValveIndex:
                    spec = ValveIndexSpec;
                    diagnostics.LookupsSucceeded++;
                    return true;
                case NativeInputControllerFamily.ViveWand:
                    spec = ViveWandSpec;
                    diagnostics.LookupsSucceeded++;
                    return true;
                case NativeInputControllerFamily.WindowsMixedReality:
                    spec = WindowsMixedRealitySpec;
                    diagnostics.LookupsSucceeded++;
                    return true;
                default:
                    spec = default(NativeInputControllerProfileSpec);
                    diagnostics.UnknownProfilesRejected++;
                    return false;
            }
        }

        public bool TryResolveByPath(string interactionProfilePath, out NativeInputControllerProfileSpec spec)
        {
            if (!enabled)
            {
                spec = default(NativeInputControllerProfileSpec);
                return false;
            }

            NativeInputControllerFamily family = ClassifyInteractionProfilePath(interactionProfilePath);
            return TryGetSpec(family, out spec);
        }

        public bool TryCreateWeaponMountConfig(
            NativeInputControllerFamily family,
            NativeInputMountHand hand,
            out NativeInputWeaponMountConfig config)
        {
            if (!enabled)
            {
                config = default(NativeInputWeaponMountConfig);
                return false;
            }
            if (!IsValidHand(hand))
            {
                config = default(NativeInputWeaponMountConfig);
                diagnostics.InvalidArgsRejected++;
                return false;
            }

            NativeInputControllerProfileSpec spec;
            if (!TryGetSpec(family, out spec))
            {
                config = default(NativeInputWeaponMountConfig);
                return false;
            }

            config = hand == NativeInputMountHand.Left
                ? NativeInputWeaponMountConfig.DefaultLeftHand()
                : NativeInputWeaponMountConfig.DefaultRightHand();
            config.LocalPositionOffset = spec.GripLocalPositionOffset;
            config.LocalRotationOffset = spec.GripLocalRotationOffset;
            return true;
        }

        public bool TryCreateWeaponMountConfig(
            string interactionProfilePath,
            NativeInputMountHand hand,
            out NativeInputWeaponMountConfig config)
        {
            if (!enabled)
            {
                config = default(NativeInputWeaponMountConfig);
                return false;
            }
            return TryCreateWeaponMountConfig(ClassifyInteractionProfilePath(interactionProfilePath), hand, out config);
        }

        public bool TryCreatePointerRayConfig(
            NativeInputControllerFamily family,
            NativeInputMountHand hand,
            out NativeInputPointerRayConfig config)
        {
            if (!enabled)
            {
                config = default(NativeInputPointerRayConfig);
                return false;
            }
            if (!IsValidHand(hand))
            {
                config = default(NativeInputPointerRayConfig);
                diagnostics.InvalidArgsRejected++;
                return false;
            }

            NativeInputControllerProfileSpec spec;
            if (!TryGetSpec(family, out spec))
            {
                config = default(NativeInputPointerRayConfig);
                return false;
            }

            config = hand == NativeInputMountHand.Left
                ? NativeInputPointerRayConfig.DefaultLeftHand()
                : NativeInputPointerRayConfig.DefaultRightHand();
            config.LocalOriginOffset = spec.PointerLocalOriginOffset;
            config.LocalRotationOffset = spec.PointerLocalRotationOffset;
            config.PressThreshold = spec.TriggerPressThreshold;
            config.ReleaseThreshold = spec.TriggerReleaseThreshold;
            return true;
        }

        public bool TryCreatePointerRayConfig(
            string interactionProfilePath,
            NativeInputMountHand hand,
            out NativeInputPointerRayConfig config)
        {
            if (!enabled)
            {
                config = default(NativeInputPointerRayConfig);
                return false;
            }
            return TryCreatePointerRayConfig(ClassifyInteractionProfilePath(interactionProfilePath), hand, out config);
        }

        public bool TryCreateComfortConfig(
            NativeInputControllerFamily family,
            NativeInputTurnMode turnMode,
            out NativeInputLocomotionComfortConfig config)
        {
            if (!enabled)
            {
                config = default(NativeInputLocomotionComfortConfig);
                return false;
            }
            if (!IsValidTurnMode(turnMode))
            {
                config = default(NativeInputLocomotionComfortConfig);
                diagnostics.InvalidArgsRejected++;
                return false;
            }

            NativeInputControllerProfileSpec spec;
            if (!TryGetSpec(family, out spec))
            {
                config = default(NativeInputLocomotionComfortConfig);
                return false;
            }

            config = turnMode == NativeInputTurnMode.Smooth
                ? NativeInputLocomotionComfortConfig.DefaultSmoothTurn()
                : NativeInputLocomotionComfortConfig.DefaultSnapTurn();
            config.TurnMode = turnMode;
            config.MoveDeadzone = spec.MoveStickDeadzone;
            config.TurnDeadzone = spec.TurnStickDeadzone;
            config.SnapEngageThreshold = spec.SnapEngageThreshold;
            config.SnapReleaseThreshold = spec.SnapReleaseThreshold;
            return true;
        }

        public bool TryCreateComfortConfig(
            string interactionProfilePath,
            NativeInputTurnMode turnMode,
            out NativeInputLocomotionComfortConfig config)
        {
            if (!enabled)
            {
                config = default(NativeInputLocomotionComfortConfig);
                return false;
            }
            return TryCreateComfortConfig(ClassifyInteractionProfilePath(interactionProfilePath), turnMode, out config);
        }

        private static bool EqualsIgnoreCase(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsValidHand(NativeInputMountHand hand)
        {
            return hand == NativeInputMountHand.Right || hand == NativeInputMountHand.Left;
        }

        private static bool IsValidTurnMode(NativeInputTurnMode turnMode)
        {
            return (uint)turnMode <= (uint)NativeInputTurnMode.Smooth;
        }

        private static bool IsFiniteInRange(float value, float min, float max)
        {
            // Ordered comparisons against finite bounds reject NaN and +/-Infinity.
            return value >= min && value <= max;
        }

        private static NativeInputQuat PitchDegreesUnit(double degrees)
        {
            double halfRad = degrees * Math.PI / 360.0;
            double sx = Math.Sin(halfRad);
            double cw = Math.Cos(halfRad);
            double invLen = 1.0 / Math.Sqrt(sx * sx + cw * cw);
            return new NativeInputQuat((float)(sx * invLen), 0.0f, 0.0f, (float)(cw * invLen));
        }

        private static NativeInputControllerProfileSpec BuildSpec(
            NativeInputControllerFamily family,
            NativeInputVec3 gripPos,
            double gripPitchDeg,
            NativeInputVec3 pointerOrigin,
            double pointerPitchDeg,
            float pressThresh,
            float releaseThresh,
            float moveDeadzone,
            float turnDeadzone,
            float snapEngage,
            float snapRelease)
        {
            return new NativeInputControllerProfileSpec
            {
                Valid = true,
                Family = family,
                GripLocalPositionOffset = gripPos,
                GripLocalRotationOffset = PitchDegreesUnit(gripPitchDeg),
                PointerLocalOriginOffset = pointerOrigin,
                PointerLocalRotationOffset = PitchDegreesUnit(pointerPitchDeg),
                TriggerPressThreshold = pressThresh,
                TriggerReleaseThreshold = releaseThresh,
                MoveStickDeadzone = moveDeadzone,
                TurnStickDeadzone = turnDeadzone,
                SnapEngageThreshold = snapEngage,
                SnapReleaseThreshold = snapRelease,
            };
        }
    }
}
