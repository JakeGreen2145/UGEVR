using System;
using UnityEngine;

namespace Ugevr
{
    // Public entry points support both startup and late attachment. Check the
    // opt-in and the existing slot before allocating controllers or logging.
    public static class NativeInputComfortWiring
    {
        public static bool TryAttachComfortController(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            Action<string> logInfo, Action<string> logWarning)
        {
            return optInEnabled && TryAttachComfortController(host, true, route,
                NativeInputLocomotionComfortConfig.DefaultSnapTurn(), logInfo, logWarning);
        }

        public static bool TryAttachComfortController(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            NativeInputLocomotionComfortConfig config,
            Action<string> logInfo, Action<string> logWarning)
        {
            if (!optInEnabled || host?.ComfortController != null) return false;
            if (!NativeInputRuntimeHost.CanAttach(host, "COMFORT", route, logWarning, needsPoses: false)) return false;

            var controller = new NativeInputLocomotionComfortController(true, config);
            if (!NativeInputRuntimeHost.Require(host.AttachComfortController(controller), "COMFORT", route, "attach_refused", logWarning)) return false;
            logInfo?.Invoke("NATIVE_INPUT_COMFORT_ENABLED route=" + (route ?? "unknown") +
                " turnMode=" + config.TurnMode + " vignette=" + config.VignetteEnabled);
            return true;
        }
    }

    public static class NativeInputHeightCalibrationWiring
    {
        public static bool TryAttachHeightCalibrator(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            Action<string> logInfo, Action<string> logWarning)
        {
            return optInEnabled && TryAttachHeightCalibrator(host, true, route,
                NativeInputHeightCalibratorConfig.DefaultStanding(), logInfo, logWarning);
        }

        public static bool TryAttachHeightCalibrator(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            NativeInputHeightCalibratorConfig config,
            Action<string> logInfo, Action<string> logWarning)
        {
            if (!optInEnabled || host?.HeightCalibrator != null) return false;
            if (!NativeInputRuntimeHost.CanAttach(host, "HEIGHT_CALIBRATION", route, logWarning)) return false;

            var controller = new NativeInputSeatedStandingHeightCalibrator(true, config);
            if (!NativeInputRuntimeHost.Require(host.AttachHeightCalibrator(controller), "HEIGHT_CALIBRATION", route, "attach_refused", logWarning)) return false;
            logInfo?.Invoke("NATIVE_INPUT_HEIGHT_CALIBRATION_ENABLED route=" + (route ?? "unknown") +
                " mode=" + config.Mode);
            return true;
        }
    }

    public static class NativeInputPointerRayWiring
    {
        public static bool TryAttachPointerRayRouter(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            Action<string> logInfo, Action<string> logWarning)
        {
            return optInEnabled && TryAttachPointerRayRouter(host, true, route,
                NativeInputPointerRayConfig.DefaultRightHand(), logInfo, logWarning);
        }

        public static bool TryAttachPointerRayRouter(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            NativeInputPointerRayConfig config,
            Action<string> logInfo, Action<string> logWarning)
        {
            if (!optInEnabled || host?.PointerRayRouter != null) return false;
            if (!NativeInputRuntimeHost.CanAttach(host, "POINTER_RAY", route, logWarning)) return false;

            var router = new NativeInputPointerRayRouter(true, config);
            if (!NativeInputRuntimeHost.Require(host.AttachPointerRayRouter(router), "POINTER_RAY", route, "attach_refused", logWarning)) return false;
            logInfo?.Invoke("NATIVE_INPUT_POINTER_RAY_ENABLED route=" + (route ?? "unknown") +
                " hand=" + router.Config.Hand + " smoothing=" + router.Config.SmoothingEnabled);
            return true;
        }

        public static bool TryShutdownHostPreservingPointerRelease(
            ref NativeInputRuntimeHost host,
            ref NativeInputPointerRayState terminalPointerState,
            string reason,
            Action<string> logWarning)
        {
            return NativeInputRuntimeHost.TryRelease(ref host, ref terminalPointerState, reason, logWarning);
        }

        public static NativeInputPointerRayState ReadPointerRayState(
            NativeInputRuntimeHost host,
            ref NativeInputPointerRayState terminalPointerState)
        {
            return host?.PointerRayEnabled == true ? host.LastPointerRayState : terminalPointerState;
        }
    }

    public static class NativeInputWeaponMountWiring
    {
        public static bool TryAttachWeaponMount(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            Action<string> logInfo, Action<string> logWarning)
        {
            return optInEnabled && TryAttachWeaponMount(host, true, route,
                NativeInputWeaponMountConfig.DefaultRightHand(), null, logInfo, logWarning);
        }

        public static bool TryAttachWeaponMount(
            NativeInputRuntimeHost host, bool optInEnabled, string route,
            NativeInputWeaponMountConfig config,
            Transform initialTarget,
            Action<string> logInfo, Action<string> logWarning)
        {
            if (!optInEnabled || host?.WeaponMountController != null) return false;
            if (!NativeInputRuntimeHost.CanAttach(host, "WEAPON_MOUNT", route, logWarning)) return false;

            var controller = new NativeInputWeaponMountController(true, config);
            if (!NativeInputRuntimeHost.Require(host.AttachWeaponMountController(controller), "WEAPON_MOUNT", route, "attach_refused", logWarning)) return false;
            bool bound = !ReferenceEquals(initialTarget, null) && initialTarget != null && host.SetWeaponMountTarget(initialTarget);
            logInfo?.Invoke("NATIVE_INPUT_WEAPON_MOUNT_" + (bound ? "ENABLED" : "WAITING_FOR_TARGET") +
                " route=" + (route ?? "unknown") + " hand=" + config.Hand + " targetBound=" + bound);
            return true;
        }

        // Binds a live game Transform onto an attached weapon-mount host and logs
        // transition from WAITING_FOR_TARGET to ENABLED.
        public static bool TryBindWeaponMountTarget(
            NativeInputRuntimeHost host,
            Transform target,
            string route,
            Action<string> logInfo, Action<string> logWarning)
        {
            if (host == null || !host.Active || !host.WeaponMountEnabled) return false;
            if (ReferenceEquals(target, null) || target == null)
            {
                logWarning?.Invoke("NATIVE_INPUT_WEAPON_MOUNT_WAITING_FOR_TARGET route=" + (route ?? "unknown") +
                    " reason=null_or_destroyed_target targetBound=False");
                return false;
            }
            if (!host.SetWeaponMountTarget(target)) return false;
            logInfo?.Invoke("NATIVE_INPUT_WEAPON_MOUNT_ENABLED route=" + (route ?? "unknown") + " targetBound=True");
            return true;
        }
    }
}
