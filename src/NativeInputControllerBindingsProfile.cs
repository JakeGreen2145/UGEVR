using System;
using System.Collections.Generic;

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

        // The enum is the lookup key. Slot zero is the unavailable profile.
        private static readonly NativeInputControllerProfileSpec[] Profiles =
        {
            default(NativeInputControllerProfileSpec),
            BuildSpec(NativeInputControllerFamily.GenericOpenXr,
                new NativeInputVec3(0.0f, 0.0f, 0.0f), 0.0f,
                new NativeInputVec3(0.0f, 0.0f, 0.04f), 0.0f,
                0.75f, 0.45f, 0.15f, 0.15f, 0.70f, 0.35f),
            BuildSpec(NativeInputControllerFamily.MetaTouch,
                new NativeInputVec3(0.0f, -0.015f, 0.025f), -12.0f,
                new NativeInputVec3(0.0f, 0.01f, 0.055f), -15.0f,
                0.72f, 0.42f, 0.14f, 0.14f, 0.68f, 0.34f),
            BuildSpec(NativeInputControllerFamily.ValveIndex,
                new NativeInputVec3(0.0f, -0.01f, 0.03f), -18.0f,
                new NativeInputVec3(0.0f, 0.005f, 0.06f), -20.0f,
                0.74f, 0.44f, 0.16f, 0.16f, 0.70f, 0.35f),
            BuildSpec(NativeInputControllerFamily.ViveWand,
                new NativeInputVec3(0.0f, -0.02f, 0.04f), -35.0f,
                new NativeInputVec3(0.0f, 0.01f, 0.08f), -38.0f,
                0.78f, 0.48f, 0.22f, 0.22f, 0.75f, 0.38f),
            BuildSpec(NativeInputControllerFamily.WindowsMixedReality,
                new NativeInputVec3(0.0f, -0.015f, 0.03f), -22.0f,
                new NativeInputVec3(0.0f, 0.01f, 0.065f), -25.0f,
                0.76f, 0.46f, 0.18f, 0.18f, 0.72f, 0.36f),
        };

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

        public static bool IsEnvOptInEnabled() => RuntimeSettings.OptIn(OptInEnvironmentKey);

        public bool Enabled { get { return enabled; } }

        public NativeInputControllerProfileDiagnostics ReadDiagnostics()
        {
            return diagnostics;
        }

        public static bool IsKnownFamily(NativeInputControllerFamily family)
        {
            return family > NativeInputControllerFamily.Unknown && (int)family < Profiles.Length;
        }

        // Defer the alias table until an enabled lookup or explicit classification.
        private static class Aliases
        {
            internal static readonly Dictionary<string, NativeInputControllerFamily> ByPath =
                new Dictionary<string, NativeInputControllerFamily>(StringComparer.OrdinalIgnoreCase)
            {
                { "generic_openxr", NativeInputControllerFamily.GenericOpenXr },
                { "simple_controller", NativeInputControllerFamily.GenericOpenXr },
                { "/interaction_profiles/khr/simple_controller", NativeInputControllerFamily.GenericOpenXr },
                { "oculus_touch", NativeInputControllerFamily.MetaTouch },
                { "/interaction_profiles/oculus/touch_controller", NativeInputControllerFamily.MetaTouch },
                { "/interaction_profiles/meta/touch_pro_controller", NativeInputControllerFamily.MetaTouch },
                { "/interaction_profiles/meta/touch_controller_plus", NativeInputControllerFamily.MetaTouch },
                { "/interaction_profiles/facebook/touch_controller_pro", NativeInputControllerFamily.MetaTouch },
                { "knuckles", NativeInputControllerFamily.ValveIndex },
                { "index_controller", NativeInputControllerFamily.ValveIndex },
                { "/interaction_profiles/valve/index_controller", NativeInputControllerFamily.ValveIndex },
                { "vive_wand", NativeInputControllerFamily.ViveWand },
                { "vive_controller", NativeInputControllerFamily.ViveWand },
                { "/interaction_profiles/htc/vive_controller", NativeInputControllerFamily.ViveWand },
                { "windows_mixed_reality", NativeInputControllerFamily.WindowsMixedReality },
                { "hpmotioncontroller", NativeInputControllerFamily.WindowsMixedReality },
                { "/interaction_profiles/microsoft/motion_controller", NativeInputControllerFamily.WindowsMixedReality },
                { "/interaction_profiles/hp/mixed_reality_controller", NativeInputControllerFamily.WindowsMixedReality },
            };
        }

        public static NativeInputControllerFamily ClassifyInteractionProfilePath(string interactionProfilePath)
        {
            NativeInputControllerFamily family;
            return !string.IsNullOrEmpty(interactionProfilePath) && Aliases.ByPath.TryGetValue(interactionProfilePath, out family)
                ? family : NativeInputControllerFamily.Unknown;
        }

        public static bool ValidateSpec(ref NativeInputControllerProfileSpec spec)
        {
            NativeInputQuat normalized;
            return spec.Valid && IsKnownFamily(spec.Family) &&
                spec.GripLocalPositionOffset.IsFinite() && spec.PointerLocalOriginOffset.IsFinite() &&
                spec.GripLocalRotationOffset.TryValidateAndNormalizeUnit(out normalized) &&
                spec.PointerLocalRotationOffset.TryValidateAndNormalizeUnit(out normalized) &&
                IsFiniteInRange(spec.TriggerPressThreshold, 0.05f, 1.0f) &&
                IsFiniteInRange(spec.TriggerReleaseThreshold, 0.0f, spec.TriggerPressThreshold - 0.05f) &&
                IsFiniteInRange(spec.MoveStickDeadzone, 0.0f, 0.5f) &&
                IsFiniteInRange(spec.TurnStickDeadzone, 0.0f, 0.5f) &&
                IsFiniteInRange(spec.SnapEngageThreshold, 0.1f, 1.0f) &&
                IsFiniteInRange(spec.SnapReleaseThreshold, 0.0f, spec.SnapEngageThreshold - 0.05f);
        }

        public bool TryGetSpec(NativeInputControllerFamily family, out NativeInputControllerProfileSpec spec)
        {
            spec = default(NativeInputControllerProfileSpec);
            if (!enabled) return false;
            diagnostics.LookupsRequested++;
            if (!IsKnownFamily(family))
            {
                diagnostics.UnknownProfilesRejected++;
                return false;
            }
            spec = Profiles[(int)family];
            diagnostics.LookupsSucceeded++;
            return true;
        }

        private bool TryGetConfigSpec(NativeInputControllerFamily family, bool valid, out NativeInputControllerProfileSpec spec)
        {
            if (valid) return TryGetSpec(family, out spec);
            spec = default(NativeInputControllerProfileSpec);
            if (enabled) diagnostics.InvalidArgsRejected++;
            return false;
        }

        private NativeInputControllerFamily ResolveFamily(string path)
        {
            return enabled ? ClassifyInteractionProfilePath(path) : NativeInputControllerFamily.Unknown;
        }

        public bool TryResolveByPath(string interactionProfilePath, out NativeInputControllerProfileSpec spec)
        {
            return TryGetSpec(ResolveFamily(interactionProfilePath), out spec);
        }

        public bool TryCreateWeaponMountConfig(
            NativeInputControllerFamily family,
            NativeInputMountHand hand,
            out NativeInputWeaponMountConfig config)
        {
            config = default(NativeInputWeaponMountConfig);
            NativeInputControllerProfileSpec spec;
            if (!TryGetConfigSpec(family, IsValidHand(hand), out spec)) return false;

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
            return TryCreateWeaponMountConfig(ResolveFamily(interactionProfilePath), hand, out config);
        }

        public bool TryCreatePointerRayConfig(
            NativeInputControllerFamily family,
            NativeInputMountHand hand,
            out NativeInputPointerRayConfig config)
        {
            config = default(NativeInputPointerRayConfig);
            NativeInputControllerProfileSpec spec;
            if (!TryGetConfigSpec(family, IsValidHand(hand), out spec)) return false;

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
            return TryCreatePointerRayConfig(ResolveFamily(interactionProfilePath), hand, out config);
        }

        public bool TryCreateComfortConfig(
            NativeInputControllerFamily family,
            NativeInputTurnMode turnMode,
            out NativeInputLocomotionComfortConfig config)
        {
            config = default(NativeInputLocomotionComfortConfig);
            NativeInputControllerProfileSpec spec;
            if (!TryGetConfigSpec(family, IsValidTurnMode(turnMode), out spec)) return false;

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
            return TryCreateComfortConfig(ResolveFamily(interactionProfilePath), turnMode, out config);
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
