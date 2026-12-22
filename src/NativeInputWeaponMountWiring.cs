using System;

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
            if (!optInEnabled) return false;
            return TryAttachWeaponMount(
                host,
                true,
                route,
                NativeInputWeaponMountConfig.DefaultRightHand(),
                logInfo,
                logWarning);
        }

        public static bool TryAttachWeaponMount(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            NativeInputWeaponMountConfig config,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return false;
            if (host == null || !host.Active || host.WeaponMountController != null)
            {
                return false;
            }
            if (!host.SixDofEnabled)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_WEAPON_MOUNT_DISABLED route=" + (route ?? "unknown") +
                        " reason=missing_sixdof_provider prerequisite=UGEVR_NATIVE_INPUT_SIXDOF=1");
                }
                return false;
            }

            var controller = new NativeInputWeaponMountController(true, config);
            if (!host.AttachWeaponMountController(controller))
            {
                return false;
            }

            if (logInfo != null)
            {
                logInfo("NATIVE_INPUT_WEAPON_MOUNT_ENABLED route=" + (route ?? "unknown") +
                    " hand=" + config.Hand);
            }
            return true;
        }
    }
}
