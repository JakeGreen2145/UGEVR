using System;
using System.Text;
using Valve.VR;

namespace Ugevr
{
    public struct NativeInputControllerProfileState
    {
        public bool Enabled;
        public NativeInputControllerFamily ActiveFamily;
        public bool ResolvedInfoLogged;
        public bool FallbackWarningLogged;
    }

    // Opt-in, fail-closed, zero-allocation wiring helper for NativeInputControllerBindingsProfile
    // in Injector.cs (OpenVR) and Injector.OpenXR.cs (OpenXR).
    // Disabled by default (UGEVR_NATIVE_INPUT_PROFILES=1): returns false / defaults with 0 B alloc.
    public static class NativeInputControllerProfileWiring
    {
        public const string ProfilePathEnvironmentKey = "UGEVR_NATIVE_INPUT_PROFILE_PATH";

        public static bool TryResolveAndBindFromDetector(
            ref NativeInputControllerProfileState state,
            ref NativeInputControllerBindingsProfile catalog,
            bool optInEnabled,
            string route,
            string explicitProfilePath,
            Func<string> detectProfilePath,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled)
            {
                state = default(NativeInputControllerProfileState);
                return false;
            }

            string path = !string.IsNullOrEmpty(explicitProfilePath)
                ? explicitProfilePath
                : (detectProfilePath != null ? detectProfilePath() : null);

            return TryResolveAndBind(
                ref state,
                ref catalog,
                true,
                route,
                path,
                logInfo,
                logWarning);
        }

        public static bool TryResolveAndBind(
            ref NativeInputControllerProfileState state,
            ref NativeInputControllerBindingsProfile catalog,
            bool optInEnabled,
            string route,
            string interactionProfilePath,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled)
            {
                state = default(NativeInputControllerProfileState);
                return false;
            }

            if (catalog == null)
            {
                catalog = new NativeInputControllerBindingsProfile(true);
            }
            if (!catalog.Enabled)
            {
                state.Enabled = false;
                state.ActiveFamily = NativeInputControllerFamily.Unknown;
                if (!state.FallbackWarningLogged && logWarning != null)
                {
                    state.FallbackWarningLogged = true;
                    logWarning("NATIVE_INPUT_PROFILE_FALLBACK route=" + (route ?? "unknown") +
                        " reason=catalog_disabled");
                }
                return false;
            }

            string effectivePath = interactionProfilePath;
            if (string.IsNullOrEmpty(effectivePath))
            {
                effectivePath = Environment.GetEnvironmentVariable(ProfilePathEnvironmentKey);
            }

            NativeInputControllerProfileSpec spec;
            if (catalog.TryResolveByPath(effectivePath, out spec) && spec.Valid)
            {
                bool changedFamily = state.ActiveFamily != spec.Family;
                state.Enabled = true;
                state.ActiveFamily = spec.Family;
                state.FallbackWarningLogged = false;
                if ((!state.ResolvedInfoLogged || changedFamily) && logInfo != null)
                {
                    state.ResolvedInfoLogged = true;
                    logInfo("NATIVE_INPUT_PROFILE_ENABLED route=" + (route ?? "unknown") +
                        " family=" + spec.Family);
                }
                return true;
            }

            state.Enabled = true;
            state.ActiveFamily = NativeInputControllerFamily.Unknown;
            state.ResolvedInfoLogged = false;
            if (!state.FallbackWarningLogged && logWarning != null)
            {
                state.FallbackWarningLogged = true;
                logWarning("NATIVE_INPUT_PROFILE_FALLBACK route=" + (route ?? "unknown") +
                    " reason=unknown_or_missing_profile path=" + (string.IsNullOrEmpty(effectivePath) ? "<none>" : effectivePath));
            }
            return false;
        }

        public static NativeInputWeaponMountConfig ResolveWeaponMountConfig(
            ref NativeInputControllerProfileState state,
            NativeInputControllerBindingsProfile catalog,
            NativeInputMountHand hand)
        {
            NativeInputWeaponMountConfig calibrated;
            if (state.Enabled && catalog != null &&
                state.ActiveFamily != NativeInputControllerFamily.Unknown &&
                catalog.TryCreateWeaponMountConfig(state.ActiveFamily, hand, out calibrated))
            {
                return calibrated;
            }
            return hand == NativeInputMountHand.Left
                ? NativeInputWeaponMountConfig.DefaultLeftHand()
                : NativeInputWeaponMountConfig.DefaultRightHand();
        }

        public static NativeInputPointerRayConfig ResolvePointerRayConfig(
            ref NativeInputControllerProfileState state,
            NativeInputControllerBindingsProfile catalog,
            NativeInputMountHand hand)
        {
            NativeInputPointerRayConfig calibrated;
            if (state.Enabled && catalog != null &&
                state.ActiveFamily != NativeInputControllerFamily.Unknown &&
                catalog.TryCreatePointerRayConfig(state.ActiveFamily, hand, out calibrated))
            {
                return calibrated;
            }
            return hand == NativeInputMountHand.Left
                ? NativeInputPointerRayConfig.DefaultLeftHand()
                : NativeInputPointerRayConfig.DefaultRightHand();
        }

        public static NativeInputLocomotionComfortConfig ResolveComfortConfig(
            ref NativeInputControllerProfileState state,
            NativeInputControllerBindingsProfile catalog,
            NativeInputTurnMode turnMode)
        {
            NativeInputLocomotionComfortConfig calibrated;
            if (state.Enabled && catalog != null &&
                state.ActiveFamily != NativeInputControllerFamily.Unknown &&
                catalog.TryCreateComfortConfig(state.ActiveFamily, turnMode, out calibrated))
            {
                return calibrated;
            }
            return turnMode == NativeInputTurnMode.Smooth
                ? NativeInputLocomotionComfortConfig.DefaultSmoothTurn()
                : NativeInputLocomotionComfortConfig.DefaultSnapTurn();
        }

        public static string TryReadOpenVrControllerType(CVRSystem vrSystem, NativeInputMountHand hand)
        {
            if (vrSystem == null) return null;
            ETrackedControllerRole role = hand == NativeInputMountHand.Left
                ? ETrackedControllerRole.LeftHand
                : ETrackedControllerRole.RightHand;
            return TryReadRoleControllerType(vrSystem, role);
        }

        public static string TryReadOpenVrRightHandControllerType(CVRSystem vrSystem)
        {
            return TryReadOpenVrControllerType(vrSystem, NativeInputMountHand.Right);
        }

        public static void Reset(
            ref NativeInputControllerProfileState state,
            ref NativeInputControllerBindingsProfile catalog)
        {
            state = default(NativeInputControllerProfileState);
            catalog = null;
        }

        private static string TryReadRoleControllerType(CVRSystem vrSystem, ETrackedControllerRole role)
        {
            uint index = vrSystem.GetTrackedDeviceIndexForControllerRole(role);
            if (index == OpenVR.k_unTrackedDeviceIndexInvalid) return null;
            var err = ETrackedPropertyError.TrackedProp_Success;
            var sb = new StringBuilder(128);
            uint len = vrSystem.GetStringTrackedDeviceProperty(
                index,
                ETrackedDeviceProperty.Prop_ControllerType_String,
                sb,
                (uint)sb.Capacity,
                ref err);
            if (err != ETrackedPropertyError.TrackedProp_Success || len <= 1u) return null;
            return sb.ToString();
        }
    }
}
