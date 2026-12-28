using System;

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

        public static bool TryResolveAndBind(
            ref NativeInputControllerProfileState state,
            ref NativeInputControllerBindingsProfile catalog,
            bool optInEnabled,
            string route,
            string interactionProfilePath,
            Action<string> logInfo,
            Action<string> logWarning,
            Func<string> detectProfilePath = null)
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

            string effectivePath = string.IsNullOrEmpty(interactionProfilePath) ? detectProfilePath?.Invoke() : interactionProfilePath;
            if (string.IsNullOrEmpty(effectivePath))
            {
                effectivePath = RuntimeSettings.Read(ProfilePathEnvironmentKey);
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

        public static void Reset(
            ref NativeInputControllerProfileState state,
            ref NativeInputControllerBindingsProfile catalog)
        {
            state = default(NativeInputControllerProfileState);
            catalog = null;
        }
    }
}
