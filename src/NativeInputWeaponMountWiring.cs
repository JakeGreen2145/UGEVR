using System;
using UnityEngine;

namespace Ugevr
{
    // Opt-in, fail-closed factory & late-attachment helper for wiring
    // NativeInputWeaponMountController into Injector.cs / Injector.OpenXR.cs.
    // Disabled by default (UGEVR_NATIVE_WEAPON_MOUNT=1): returns false with 0 B alloc.
    public static class NativeInputWeaponMountWiring
    {
        public static bool TryAttachWeaponMount(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            return optInEnabled && TryAttachWeaponMount(host, true, route,
                NativeInputWeaponMountConfig.DefaultRightHand(), null, logInfo, logWarning);
        }

        public static bool TryAttachWeaponMount(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            NativeInputWeaponMountConfig config,
            Transform initialTarget,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled || host?.WeaponMountController != null) return false;
            if (host == null || !host.Active) return false;
            if (!host.HasPoseSource("WEAPON_MOUNT", route, logWarning)) return false;

            var controller = new NativeInputWeaponMountController(true, config);
            if (!host.AttachWeaponMountController(controller)) return false;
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
            Action<string> logInfo,
            Action<string> logWarning)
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
